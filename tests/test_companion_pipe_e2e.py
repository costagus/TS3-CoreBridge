#!/usr/bin/env python3
"""
test_companion_pipe_e2e.py — Black-box Named Pipe -> Companion64 -> HTTP Dashboard & CSV/JSON Export smoke test.
Uses randomized pipe name (TS3_COREBRIDGE_PIPE_NAME), ephemeral HTTP port (TS3_COREBRIDGE_HTTP_PORT),
and isolated temp export directory (--export-dir / TS3_COREBRIDGE_EXPORT_DIR).
"""

from __future__ import annotations

import csv
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
import uuid

PIPE_ACCESS_OUTBOUND = 0x00000002
PIPE_TYPE_BYTE = 0x00000000
PIPE_WAIT = 0x00000000
INVALID_HANDLE_VALUE = wintypes.HANDLE(-1).value
ERROR_PIPE_CONNECTED = 535

CTS3_MAGIC = 0x33535443  # "CTS3"
CTS3_VERSION = 1
REC_SESSION_META = 1
REC_FRAME_TICK = 2
REC_MEMORY_STATS32 = 3
REC_PROFILE_SAMPLE = 4
REC_ROUTE_EVENT = 5

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
kernel32.CreateNamedPipeW.argtypes = [
    wintypes.LPCWSTR,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.DWORD,
    wintypes.LPVOID,
]
kernel32.CreateNamedPipeW.restype = wintypes.HANDLE
kernel32.ConnectNamedPipe.argtypes = [wintypes.HANDLE, wintypes.LPVOID]
kernel32.ConnectNamedPipe.restype = wintypes.BOOL
kernel32.WriteFile.argtypes = [
    wintypes.HANDLE,
    wintypes.LPCVOID,
    wintypes.DWORD,
    ctypes.POINTER(wintypes.DWORD),
    wintypes.LPVOID,
]
kernel32.WriteFile.restype = wintypes.BOOL
kernel32.FlushFileBuffers.argtypes = [wintypes.HANDLE]
kernel32.FlushFileBuffers.restype = wintypes.BOOL
kernel32.DisconnectNamedPipe.argtypes = [wintypes.HANDLE]
kernel32.DisconnectNamedPipe.restype = wintypes.BOOL
kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
kernel32.CloseHandle.restype = wintypes.BOOL


def find_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def find_companion_command(workspace: Path) -> list[str]:
    release_dir = workspace / "src" / "Companion64" / "bin" / "Release"
    if release_dir.exists():
        exes = list(release_dir.rglob("Companion64.exe"))
        if exes:
            return [str(exes[0])]
        dlls = list(release_dir.rglob("Companion64.dll"))
        if dlls:
            return [r"C:\Program Files\dotnet\dotnet.exe", str(dlls[0])]
    raise FileNotFoundError(
        f"Companion64 binary not found under {release_dir}. Build src/Companion64/Companion64.csproj first."
    )


def build_packet(record_type: int, seq: int, payload: bytes) -> bytes:
    header = struct.pack("<IHHII", CTS3_MAGIC, CTS3_VERSION, record_type, len(payload), seq)
    return header + payload


def write_all(pipe_handle: wintypes.HANDLE, data: bytes) -> None:
    written = wintypes.DWORD(0)
    ok = kernel32.WriteFile(pipe_handle, data, len(data), ctypes.byref(written), None)
    if not ok or written.value != len(data):
        err = ctypes.get_last_error()
        raise OSError(f"WriteFile failed (written={written.value}/{len(data)}, winerr={err})")


NO_PROXY_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def http_get(url: str, timeout: float = 5.0) -> tuple[int, str, bytes]:
    req = urllib.request.Request(url, method="GET")
    try:
        with NO_PROXY_OPENER.open(req, timeout=timeout) as resp:
            return resp.status, resp.headers.get("Content-Type", ""), resp.read()
    except urllib.error.HTTPError as e:
        return e.code, e.headers.get("Content-Type", "") if e.headers else "", e.read()


