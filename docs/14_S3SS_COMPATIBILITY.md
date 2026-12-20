# Sims3SettingsSetter compatibility checklist

| Combination | Status | Loader requirement |
| --- | --- | --- |
| TS3 CoreBridge + SimFluidity + Sims3SettingsSetter (S3SS) | Expected compatible — not yet live-tested | One shared 32-bit ASI loader that starts both plug-ins. |

This review compares the local CoreBridge sources with the public S3SS main branch. No S3SS binary was available locally. The upstream links track a moving branch. Record the exact versions and settings before testing.

## Hook audit

| Area | CoreBridge | S3SS and residual risk |
| --- | --- | --- |
| Startup | `src/CoreBridge.Native/src/version_proxy.cpp:69–86,143–146` starts only CoreBridge.Native.asi. `dllmain.cpp:157–175` guards against duplicate CoreBridge initialization and starts a worker. | [S3SS startup](https://github.com/sims3fiend/Sims3SettingsSetter/blob/main/dllmain.cpp) initializes allocator hooks early and starts its own worker. Loader enumeration order cannot guarantee worker completion order. A late CoreBridge hook may miss an assembly already loaded. Do not depend on alphabetical filenames. |
| Mono | `aob_scanner.cpp:229–232` locates three runtime functions. `patch_bridge.cpp:180–210,495–500` detours image opening, registers internal calls under CoreBridge.Injected.NativeStub and CoreBridge.Managed.NativeBridge, and reads GC usage separately. SimFluidity changes managed IL. | The [S3SS patch list](https://github.com/sims3fiend/Sims3SettingsSetter/tree/main/patches) includes native GC changes, including [finalizer throttling](https://github.com/sims3fiend/Sims3SettingsSetter/blob/main/patches/gc_finalize_throttle_patch.cpp). No competing mono_image_open_from_data detour or CoreBridge ICall registration was identified in the reviewed sources. GC settings can affect timings and memory measurements. |
| Memory | `telemetry.cpp:334` and `minhook_compat.cpp:315–324` call VirtualQuery for VA statistics and executable-page checks. Trampoline storage uses VirtualAlloc. CoreBridge does not replace the game allocator. | [S3SS memory statistics](https://github.com/sims3fiend/Sims3SettingsSetter/blob/main/memory_statistics.cpp) also calls VirtualQuery. Neither observed call redirects it. [S3SS allocator hooks](https://github.com/sims3fiend/Sims3SettingsSetter/blob/main/allocator_hook.cpp) can change heap behavior. Avoid enabling another allocator replacement at the same time. |
| Rendering and timing | No native Present/Reset detour, frame cap or TPS limiter found in CoreBridge.Native. | [S3SS features](https://github.com/sims3fiend/Sims3SettingsSetter#readme) include D3D9 functionality, Smooth Patch variants and frame limiting. Inspect other installed plug-ins for competing caps or tick patches. Hold these settings fixed during A/B runs. |
| Profile isolation | `profile_isolation.cpp:90–123,137–166` can redirect Documents requests via SHGetFolderPathW when an isolated profile is configured. | Verify which S3SS settings file is active before comparing runs. CoreBridge isolation does not guarantee that every third-party path lookup is redirected. |

## Installation and live checks

1. Close the game. Inventory `Game\Bin` and back up the current loader configuration. Never replace an existing `wininet.dll`, `dinput8.dll` or `version.dll`. A filename is only a hint. Confirm which loader actually handles ASI files.
2. Follow the [S3SS installation instructions](https://github.com/sims3fiend/Sims3SettingsSetter#installation) for a shared Win32 loader. Keep both ASI files in the base game's Bin folder. Omit CoreBridge's optional proxy. If the only loader is the bundled CoreBridge proxy, it cannot start S3SS. Review its installation receipt and migrate to a shared loader before combining the mods.
3. The updated installer preserves all six markers listed in `tools/release_v1/scripts/common.ps1`. It warns for S3SS, multiple possible proxy DLLs or S3SS without a recognized proxy. It never selects a DLL to delete. Older v1.2 downloads may miss wininet.dll and S3SS. Use manual installation without the proxy for those downloads.
4. With a disposable profile and the same game build, compare each plug-in alone and then both together. Restart between runs. Confirm S3SS initialization through its log or overlay if enabled. In `CoreBridgeCache/corebridge_native.log`, check `aobOk=1`, `monoHook=1` and actual target image messages. A successful hook alone does not prove the gameplay assembly was patched.
5. Check repeated cold starts, CAS, Speed 3, save/reload and exit. Record missed hooks, fallback warnings, crashes, script exceptions and unstable memory use. Test optional S3SS GC, allocator and timing features separately if a problem appears.

## Offline coverage

Run `powershell -ExecutionPolicy Bypass -File tools/verify_release_v1.ps1 -UseSourceScripts`. The verifier checks the existing archive checksum, extracts a temporary copy, overlays the installer sources and exercises 12 file-layout scenarios. It checks warnings, ownership, installed files, cache cleanup and restoration of the original tree. The fixtures contain marker files only. They cannot establish runtime compatibility or load order.
