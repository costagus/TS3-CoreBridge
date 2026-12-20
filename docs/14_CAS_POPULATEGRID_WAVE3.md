# CAS Index revision 3 — clothing grid

## What the live run establishes

Reported Wave 2 results, mean milliseconds per call. The run had no reported visual errors or crashes.

| ID | Method | A calls | A ms | B calls | B ms |
|---|---|---:|---:|---:|---:|
| 25 | GetVisibleCASParts | 91 | 1.3311 | 71 | 0.2487 |
| 26 | SetTypeCategory | 7 | 531.1635 | 5 | 661.0662 |
| 27 | LoadParts | 7 | 5.7787 | 5 | 2.1396 |
| 28 | PopulateGrid | 7 | 497.4933 | 5 | 621.4061 |
| 29 | Clothing.HideUnusedIcons | 7 | 9.5009 | 5 | 1.9730 |
| 30 | Hair.HideUnusedIcons | 1 | 2.3695 | 1 | 2.8112 |

The ratios of the reported means for 28 and 26 are 93.66% and 94.00%. These are inclusive aggregate timings. Probe 28 got slower in this sample, despite faster catalog lookups. Different switch counts and unknown part, preset and cache mixes preclude a causal comparison. One hair observation per run is insufficient. The reported Mono usage was 112.18 to 119.07 MB, positive allocation deltas 485.7 to 452.4 MB and largest free block approximately 2,000 MB. These measurements do not isolate clothing allocations.

The original exports cannot identify the dominant operation inside 28. No Wave 3 performance measurements are available.

## Synchronous work

Paths below are relative to `decompiled/cs`. U = `UI/Sims3/UI`, G = `Sims3GameplaySystems/Sims3/Gameplay/CAS`, I = `SimIFace/Sims3/SimIFace`, S = `ScriptCore/ScriptCore`.

1. **Before probe 28.** U/CAS/CASClothingCategory.cs:465–545, 1083–1122, 1262–1269. The switch hides icons, loads parts and calls PopulateTypesGrid. Store requests for featured items and concatenation of accessory lists occur in LoadParts. The Store rows themselves are processed later.
2. **Tear down the previous category.** U/ItemGrid.cs:643–685, 735, 1716–1753. Clear aborts pending population, visits the used grid rectangle, clears tooltip callbacks and tags, clears cells, resets dimensions and scroll state, updates the scrollbar and scrolls to origin. This can scale with the previous category. U/Grid.cs:829–836, 869–889 and S/UIManager.cs:249, 766–768 cross the native grid boundary.
3. **State and early return.** U/CAS/CASClothingCategory.cs:1267–1297. Career outfit zero can invoke the completion event and return after clearing. Otherwise reset selection, focused rows, buttons and sort state, construct the layout key and call BeginPopulating with stride 3. U/CAS/CASDresserSheet.cs:166,424–431 subscribes and updates input-blocking state on completion.
4. **Initial batch.** U/ItemGrid.cs:1436–1495. The loop condition is `itemsPerTick >= 0` and only a true callback decrements it. Starting at 3 therefore permits **four successful callbacks**. A filtered-out part can cost a full row attempt without consuming any quota. The loop can traverse the remaining collection. Null ends the loop after calling the completion path. The featured list branch returns true even if it adds no row. Callback count is not row count.
5. **Construct rows.** U/CAS/CASClothingCategory.cs:1298–1374 calls UIManager.LoadLayout, resolves export 1, assigns the model and calls CreateGridItems(true). U/UIManager.cs:303–305,1471–1474, U/Layout.cs:12–26 and S/UIManager.cs:31,406–409 identify managed wrappers around layout loading and handle lookup. U/CAS/CASClothingRow.cs:66–101,260–310,318–331 shows five window slots, three visible, event handlers, arrays, an ArrayList and a separate row-level PopulateGrid(true) during Init. Dispose releases thumbnail objects. The order and cost of callbacks inside the native layout loader require live evidence.
6. **Part and preset data.** U/CAS/CASClothingRow.cs:821–829,1036–1106. SetCASPart establishes designer state. GetWornPart takes the first match from a newly collected list (G/CASLogic.cs:13128–13135, I/CAS/SimBuilder.cs:653–668). The row checks the active wardrobe, loads XML and tests the default preset. Only the matching worn key requests GetDesignPreset. G/CASLogic.cs:12467–12470 calls I/CAS/SimBuilder.cs:535–552, which checks stored strings and entries before XML fallback. I/Simulator.cs:503–506 and S/Simulator.cs:68,251–254 show the XML boundary.
7. **Preset loop.** U/CAS/CASClothingRow.cs:1068–1087. One PartDataNumPresets query per ordinary row, then ID and string queries and a new CASPartPreset per entry. S/CASUtils.cs:46–53,779–791,1679–1682 exposes native calls. Repeated matching strings can change the final selected index. A missing worn design can append a temporary item. No sort of the full catalog was found in this loop.
8. **Eligibility and thumbnails.** U/CAS/CASClothingRow.cs:1108–1137 tests disabled content and the current filter, appends to the controller's preset list when present and requests a large image for each accepted non-null preset. U/UIManager.cs:1375–1383 and S/UIManager.cs:67,466–469 resolve a native image handle and wrap nonzero handles. The Store branch at U/CAS/CASClothingRow.cs:1089–1105 copies the list, filters it and calls GetUIImageFromThumbnailKey. No per-row thumbnail cache was added.
9. **Insertion and finish.** U/ItemGrid.cs:1568–1617,1107–1177. AddItem sets dimensions, the cell window and its tag. The `!mPopulating` guard already suppresses per-item refresh and scrollbar updates during the batch. BeginPopulating updates the scrollbar, refreshes the grid and signals ItemRowsChanged. U/Grid.cs:1059–1066 forwards Refresh to GridGeneric. If more work remains, U/ItemGrid.cs:1511–1557 schedules it through Tick. Later ticks fall outside probe 28.

