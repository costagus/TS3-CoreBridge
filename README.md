![TS3 CoreBridge + SimFluidity v1.0 — Simulation & Routing Optimizer for The Sims 3](release/branding/banner_corebridge_simfluidity_v1.svg)

# TS3 CoreBridge — SimFluidity v1.0

**Zero-Placebo Simulation & Routing Engine Optimizer for The Sims 3**

If Speed 3 turns a busy evening in Isla Paradiso into a series of long pauses, **SimFluidity** targets the simulation and routing work behind those pauses. Built on top of the modular **TS3 CoreBridge** engine, it spaces out idle NPC updates, stops Sims from hammering failed routes in tight loops, fixes a houseboat port-departure bug, and eliminates redundant per-tick allocations.

In our apples-to-apples 3-minute Isla Paradiso comparison (same frozen heavy save, Speed 3), average frame-time interval dropped from **59.95 ms to 47.10 ms**, global **1% Low** improved from **1,689.3 ms to 610.7 ms (-63.8%)**, and total routing CPU cost fell by **-64.7%**.

> **[Download SimFluidity v1.0 (Latest Release)](https://github.com/costagus/TS3-CoreBridge/releases/latest)** · **Platform:** Windows x64 · **Audited Build:** `1.67.2.024037` · **Preset:** 14 verified optimizations enabled

---

## Features

- **Fewer idle wake-ups:** Eligible off-screen NPCs with low simulation detail wait 15–25 ticks between idle updates, with staggered jitter to prevent synchronized spikes.
- **Fewer repeated route failures:** Limits rapid retries toward the same blocked area and replaces eligible off-camera failure animations with a cooperative wait.
- **Houseboats & ports:** Stops port reassignment after a failed houseboat departure (`LeavePort`) and skips unnecessary land turning checks for eligible NPCs seated in boats.
- **Less temporary GC churn:** Avoids unnecessary list allocations for empty delayed-buff and opportunity queues, simplifies motive display updates, skips redundant weather-scoring allocations, and reuses follower lookups across adjacent route callbacks.
- **Soft alarm scheduling:** Busy lots share a soft dispatch budget (~15.6 ms per simulation tick) so alarm bursts spread smoothly across frames.
- **Independent controls:** Every optimization has its own toggle in `corebridge_patches.json` — zero placebo, zero forced regressions.

---

## Real Benchmarks (Isla Paradiso — Speed 3, 3 Minutes)

**Test G** compared the exact same frozen heavy Isla Paradiso save at Speed 3 for three minutes per configuration. Lower is better.

![Vanilla and SimFluidity benchmark on Isla Paradiso](release/branding/benchmark_isla_paradiso.svg)

| Measurement | Vanilla | SimFluidity v1.0 | Change |
|---|---:|---:|---:|
| Average frame-time interval | 59.95 ms | **47.10 ms** | **−21.4%** (~+27% FPS est.) |
| 1% Low, global | 1,689.3 ms | **610.7 ms** | **−63.8%** |
| Worst freeze spike | >5,663 ms | **2,074 ms** | **>3.58 s shorter** |
| Total Routing C++ CPU / 10k ticks¹ | 44.31 s | **15.66 s** | **−64.7%** |
| `Route.PlanFromPoint` average | 361.5 ms | **28.5 ms** | **−92.1%** |
| `CheckAndUpdateForHouseboats` average | 38.3 ms | **7.94 ms** | **−79.3%** |

*¹ Timing includes callbacks, waits, and nested plans, normalized per 10,000 simulation ticks. Hardware, world, population, weather, and other mods will affect individual results.*

---

## SimFluidity v1.1 and NRaas

In a three-minute run on patch 1.67 with ErrorTrap v100, Overwatch v123 and MasterController v135, average frame time was **50.36 ms**, down 16.0% from Vanilla. ErrorTrap logged no script exceptions. We saved and reloaded successfully.

![Isla Paradiso at Speed 3 with Vanilla, v1.0 standalone and v1.1 with three NRaas mods](release/branding/benchmark_v1_1_nraas.svg)

The [v1.1 patcher](docs/09_V1_1_MODULARIZATION_AND_169_NRAAS.md) splits the IL patches into modules and checks method layouts. We tested `TS3.exe` detection in a simulated 1.69 install and verified all 24 probes offline with ErrorTrap P169’s `ScriptCore.dll`. A live 1.69 test is still pending.

## Requirements & Compatibility

- **OS:** 64-bit Windows running the 32-bit Windows edition of The Sims 3.
- **Runtimes:**
  - [.NET 8 Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/8.0) (for `CoreBridge.Patcher`)
  - [Microsoft Visual C++ Redistributable (x86)](https://aka.ms/vs/17/release/vc_redist.x86.exe) (for `CoreBridge.Native.asi`)
- **Audited Game Build:** `1.67.2.024037` (Steam/Retail). The v1.1 checks for 1.69 are offline only.

| Existing Setup | Coexistence Notes |
|---|---|
| **NRaas Overwatch** | Compatible. Keep your package as-is. |
| **NRaas ErrorTrap** | Match ErrorTrap to your game patch. The v1.1 run on 1.67 used v100. |
| **Smooth Patch / `TS3Patch.asi`** | Compatible. Installer detects existing ASI loaders and will **never** overwrite your `version.dll`. |
| **Apex Radiance** | Compatible. CoreBridge does not hook D3D9 or overwrite Apex Radiance's engine patches. |
| **DXVK / ReShade** | Compatible. Ships no `d3d9.dll`. |

---

## Save Safety

- CoreBridge patches game assemblies in memory at load time (with a SHA-256 disk cache) — your original game files are never modified.
- All 15 transient runtime fields use `[Persistable(false)]`, so they are never written into your save files.
- **Always back up your saves** before trying any new script/engine mod, and test on a separate **Save As** slot first.

---

## Installation

### Easy Install (Recommended)
1. Close The Sims 3 and Launcher, then back up your saves.
2. Download **`TS3_CoreBridge_SimFluidity_v1.0.zip`** from [GitHub Releases](https://github.com/costagus/TS3-CoreBridge/releases/latest) and extract it to a folder outside the game.
3. Double-click **`Install_SimFluidity.bat`** and follow the prompts (it auto-detects Steam/EA App/Retail paths and preserves any existing `version.dll` / ASI loader).
4. Launch the game normally and enjoy! To uninstall cleanly at any time, run **`Uninstall_SimFluidity.bat`**.

### Manual Install
See [release/MOD_PAGE_EN.md](release/MOD_PAGE_EN.md) for full manual install instructions, configuration reference (`corebridge_patches.json`), and FAQ.

---

## Support the Project

**TS3 CoreBridge** and **SimFluidity** are free, open-source community projects. If this mod saved your Isla Paradiso save and you'd like to support development of upcoming CoreBridge modules (Memory/Error 12, I/O & Loading), you can buy me a coffee:

- **Ko-fi:** [https://ko-fi.com/guscosta](https://ko-fi.com/guscosta)
- **Mod The Sims:** `costagus`

---

*Independent community project. The Sims 3 belongs to its respective rights holders. Not affiliated with or endorsed by Electronic Arts.*
