![TS3 CoreBridge + SimFluidity v1.0 — Simulation & Routing Optimizer for The Sims 3](branding/banner_corebridge_simfluidity_v1.svg)

# TS3 CoreBridge — SimFluidity v1.2.1

**Zero-Placebo Simulation & Routing Engine Optimizer for The Sims 3**

If Speed 3 turns a busy evening in Isla Paradiso into a series of long pauses, SimFluidity targets some of the work behind those pauses. It spaces out idle NPC updates, gives Sims a break from repeatedly planning failed routes and fixes a houseboat problem that can leave a boat linked to the wrong port.

With ErrorTrap v100, Overwatch v123 and MasterController v135 installed, average frame time fell from 50.36 ms in v1.1 to 43.27 ms in v1.2. The 95th percentile fell from 113.71 ms to 77.08 ms.

**Download** `TS3_CoreBridge_SimFluidity_v1.2.zip` · **Platform** Windows x64 · **Audited game build** 1.67.2.024037 · **Preset** 18 optimizations enabled

## SimFluidity v1.2 with NRaas (revision 7)

- `nonResidentialLotScanSkip` — Skip the nearby lot scan when the outdoor score cannot use its results on a non-residential lot.
- `boundedEnvironmentScores` — Keep only the highest outdoor scores that can contribute under the current tuning. Preserve ties and the original order of addition.
- `alarmCatchUp` — Advance overdue repeating alarms directly to the first scheduled tick at or after the current time.
- `reactionRoomShortCircuit` — Skip both visibility checks when the room test already rules out a reaction.

Both versions ran for three minutes at Speed 3 on the same Isla Paradiso save (baseline_isla_A) with the three NRaas mods above. Times are in milliseconds. Lower is better.

![Isla Paradiso at Speed 3 with NRaas](branding/benchmark_v1_2.svg)

| Metric (ms) | Vanilla | v1.1 + NRaas | v1.2 + NRaas | vs v1.1 |
|---|---:|---:|---:|---:|
| Average frame time | 59.95 | 50.36 | 43.27 | −14.1% |
| 1% low (global) | 1,689.3 | 791.9 | 605.15 | −23.6% |
| P95 frame time | — | 113.71 | 77.08 | −32.2% |
| CalculateSimEnvironmentScore total | — | 1,271.7 | 352.07 | −72.3% |
| Autonomy.Update total | — | 97,589 | 46,257 | −52.6% |

Compared with Vanilla, v1.2 reduced average frame time by 27.8% and global 1% low frame time by 64.2%. The longest Autonomy.Update call fell from 5,782 ms in v1.1 to 2,120 ms in v1.2. These runs measure the full preset and cannot isolate the effect of a single switch.

## Features

- **Fewer idle wake-ups.** Eligible off-screen NPCs with low simulation detail wait 15–25 ticks between idle updates. Staggered wake-ups spread the work across ticks.
- **Fewer repeated route failures.** The mod limits rapid retries toward the same area and reduces extra failure animations out of view. A newly opened path may take a little longer to retry.
- **Houseboats and ports.** If a docked houseboat fails to leave port, the interaction stops before assigning a new gangway. Eligible NPCs sitting in boats also skip a land-based turning check.
- **Less temporary work.** SimFluidity avoids unnecessary lists for empty buff and opportunity queues, simplifies motive display updates and skips selected weather-scoring allocations. Route callbacks reuse a follower lookup between adjacent checks.
- **Alarm scheduling.** Busy lots share a soft dispatch budget of about 15.6 ms per simulation tick. A single long callback can still exceed that budget. Some alarms may run later.
- **Independent controls.** Each feature has a specific code path and an off switch. The release keeps the game's autonomy clock and the full event dispatch system.

## v1.0 benchmarks

**Test G** compared the same heavy Isla Paradiso save at Speed 3 for three minutes per configuration. Lower times are better. The changes below describe the complete preset, so they cannot establish how much any one toggle contributed.

![Vanilla and SimFluidity benchmark on Isla Paradiso](branding/benchmark_isla_paradiso.svg)

| Measurement | Vanilla | SimFluidity v1.0 | Change |
|---|---:|---:|---:|
| Average frame-time interval | 59.95 ms | 47.10 ms | −21.4% |
| 1% Low, global | 1,689.3 ms | 610.7 ms | −63.8% |
| Worst freeze spike | >5,663 ms | 2,074 ms | >3.58 s shorter |
| Total Routing C++ CPU / 10k ticks¹ | 44.31 s | 15.66 s | −64.7% |
| Route.PlanFromPoint average | 361.5 ms | 28.5 ms | −92.1% |
| CheckAndUpdateForHouseboats average | 38.3 ms | 7.94 ms | −79.3% |

**How to read the results.** CoreBridge samples simulation timing. Taking the inverse of the mean interval gives about 16.7 versus 21.2 intervals per second, equivalent to **about +27% FPS** by this estimate. There was no separate GPU presentation measurement. The global 1% Low here is the average duration of the slowest 1% of samples, in milliseconds.