## Two independent switches

Both are false in the development descriptor. Revision 3 changes the resolved plan and cache key. The original public helpers remain callable without the new behavior. No data cache survives the call, category, Sim, filter, designer change or catalog reload.

- **presetIndexReuse** specializes U/UIUtils.cs:216–231 only for CASClothingRow.AddPresetGridItem. The zero-content branch resolves the same designer index again to test IsUserDesignPreset. Retain the first uint in a local. Preserve the default sentinel, content flags and fallback. Saves one index lookup each time this branch runs. I/ObjectDesigner.cs:154–161,224–227 and S/World.cs:717–720,757–760,2468–2476,2518–2521 show the native boundary. This relies on a stable designer index across the immediate content-category getter.
- **presetFilterReuse** specializes the predicate chain in U/CatalogProductFilter.cs:224–370,524–534,549–575. Multiple eligible cells can independently call U/UIUtils.cs:273–288 with the same part key and preset ID. Pass a ready flag and raw category by reference from the predicate's initialized locals. Resolve lazily on the first cell that reaches the preset path. Zero is a valid cached value. For K such visits, calls fall from K to at most one. Each cell still applies its own checks in order, including the separate text cell. The keyed lookup is distinct from the designer-state lookup above. The flag for enabling filters, short circuits and enumerator cleanup are preserved.

The filter optimization assumes content metadata is stable within one synchronous predicate evaluation. Keep it off for mods that mutate the catalog during such checks. Neither optimization caches a decision about visibility. Neither touches Store list processing. A modified helper fails the corresponding layout check independently. Normal mode reports the skip and bypasses cache. Strict verification rejects partial results.

## Probe map

IDs 1–30 retain their meaning. All new probes time only clothing call sites. 31 and 32 wrap calls from PopulateGrid. Probe 32 increments a nonpersistent static depth counter and decrements it in finally. Probes 33–54 sample while the counter is positive. This assumes serialized CAS UI callbacks. Reentrant work contributes to inclusive times. Concurrent callbacks from a mod could contaminate timings. The counter never controls game logic. Deferred callbacks still execute. The public ItemGrid.BeginPopulating body remains unchanged. Timing uses a guarded copy for clothing to isolate its three end-of-batch call sites.

### December 20 crash investigation

In the 13:33:38 Test A dump, EIP was 0x00EBAB5B, EAX was zero and the faulting read was 0x40. In TS3W.exe (SHA-256 `10B2423E2368E161774462B0EF1960231AD0AF298D564A7BB6A6E78C5E880609`), 0x00EBAB55 calls KERNEL32!TlsGetValue through IAT slot 0x00F95208. The next instruction reads [eax+0x40] before indexing the static storage table. The null pointer is the TLS lookup result. The dump does not establish why it was null or provide the managed field name.

The raw stack gives return address 0x00E56DF9 and argument 0x0100002C (block 0, offset 0x2C). The resolver at 0x00EBAB30 takes this path after a nonzero lookup at 0x00E56DE7. The zero lookup path uses ordinary static storage at 0x00E56DFE. The outer return addresses 0x00E5A48E and 0x00E5A668 follow calls to 0x00E53EB0 and 0x00E59FD0 respectively.

