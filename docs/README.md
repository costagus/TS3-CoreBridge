[← TS3 CoreBridge](../README.md) · [Downloads and installation](../release/README.md)

# Developer notes

Start with the [live SimFluidity results](../release/README.md#isla-paradiso-at-speed-3) or the [current CAS investigation](14_CAS_POPULATEGRID_WAVE3.md). For a code review, the tables below link to the original notes by topic.

**EN** · English technical notes &nbsp; **PT-BR** · Historical development notes in Portuguese. Early plans include experiments that were later dropped. Check the release notes before using an old setting.

## Releases & benchmarks

| Notes | Focus | Language |
|---|---|---|
| [10 · SimFluidity v1.2](10_V1_2_DEEP_RE_AND_ROADMAP.md) | Remaining costs, candidate changes and module design | EN |
| [08 · SimFluidity v1.0 audit](08_SIMFLUIDITY_V1_AUDIT_AND_TUNING.md) | Which experiments shipped and why | PT-BR |
| [07 · Wave 4](07_SIMFLUIDITY_WAVE4_PLAN.md) | Route planning and autonomy at Speed 3 | PT-BR |
| [06 · Wave 3](06_SIMFLUIDITY_WAVE3_PLAN.md) | Route retries and alarm scheduling | PT-BR |
| [05 · Wave 2](05_SIMFLUIDITY_WAVE2_PLAN.md) | Isla Paradiso investigations | PT-BR |
| [04 · First patches](04_SIMFLUIDITY_TIER1_PLAN.md) | Initial simulation changes | PT-BR |
| [02 · Bottleneck survey](02_FLAGSHIP1_BOTTLENECK_DOSSIER.md) | Where profiling began | PT-BR |

## CAS Index research

| Notes | Focus | Language |
|---|---|---|
| [15 · Wave 4](15_CAS_ROW_REUSE_AND_NATIVE_UI_RE.md) | Attached clothing row reuse and native UI call chain | EN |
| [14 · Wave 3](14_CAS_POPULATEGRID_WAVE3.md) | Wave 2 live results, clothing grid probes and the next A/B run | EN |
| [12 · Wave 2](12_CAS_INDEX_WAVE2_AUDIT.md) | Filtering, icon checks and rejected shortcuts | EN |
| [11 · Wave 1](11_CAS_INDEX_V0_1.md) | Ordered BodyType buckets and the modular configuration | EN |

## FastLoad & Configurator

| Notes | Focus | Language |
|---|---|---|
| [19 · CoreBridge Configurator](19_COREBRIDGE_CONFIGURATOR.md) | Desktop setup & modular preset app (.NET 8 WPF) | EN |
| [18 · FastLoad wave 2](18_FASTLOAD_WAVE2_NOINTRO.md) | Native `skipIntroMovies` state mask (`TS3W.exe` 1.67) | EN |
| [17 · FastLoad wave 1](17_FASTLOAD_WAVE1.md) | Managed loading optimizations and probes 55–58 | EN |
| [16 · FastLoad research](16_FASTLOAD_RESEARCH_AND_PLAN.md) | Boot, intro states and interactive loading XML audit | EN |

## Compatibility & safety

| Notes | Focus | Language |
|---|---|---|
| [20 · Simler90 UPDATE242](20_SIMLER90_FULL_COMPATIBILITY.md) | Real assembly audit, per-module matrix and safe coexistence plan | EN |
| [14 · Sims3SettingsSetter](14_S3SS_COMPATIBILITY.md) | ASI loaders and the live test checklist | EN |
| [13 · Gameplay core mods](13_COMPAT_GUARD_AND_CAS_AB.md) | Foreign core-mod guard policy and the CAS comparison tool | EN |
| [09 · SimFluidity v1.1](09_V1_1_MODULARIZATION_AND_169_NRAAS.md) | Patcher modules, 1.69 detection and ErrorTrap P169 | EN |

## Architecture

| Notes | Focus | Language |
|---|---|---|
| [03 · Build and test guide](03_PHASE1_COREBRIDGE_GUIDE.md) | Local dependencies, isolated profiles and benchmarks | PT-BR |
| [01 · Native bridge](01_NATIVE_MONO_BRIDGE.md) | How the Windows process reaches Mono | PT-BR |
| [00 · Engine overview](00_ARCHITECTURE_OVERVIEW.md) | Game assemblies, resources and the original design | PT-BR |

[Tooling guide (PT-BR)](../tools/README.md) · [Current base configuration](../src/CoreBridge.Patcher/CoreBridge/base.json) · [Module settings](../src/CoreBridge.Patcher/CoreBridge/modules/)
