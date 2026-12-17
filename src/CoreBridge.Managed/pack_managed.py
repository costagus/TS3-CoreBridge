#!/usr/bin/env python3
"""
Pack CoreBridge.Managed.dll (S3SA) and CoreBridgeBootstrap tuning (_XML)
into build/managed/CoreBridge.Managed.package via tools/ts3_dbpf.py.
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path


def main() -> int:
    script_dir = Path(__file__).resolve().parent
    repo_root = script_dir.parent.parent
    build_dir = repo_root / "build" / "managed"
    dll_path = build_dir / "CoreBridge.Managed.dll"
    xml_path = build_dir / "CoreBridge.Managed.CoreBridgeBootstrap.xml"
    manifest_path = build_dir / "CoreBridge.Managed.dbpf.json"
    package_path = build_dir / "CoreBridge.Managed.package"
    ts3_dbpf = repo_root / "tools" / "ts3_dbpf.py"

    if not dll_path.is_file():
        print(
            f"[ERROR] Compiled DLL not found: {dll_path}. Run src/CoreBridge.Managed/build.ps1 first.",
            file=sys.stderr,
        )
        return 1

    if not ts3_dbpf.is_file():
        print(f"[ERROR] DBPF tool not found: {ts3_dbpf}", file=sys.stderr)
        return 1

    build_dir.mkdir(parents=True, exist_ok=True)

    tuning_xml = (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        "<base>\n"
        "  <Current_Tuning>\n"
        '    <kInstantiator value="True" />\n'
        "  </Current_Tuning>\n"
        "</base>\n"
    )
    xml_path.write_text(tuning_xml, encoding="utf-8")

    manifest = {
        "resources": [
            {
                "type_id": "0x073FAA07",
                "group_id": "0x00000000",
                "instance_name": "CoreBridge.Managed.dll",
                "wrap_s3sa": True,
                "file": str(dll_path),
            },
            {
                "type_id": "0x0333406C",
                "group_id": "0x00000000",
                "instance_name": "CoreBridge.Managed.CoreBridgeBootstrap",
                "file": str(xml_path),
            },
        ]
    }
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")

    pack_res = subprocess.run(
        [sys.executable, str(ts3_dbpf), "pack", str(package_path), str(manifest_path)],
        capture_output=True,
        text=True,
        check=False,
    )
    if pack_res.stdout:
        print(pack_res.stdout.strip())
    if pack_res.returncode != 0:
        if pack_res.stderr:
            print(pack_res.stderr.strip(), file=sys.stderr)
        return pack_res.returncode

    list_res = subprocess.run(
        [sys.executable, str(ts3_dbpf), "list", str(package_path)],
        capture_output=True,
        text=True,
        check=False,
    )
    if list_res.stdout:
        print(list_res.stdout.strip())
    if list_res.returncode != 0:
        if list_res.stderr:
            print(list_res.stderr.strip(), file=sys.stderr)
        return list_res.returncode

    if "S3SA" not in list_res.stdout or "_XML" not in list_res.stdout:
        print(
            "[ERROR] Packed DBPF verification failed: expected both S3SA and _XML resources.",
            file=sys.stderr,
        )
        return 1

    print(f"[CoreBridge.Managed] Verified DBPF package: {package_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
