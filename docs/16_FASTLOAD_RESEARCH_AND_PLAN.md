# FastLoad research and test plan

Static review · 20 December 2026 · Windows x86 · proposal only

## Decision

Start with measurement and the interactive loading data parser. A player can already turn off the hidden-object game. The code still builds its catalog at startup. That is the best supported opportunity to remove work while keeping the player's existing choice. Separately, measure the delay between readiness and dismissal. Shortening a transition changes perceived latency even when file loading takes exactly as long.

| Priority | Candidate | Evidence | Decision |
|---|---|---|---|
| 1 | Skip unused hidden-object data | Startup XML registers an unconditional parser. Local base data references 123 sheets. | Managed prototype with an option-change path, or explicit static-only mode |
| 2 | Shorter loading screen dismissal | Five UI ticks followed by a timed task requesting 0.5 s. Some callers wait for disposal. | Instrument first. Retain the task and teardown sequence |
| 3 | Shorter CAS exit minimum | Three-second deadline can overlap actual work | Measure remaining wait by exit type. Hold until readiness is independently verified |
| 4 | Skip opening movies | Four separate native states and matching package resources | Prefer an existing compatible resource override. Native path requires separate validation |
| 5 | Menu metadata and game tips | Repeated calls, transient images and growing list copies | Attribute time and allocation before introducing caches |

No live timings, physical disk reads, peak memory savings or compatibility results were measured. All addresses below are preferred virtual addresses for this one executable. No writes to game resources, configuration or binaries were made.

### Source key

Line numbers refer to the local decompilation. For example, `G/UI/MainMenuModel.cs` expands to `decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/UI/MainMenuModel.cs`.

| Prefix | Directory |
|---|---|
| G | `decompiled/cs/Sims3GameplaySystems/Sims3/Gameplay/` |
| U | `decompiled/cs/UI/Sims3/UI/` |
| I | `decompiled/cs/SimIFace/Sims3/SimIFace/` |
| S | `decompiled/cs/ScriptCore/ScriptCore/` |
| Bin | `The Sims 3/Game/Bin/` |
| Packages | `The Sims 3/GameData/Shared/Packages/` |

## 1. Boot and opening movies

`re_ghidra/ts3_native_map.json:2–4` identifies TS3W.exe at image base `0x00400000`. Direct PE inspection and x86 disassembly used `Bin/TS3W.exe`, SHA-256 `10b2423e2368e161774462b0ef1960231ad0af298d564a7bb6a6e78c5e880609`. Reproduce with MSVC DUMPBIN using `/disasm:nobytes /range:0xEC6A80,0xEC6BC7` and the other ranges below. Read the jump tables as data. Live VA equals loaded base plus preferred VA minus preferred base. Do not transplant these addresses to TS3.exe or another build.

### Who picks the next screen?

* The loop at `0x00ECA9B1–0x00ECA9B9` passes a subobject to `0x00EC6C30`. At `0x00EC6C33–0x00EC6C5A` the pending word at subobject +4 is reduced to its lowest set bit using `(-mask) & mask`. If the current state's ID differs, the code creates a state and passes it to the transition routine. The active state's virtual slot +0x0C runs at `0x00EC6C5F–0x00EC6C6B`.
* `0x00EC6A80–0x00EC6AA0` indexes bytes at `0x00EC6BE8` with ID minus one, then pointers at `0x00EC6BC8`. The allocation labels, constructor calls and state entry methods below are distinct. Names are labels from the binary, not recovered C++ symbols.

| Bit | Allocation label under Misc/LoadState | Case / constructor call site | Entry and resource evidence |
|---|---|---|---|
| 0x01 | Warnings | 0x00EC6AA1 / 0x00EC6AC3 | Preserve |
| 0x02 | EALogo | 0x00EC6ACC / 0x00EC6AEE | 0x00EC5880, EALogo at 0x010F3E48, call 0x00EC58C1 |
| 0x04 | MaxisLogo | 0x00EC6AF7 / 0x00EC6B19 | 0x00EC5A10, MAXISLogo at 0x010F3EB8, call 0x00EC5A51 |
| 0x08 | Sims3Logo | 0x00EC6B22 / 0x00EC6B44 | 0x00EC61E0, localized selection 0x00EC621E–0x00EC6317, call 0x00EC6356 |
| 0x10 | Intro | 0x00EC6B4D / 0x00EC6B6B | 0x00EC6060, Sims3Intro at 0x010F3FEC, call 0x00EC60A1 |
| 0x20 | Gameplay | 0x00EC6B74 / 0x00EC6B92 | Preserve |
| 0x40 | Startup | 0x00EC6B9B / 0x00EC6BB9 | Preserve |

