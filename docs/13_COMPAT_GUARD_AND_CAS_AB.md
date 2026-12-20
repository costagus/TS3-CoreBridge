# Gameplay core-mod guard and CAS A/B comparison

## Scope

The December 18 incident report describes an access violation and a breakpoint during a session using a modified gameplay image. The reported SHA-256 prefix was `77e0cdab`. The Simler90 DLL was unavailable for reproduction. The guard addresses the risk of rewriting an already modified image. The crash cause remains unconfirmed.

The guard reads the CLR assembly identity from the input bytes. It applies to `Sims3GameplaySystems` even if the filename is temporary. The pinned reference is the locally extracted `extracted/dlls/Sims3GameplaySystems.dll` with SHA-256 `1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5`. Another EA build may also differ. A digest mismatch alone does not identify a mod.

### Policy

Set the top-level property in `CoreBridge/base.json` and restart the game.

```json
"foreignGameplayPolicy": "skip"
```

| Input | Behavior |
| --- | --- |
| Pinned gameplay image | Run the existing IL guards and instrument only enabled targets. |
| Reported digest prefix or type, assembly reference or member reference containing Ts3Fixes or simler90 | Keep the entire gameplay image byte-for-byte, including its original methods. No injected profiler, helpers or fields. This overrides both policies. A prefix is a precautionary signal, not proof of identity. |
| Other gameplay image with `skip` | Same whole-image fallback. This is the default for modular and legacy configurations. |
| Other gameplay image with `verifyMethods` | Opt-in diagnostic mode for unmarked builds. Requires a separately extracted reference file matching the full pinned digest. Missing or mismatched reference falls back to the whole image. |
| ScriptCore or UI | Keep their existing guards. The gameplay allowlist does not block ErrorTrap P169 ScriptCore. |

For `verifyMethods`, point `--ref-dir` or `TS3_COREBRIDGE_REF_DIR` at the directory containing the clean reference. The guard compares method signatures, flags, local types, instructions, branch targets, member scopes and exception regions before editing. It checks all overloads of a target name. An added or missing overload also counts as a change. Each dependent patch is disabled as a unit and probes on changed methods are removed. For example, a change to AlarmManager.Simulate excludes alarmCatchUp, alarmFrameBudget and probe 1. The original patch-specific validators still apply.

This mode can reserialize a foreign image. It cannot establish that a mod left every dependency, runtime hook or gameplay invariant intact. Keep `skip` for normal use. Maintain the target map in `GameplayGuard.cs` when adding gameplay patches. A gameplay skip can leave UI probes active. A missing probe 25 then has a known explanation. The ScriptCore route gate has a pass-through path when gameplay callbacks are absent (`Patches/RoutePlanner.cs`, callback lookup and gate).

### Diagnostics and caching

- CLI warnings include the actual and reference digests, the reason, affected options and probe IDs. A normal whole-image fallback writes the original bytes. Strict mode rejects foreign gameplay results, including partially verified ones, before writing an output. Use a fresh output path.
- The native bridge forwards patcher diagnostics to `corebridge_native.log` under the selected cache directory. If output matches the input, Mono receives the original buffer and original copy flag. On a patcher error or timeout, the bridge also uses the original input.
- Update the native bridge and patcher together. An older loader can serve a stale native cache entry before starting a new patcher. The new bridge bypasses that cache for gameplay. Modular and legacy gameplay runs use separate managed cache directories, `modules-v2` and `legacy-guard-v1`. The managed CLI checks foreign gameplay identity before accepting a cache hit and never stores a foreign gameplay result.
- Discovery order is `TS3_COREBRIDGE_MANIFEST`, then `CoreBridge/base.json` beside the native module, then `corebridge_patches.json`. A present but invalid modular configuration keeps original images. It cannot silently enable a legacy preset. The loader resolves the plan once and verifies its digest at patch time.
- Save JSON as UTF-8 without BOM. The plan includes module revisions, effective switches, policy and patcher build identity. The SimFluidity descriptor remains revision 1 with patch revision 7. CAS Index revision 2 retains four disabled optimization switches and disabled timing in development. An empty SimFluidity options object inherits the sibling legacy settings. Explicit false and zero win. CAS options start disabled even when inherited legacy data contains CAS flags.

## Comparing CAS exports

Use Python 3.9 or newer. Only the standard library is required.

```powershell
python tools/compare_cas_ab.py reports/A_summary.json reports/B_summary.json --markdown reports/CAS_AB.md
python tools/compare_cas_ab.py reports/A_hotspots.csv reports/B_hotspots.csv --count-threshold 15
```

Keep each pair of `<label>_summary.json` and `<label>_hotspots.csv` together. The summary contains only the top N hotspots. The CSV contains all exported hotspots. The tool joins matching siblings, checks the overlap and refuses conflicting probe values. A standalone CSV lacks global metrics. A standalone summary can omit CAS probes. Missing rows are N/A. Zero calls are reported separately. Frame-history CSV is not a hotspot export.

The terminal and optional Markdown report show A, B, signed B minus A and percent change relative to A for call count, total, average and maximum milliseconds on probes 25–30. A zero baseline has no percentage. The default call-count warning threshold is 20% relative to A. It is a comparison aid, not a confidence interval. The report includes available frame percentiles, 1% low times, committed and free virtual address space, largest free block and Mono metrics. Higher timings, higher memory usage and smaller free blocks trigger directional warnings. A memory difference alone does not demonstrate a leak.

For a repeatable run, use the same profile, CC, mods, Sim and sequence of actions. Alternate A/B order. Separate cold opening from repeated category changes. Confirm timings are enabled on both sides and check the native log before interpreting missing calls. MasterController proxies can bypass EA methods. Fewer probe 25 calls can also be an intended result of skipping inactive categories. Compare the outer category timings and visual results. Do not sum nested probes.

## Validation boundaries

- `python tests/test_compare_cas_ab.py` uses only synthetic exports under `tests/fixtures/cas_synthetic/`. It covers mixed formats, a truncated summary, zero calls, unequal counts, memory changes and Markdown output.
- `powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1` includes a changed alarm body, synthetic Simler90 markers, a stale cache entry, reference-based isolation, strict rejection, Wave 2 configurations, the legacy preset and native manifest discovery in a temporary directory.
- Live validation still requires the actual affected package, the correct EA reference for each build, a fresh process with the updated loader and a check of the native log. Test MasterController Integration and Smooth Patch separately. Verify CAS ordering, UI behavior, save/reload and stability before drawing conclusions about the crashes or performance.
