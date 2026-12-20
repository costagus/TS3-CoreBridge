<p align="center">
  <img src="release/branding/banner_corebridge_simfluidity_v1.svg" width="820" alt="TS3 CoreBridge + SimFluidity">
</p>

<p align="center">
  <a href="https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.0"><img alt="SimFluidity v1.2.0" src="https://img.shields.io/badge/SimFluidity-v1.2.0-1B5EBF?style=flat-square"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-29845E?style=flat-square"></a>
  <img alt="Windows · The Sims 3 patches 1.67 and 1.69" src="https://img.shields.io/badge/Windows-1.67%20%2F%201.69-387DA7?style=flat-square">
</p>

<p align="center">
  <a href="release/README.md"><strong>Download &amp; install</strong></a> ·
  <a href="docs/README.md">Developer notes</a> ·
  <a href="https://costagus.tumblr.com/">@costagus</a> ·
  <a href="https://ko-fi.com/guscosta">Ko-fi</a>
</p>

# TS3 CoreBridge

I started with a busy save in Isla Paradiso and a question. Why does the whole town pause when I turn up the speed?

CoreBridge helps me time what The Sims 3 is doing and change small pieces of game code as they load. If you’re here to play, **[SimFluidity v1.2.0](https://github.com/costagus/TS3-CoreBridge/releases/tag/v1.2.0)** is the public download. It cuts down on repeated route planning and work the simulation can safely skip.

## What’s in the project

```text
TS3 CoreBridge                     runtime, telemetry and cache
CoreBridge/base.json
└── modules/
    ├── simfluidity.json           simulation & routing   · v1.2.0 released
    └── casindex.json              Create a Sim          · Wave 3 in progress
```

This is the [source layout](src/CoreBridge.Patcher/CoreBridge/). The released ZIP still uses `corebridge_patches.json`. Keep that file if you’re playing v1.2.0.

**SimFluidity** · On the same Isla Paradiso save at Speed 3, average frame time went from **50.36 ms** in v1.1 to **43.27 ms** in v1.2. Both runs lasted three minutes with the same three NRaas mods. [See the comparison](release/README.md#isla-paradiso-at-speed-3).

**CAS Index** · In the Wave 2 test, the average part lookup dropped from 1.3311 to 0.2487 ms. The full category switch took longer, with seven switches in A and five in B. Wave 3 measures where the clothing grid spends that time. It’s unreleased and still needs a live A/B test. [Read the timings](docs/14_CAS_POPULATEGRID_WAVE3.md).

## Before loading a save

Back up your saves and try a separate **Save As** slot first. Live testing used **1.67**. The [1.69 checks](docs/09_V1_1_MODULARIZATION_AND_169_NRAAS.md) cover executable detection and ErrorTrap P169 offline.

| Playing with | What to know |
|---|---|
| NRaas | Tested on 1.67 with ErrorTrap v100, Overwatch v123 and MasterController v135. Match ErrorTrap to your patch. |
| Smooth Patch | Keep one ASI loader. Skip the optional proxy if you already have a working loader. |
| [Sims3SettingsSetter (S3SS)](docs/14_S3SS_COMPATIBILITY.md) | Expected compatible — not live-tested yet. Keep your existing loader. |
| [Simler90 / Ts3Fixes](docs/13_COMPAT_GUARD_AND_CAS_AB.md) | Avoid combining with the v1.2.0 ZIP. In current source, `"foreignGameplayPolicy": "skip"` leaves unrecognized gameplay assemblies untouched. |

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

*An independent fan project, unaffiliated with Electronic Arts.*
