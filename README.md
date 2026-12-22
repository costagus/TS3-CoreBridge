<p align="center"><img src="release/branding/banner_corebridge_hub.svg" width="940" alt="TS3 CoreBridge Hub · Modules for The Sims 3"></p>

<p align="center">
  <a href="https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.1"><strong>Download SimFluidity v1.2.1</strong></a> ·
  <a href="release/README.md">Install guide</a> ·
  <a href="docs/README.md">Developer notes</a> ·
  <a href="https://costagus.tumblr.com/">@costagus</a> ·
  <a href="https://ko-fi.com/guscosta">Ko-fi</a>
</p>

# TS3 CoreBridge Hub

I started timing The Sims 3 to find out why a houseboat in Isla Paradiso could hold up a whole town. CoreBridge lets me measure the game and patch specific methods as they load. **SimFluidity is the only public download.** It includes the base.

## Mod shelf

| Project | Status | What it does |
|:---|:---|:---|
| <img width="195" src="release/branding/corebridge_logo.svg" alt="CoreBridge"> | <img height="24" alt="released" src="release/branding/status_released.svg"> | **CoreBridge** · Shared runtime, telemetry and cache. [Source layout](src/CoreBridge.Patcher/CoreBridge/) · [Configurator (WIP)](release/README.md#corebridge-configurator-wip) |
| <img width="195" src="release/branding/simfluidity_badge.svg" alt="SimFluidity"> | <img height="24" alt="released" src="release/branding/status_released.svg"> | **SimFluidity v1.2.1** · Simulation and routing fixes + safety guard. [Download and install](release/README.md) |
| <img width="195" src="release/branding/casindex_badge.svg" alt="CAS Index"> | <img height="24" alt="wip" src="release/branding/status_wip.svg"> | **CAS Index** · Opt-in clothing search and grid experiments. [Wave 4 results](#cas-index) |
| <img width="195" src="release/branding/fastload_badge.svg" alt="FastLoad"> | <img height="24" alt="wip" src="release/branding/status_wip.svg"> | **FastLoad** · Static loading, deferred XML &amp; intro skip (1.67). [Wave 1–2 notes](#fastload) |
| MemoryGuard | <img height="24" alt="planned" src="release/branding/status_planned.svg"> | [Save diagnostics](docs/10_V1_2_DEEP_RE_AND_ROADMAP.md#memoryguard--save-diagnostics) |
| RouteWatch | <img height="24" alt="planned" src="release/branding/status_planned.svg"> | [Stuck-route diagnostics](docs/10_V1_2_DEEP_RE_AND_ROADMAP.md#routewatch--stuck-route-diagnostics) |

In source, `CoreBridge/base.json` configures the runtime and `CoreBridge/modules/*.json` holds each module’s settings. Keep `corebridge_patches.json` if you play with the standalone v1.2.1 ZIP.

## SimFluidity

Average frame time fell from **50.36 to 43.27 ms** between v1.1 and v1.2. Both runs used the same Isla Paradiso save, three minutes at Speed 3 and the same three NRaas mods. [See the full comparison](release/README.md#isla-paradiso-at-speed-3).

## CAS Index

**Wave 4 is still in testing.** Clothing rows were reused on **4/4 eligible switches** after one cold start. The full switch was slower in B. A single preset lookup took 642 ms, and that spike alone does not explain the difference.

| Five category switches per run | A · reuse off | B · reuse on |
|:---|---:|---:|
| `ItemGrid.Clear` total | 256.3 ms | 0.11 ms (−99.96%) |
| `ItemGrid.AddItem` calls | 20 | 8 (−60%) |
| `UIManager.LoadLayout` calls | 20 | 8 (−60%) |
| Full switch, mean | 354.17 ms | 584.10 ms |

Waves 1–2 reduced the work needed to find clothes. These means compare the earlier off run with **two later sessions** using the lookup changes. They are separate from the row test above.

| Mean ms per call | Earlier baseline | Later runs |
|:---|---:|---:|
| `GetVisibleCASParts` | 1.33 | 0.13–0.18 |
| `HideUnusedIcons` | 9.50 | 1.08–1.33 |
| `LoadParts` | 5.78 | 1.83–1.89 |

The Store row still gets a fresh layout. Long sessions and safe Store row reuse are open work before a public release. [Read the test notes](docs/README.md#cas-index-research).

## FastLoad

**Waves 1–2 are still in testing.** In a single live A→B run on the same save (same 878 `GetObjects(Type)` calls and 603 events), deferring the unused interactive loading XMLs and shortening the dismissal timer cut measured work and Mono memory. Reverse-order runs, CAS exit (`probe 58`), and live `skipIntroMovies` (`TS3W.exe` 1.67) are still pending.

| Metric | A · FastLoad off | B · FastLoad on |
|:---|---:|---:|
| `InteractiveData` (123 XMLs) | 264.43 ms | 0.29 ms (−99.89%) |
| `Dismissal` | 1,651.9 ms | 1,098.1 ms (−33.5%) |
| `Screen` (single A→B run) | 36.80 s | 28.05 s (−23.8%) |
| Mono memory used | 114.10 MB | 98.34 MB (−15.76 MB) |

*Part of the `Screen` delta may reflect OS disk cache on the second launch.* [Read the notes](docs/README.md#fastload--configurator).

## Before loading a save

Back up your saves and try a separate **Save As** slot first. Live testing used **1.67**. The [1.69 checks](docs/09_V1_1_MODULARIZATION_AND_169_NRAAS.md) cover executable detection and ErrorTrap P169 offline.

| Playing with | What to know |
|---|---|
| NRaas | Tested on 1.67 with ErrorTrap v100, Overwatch v123 and MasterController v135. Match ErrorTrap to your patch. |
| Smooth Patch | Keep one ASI loader. Skip the optional proxy if you already have a working loader. |
| [Sims3SettingsSetter (S3SS)](docs/14_S3SS_COMPATIBILITY.md) | Expected compatible — not live-tested yet. Keep your existing loader. |
| [Simler90 / Ts3Fixes](docs/20_SIMLER90_FULL_COMPATIBILITY.md) | **v1.2.1** leaves all three UPDATE242 Simler90 DLLs untouched byte-for-byte (never combine with legacy v1.2.0). In modular source, 5 CAS UI + 3 FastLoad UI + 1.67 `skipIntroMovies` + 40 probes are eligible (offline-verified; live test pending). |

## Build from source

On Windows, use the .NET 8 SDK, Visual Studio 2022 C++ tools and CMake 3.20+. In PowerShell, set `$env:CECIL_DIR` to the folder containing `Mono.Cecil.dll` and `Mono.Cecil.Rocks.dll`. For the managed DLL, [extract your game references](tools/README.md) into `extracted/dlls` first.

```powershell
dotnet build src/CoreBridge.Patcher -c Release "-p:MonoCecilDir=$env:CECIL_DIR/"
dotnet build src/Companion64 -c Release
cmake -S src/CoreBridge.Native -B build/win32 -G "Visual Studio 17 2022" -A Win32
cmake --build build/win32 --config Release
powershell -ExecutionPolicy Bypass -File src/CoreBridge.Managed/build.ps1
```

[Build and test guide (Português)](docs/03_PHASE1_COREBRIDGE_GUIDE.md) · [Test suites](tests/run_all_tests.ps1) · [Research index](docs/README.md)

---

I use ILSpy, Ghidra and Companion64 to trace and measure the game, and Codex to help with code and documentation. The [MIT-licensed source](LICENSE) and test notes are open for review. Timings come from individual saves and can vary with your town and mods.

Independent fan project. Unaffiliated with Electronic Arts.