def main() -> int:
    workspace = Path(__file__).resolve().parent.parent
    companion_base_cmd = find_companion_command(workspace)

    port = find_free_port()
    pipe_short = f"TS3CoreBridgeSmoke_{uuid.uuid4().hex[:12]}"
    pipe_full = f"\\\\.\\pipe\\{pipe_short}"

    # Inherit the parent's Windows ACL so the test and Companion can both write.
    temp_root = Path(tempfile.gettempdir()) / f"cb_companion_e2e_{uuid.uuid4().hex}"
    temp_root.mkdir()
    export_dir = temp_root / "exports"
    appdata_dir = temp_root / "appdata"
    dotnet_home = temp_root / "dotnet_home"
    export_dir.mkdir(parents=True, exist_ok=True)
    appdata_dir.mkdir(parents=True, exist_ok=True)
    dotnet_home.mkdir(parents=True, exist_ok=True)

    pipe_handle = INVALID_HANDLE_VALUE
    proc: subprocess.Popen[str] | None = None

    try:
        print(f"[E2E] Pipe={pipe_full} Port={port} ExportDir={export_dir}")
        pipe_handle = kernel32.CreateNamedPipeW(
            pipe_full,
            PIPE_ACCESS_OUTBOUND,
            PIPE_TYPE_BYTE | PIPE_WAIT,
            1,
            65536,
            65536,
            5000,
            None,
        )
        if pipe_handle == INVALID_HANDLE_VALUE or pipe_handle == 0:
            raise OSError(f"CreateNamedPipeW failed: winerr={ctypes.get_last_error()}")

        connect_result = {"ok": False, "err": 0}

        def accept_pipe() -> None:
            ok = kernel32.ConnectNamedPipe(pipe_handle, None)
            err = ctypes.get_last_error()
            if ok or err == ERROR_PIPE_CONNECTED:
                connect_result["ok"] = True
            else:
                connect_result["err"] = err

        accept_thread = threading.Thread(target=accept_pipe, daemon=True)
        accept_thread.start()

        env = os.environ.copy()
        env["TS3_COREBRIDGE_PIPE_NAME"] = pipe_short
        env["TS3_COREBRIDGE_HTTP_PORT"] = str(port)
        env["TS3_COREBRIDGE_EXPORT_DIR"] = str(export_dir)
        env["ASPNETCORE_URLS"] = f"http://127.0.0.1:{port}"
        env["APPDATA"] = str(appdata_dir)
        env["DOTNET_CLI_HOME"] = str(dotnet_home)

        cmd = companion_base_cmd + ["--port", str(port), "--export-dir", str(export_dir)]
        proc = subprocess.Popen(
            cmd,
            cwd=str(workspace),
            env=env,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )

        accept_thread.join(timeout=15.0)
        if not connect_result["ok"]:
            rc = proc.poll()
            raise RuntimeError(
                f"Companion64 did not connect to {pipe_full} within 15s (pipe_err={connect_result['err']}, proc_rc={rc})"
            )

        print("[E2E] Companion64 connected to mock Named Pipe. Streaming CTS3 telemetry...")
        seq = 1
        qpc_freq = 10_000_000
        base_qpc = 1_000_000_000

        # 1. SessionMeta
        prof_b = b"clean_smoke"
        world_b = b"Sunset Valley"
        meta_payload = (
            struct.pack("<IqqIH", 4242, qpc_freq, int(time.time() * 1000), 0x08, len(prof_b))
            + prof_b
            + struct.pack("<H", len(world_b))
            + world_b
        )
        write_all(pipe_handle, build_packet(REC_SESSION_META, seq, meta_payload))
        seq += 1

        # 2. 120 FrameTick packets:
        # 100 @ 16.0 ms, 14 @ 25.0 ms, 4 @ 45.0 ms, 2 @ 120.0 ms
        frame_times = ([16.0] * 100) + ([25.0] * 14) + ([45.0] * 4) + ([120.0] * 2)
        for i, ft in enumerate(frame_times):
            qpc = base_qpc + i * 160_000
            payload = struct.pack("<qdIIII", qpc, ft, i + 1, 10 + (i % 5), 2 + (i % 3), 50)
            write_all(pipe_handle, build_packet(REC_FRAME_TICK, seq, payload))
            seq += 1

        # 3. 4 MemoryStats32 packets with decreasing free VA and GC drop for positive-delta Mono bytes/s:
        # Mono heap: 100 MB -> 130 MB (+30MB) -> 80 MB (-50MB GC drop) -> 110 MB (+30MB)
        mem_samples = [
            (0, 4_194_304, 1_500_000, 1_200_000, 2_694_304, 100_000_000),
            (1, 4_194_304, 1_800_000, 900_000, 2_394_304, 130_000_000),
            (2, 4_194_304, 2_100_000, 600_000, 2_094_304, 80_000_000),
            (3, 4_194_304, 2_200_000, 500_000, 1_994_304, 110_000_000),
        ]
        for idx, tot_va, comm_va, lfb, free_va, mono_bytes in mem_samples:
            qpc = base_qpc + idx * 2_500_000  # 0.25s steps
            payload = struct.pack("<qIIIIq", qpc, tot_va, comm_va, lfb, free_va, mono_bytes)
            write_all(pipe_handle, build_packet(REC_MEMORY_STATS32, seq, payload))
            seq += 1
            time.sleep(0.15)

        # 4. ProfileSamples covering all ProbeIds 1..24
        for pid in range(1, 25):
            start_t = base_qpc + pid * 1000
            end_t = start_t + (pid * 5_000)  # 0.5 us * pid * 1000 -> distinct hotspot weights
            payload = struct.pack("<IIqqQII", pid, 10, start_t, end_t, 0xABCDEF00 + pid, 0, 0)
            write_all(pipe_handle, build_packet(REC_PROFILE_SAMPLE, seq, payload))
            seq += 1

        # Synthetic count-only row outcomes must survive zero durations and a full top-24.
        for pid in (5500, 5500, 5507):
            payload = struct.pack("<IIqqQII", pid, 1, 0, 0, 0, 0, 0)
            write_all(pipe_handle, build_packet(REC_PROFILE_SAMPLE, seq, payload))
            seq += 1

        # 5. RouteEvents: RoutePlanResultType (1=Succeeded, >=2=Failed*, 0x10000=OffCamera)
        # Include 3 GoHome events for actorId=1000 to trigger goHomeStormActors >= 1
        route_events = [
            (1001, 1, 1),        # Plan Succeeded (resultType=1)
            (1002, 1, 0x10002),  # Plan Failed + OffCamera (resultType=2, flag=0x10000)
            (1003, 2, 3),        # Replan FailedNoPath (resultType=3)
            (1004, 3, 2),        # RouteFail
            (1000, 4, 0),        # GoHome #1 (actor 1000)
            (1000, 4, 0),        # GoHome #2 (actor 1000)
            (1000, 4, 0),        # GoHome #3 (actor 1000 -> GoHomeStorm)
            (1005, 5, 0),        # Houseboat
            (1006, 6, 0),        # SubwayStation
            (1007, 7, 0),        # ElevatorSpinWait
        ]
        for idx, (actor_id, ekind, rflags) in enumerate(route_events):
            payload = struct.pack("<qqQQII", base_qpc + idx * 10_000, 250_000, actor_id, 2000, ekind, rflags)
            write_all(pipe_handle, build_packet(REC_ROUTE_EVENT, seq, payload))
            seq += 1

        kernel32.FlushFileBuffers(pipe_handle)

        # Poll /api/telemetry until all 120 frames are processed
        base_url = f"http://127.0.0.1:{port}"
        telemetry = None
        deadline = time.time() + 15.0
        while time.time() < deadline:
            try:
                status, _, body = http_get(f"{base_url}/api/telemetry", timeout=2.0)
                if status == 200:
                    data = json.loads(body.decode("utf-8"))
                    fs = data.get("frameStats", {})
                    if fs.get("sampleCount", 0) >= 120:
                        telemetry = data
                        break
            except Exception:
                pass
            time.sleep(0.2)

        if telemetry is None:
            raise AssertionError("Timed out waiting for /api/telemetry to ingest 120 FrameTick samples")

        print("[E2E] Telemetry ingested. Verifying HTTP endpoints...")

        # Check GET /
        st, ctype, html_bytes = http_get(f"{base_url}/")
        assert st == 200, f"GET / expected 200, got {st}"
        assert "html" in ctype.lower(), f"GET / unexpected Content-Type: {ctype}"
        assert b"<html" in html_bytes.lower(), "GET / did not return HTML document"

        # Check GET /api/telemetry metrics
        fs = telemetry["frameStats"]
        assert fs["sampleCount"] >= 120, f"Unexpected sampleCount: {fs}"
        assert 15.0 <= fs["p50Ms"] <= 17.0, f"Unexpected P50: {fs['p50Ms']}"
        assert fs["p95Ms"] >= fs["p50Ms"], f"P95 < P50: {fs}"
        assert fs["p99Ms"] >= fs["p95Ms"], f"P99 < P95: {fs}"
        assert fs["onePercentLowMs"] >= 45.0, f"Unexpected 1% Low (expected worst 1% >= 45ms): {fs['onePercentLowMs']}"

        ms = telemetry["memoryStats"]
        mono_rate = ms.get("avgMonoBytesPerSec", ms.get("monoBytesPerSec", 0))
        assert mono_rate > 0, f"Expected positive-delta Mono allocation rate > 0 across GC drop, got {ms}"

        hotspots = telemetry.get("topHotspots", [])
        assert len(hotspots) == 24, f"Expected all 24 probes in topHotspots, got {len(hotspots)}"
        hotspot_ids = {int(h["probeId"]) for h in hotspots}
        assert hotspot_ids == set(range(1, 25)), f"Missing ProbeIds in topHotspots: {set(range(1, 25)) - hotspot_ids}"

        rs = telemetry.get("routeSummary")
        assert rs is not None, f"Missing routeSummary in telemetry: {telemetry.keys()}"
        assert rs["routePlanFailures"] >= 2, f"Expected routePlanFailures >= 2, got {rs}"
        assert rs["routePlanFailRate"] > 0.0, f"Expected routePlanFailRate > 0, got {rs}"
        assert rs["offCameraFailures"] >= 1, f"Expected offCameraFailures >= 1, got {rs}"
        assert rs["routeFailEvents"] >= 1, f"Expected routeFailEvents >= 1, got {rs}"
        assert rs["goHomeStormActors"] >= 1, f"Expected goHomeStormActors >= 1, got {rs}"
        assert rs["houseboatEvents"] >= 1, f"Expected houseboatEvents >= 1, got {rs}"
        assert rs["subwayStationEvents"] >= 1, f"Expected subwayStationEvents >= 1, got {rs}"
        assert rs["elevatorSpinEvents"] >= 1, f"Expected elevatorSpinEvents >= 1, got {rs}"

        # Check GET /api/export?format=json&label=smoke_test
        st, ctype, exp_json_bytes = http_get(f"{base_url}/api/export?format=json&label=smoke_test")
        assert st == 200, f"JSON export expected 200, got {st}"
        assert "json" in ctype.lower(), f"JSON export unexpected Content-Type: {ctype}"
        exp_json = json.loads(exp_json_bytes.decode("utf-8"))
        assert exp_json.get("schemaVersion") == 1, f"Unexpected schemaVersion: {exp_json}"
        assert exp_json.get("label") == "smoke_test", f"Unexpected label: {exp_json}"
        for req_key in ("sessionMeta", "frameStats", "memoryStats", "topHotspots", "routeSummary"):
            assert req_key in exp_json, f"Export JSON missing '{req_key}'"
        assert exp_json["memoryStats"]["avgMonoBytesPerSec"] > 0, f"Export memoryStats positive-delta Mono rate <= 0: {exp_json['memoryStats']}"
        assert exp_json["memoryStats"]["minLargestFreeMb"] > 0, f"Export memoryStats minLargestFreeMb <= 0: {exp_json['memoryStats']}"

        summary_path = export_dir / "smoke_test_summary.json"
        hotspots_csv = export_dir / "smoke_test_hotspots.csv"
        frames_csv = export_dir / "smoke_test_frames.csv"
        assert summary_path.is_file(), f"Missing exported file: {summary_path}"
        assert hotspots_csv.is_file(), f"Missing exported file: {hotspots_csv}"
        assert frames_csv.is_file(), f"Missing exported file: {frames_csv}"

        # Check GET /api/export?format=csv&label=smoke_test (hotspots) & table=frames
        st, ctype, csv_bytes = http_get(f"{base_url}/api/export?format=csv&label=smoke_test")
        assert st == 200, f"CSV export expected 200, got {st}"
        assert "csv" in ctype.lower(), f"CSV export unexpected Content-Type: {ctype}"
        csv_rows = list(csv.reader(csv_bytes.decode("utf-8").splitlines()))
        assert len(csv_rows) >= 25, f"CSV hotspots export expected header + 24 probes, got {len(csv_rows)} rows"

        st, ctype, frames_http_bytes = http_get(f"{base_url}/api/export?format=csv&table=frames&label=smoke_test")
        assert st == 200, f"CSV frames export expected 200, got {st}"
        assert "csv" in ctype.lower(), f"CSV frames export unexpected Content-Type: {ctype}"
        frames_http_rows = list(csv.reader(frames_http_bytes.decode("utf-8").splitlines()))
        assert len(frames_http_rows) >= 121, f"CSV frames export expected header + >=120 rows, got {len(frames_http_rows)}"

        hotspots_rows = list(csv.reader(hotspots_csv.read_text(encoding="utf-8").splitlines()))
        frames_rows = list(csv.reader(frames_csv.read_text(encoding="utf-8").splitlines()))
        counters = {int(r[0]): (int(r[5]), float(r[6])) for r in hotspots_rows[1:] if int(r[0]) >= 5500}
        assert counters == {5500: (2, 0.0), 5507: (1, 0.0)}, counters
        assert len(hotspots_rows) >= 25, f"smoke_test_hotspots.csv expected header + 24 probes, got {len(hotspots_rows)}"
        assert len(frames_rows) >= 121, f"smoke_test_frames.csv expected header + >=120 rows, got {len(frames_rows)}"

        # Exercise the expanded dashboard after checking the legacy top-24 contract.
        for pid in range(25, 59):
            payload = struct.pack("<IIqqQII", pid, 1, base_qpc, base_qpc + 10_000, 0, 0, 0)
            write_all(pipe_handle, build_packet(REC_PROFILE_SAMPLE, seq, payload))
            seq += 1
        kernel32.FlushFileBuffers(pipe_handle)
        deadline = time.monotonic() + 5
        while True:
            _, _, body = http_get(f"{base_url}/api/telemetry?topN=58")
            rows = {h["probeId"]: h for h in json.loads(body)["topHotspots"]}
            if set(rows) == set(range(1, 59)):
                break
            assert time.monotonic() < deadline, "Incomplete modular dashboard"
            time.sleep(0.05)
        for pid, name in enumerate(("InteractiveData", "Screen", "Dismissal", "CasExit"), 55):
            assert rows[pid]["group"] == "FastLoad" and rows[pid]["name"] == "FastLoad." + name
            assert rows[pid]["callCount"] == 1 and rows[pid]["totalMs"] == 1, rows[pid]

        # Check path-traversal rejection -> HTTP 400
        for bad_label in ("../bad", "bad/sub", "bad%20label"):
            st, _, _ = http_get(f"{base_url}/api/export?format=json&label={bad_label}")
            assert st == 400, f"Expected HTTP 400 for invalid label '{bad_label}', got {st}"

        print("[PASS] test_companion_pipe_e2e.py passed all Named Pipe, Dashboard, Metric, Export, and Security assertions.")
        return 0

    finally:
        if pipe_handle not in (INVALID_HANDLE_VALUE, 0):
            kernel32.DisconnectNamedPipe(pipe_handle)
            kernel32.CloseHandle(pipe_handle)
        if proc is not None and proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=5)
            except subprocess.TimeoutExpired:
                proc.kill()
        shutil.rmtree(temp_root, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