The four entry addresses are the second pointers in tables at `0x010F3E38`, `0x010F3EA8`, `0x010F3E84` and `0x010F3EFC`. All four call `0x00EC5630`. At `0x00EC5684–0x00EC56CF` the code supplies the name, type `0xB1CC1AF6` and zero group to a virtual lookup, then calls `0x009D9330`. The intro also references `Misc/LoadState/IntroWinProc` at `0x00EC60BA`. Skipping a global decoder would affect unrelated videos and could bypass window handling.

Read-only DBPF index cross-check using `tools/ts3_dbpf.py:58–64,175–192,267–277` and lowercase FNV-1 of each name. All four examples have the type above and group zero.

| Package | Name | Instance |
|---|---|---|
| Packages/FullBuild1.package | EALogo | 0x799AE80054CEE156 |
| Packages/DeltaBuild1.package | MAXISLogo | 0x7A9A9BC88EC40774 |
| Packages/FullBuild1.package | Sims3Logo_ENG | 0x5D9260E8E534E1D0 |
| Packages/FullBuild1.package | Sims3Intro | 0xB50331A5F69E749A |

English is only one localized key. For example `0x00EC6310` selects `Sims3Logo_POR` at `0x010F4084`. Check the effective resource for each locale. File size does not predict decode latency.

### Implementation choices

* **Managed IL**. No opening sequence or matching managed skip switch surfaced in ScriptCore, Gameplay, UI or SimIFace. `I/CommandLine.cs:3–8` forwards to GameUtils, ending at `S/GameUtils.cs:154,512–514`. The managed startup at `G/StartupState.cs:15–31` runs gameplay initializers. A managed-only guarantee to skip all movies is unsupported.
* **Settings**. `Bin/Sims3.ini:23–27` lists four gains. `0x00EC58A2–0x00EC58AC` passes EALogoGain to `0x00EC5480`, which uses IntroMovies at `0x00EC555B` and multiplies the result at `0x00EC5565`. Muting audio leaves the movie path intact. No verified DisableIntro, NoIntro or equivalent Options.ini switch emerged. String searches cannot exclude hashed settings.
* **NoIntro-style package**. A per-key resource override avoids executable-specific code and can be removed independently. It can still incur state setup, conflict with another override or miss Maxis or a locale. No particular NoIntro package was verified here. Inspect the actual file's type/group/instance list and version before testing. Never edit FullBuild or DeltaBuild.
* **Native experiment**. Trace the initial pending mask, updates, completion and cleanup first. Only consider excluding the four confirmed movie bits before selection on first boot, once, with no active state and a verified writer. Keep all other bits, including warnings. No writer or safe insertion point was proven. At `0x00EC5C90–0x00EC5CBB` the old state is released and a null replacement exits. At `0x00EC5D27–0x00EC5D5E` a failed entry goes through cleanup and clears the lowest pending bit. Returning null from the factory can therefore leave a pending state indefinitely. Do not fake failure, disable the whole loop or call virtual methods out of sequence. Require an exact build profile, unique control-flow match and early installation before considering this option. Unknown builds, late injection or another movie override must leave stock behavior intact.

## 2. Interactive loading has two separate costs

### Data preparation happens before screen selection