The 13:29 cache contained exactly one ThreadStatic field across the three patched images, CASClothingCategory.CoreBridge_GridDepth. The 02:19 cache contained none. CASMakeup instruction listings matched between runs. This makes the scope field the leading suspect, without proving which field triggered the fault. The verifier rejects injected thread statics and checks receiver signatures, dispatch and cleanup. Retest full-face makeup in a fresh process before interpreting benchmark results.

| ID | Operation | Parent / interpretation |
|---|---|---|
| 31 | ItemGrid.Clear | 28, previous grid |
| 32 | ItemGrid.BeginPopulating | 28, whole initial batch |
| 33 | AddGridItem | 32, includes failed attempts and null completion |
| 34, 51 | LoadLayout, GetWindowByExportID | 33, both ordinary and Store layouts |
| 35, 36 | CreateGridItems, AddItem | 33, compare attempts with insertions |
| 37, 38 | LoadXMLString, PartDataGetPreset | 35, direct XML and preset string calls |
| 39 | AddPresetGridItem | 35, default and numbered preset call sites |
| 40, 41, 42 | GetCASThumbnailImage, ObjectMatchesFilter, GetCustomContentType | 39, also reached from the temporary-item helper where applicable |
| 43, 44 | GetDesignPreset, SetCASPart | 35, worn match and designer setup |
| 45, 46 | PartDataNumPresets, PartDataGetPresetId | 35, per part and per preset |
| 47 | GetUIImageFromThumbnailKey | 35, Store |
| 48, 49, 50 | ActiveWardrobeContains, GetWornPart, DesignPresetCompare | 35 |
| 52, 53, 54 | UpdateScrollbar, Grid.Refresh, ItemRowsChanged | 32, final batch work outside the callback |

Each timing shim uses typed arguments, scalar locals, QPC and the existing fixed native sample. There are no new managed arrays, delegates or boxing per sample. Timing calls and the queue still have overhead. Frames that complete later on another thread, GPU uploads and the native split between thumbnail cache hits and generation are not measured separately.

## Rejected changes

- Reducing the stride or skipping failed callbacks would change the first visible batch, spinner timing and selection. A second batching layer would duplicate the existing guard.
- Delaying offscreen images, pooling windows or dropping Store rows would change object lifetime, callbacks, filtering or the sequence of thumbnails. The five slots do not bound the number of presets retained by the row.
- The default XML and worn preset paths can use different keys and different cached state. Do not merge them. Do not break after the first selected preset.
- Avoid persistent designer caches and list reuse across callbacks. Native getters are opaque and the model may be replaced by a proxy. An IL match alone cannot certify runtime detours by other mods.

## Validation and next run

The strict matrix covers off, timing only, six individual switches and all on. PatcherVerifier checks CLR 2 references, branch and exception targets, timing entry points, shared helper preservation and depth attributes. Synthetic tests compare preset order, repeated identities, selection and lookup counts under three switch combinations. A separate test runs the emitted designer-index method with scalar stand-ins. These checks do not render the game.

1. Build the Release patcher and Companion64. Run `powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1`. Both plans enable the previous four switches and probes 1–54. Only B enables the two new switches. This A is the Wave 2 baseline.
2. Use `-Launch A` and `-Launch B` in separate isolated sessions with the matching Companion64 build. Confirm the UI patch log, active probes and absence of layout warnings. Keep CC, Store, mods, filters, worn designs and the sequence of previous and next categories identical. Alternate run order. Separate first entry and warm runs.
3. Check accessories, filtered-empty rows, duplicate presets, temporary designs, Store rows, scrolling, selection, career return, Sim switch and re-entry. Stop on an error or visual difference.
4. Export both summaries and full hotspot CSVs. Run `python tools/compare_cas_ab.py reports/A_hotspots.csv reports/B_hotspots.csv --markdown reports/grid.md`. Start with 31 vs 32. Within 32 compare 33 with 52–54. Within 33 compare 34, 51, 35 and 36. Inside 35 compare 39 with the direct data calls. Inside 39 compare 40–42. Divide each total by the number of 28 calls for cost per switch. Never sum ancestors and descendants. A missing conditional probe can simply mean the branch did not execute.
5. Repeat with each new switch alone. A shift in 41 or 42 is useful only if the full switch and correctness checks also hold. No compatibility or speed claim is made for untested live configurations.
