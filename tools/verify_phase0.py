#!/usr/bin/env python3
"""verify_phase0.py — Final completeness & integrity check for Phase 0 deliverables."""

import json
import sys
from pathlib import Path

REQUIRED_FILES = [
    "tools/ts3_dbpf.py",
    "tools/ts3_pe_scan.py",
    "tools/ts3_mono_scan.py",
    "tools/decompile_all.ps1",
    "tools/launch_isolated.ps1",
    "tools/README.md",
    "extracted/s3sa_manifest.json",
    "extracted/gameplaydata_catalog.json",
    "re_ghidra/ts3_mono_bridge.json",
    "re_ghidra/ts3_native_map.json",
    "re_ghidra/ts3_pe_imports.json",
    "re_ghidra/project/TS3W_167.rep/project.prp",
    "_test_profile/clean/Documents/Electronic Arts/The Sims 3/Mods/Resource.cfg",
    "_test_profile/benchmark/Documents/Electronic Arts/The Sims 3/Mods/Resource.cfg",
    "docs/README.md",
    "docs/00_ARCHITECTURE_OVERVIEW.md",
    "docs/01_NATIVE_MONO_BRIDGE.md",
    "docs/02_FLAGSHIP1_BOTTLENECK_DOSSIER.md",
]

all_ok = True
for rel in REQUIRED_FILES:
    p = Path(rel)
    ok = p.exists() and p.stat().st_size > 0
    print(f"[{'OK' if ok else 'FAIL'}] {rel} ({p.stat().st_size if p.exists() else 0:,d} bytes)")
    all_ok = all_ok and ok

dlls = sorted(Path("extracted/dlls").glob("*.dll"))
mz_ok = all(d.read_bytes()[:2] == b"MZ" for d in dlls)
cs_files = list(Path("decompiled/cs").rglob("*.cs"))
mb = json.loads(Path("re_ghidra/ts3_mono_bridge.json").read_text(encoding="utf-8"))
nm = json.loads(Path("re_ghidra/ts3_native_map.json").read_text(encoding="utf-8"))
aob_ok = all(a["unique_match"] for a in mb["aob_verification"])
ic_resolved = mb["internal_calls_summary"]["resolved_native_handlers"]
ic_total = mb["internal_calls_summary"]["total_icalls"]

print(f"\nDLLs extracted : {len(dlls)} (all valid MZ PE: {mz_ok})")
print(f".cs decompiled : {len(cs_files):,d}")
print(f"Ghidra funcs   : {nm['function_count']:,d}")
print(f"InternalCalls  : {ic_resolved:,d} / {ic_total:,d} native C++ handlers resolved")
print(f"AOB signatures : {len(mb['aob_verification'])} / {len(mb['aob_verification'])} unique (all_ok={aob_ok})")

if not (all_ok and len(dlls) == 10 and mz_ok and len(cs_files) >= 9700 and aob_ok and ic_resolved >= 1750):
    print("\nPHASE 0 AUDIT: FAILED")
    sys.exit(1)

print("\nPHASE 0 AUDIT: ALL CHECKS PASSED")