1. `G/StartupState.cs:18–31` runs GameplayInitializers. `G/Utilities/Initializers.cs:256–297,333–339` loads the named XML, reads Action attributes and walks the records. Type resolution and delegate creation appear at lines 90 and 170. A search for direct C# callers misses this path.
2. In `Bin/Gameplay/GameplayData.package`, XML type `0x0333406C`, group 0, instance `0x11643901F5C1C1C2`, GameplayInitializers line 23 registers `Sims3.Gameplay.UI.InteractiveLoadingScreenModel,Sims3GameplaySystems` with init `ParseInteractiveLoadingData`. That action has no interactive option predicate.
3. `G/UI/InteractiveLoadingScreenModel.cs:10–35` reads MasterList, replaces the static screen list, allocates per-screen records and lists, then reads each named spreadsheet. Lines 36–54 allocate findables, parse button IDs into ulong arrays, localize strings and store points. There is no DeviceConfig check in this parser.
4. `G/Utilities/XmlDbData.cs:532–545` hashes the name, calls CountResources, reads XML and creates the fast reader model. `I/Simulator.cs:508–518` and `S/Simulator.cs:246–259,266–277` connect to native resource calls, a managed string, StringReader and XmlReader. A logical lookup can hit a cache. It is not evidence of a disk seek.

**Reproducible local count.** Read the package index in memory. Resolve MasterList instance `0xFFEF255B231CCC3B` and enumerate Sheet1 children in document order. Skip the first row of each table, which supplies defaults under `G/Utilities/XmlDbData.cs:447–466`. MasterList lines 3–8 are defaults and 9–13 give the first real sheet. Resolve each SpreadsheetFilename via the same lowercase FNV-1 lookup. Count non-default Sheet1 records and split ControlID strings on commas.

| Local XML data | Count |
|---|---:|
| MasterList rows including defaults | 124 |
| Distinct referenced sheets found | 123 |
| Non-default findable rows across those sheets | 1,884 |
| Comma-separated control ID tokens | 3,033 |

For these inputs the parser requests one master plus 123 sheets if every read succeeds. These are source counts, not simultaneously instantiated buttons or measured allocations. Higher-priority packages, malformed rows and other installations can change them. Avoiding construction removes references and temporary work, but committed virtual address space might stay unchanged. Measure Mono used/allocated memory, process private bytes, committed VA and largest free region separately.

### Runtime option and actual UI work

* `Bin/GraphicsRules.sgr:922–928` defines EnableInteractiveLoading, its 0/1 values and an On default. `G/UI/OptionsModel.cs:75,183` exposes the key. `U/OptionsDialog.cs:1378–1379,1536–1541,1608–1610,1687–1689` connects the checkbox, reads the setting and commits changes. `S/DeviceConfig.cs:54–62,164–176` exposes native get/default/set operations. A wide `%lsOptions.ini` string at `0x00FCD158` has a pointer reference at `0x005929AD`. This does not prove a particular user's value or persistence timing. Leave the file alone.
* `U/LoadingScreenController.cs:337–373` reads the option, derives DebugLoadScreen state, checks the catalog, handles a forced choice, avoids repeats and handles first travel to the future. Its disabled branch sets the chosen index to −1 and returns false. Callers at 205–240 and 243–282 select GameLoadingScreen, NewGameLoadingScreen or TravelLoadingScreen. Preserve the travel check for an existing layout.
* Both paths run Init at 407–436, including tips, a modal trigger and Tick. The ordinary path can use lot and household images (442–446), load a PNG and start tips (585–594). The interactive path allocates and shuffles a list of indices, finds controls, walks the selected sheet's button IDs, subscribes clicks, sets a localized logo and starts timers (596–665). `UICategory.Tooltips` is the placement layer. There is no proof here of one thumbnail, 3D model or tooltip allocation per hidden object.
* Lines 756–785, 815–848 and 850–905 handle timeouts, reward UI, debug panes, clicks, subsequent targets and screen swaps. The full debug traversal is gated. Lines 319–326 unload and recreate during swaps. Lines 701–717 remove the trigger, release timers, detach events and clear the instance. Do not patch teardown or change mode during a swap.
* `G/Rewards/LifeEventRewards.cs:34–54` schedules a reward when points exist, displays a notification, divides points among household members with a minimum of one and clears the total. Static loading removes the opportunity to earn those points. Never grant substitutes or clear already earned points.

