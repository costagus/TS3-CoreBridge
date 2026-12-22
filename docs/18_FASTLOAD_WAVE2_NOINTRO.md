# FastLoad wave 2 – opening movies

Experimental, opt-in, no live result yet. The previous A/B pair measured managed loading with four changes together. Its screen interval (36.80 to 28.05 s) may include warm disk effects. It cannot measure movie time.

## Queue construction on 1.67

See [the state map](16_FASTLOAD_RESEARCH_AND_PLAN.md). The following addresses are disassembly landmarks for TS3W.exe SHA-256 `10b2423e2368e161774462b0ef1960231ad0af298d564a7bb6a6e78c5e880609`. Runtime lookup uses signatures.

* In the routine at 0x00EC9AD0, MOV ESI, 0x7F at 0x00EC9ADB seeds the pending mask. Edit-in-game selects 0x60. Thumbnail generation and the tests of offsets 0x6B1 through 0x6B3 can clear the low five bits. At 0x00EC9B29–0x00EC9B2D the code passes ESI and the subobject at +0x10 to 0x00534E60, which stores the argument at subobject +4.
* The loop at 0x00ECA9B1 reaches 0x00EC6C30. It selects the lowest pending bit, calls the factory at 0x00EC6A80 and transitions via 0x00EC5C90. Clearing only EA, Maxis, localized logo and intro bits (0x1E) at the source changes 0x7F to 0x61. Warnings, Gameplay and Startup remain. Both masks give 0x60 after AND with 0xFFFFFFE0.
* No null state, fabricated completion callback or direct menu jump. The ordinary dispatcher selects the next eligible state. The byte remains changed in process memory for any subsequent invocation of that writer. No active queue is edited. A late ASI worker can miss startup. The log message “armed” confirms a write only. Check actual video playback, menu entry and subsequent returns live.

## Activation and limits

Enable fastload in CoreBridge/base.json and set skipIntroMovies in CoreBridge/modules/fastload.json (revision 2, default false). The native reader requires an enabled resolved plan with the exact fastload@2 component. Regenerate old descriptors from the new defaults. Explicit flattened plans avoid spinning up the resolver during boot. Legacy plans keep stock movies. Managed flags, gameplay safety policy and telemetry remain independent.

The executable name and digest must match. TS3.exe 1.69 and other builds skip this feature. Unique loaded .text patterns locate writer and dispatcher. Code hashes cover both and the resolved setter, factory and transition ranges. Changed code or relocation differences can cause a conservative skip. The one-byte compare/exchange expects 0x7F. The worker flushes the instruction cache and restores protection. Inspect corebridge_native.log for warnings. No file or video is patched on disk.

Before arming, the worker scans the active Documents game Mods folder and game-root Mods for NoIntro package names and DBPF video resource IDs. This adds startup I/O, including for inactive files in those folders. Unreadable packages, unsupported indexes, indexes over 8 MiB and nested reparse points can suppress the skip. Custom paths outside these roots and unrelated native loaders are not covered. Keep this option off with an existing override. A positive conflict test should produce a skip warning and leave the other mod in control.

## Isolated A/B

Run from the workspace root with Release builds of Patcher, Companion64 and the current x86 ASI and proxy in build/native-x86. Use a trusted workspace game tree with no other loader. The current stage script supersedes the [wave 1 launch commands](17_FASTLOAD_WAVE1.md).

~~~powershell
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1 -PrepareRuntime
~~~

The first command only resolves plans under build/fastload-dev/benchmark/wave2. The second is an explicit one-time full game copy into a new runtime directory there. Budget space for the whole game. The script excludes the old proxy and ASI and places the new builds only in that copy. Move the disposable runtime aside before preparing a new build. Use the existing _test_profile/benchmark/Documents save copy. Confirm the isolation log before opening a save.

~~~powershell
# Window 1, fresh process and label for each run
.\src\Companion64\bin\Release\net8.0\Companion64.exe --port 5088 --export-dir build\fastload-dev\benchmark\wave2\reports --export-on-exit intro_A_01
# Window 2
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1 -Launch A
~~~

1. Repeat with -Launch B and intro_B_01. Both keep all four managed changes and timing on. Only B requests movie skipping. Both include 1–24 and 55–58. CAS Index and SimFluidity optimizations are excluded. Inspect cache-A and cache-B separately.
2. Use external timestamped capture from process start to the first responsive main menu. Do not click through movies. Check warnings, logos, audio, input and the menu. Record any B run with movies still visible as a miss even when armed.
3. Open the same save, wait for responsive Live Mode, enter CAS from the same lot, accept changes and return to the live lot to capture probe 58 (CAS exit construction through disposal). Check 55 interactive data, 56 screen and 57 dismissal separately. None times the native intro. Return to menu, reload, quit without saving and stop Companion with Ctrl+C. Inspect the hotspots CSV for missing calls.
4. Prime each cache. Alternate AB and BA for at least five pairs. Separate cold boots from warm starts. Hold profile, save, mods, settings and focus fixed. Repeat separately with NoIntro as a conflict control. Keep S3SS in separate cohorts. Record hangs, late installs, missing telemetry and regressions before drawing conclusions.
