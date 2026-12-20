<p align="center"><img src="branding/banner_corebridge_simfluidity_v1.svg" width="940" alt="CoreBridge + SimFluidity v1.2.0"></p>

[← TS3 CoreBridge](../README.md) · [All GitHub releases](https://github.com/costagus/TS3-CoreBridge/releases)

# SimFluidity v1.2.0

<img height="24" alt="released" src="branding/status_released.svg"> &nbsp; CoreBridge included · Windows · Live-tested on 1.67 · 1.69 checked offline

**[Download from GitHub Releases](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.0)**

Under **Assets**, choose `TS3_CoreBridge_SimFluidity_v1.2.zip`. The automatic source archives are for developers. The ZIP excludes CAS Index, which is still in testing.

## Set up your game

You’ll need 64-bit Windows, the [.NET 8 Runtime for x64](https://dotnet.microsoft.com/download/dotnet/8.0) and the [Visual C++ Redistributable for x86](https://aka.ms/vs/17/release/vc_redist.x86.exe). The game itself runs in 32 bits.

1. Close the game and launcher, back up your saves and extract the ZIP outside the game folder.
2. Run `Install_SimFluidity.bat` and check the paths it finds. **Already using an ASI loader?** Follow the [manual instructions](MOD_PAGE_EN.md#manual-install) and leave out the optional proxy. Keep just one loader and preserve your existing `wininet.dll`, `dinput8.dll` or `version.dll`.
3. Launch normally and try a separate **Save As** slot. If you used the installer, keep the extracted folder for `Uninstall_SimFluidity.bat`.

The ZIP uses `Game\Bin\corebridge_patches.json` with 18 optimizations enabled. The newer modular configuration and core-mod guard are in development. Check [compatibility](../README.md#before-loading-a-save) before combining mods.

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

## Other modules

<img height="24" alt="wip" src="branding/status_wip.svg"> &nbsp; [CAS Index · Wave 4](../README.md#cas-index) is opt-in in source. MemoryGuard and RouteWatch are planned. None of these modules ships in this ZIP.

## Earlier releases

| Version | What changed | Measurements |
|---|---|---|
| [v1.1.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.1.0) | Split the patcher into modules and added offline checks for 1.69. | [NRaas comparison](branding/benchmark_v1_1_nraas.svg) |
| [v1.0.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.0.0) | First public simulation and routing patches. | [Standalone comparison](branding/benchmark_isla_paradiso.svg) |