**Policy.** With no module override, let DeviceConfig decide. For explicit static mode, change only the local value consumed after the successful option read at line 339, before both debug flags. Execute the existing disabled branch. Preserve the user's stored preference and show the effective override in diagnostics. Forcing the branch takes precedence over an enabled checkbox, so it cannot be described as honoring that checkbox. A blind early return can leave stale screen state.

**Parser optimization.** First prototype skipping the parser only for a session pinned to static screens. Treat the UI branch and parser as a dependency pair. If UI verification fails, do not skip data in Gameplay. Independent assembly loading makes this a real design constraint. An option-respecting version needs a verified way to initialize the catalog on the normal game thread when the user re-enables it, before the next selection or forced-screen request (375–391). The parser lives in Gameplay and the consumer in UI. Avoid adding a reverse assembly dependency. Reuse the original parser at a verified Gameplay point, guard reentrancy and partial publication, and reset on gameplay restart. Until those conditions and mod consumers of the public field (line 111) are covered, leave the parser intact in automatic mode.

## 3. What sits on the loading path?

### Menu, saves and world transition

| Stage | Verified path and implication |
|---|---|
| Main menu | `G/MainMenuState.cs:71–81` can enter a world directly or load GameEntryMainMenu. `U/GameEntry/MainMenu.cs:323,397–414,889–903` populates worlds, saves and controls. A direct start does not have a menu click. |
| File discovery | `I/WorldFileSearch.cs:8–27,38–44` wraps a native search handle. `U/GameEntry/MainMenu.cs:825–864` searches saves with type 1, reads metadata, scans the world list for unknown types, tracks corruption and sorts. The break is after increment when count exceeds 100, allowing 101 entries. Worlds use type 0. An exact-name map would need last-match semantics. Measure comparisons before considering it. |
| Metadata | `G/UI/MainMenuModel.cs:87–99,143–146`, `U/UIManager.cs:1947–1964,1972–1977` and `S/UIManager.cs:339–346,910–922` reach native metadata requests and wrap nonzero image handles. Save launch calls the API again at `G/UI/MainMenuModel.cs:48–61` to check success. Skipping that second call can accept a removed or changed save. Do not retain native handles or bypass validation. |
| Online content | `U/GameEntry/MainMenu.cs:920,1271,1534–1541` includes profile and featured-world download waits. The banner is queued as a task. Measure overlap and login state before claiming either blocks Play. Preserve Store behavior. |
| Save selection | `U/GameEntry/MainMenu.cs:1504–1514` schedules SavedGameTask (1460–1501). Double-click has a separate path at 1768–1789. Failed validation can rebuild the save list. `G/GameStates.cs:2784–2803` records the filename and metadata, distinguishing travel arrival from ToInWorld. |
| World start | `G/ToInWorldState.cs:63–96` subscribes to four events, runs PreWorldInitializers and calls TransitionToLoadWorld **before** StartLoadingScreen. `S/GameUtils.cs:68,327–329` forwards to native code. The relevant entries here are not methods named GameStates.PreWorldInit or GameStates.LoadWorld. |
| Readiness | `G/ToInWorldState.cs:99–129` restores camera state and queues SceneReadyTask on success. Its lines 24–30 wait for frame evaluation, detailed lots and scene readiness before entering InWorld. `S/GameUtils.cs:663–670` and `S/World.cs:2934–2952` pass callbacks. `G/InWorldState.cs:235–243,285–338` runs PostWorldInitializers and handles different UI paths. WorldLoadFinished alone is too early to stop a player-facing timer. |
| Restoration | `S/LoadSaveManager.cs:59,141–143` has a native LoadGame entry. The menu path above does not establish a direct call to it. Lines 244–298 and 461–466 handle task contexts. `S/LoadSaveManagerTask.cs:15–41` wakes on the first queued request, restores and disposes contexts, then sleeps indefinitely. Removing this sleep would turn a waiting worker into a polling loop. |

`re_ghidra/ts3_mono_bridge.json:2616–2619,2831–2834,9061–9064,11821–11824,13792–13795,14208–14211` records the DeviceConfig, LoadGame, save metadata, detailed lot, world transition and scene readiness names. Registration fields there are null. These strings are useful for tracing and do not establish safe hook boundaries.

### Delays worth timing separately