¹ The routing label follows the benchmark report. Timing includes callbacks, waits and nested plans, so it cannot isolate native CPU time. Only the routing total in this table is normalized per 10,000 simulation ticks. Hardware, world, weather, population and other mods can all affect your results.

## SimFluidity v1.1 with NRaas

We ran the same Isla Paradiso save for three minutes at Speed 3 on patch 1.67 with ErrorTrap v100, Overwatch v123 and MasterController v135. Average frame time was **50.36 ms** (16.0% below Vanilla). ErrorTrap logged no script exceptions, and the save reloaded successfully.

![Vanilla, v1.0 standalone and v1.1 with three NRaas mods](branding/benchmark_v1_1_nraas.svg)

In v1.1 the patcher groups related IL changes into modules and checks method layouts. Offline tests covered `TS3.exe` detection in a simulated 1.69 installation and all 24 probes with ErrorTrap P169’s `ScriptCore.dll`. We haven’t run the game on 1.69 yet.

## Requirements and compatibility

Use a **64-bit Windows PC** running the 32-bit Windows edition of The Sims 3. Install the [.NET 8 Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/8.0) for the patcher and the [Microsoft Visual C++ v14 Redistributable for x86](https://aka.ms/vs/17/release/vc_redist.x86.exe) for the native plug-in. The dashboard and .NET SDK are optional.

The installer can locate Steam, EA App, Origin and retail folders. The original v1.0 release checks assembly hashes from **1.67.2.024037**. There is no native Mac build.

| Existing setup | What to do |
|---|---|
| NRaas Overwatch | Keep your package. Overwatch can still perform scheduled cleanup. Check its timing and logs on a copy of your save. |
| NRaas ErrorTrap or another core mod | Match the mod to your game patch. The original v1.0 release skips optimizations for unrecognized assemblies. Some features need both assemblies. |
| Smooth Patch / TS3Patch.asi | Keep the existing loader. Confirm that it loads additional ASI files from the base game's Bin folder. |
| Sims3SettingsSetter (S3SS) | Expected compatible — not yet live-tested. S3SS applies native patches. CoreBridge uses a native ASI to load managed Mono IL edits. Use one shared 32-bit ASI loader for both. |
| Simler90 / Ts3Fixes | **Do not mix with the legacy v1.2.0 ZIP.** In current source, CoreBridge recognizes UPDATE242 and preserves all three Simler90 assemblies byte-for-byte while leaving UI-side modules eligible (offline-verified; live test pending — see `docs/20_SIMLER90_FULL_COMPATIBILITY.md`). |
| Apex Radiance | Keep its files. Setup treats ApexRadiance.asi as an existing loader marker and skips the optional proxy. |
| DXVK or ReShade | Keep your graphics files. SimFluidity ships no d3d9.dll and does not replace the graphics wrapper. |

These are coexistence guidelines. The release has not been tested with every combination of mod versions.

## Save safety

CoreBridge patches game assemblies as they load and caches the generated copies. Your installed game assemblies and save files stay in place. New runtime fields use `[Persistable(false)]` so the game excludes them from serialized fields.

**Back up your saves first.** The game checks the code of suspended tasks when resuming a save. Changing a patch or game version may interrupt a pending interaction. The mod can also change the timing of alarms and NPC retries during play. Try a separate **Save As** slot before continuing a long-running household. Removing the mod cannot undo gameplay already saved or repair old port links.

## Easy install

1. Close the game and launcher. Back up your saves, then extract the entire ZIP to its own folder outside the game. Keep this folder for removal.
2. Run **Install_SimFluidity.bat**. Select your base game or paste its path. Confirm the player folder containing your Mods and Saves, normally `Documents\Electronic Arts\The Sims 3`. If you use OneDrive or a localized player folder, check this path carefully. Setup creates missing mod folders and a default Resource.cfg when needed.
3. Launch the game normally. Try a copy of your save. Look in `Game\Bin\CoreBridgeCache\corebridge_native.log` for `monoHook=1`. On the first launch, look for new cache files and check for fallback warnings.

The updated installer skips the optional proxy if it finds `version.dll`, `dinput8.dll`, `wininet.dll`, `TS3Patch.asi`, `ApexRadiance.asi` or `Sims3SettingsSetter.asi`. Otherwise it adds the included proxy and records ownership. **Keep one ASI loader. Never replace an existing loader DLL.** A filename alone cannot confirm that both plug-ins load.

**Using S3SS with an older v1.2 installer?** If it does not check for `wininet.dll` or S3SS, use manual installation and omit the optional proxy. The bundled proxy loads CoreBridge only.

## Manual install

Use this route if you manage your own files or if setup stops at a linked or cloud-managed folder. Verify the actual destinations first. Stop and review any file conflict.

1. Copy the contents of `Manual_Install\Game\Bin\` into the base game's `Game\Bin\`. Keep the `CoreBridge.Patcher` folder intact. The JSON goes next to `CoreBridge.Native.asi`.
2. Place `Manual_Install\Mods\Packages\CoreBridge.Managed.package` in the player folder's `Mods\Packages\`. If `Mods\Resource.cfg` is missing, copy `Manual_Install\Resource.cfg` there. Keep existing rules and check for `PackedFile Packages/*.package`.
3. Only if there is no ASI loader and none of the markers above, copy `Manual_Install\Optional_ASI_Loader\version.dll` into `Game\Bin\`. The supplied proxy loads CoreBridge only. Keep a record of every file you add.

The two small files in `CoreBridge.Patcher\refs` contain only type information generated for the patcher. Keep them there. They contain no game implementation and must never replace game files.

## Configuration guide

Close the game, make a backup and edit **Game\Bin\corebridge_patches.json**. Save as UTF-8 without BOM. Use lowercase JSON booleans and keep `simFluidityRevision` at 7. Restart after each change. The new configuration gets its own cache key.

| Setting | Default | What it controls |
|---|---:|---|
| `lowLodSleepTicks` | 15 | Base sleep for eligible low-detail NPCs. |
| `lowLodSleepJitter` | true | Adds 0–10 ticks. When enabled with a base of zero, it uses 15. |
| `motiveLerp` | true | Updates the 11 supported motive displays without copying the full list. |
| `rainHail` | true | Skips disposable interaction creation for selected NPC weather checks. |
| `offCameraRouteFailSkip` | true | Replaces eligible off-camera reactions with a 60-tick wait. |
| `houseboatHelmLeavePortFix` | true | Stops port reassignment after a failed departure. |
| `boatTurnJigSkip` | true | Skips a land turning test for eligible seated boat NPCs. |
| `lotReactionsIdleSkip` | true | Reduces work for empty or single-entry reaction lists. |
| `routeStormBackoff` | true | Adds a longer wait after repeated failures at the same destination. |
| `alarmFrameBudget` | true | Shares alarm dispatch time across lots. |
| `routePlanStormBreaker` | true | Temporarily pauses repeated failed plans to nearby destinations. |
| `routeCallbackFollowerReuse` | true | Reuses a follower lookup within each route callback. |
| `emptyDelayedBuffsSkip` | true | Skips copying an empty delayed-buff list. Active buffs still update. |
| `emptyOpportunitiesSkip` | true | Skips empty queues while preserving travel callbacks and rejection expiry. |
| `nonResidentialLotScanSkip` | true | Skips the unused lot scan on non-residential lots. |
| `boundedEnvironmentScores` | true | Limits outdoor sorting when tuning permits a cutoff. |
| `alarmCatchUp` | true | Computes the next due tick for overdue repeating alarms. |
| `reactionRoomShortCircuit` | true | Skips visibility checks after a failed room test. |

To restore the original NPC wake-up schedule, set both `lowLodSleepTicks` to `0` and `lowLodSleepJitter` to `false`. Leave the 24 probes and assembly list intact. The top-level `enabled` switch controls assembly patching. Turning it off leaves the installed plug-in and managed package on disk.

## FAQ

**Will this fix every freeze?**  
No. Large callbacks, complex routes, content and unrelated mods can still cause stalls. If an NPC takes too long to retry a newly opened route, test with `routePlanStormBreaker` off first. Compare the same save and camera position.

**Does it slow down my selected Sim?**  
The NPC sleep and retry guards exclude the active Sim and selectable Sims at decision time. A sleep already in progress can finish after a selection change. Shared alarms may indirectly affect the active household.

**Why is the first launch slower?**  
The patcher creates cached copies for the game assemblies and current configuration. It may run again after edits. The game account needs write access to the cache directory.

**What if there is no log?**  
Check the two runtimes, the base game path and the loader. A loose ASI file is a plug-in, not proof of a working loader. If the log reports `monoHook=0`, check your game build. If it reports a fallback, check the patcher folder and JSON. Keep your original loader in place.

**How do I uninstall?**  
Close the game and launcher. For automatic installation, run **Uninstall_SimFluidity.bat** with the original folders. Keep `Game\Bin\CoreBridge.SimFluidity.install.json` until then. The uninstaller checks recorded hashes, preserves changed files and cleans newly generated default cache entries. It retains the mod configuration when other mods need it. Review any files it reports as modified.

For manual installation, remove only what you copied. Remove the proxy only if you added it yourself. Leave other loaders, mods, shared settings and saves untouched.

## Changelog v1.0

- First public package with the revision 5 preset, 14 enabled options and 24 profiling points.
- Added follower lookup reuse and fast paths for empty buff and opportunity queues.
- Protected the Go Home timer against invalid or restored timestamps and tightened NPC eligibility checks.
- Removed the experimental autonomy budget after it regressed performance.
- Added loader-aware installation, file receipts, selective removal and a separate manual loader option.

Independent community project. The Sims 3 belongs to its respective rights holders. This project is not affiliated with or endorsed by Electronic Arts.
