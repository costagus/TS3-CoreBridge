# FastLoad · Wave 1

Development only. No live speed, memory or compatibility claim. [Research and source locations](16_FASTLOAD_RESEARCH_AND_PLAN.md) cover the native movie state machine and managed transitions. Movie skipping is outside this wave.

## Configuration

The modular development plan includes `fastload` in `CoreBridge/base.json`. Its descriptor is `CoreBridge/modules/fastload.json`, schema 1, revision 1. All five booleans default to false. A flat legacy plan needs no migration. Module identity, revision, patcher build identity, resolved flags and probe definitions participate in the modular plan digest. A missing descriptor for an explicitly enabled module is a configuration error.

| Option | Effective behavior |
|---|---|
| `timing` | Adds probes 55–58 when base telemetry is enabled. Independent of CAS timing. |
| `forceStaticLoading` | Sets the local option value to zero after the GetOption call, before debug flags and selection. The original disabled branch resets the chosen index. No change to Options.ini. The player cannot earn hidden-object rewards in this mode. |
| `skipUnusedInteractiveData` | Defers catalog construction when the option is off or static mode is active. With interactive loading enabled and no override, the original parser runs at startup. |
| `shortenLoadDismissal` | Uses a 0.1 s scheduled delay in place of 0.5 s for static save loads with no pending swap. Retains five UI ticks, progress interpolation, the debug gate, the task, audio and layout teardown. Travel, new games and interactive screens keep the stock delay. |
| `shortenCasExitMinimum` | Sets a 1 s deadline in place of 3 s only when waitOnLot is true. Preserves the lot wait, modal task, fade, focus and cleanup. The household creation path without a lot barrier keeps 3 s. The deadline overlaps other work. |

The two shorter delays are experimental presentation changes. A completed callback does not guarantee that all textures are visible or input is ready. A timer difference is not a measured speedup.

## Catalog handoff and failure behavior

The two images can be patched independently. Gameplay looks up a versioned public UI field once at startup. Static and lazy modes use distinct field names. A missing matching field, denied registration or unavailable option in automatic mode falls back to the full parser. The slot uses the game's existing Sims3.UI.Function delegate. No UI dependency on Gameplay is added.

On deferral the public catalog is a non-null empty list. UI checks the option before a lazy request. When the checkbox is re-enabled the next selection can load the catalog. A forced screen request in automatic mode also requests it. The callback is consumed before invocation. The parser builds locally and publishes at completion. Recursive requests see no partial rows. Empty and missing catalogs follow the ordinary static path. A one-entry catalog selects index zero outside first-time future travel. In pinned static mode the option stays effectively off even if the stored checkbox changes.

The original XML order, localization, point values and reward code remain in place. A third-party consumer that expects a fully populated public list at startup may observe an empty list. Disable deferral in that case. The default foreign gameplay policy remains skip. On a foreign Gameplay image UI-only options may still apply independently. The runtime registration fallback is not a patch-time warning, so confirm actual work with probe 55.

The patcher checks each site's original method signature, locals, instructions, references and exception regions against the local IL layout. A mismatch rejects dependent changes and reports a warning. Strict mode refuses partial results. Revalidate layouts on other game builds. New fields carry Persistable(false). No thread-local storage, file I/O in probes or new game UI is used.

## Probe semantics

| ID | Companion64 label | Interval |
|---|---|---|
| 55 | FastLoad.InteractiveData | Gameplay startup parser entry to return, including the decision and registration on a deferred run. A later lazy callback is outside this interval. |
| 56 | FastLoad.Screen | LoadingScreenController.Init to successful Dispose, per layout instance. Interactive swaps may create multiple samples. |
| 57 | FastLoad.Dismissal | First Unload request for an existing instance to its Dispose. A swap without Unload does not start this timer. |
| 58 | FastLoad.CasExit | CAS exit dialog construction after the base constructor to its Dispose after the modal returns. Includes the overlapping wait and fade. |

The UI intervals use instance-local QPC timestamps and the existing native profile sample call. No managed allocations per timing call. A missing start or incomplete transition is not a zero-duration sample. Probe 57 overlaps 56. Do not sum these intervals. Record launcher-to-menu and click-to-responsive-world separately using synchronized capture. No native boot clock is installed here.

## Isolated A/B

Run from the repository root. Use the workspace isolation loader and an existing benchmark save copy. Confirm profile redirection before loading a save. Staging alone starts no game and installs nothing.

```powershell
dotnet build src/CoreBridge.Patcher -c Release
dotnet build src/Companion64 -c Release
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1
```

The stage script creates separate descriptors and flattened A.json and B.json under `build/fastload-dev/benchmark/`. Both keep baseline probes 1–24 and add 55–58. SimFluidity and CAS Index optimizations are excluded from this comparison. A enables FastLoad timing only. B adds all four changes. Cache directories are case-specific. Restage after each build.

1. Set the interactive checkbox **off** in the isolated profile for both arms to compare equivalent static UI. Use a second, separately labelled cohort with the checkbox on to test the override. Keep the same save, expansions, foreground focus, camera, frame limiter, mods and connection state.
2. In one PowerShell window start a fresh Companion64 for each run. Use a unique label. In another window launch the matching arm.

```powershell
# Window 1
.\src\Companion64\bin\Release\net8.0\Companion64.exe --port 5088 --export-dir build\fastload-dev\benchmark\reports --export-on-exit fast_A_01

# Window 2
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1 -Launch A
```

3. Keep the game foreground. Load the same save, wait for responsive Live Mode and visible lot detail, enter and exit CAS through the same route, then quit without saving. Check the native cache log and the Companion dashboard at http://127.0.0.1:5088/. Stop Companion with Ctrl+C after samples arrive. Use the full hotspots CSV for low-frequency probes. Repeat with `-Launch B` and `fast_B_01`.
4. Prime both patch caches before warm trials. Alternate AB and BA for at least five valid pairs. Separate first-run patch costs, reboot trials and warm restarts. Compare counts, per-transition durations, memory and first interaction. Record errors, missing samples and outliers. A combined run cannot attribute a gain to one option. For attribution enable one change at a time in a separate modular plan.
5. Check loading audio, failed saves, repeated menu returns, travel, active household, keyboard focus, camera, modal cleanup and rewards. For a re-enable test run deferral alone, start with the option off, then enable it in the menu before loading. Exercise household creation separately from returns that wait for a lot. Stop on a stuck transition or missing content.

## Offline checks

`powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1` includes individual, combined and mixed plans, divergent UI and foreign Gameplay fixtures, IL checks for callback and lot barriers, and execution of the emitted startup gate and UI catalog helper against test doubles. The latter runs under .NET 8 and cannot certify the game's Mono runtime, reflection permissions, on-screen readiness or memory behavior.