**Loading curtain.** `U/LoadingScreenController.cs:285–287` requests shutdown. Lines 786–814 normally count down five UI ticks (field at 165), update the bar, detach Tick and queue UnloadNow with a 0.5-second stopwatch. Debug panes can inhibit the countdown. `U/OneShotFunctionTask.cs:56–61,86–124,144` checks elapsed time and executes through a scheduled task. The nominal delay excludes scheduling latency. `U/LoadingScreenController.cs:304–315,701–717` handles travel audio, layout shutdown, disposal and clearing the instance. `G/LiveModeState.cs:99–103,312–324` can wait for that instance to disappear. The progress formula at 786–800 is visual interpolation. Changing its slope cannot speed up loading.

First trial on ordinary saves only, with static screens, no debug, travel, swaps or pending failure. Change only the timer argument at the verified call site to a shorter **positive** test value. Keep the five ticks, callback, task type and event order. Do not call UnloadNow synchronously inside Tick. Compare request → task scheduled → actual disposal → responsive world. Reject on audio overlap, visible unfinished geometry, stuck input or an unchanged end-to-end result.

**Lot and camera.** `G/LiveModeState.cs:42–66,76–123,263–324` distinguishes travel, flythrough, normal saves, map view and diagnostic overrides. Sleep with a positive argument checks DateTime.Now against a deadline while yielding via Simulator.Sleep(0). The non-active-Sim-lot path can wait 1.5 seconds before reading ActiveLot outside map view. The active-Sim-lot branch with a valid lot changes camera and lock state, waits 1.5 seconds, calls World.WaitForLot for Sims and objects, then changes camera again and waits 3 seconds. These are conditional paths. They do not add 4.5 seconds to every save. A camera transition or streaming work can depend on these intervals. Log each site and preserve it until an equivalent readiness signal is demonstrated. Never force the perf-test or command-line camera branches.

**CAS exit.** `U/CAS/CASExitLoadScreen.cs:16,50–59,77–83,90–109,113–155` creates a modal, sets a deadline three seconds from construction when the window exists, queues WaitCloseTask, optionally waits for Sims on the lot, yields until the deadline, then fades, stops the modal, restores focus and detaches the animation. The removable upper bound from that deadline alone is `max(0, deadline − time after optional lot wait)`. It can be zero. The animation cycle at line 104 is not proof of a simulation FPS cap.

* `U/CAS/CAF.cs:349–357` requests household saving and shows the dialog with waitOnLot false. `G/GameStates.cs:2981–2984` has a true branch before returning to Live Mode. False does not certify that saving is complete.
* `G/EditTownState.cs:37–53`, `G/PlayFlowState.cs:30` and `G/LiveModeState.cs:53` request close. Separate all destinations. Never bypass the lot wait, fade, keyboard focus or household work. Only trial a shorter deadline after demonstrating a reliable completion condition for each eligible path.
* On entry, `G/CAS/CASLogic.cs:8120–8154,8308–8331,8381–8383` clears, searches, filters, sorts and rebuilds the catalog, including after new content. Keep ownership with CAS Index. Reusing an old catalog could expose locked parts or miss installed content.

### Further checks and exclusions

