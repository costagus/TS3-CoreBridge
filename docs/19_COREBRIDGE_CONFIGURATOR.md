# TS3 CoreBridge Configurator

Desktop setup and modular control app for Windows (.NET 8 WPF), backed by a UI-free core library (`CoreBridge.Configurator.Core`).

## Projects

- `src/CoreBridge.Configurator.Core/` — detection, scanning, modular JSON config (`UTF-8` without BOM), safe install/uninstall engine, and support report builder.
- `src/CoreBridge.Configurator/` — WPF interface with 4 tabs (`Install & Status`, `Modules`, `Compatibility & Diagnostics`, `About`).
- `tests/ConfiguratorTests/` — isolated `%TEMP%` test suite covering detection, markers, presets, patcher resolution, proxy ownership, cache cleanup, and uninstall safety.

## Safe defaults

- Default preset (`Recommended (Stable)`) enables **SimFluidity v1.2.0** only.
- **CAS Index** (`casindex@4`) and **FastLoad** (`fastload@2`) are marked **WIP / Experimental** and start **OFF**.
- `foreignGameplayPolicy` defaults to `"skip"` in `CoreBridge/base.json`.
- Legacy `corebridge_patches.json` is never silently deleted.
- Existing `version.dll`, `dinput8.dll`, and `wininet.dll` files are preserved.

## Build & test

```powershell
dotnet build src/CoreBridge.Configurator -c Release
dotnet run --project tests/ConfiguratorTests -c Release
```

Run these commands from the repository root on Windows with the .NET 8 SDK and Desktop Runtime. The isolated tests build the Patcher and require its existing Mono.Cecil build prerequisites. The WPF shell opens without a game or payload.

~~~powershell
powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1
.\src\CoreBridge.Configurator\bin\Release\net8.0-windows\CoreBridge.Configurator.exe
~~~

### Local payload

Run the following once after building the current native x86 ASI and proxy, the managed package and the Patcher. Use trusted local builds. Move any earlier staged Manual_Install folder aside before restaging.

~~~powershell
dotnet build src/CoreBridge.Patcher -c Release
powershell -ExecutionPolicy Bypass -File tools/stage_configurator.ps1
~~~

The script stages Manual_Install beside the Release EXE. It uses build/native-x86, build/managed and the existing metadata generator. It generates no ZIP and copies no game DLLs. Keep the app, .NET dependencies and this directory together. Do not substitute the old standalone v1.2 payload. The installer runs the bundled Patcher to validate the proposed configuration.

| Relative to Manual_Install | Purpose |
| --- | --- |
| Game/Bin/CoreBridge.Native.asi | Native bridge |
| Game/Bin/CoreBridge.Patcher/ | Patcher, runtime files, Cecil and generated refs |
| Optional_ASI_Loader/version.dll | CoreBridge-only proxy |
| Mods/Packages/CoreBridge.Managed.package | Player package |
| Resource.cfg | Missing framework only |

## First run

1. Check both folders under Install & Status. Browse accepts the game root or Game/Bin. Select the player folder containing Mods or Saves, normally Documents/Electronic Arts/The Sims 3. Launch the game once first if that folder is missing.
2. Close the game and launcher. Review Compatibility & Diagnostics, then choose a preset or adjust the module switches. The advanced preview shows the proposal. Rescan reloads disk settings and discards pending changes.
3. Install / Update writes the selected configuration with the payload. Save Config only writes settings. Both ask for confirmation. A protected game directory may require write access. The app does not self-elevate.
4. After playing, check the native log before clearing caches. Export Support Report reads disk settings and the last 30 lines within the last 64 KiB of log data. Username masking defaults on. Inspect the text for other private details before sharing. Copy Summary copies the current compatibility checks, without log contents.

| Preset | Result |
| --- | --- |
| Recommended (Stable) | SimFluidity descriptor 1, 15 ticks and 17 booleans on |
| FastLoad Preview (WIP) | Recommended plus timing and the four managed FastLoad options. Static loading removes the interactive hunt and its rewards. Movie skipping requires a separate opt-in and a matching 1.67 binary |
| CAS Testing (WIP) | Recommended plus CAS timing and all revision 4 switches. Test on a save copy, especially Store items and long sessions |
| Minimal / Safe Mode | No modules. Base telemetry and cache stay enabled |

All presets set the foreign gameplay policy to skip. Existing modular settings load as custom. Toggling a module back on selects its full preset options except native movie skipping. Selecting a preset replaces custom values. The legacy JSON remains in place. Its disabled master switch still wins during resolution.

## Safety and compatibility

The core accepts a payload path separately from both destinations. It checks for TS3, TS3W and both launcher process names, rejects linked destinations, and confines binary writes to a fixed map. The Patcher resolves a temporary copy with the legacy input when present. Standalone config saves can run without a bundled resolver. Files are written to temporary siblings and renamed individually, base.json last among descriptors. A batch restores backups on normal write failures. Power loss across multiple files is not transactional.

Game/Bin/CoreBridge.Configurator.install.json records folder identity and SHA-256 hashes. Updates refuse unmanaged or modified payloads. Existing loader DLLs are never upgraded. Uninstall rechecks hashes, preserves changed binaries, retains configuration and keeps Resource.cfg when shared. Cache cleanup targets known CoreBridgeCache filenames and the selected player's scriptCache.package. Save games and other packages are outside the deletion map.

| Finding | Action |
| --- | --- |
| TS3W.exe / TS3.exe | 1.67 live-tested host / 1.69 offline only. SKU 1.69 takes precedence when both executables exist. Host detection alone does not prove movie support |
| No marker | Offer the CoreBridge-only proxy as part of installation |
| version.dll, wininet.dll or dinput8.dll | Preserve all. Verify a single working 32-bit loader if several appear |
| TS3Patch.asi, ApexRadiance.asi or Sims3SettingsSetter.asi | Suppress proxy installation even if no loader DLL is present. Verify a shared loader. S3SS coexistence remains untested live |
| NRaas ErrorTrap, Overwatch, MasterController | Check the ErrorTrap build against the game patch and distribution |
| NoIntro | Disable movie skipping. The panel uses package names, the native guard also checks DBPF indexes |
| Simler90 / Ts3Fixes | Use skip. Avoid combining with the legacy v1.2.0 ZIP. Remove old receipt-based installs with their own uninstaller |

The panel scans filenames under Mods/Packages. Merged, renamed and externally referenced packages may escape detection. Markers cannot establish actual hook activity. See the [gameplay guard](13_COMPAT_GUARD_AND_CAS_AB.md), [loader checklist](14_S3SS_COMPATIBILITY.md), [CAS research](15_CAS_ROW_REUSE_AND_NATIVE_UI_RE.md), [managed loading](17_FASTLOAD_WAVE1.md) and [native movie guard](18_FASTLOAD_WAVE2_NOINTRO.md).
