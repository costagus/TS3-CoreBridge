<p align="center"><img src="../release/branding/banner_corebridge_hub.svg" width="940" alt="TS3 CoreBridge Hub"></p>

[← TS3 CoreBridge](../README.md) · [Downloads and installation](../release/README.md)

# Developer notes

Start with the [live SimFluidity results](../release/README.md#isla-paradiso-at-speed-3) or the [current CAS investigation](15_CAS_ROW_REUSE_AND_NATIVE_UI_RE.md). For a code review, the tables below link to the original notes by topic.

**EN** · English technical notes &nbsp; **PT-BR** · Historical development notes in Portuguese. Early plans include experiments that were later dropped. Check the release notes before using an old setting.

[Release standard](RELEASE_STANDARD.md) · [GitHub template](../templates/GITHUB_RELEASE_TEMPLATE.md) · [Tumblr template](../templates/TUMBLR_MODULE_POST_TEMPLATE.md)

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

[Wave 4 results](../README.md#cas-index) · Opt-in development build only. The attached-row A/B used `attached_A_20261220_145514_hotspots.csv` and `attached_B_20261220_192207_hotspots.csv`. Both recorded five switches. B logged four hits (5500) and one cold or changed Sim (5501). Probe 38 peaked at 642.0757 ms. Probe 26 averaged 354.1716 ms in A and 584.0985 ms in B.

For the lookup table, compare probes 25, 29 and 27 in `TesteA_hotspots.csv` with `wave4A_hotspots.csv` and `wave4B_hotspots.csv`. Those are separate sessions with different call counts. The original Wave 2 paired results are preserved in note 14. Raw exports stay local.

| Notes | Focus | Language |
|---|---|---|
| [15 · Attached rows](15_CAS_ROW_REUSE_AND_NATIVE_UI_RE.md) | Current Wave 4 design, native call chain and fallback counters | EN |
| [15 · Earlier row experiment](15_CAS_ROW_REUSE_WAVE4.md) | Superseded approach for rejected layouts | EN |
| [14 · Wave 3](14_CAS_POPULATEGRID_WAVE3.md) | Wave 2 live results, clothing grid probes and the next A/B run | EN |
| [12 · Wave 2](12_CAS_INDEX_WAVE2_AUDIT.md) | Filtering, icon checks and rejected shortcuts | EN |
| [11 · Wave 1](11_CAS_INDEX_V0_1.md) | Ordered BodyType buckets and the modular configuration | EN |

## Compatibility & safety

| Notes | Focus | Language |
|---|---|---|
| [14 · Sims3SettingsSetter](14_S3SS_COMPATIBILITY.md) | ASI loaders and the live test checklist | EN |
| [13 · Gameplay core mods](13_COMPAT_GUARD_AND_CAS_AB.md) | Simler90, assembly checks and the CAS comparison tool | EN |
| [09 · SimFluidity v1.1](09_V1_1_MODULARIZATION_AND_169_NRAAS.md) | Patcher modules, 1.69 detection and ErrorTrap P169 | EN |

## Architecture

| Notes | Focus | Language |
|---|---|---|
| [03 · Build and test guide](03_PHASE1_COREBRIDGE_GUIDE.md) | Local dependencies, isolated profiles and benchmarks | PT-BR |
| [01 · Native bridge](01_NATIVE_MONO_BRIDGE.md) | How the Windows process reaches Mono | PT-BR |
| [00 · Engine overview](00_ARCHITECTURE_OVERVIEW.md) | Game assemblies, resources and the original design | PT-BR |

[Tooling guide (PT-BR)](../tools/README.md) · [Current base configuration](../src/CoreBridge.Patcher/CoreBridge/base.json) · [Module settings](../src/CoreBridge.Patcher/CoreBridge/modules/)