* **Tips.** `U/LoadingScreenController.cs:407–436,591–598,720–754` resets the tips list, reads an override or base plus installed product XML, localizes tips and copies the cumulative list after each successful file. The interactive path also does this before branching. The first consumer shown is on the ordinary path. A local candidate is one copy after the last successful file, preserving order, null behavior, missing files, duplicates, locale and override semantics. Count copies and bytes first. A global localized cache or skipping the entire Init would change behavior.
* **Native scheduling.** `Bin/Sims3.ini:16–21,79–83` has preloader keys and four Timeslices rows, each `10,10,25,50`. The pointer array at `0x010F435C–0x010F4368` names SimService, JobManager, ResourceSystem and TextureCompositor. `0x00EC6DC6–0x00EC6EBE` references the array and Timeslices string and loops over the entries. `0x00EC6CA0–0x00EC6D20` bounds an index to 0–3 and selects four values. Units, active load index and critical-path impact remain unverified. Do not raise budgets or disable preloading by analogy with FPS.
* **Focus.** `0x00ECA96C–0x00ECA98A` references NoInactiveIdle and `0x00ECA9DD–0x00ECA9E8` conditionally calls `0x005887A0`. At `0x005887A1–0x005887C3`, the PE imports at `0x00F958F8`, `0x00F95840`, `0x00F95170` resolve to GetForegroundWindow, GetWindowThreadProcessId and GetCurrentProcessId. No foreground window or a different foreground PID can lead to Sleep(10). `re_ghidra/ts3_pe_imports.json:6` confirms the Sleep slot `0x00F95110`. The indirect call at `0x00ECAA9F` instead uses QueryPerformanceCounter at `0x00F953B8`. This is no evidence of a general 30 FPS loading cap. Keep the game foreground and log focus loss. Do not hook Sleep or change frame limiters.
* **Resources and errors.** `S/ThumbnailManager.cs:160–178` exposes separate native invalidation and generation calls. A metadata thumbnail handle alone does not establish regeneration. `S/Simulator.cs:412–424,452–464` separates scheduler sleep/wake from script-error file calls. `S/ScriptProxy.cs:94–120` distinguishes resets from exceptions. Repeated errors invalidate a clean run. Preserve logs, ErrorTrap and restore tasks. No explicit GC.Collect call was found in the reviewed GameStates, InWorldState, LiveModeState, LoadSaveManager, LoadingScreenController or CASExitLoadScreen paths. Native GC and allocation pressure remain measurable questions. Avoid forced GC, GC suppression, global package caches and parallelizing ordered initializers.

## 4. Proposed module contract

Design example only. No manifest was installed. The current modular pattern is visible in `src/CoreBridge.Patcher/CoreBridge/base.json:1–13` and `src/CoreBridge.Patcher/CoreBridge/modules/casindex.json:1–14`. A future loader must explicitly recognize the new ID and revision before adding it to enabledModules.

`CoreBridge/modules/fastload.json`

```json
{
  "schemaVersion": 1,
  "id": "fastload",
  "revision": 1,
  "options": {
    "timing": false,
    "skipIntroMovies": false,
    "forceStaticLoading": false,
    "skipUnusedInteractiveData": false,
    "shortenLoadDismissal": false,
    "shortenCasExitMinimum": false
  }
}
```

* Every option defaults off. Missing module, legacy-only config or unsupported revision means stock behavior. Treat timing as independently selectable. UI, Gameplay and native capabilities must report requested, effective and skipped settings separately.
* Keep skipIntroMovies unavailable until native profiling is complete. It requires an early native configuration read, independent of managed injection. Prefer NoIntro alone when already installed. Do not infer overrides solely from filenames.
* In the first prototype, skipUnusedInteractiveData requires a session guaranteed static, as described above. Reject it alone until lazy re-enable is proven. Keep both delay experiments unavailable outside their verified paths. Unknown UI, core replacements, ambiguous IL, missing dependencies or unresolved options leave the affected path stock. Preserve existing foreign-core policy. No global DeviceConfig changes.
* Include module revision, resolved flags, dependency decisions, patcher version and input assembly identity in the affected cache keys. Verify the original branch layout, signature, exception regions, stack and exact call count per edit. Validate mixed UI/Gameplay versions, missing module and old cache cases. Never persist runtime timing or UI references in a save.

## 5. Measurement before optimization

### Clock and milestones

Use one monotonic clock and record its frequency. A launcher Play click, game process creation, ASI initialization and the in-game save Play click are different events. For launcher-to-world timing use an external timestamp or synchronized capture. Without it, report process-to-menu and in-game Play-to-ready separately. Never estimate missing pre-injection time. Exclude menu browsing time from automated totals.

