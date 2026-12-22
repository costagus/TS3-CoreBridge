[← TS3 CoreBridge](../README.md) · [All GitHub releases](https://github.com/costagus/TS3-CoreBridge/releases)

# SimFluidity v1.2.1

**[Download from GitHub Releases](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.1)** · Windows · The Sims 3

Under **Assets**, choose `TS3_CoreBridge_SimFluidity_v1.2.1.zip`. The automatic source archives are for developers. The ZIP excludes WIP modules (`CAS Index`, `FastLoad`).

`v1.2.1` is a safety & compatibility patch over `v1.2.0` (same 18 simulation/routing optimizations and revision 7 preset): adds the `GameplayGuard` Simler90 UPDATE242 protection, native cache verification fix, and expanded S3SS / `wininet.dll` loader detection.

## Set up your game

You’ll need 64-bit Windows, the [.NET 8 Runtime for x64](https://dotnet.microsoft.com/download/dotnet/8.0) and the [Visual C++ Redistributable for x86](https://aka.ms/vs/17/release/vc_redist.x86.exe). The game itself runs in 32 bits.

1. Close the game and launcher, back up your saves and extract the ZIP outside the game folder.
2. Run `Install_SimFluidity.bat` and check the paths it finds. **Already using an ASI loader?** Follow the [manual instructions](MOD_PAGE_EN.md#manual-install) and leave out the optional proxy. Keep just one loader and preserve your existing `wininet.dll`, `dinput8.dll` or `version.dll`.
3. Launch normally and try a separate **Save As** slot. If you used the installer, keep the extracted folder for `Uninstall_SimFluidity.bat`.

The ZIP uses `Game\Bin\corebridge_patches.json` with 18 optimizations enabled. The newer modular configuration and core-mod guard are in development. Check [compatibility](../README.md#before-loading-a-save) before combining mods.

## Already using SimFluidity v1.2.0 / v1.2.1?

You **do not** need to start a new save or remove your CC, NRaas mods, or existing ASI loader (`wininet.dll`, `dinput8.dll`, or `version.dll`).

- **If you only want SimFluidity v1.2.1:** stay on the v1.2.1 ZIP above (upgrade from v1.2.0 by running `Uninstall_SimFluidity.bat`, then installing v1.2.1). Nothing extra is needed.
- **If you want to add WIP modules (`CAS Index`, `FastLoad`) or the Simler90 UPDATE242 guard:** those use the newer modular layout (`Game\Bin\CoreBridge\base.json` + `modules/*.json`) rather than the standalone v1.2.0 `corebridge_patches.json` file.
  1. Close The Sims 3 and its launcher, then back up your `Saves` folder (and keep a copy of `Game\Bin\corebridge_patches.json` if you customized it).
  2. Run `Uninstall_SimFluidity.bat` from your v1.2.0 folder (it preserves third-party loaders, other mods, CC, and saves).
  3. Install using the **CoreBridge Configurator (WIP)** below and pick your preset (`Recommended (Stable)` keeps **SimFluidity ON** and WIP modules **OFF** until you toggle them on).
  4. Clear `CoreBridgeCache` and `scriptCache.package` (the Configurator does this automatically), then test on a separate **Save As** slot.
- **Want to roll back to v1.2.0?** Click **Uninstall** in the Configurator and run `Install_SimFluidity.bat` from the v1.2.0 ZIP again.

## CoreBridge Configurator (WIP)

The desktop configurator (`src/CoreBridge.Configurator`, Windows .NET 8 WPF) lets you install, update, uninstall, clear cache, check compatibility (NRaas, Smooth Patch, S3SS, Simler90, NoIntro), export a support report, and toggle modules without editing JSON.

- **Status:** usable **WIP / pre-release** — tested offline (`34/34` `ConfiguratorTests` + real payload install/uninstall in `%TEMP%`). Interactive testing on a disposable install and protected folders is still pending.
- **Prerequisites:** 64-bit Windows, [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) and [Visual C++ Redistributable (x86)](https://aka.ms/vs/17/release/vc_redist.x86.exe).
- **Safe defaults:** `Recommended (Stable)` enables **SimFluidity v1.2.1** only, sets `"foreignGameplayPolicy": "skip"`, and leaves **CAS Index** (`casindex@4`) and **FastLoad** (`fastload@2`) **OFF**. `skipIntroMovies` requires a separate toggle and is restricted to verified `TS3W.exe` 1.67.
- **Guide & build:** [docs/19_COREBRIDGE_CONFIGURATOR.md](../docs/19_COREBRIDGE_CONFIGURATOR.md) · Local packager: `tools/build_configurator_wip.ps1`.

## Isla Paradiso at Speed 3

In v1.2, the simulation skips redundant lot and room checks, keeps only the outdoor scores that can affect the result and catches up overdue repeating alarms in one calculation.

Each run used the same save, `baseline_isla_A`, for three minutes. Both modded runs included ErrorTrap v100, Overwatch v123 and MasterController v135. Lower times are better.

| Frame time | v1.1 + NRaas | v1.2 + NRaas |
|---|---:|---:|
| Average | 50.36 ms | **43.27 ms** |
| 95th percentile | 113.71 ms | **77.08 ms** |
| 1% low, global | 791.9 ms | **605.15 ms** |

These figures describe the full preset on one save. They don’t isolate any individual change.

[Full benchmark chart](branding/benchmark_v1_2.svg) · [Settings and FAQ](MOD_PAGE_EN.md) · [Technical notes](../docs/README.md)

## Earlier releases

| Version | What changed | Measurements |
|---|---|---|
| [v1.2.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.0) | Previous release with the same 18 optimizations (without the v1.2.1 safety guard / S3SS installer update). | [v1.2 benchmark](branding/benchmark_v1_2.svg) |
| [v1.1.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.1.0) | Split the patcher into modules and added offline checks for 1.69. | [NRaas comparison](branding/benchmark_v1_1_nraas.svg) |
| [v1.0.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.0.0) | First public simulation and routing patches. | [Standalone comparison](branding/benchmark_isla_paradiso.svg) |
