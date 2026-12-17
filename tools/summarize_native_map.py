import json
from pathlib import Path

mb = json.loads(Path("re_ghidra/ts3_mono_bridge.json").read_text(encoding="utf-8"))
nm = json.loads(Path("re_ghidra/ts3_native_map.json").read_text(encoding="utf-8"))

print("=== GHIDRA SUMMARY ===")
print("function_count:", nm.get("function_count"))
print("s3sa_anchors:", [(a["anchor_va"], a["function"], a["entry"], len(a.get("decompiled", ""))) for a in nm.get("s3sa_anchors", [])])
print("s3sa_call_chain:", [(c["relation"], c["name"], c["va"], len(c.get("decompiled", ""))) for c in nm.get("s3sa_call_chain", [])])
print("win32_imports:", [(w["import"], w["addr"], w["xref_count"]) for w in nm.get("win32_imports", [])])

print("\n=== KEY INTERNAL CALLS (EXACT C++ VAs) ===")
prefixes = [
    "ScriptCore.Simulator::",
    "ScriptCore.Queries::",
    "ScriptCore.Route::Route_Plan",
    "ScriptCore.Route::Route_Replan",
    "ScriptCore.Route::Route_Create",
    "ScriptCore.Route::Route_BeginFollowing",
    "ScriptCore.Route::Route_FindObstacles",
    "ScriptCore.RouteManager::",
    "ScriptCore.LoadSaveManager::",
    "ScriptCore.ProfilerUtils::",
]
for ic in mb["internal_calls"]:
    if any(ic["name"].startswith(p) for p in prefixes):
        print(f"  {ic['name']:66s} -> {ic.get('native_fn_va')}")