| Proposed marker | Measurement |
|---|---|
| process / native ready / movie enter and exit | External process event, first native timestamp, then state IDs from section 1 if safely observable. Record skipped, completed and user-dismissed states separately. |
| gameplay / initialization | `G/StartupState.cs:15–31` and the parser in section 2. `G/Utilities/Initializers.cs:333–348` already brackets GameInit and each record. Inspect these markers through `I/GameUtils.cs:428–435` and `S/GameUtils.cs:613–620` before adding per-record instrumentation. Verify balance on exceptions. |
| menu visible / usable | MainMenu.Init entry and return, world and save enumeration counts, metadata time and first enabled input confirmed on screen. A queued online task can outlive Init. |
| save Play / request | Record accepted click or double-click, SavedGameTask start, successful validation and TransitionToLoadWorld call separately. Flag prompts, login, cancellation and failure. |
| world / scene | World load started, finished or failed, then the three SceneReadyTask boundaries and the post-world initializer interval. Record actual event order, including early callbacks. |
| lot / curtain | LiveModeState.Startup, camera branch, each wall-clock wait, lot wait, final Unload request, scheduled callback, Dispose and return from Startup. Tag intermediate screen swaps separately. |
| live ready | First observed `G/Gameflow.cs:458–474` simulation iteration after Live startup returns and the curtain is gone, plus independent confirmation that input works and the world advances if unpaused. A scheduler tick alone cannot prove playability. Record paused and Edit Town destinations separately. |
| CAS and editing | Time request → CAS controls usable and exit request → lot wait end → deadline loop end → fade completion → focus and input at destination. Separate those trials from boot. |

Use fixed event codes in a bounded preallocated buffer with session ID, transition ordinal, timestamp, thread/task identity where available, branch bits and outcome. No per-frame strings, synchronous file writes or thread-static state. Emit once per boundary and flush after readiness or failure. Nested spans are inclusive. Never sum overlapping UI, world and initializer times. Record dropped events and treat missing endpoints as incomplete. Compare observer-on and observer-off runs externally.

Sample process private bytes, working set, committed VA, largest free block, Mono usage and collections where available at phase boundaries and with the same low-rate sampler in both arms. Report observed peaks and sampling rate. Use separate OS I/O traces for physical reads, file latency and cache hits. Neither package count nor positive heap deltas measure bytes read.

### A/B protocol

1. Freeze executable hash, save copy, world, household, camera, pause state, locale, expansions, CC, mod versions, loader, graphics, frame settings and power profile. Use a disposable isolated profile. Restore identical profile snapshots between runs. Keep game focus, login and network conditions constant. Never save over the baseline.
2. Separate **cold** trials after a reboot and a fixed idle interval from **warm** trials with a priming launch, full exit and immediate relaunch. A reboot is an operational approximation of cold OS caches. Record CoreBridge cache hits independently. Compare primed patch caches in both arms, then run a separate empty-cache cohort if needed. Never delete player caches.
3. For every cache cohort run the four NoIntro × S3SS combinations (absent/absent, present/absent, absent/present, present/present). Record exact package keys, ASI build and configuration. Keep a single loader. [The existing S3SS review](14_S3SS_COMPATIBILITY.md) does not validate FastLoad. Do not stack two intro skippers. With NoIntro present, test coexistence and confirm the native option stays inactive.
4. Start with stock interactive on versus stock off. Next compare stock off against static override with parsing still enabled as a control. Then compare **identical static UI** with parser on versus skipped. Test dismissal, CAS deadline and any native movie option in separate pairs. Keep timing enabled on both sides. No hidden-object clicks or manual skips in timing runs. Exercise them separately for correctness.
5. Alternate AB/BA order and target at least five valid pairs per condition for screening. Publish individual phase times, paired differences, median and range, failures, memory peaks and focus changes. Expand the sample before interpreting tails. Report missing stages as unavailable. Repeat separately on each executable, with and without core replacements. Never pool new worlds, normal saves, travel and CAS exits.
6. Verify option changes without restarting, forced screen selection, travel home and first future travel, rewards, normal and failed loads, menu return, Store images, household creation, Edit Town, repeated CAS exits, keyboard focus, audio, camera, lot detail, save/reload and script errors. Roll back on any functional regression, VA deterioration, stalled transition or work merely shifted to first interaction.

**Release gate.** Ship only isolated improvements that reduce a reproducible player-facing interval without moving the cost into the first playable seconds. Publish movie time, presentation delay, world work and memory as separate outcomes. This review establishes no speedup or support claim for either patch version.
