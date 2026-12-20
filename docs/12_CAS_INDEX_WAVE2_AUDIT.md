# CAS Index • Wave 2

Module revision 2. All switches default to false. This is an offline audit. No CAS latency or FPS result is available.

## Scope

Searched 25 gameplay and 151 UI C# files recursively for catalog reads, part searches, visibility queries, grid population and preset work. Cross-checked the selected methods against extracted IL. Paths below are relative to `decompiled/cs/`.

- G = `Sims3GameplaySystems/Sims3/Gameplay/CAS/`
- U = `UI/Sims3/UI/CAS/`
- I = `SimIFace/Sims3/SimIFace/CAS/`
- S = `ScriptCore/ScriptCore/CASUtils.cs`

## Selected changes

| Switch | Evidence | Work avoided | Cost and limits |
| --- | --- | --- | --- |
| `ageGenderIndex` | G/OutfitUtils.cs:808–811,826–839, G/CASLogic.cs:7427–7451,13154–13173, I/SimBuilder.cs:38–76, I/CASPart.cs:13 | Reject incompatible parts once per index build. Both age and gender must be subsets of AgeGenderSpecies. Testing their union is equivalent. This reduces retained references, position checks and calls into the stock predicate on mixed catalogs. | Linear build. With `bodyTypeIndex` off, one ordered bucket holds all age/gender matches. With both on, partition those matches by body. Little benefit for a homogeneous catalog. |
| `inactiveCategorySkip` | U/CASClothingCategory.cs:548–634,1063–1076 | The seven buttons include four human-only and two pet-only slots. Stock tests validity after materializing results. Branch directly to the original hidden-button block for an invalid slot. Saves two queries for humans or four for pets per complete pass. | The accessories slot stays valid. Selection repair, layout and every valid query stay intact. Includes a runtime type lookup on invalid slots. |
| `hairIconEarlyExit` | U/CASHair.cs:861–866,1240–1277 | Only presence matters for the two buttons. After the first hat and first ordinary hair, branch to the existing leave inside the try. The enumerator finally still runs. | Removes the suffix of the second scan only. The original model query still runs. With one class absent it scans everything and adds guard overhead. Measure this switch separately. |

The selector uses the same instance-scoped `[Persistable(false)]` cache as Wave 1. No additional long-lived cache, preset strings or per-category result lists. The position array still scales with source length. A query returns a fresh list of the original boxed objects in source order, including duplicates. The original mode adjustment and full predicate run for every surviving candidate of the requested body type.

G/CASLogic.cs:7108,8082–8088,8120–8152,13677–13681 covers catalog ownership, dispose, load and builder cleanup. LoadDB, CleanBuilder and the mode setter clear state. Builder, Sim, mode, age, gender, species and list identity must match at lookup. Enumerator reset detects versioned edits. The reverse links compare retained object identities at original positions even for a comparer sort without a version bump. A permutation that leaves every retained position unchanged cannot change that bucket's order. Unknown body values and custom lists take the original path. Unsupported writers that mutate boxed fields or backing storage outside the collection contract require disabling indexing. The two UI changes retain no state.

## Other paths reviewed

| Location | Decision |
| --- | --- |
| G/CASLogic.cs:458–476,8120–8152,8947–8953 and S:15–29,739–756 | LoadDB consumes native PartSearch, evaluates hidden flags, wardrobe, Stylist and passport unlocks, then sorts by display index. Building buckets before the sort could reorder ties. Preserve the search and build lazily after loading. G/OutfitUtils.cs:240,262 and G/CASLogic.cs:9251–9267 construct PartSearch outside this catalog. The latter filters for a separate builder and randomly selects parts. |
| G/PartCache.cs:33–64 | UpdateRequests can query body values 1 through 59 on a context change and retry an empty result for a worn part. Both paths reach the selector. Keep typed snapshots and request ordering. |
| G/OutfitUtils.cs:826–905 and G/CASLogic.cs:13146–13173 | The predicate is managed. Dog pelt exceptions, the 262144 category fallback, species rules and Stylist adjustments invalidate a simple category intersection. No category-result memoization. |
| U/CASClothingCategory.cs:465–547,561–580,1083–1122,1262–1312 | SetTypeCategory drives icon checks, part loading and grid work. The accessory existence loop already stops on the first nonempty subcategory. LoadParts needs the union in order and inserts featured Store items. Leave IGS, asynchronous grid batches and callbacks alone. |
| U/CASMakeup.cs:269–323,496–501,536–580 and U/ICASModel.cs:541,545 | Five icon queries only need existence. The general path mutates its fresh list with a sentinel and copies to another container. UI has no direct gameplay assembly reference. A new interface method would affect proxies, while returning truncated lists would affect consumers. No shared result list or cross-assembly existence shortcut. |
| U/CASClothingRow.cs:667,1036–1124 and S:36–53,594,764–791 | ObjectDesigner and worn design state influence selection. PartDataNumPresets runs once in the row loop setup. Each preset needs its ID and string. Later matching presets can update selection again. Native add/remove and temporary items make a long-lived preset cache unsafe. |
| U/CASHair.cs:874, U/CASBeard.cs:362, U/CASBodyHair.cs:236–269, U/CASEyebrows.cs:190–211, U/CASMoles.cs:162,169,176, U/CASTattoo.cs:1255–1260 | These model queries can benefit from the shared selector. Keep downstream filters, conversions, sentinels and preset order. Facial hair appears under CASBeard. No direct GetVisibleCASParts or PartSearch construction found in U/CASFacialDetails.cs, U/CASPuck.cs or U/CASCharacter.cs. |
| U/CASClickOnSim.cs:1043,1138,1173,1521,1534, U/CAB/CABPartSelection.cs:484,498, U/CAP/CAPCCMAdvanced.cs:1169,1492, U/CAP/CAPColoringTMH.cs:512, U/CAP/CAPEyeUtils.cs:31 | Model consumers share the stock route when backed by CASLogic. No second pets catalog. |
| G/CASLogic.cs:4914,4920,12308,13200–13213,13748 | Preserve model lookups including random selection. GetCASPartForKey uses a separate first-match scan. No caller in the two scanned CAS directories justified a second key index. |

## Compatibility and instrumentation

The selector requires the original scan shape. Individual method fingerprints cover signatures, Cecil instructions, branch destinations and locals. UI exception regions are checked separately. A mismatched predicate disables age/gender filtering. A mismatched icon method or helper skips that change and its paired timing probe. Partial plans bypass disk cache and fail strict mode. The resolved plan includes `casindex@2`, effective flags and patcher build identity. Replace the revision 1 module descriptor when upgrading. The legacy flat SimFluidity preset remains supported.

G/CASLogic.cs:8049–8053 and `Sims3GameplaySystems/Sims3/Gameplay/UI/Responder.cs:69` identify the stock model. UI compares runtime type identity with the assembly-qualified EA type. A failed lookup returning null or a proxy leaves the original path in place. CLR 2 references use the target core library. No new UI-to-gameplay assembly reference. The MasterController v135 findings in [Wave 1](11_CAS_INDEX_V0_1.md) apply here. Replacing mCasParts invalidates the index. CASModelProxy and CASHairEx can bypass EA methods. A mod changing the behavior of the same EA type without changing UI may escape UI guards. Test Integration and Smooth Patch separately. Offline ErrorTrap P169 ScriptCore verification cannot establish CAS compatibility on 1.69.

Probes 1–28 retain their IDs. Probe 29 times CASClothingCategory.HideUnusedIcons and 30 times CASHair.HideUnusedIcons using the existing MethodTiming scalar locals and native samples. No per-call managed probe object. Probe 25 covers the shared selector and stock result construction. Times nest inside UI work and must not be summed.

## Validation and live protocol

- Run `powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1`. The offline matrix covers disabled, timing-only, each individual optimization and all on. It checks CLR 2 references, cache separation, old descriptors, changed IL, legacy settings and independent fallback. Equivalence tests exercise the compiled selector template and model the UI decisions. They do not run the game's UI.
- Run `powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1` after the Release build. The generated A and B plans use the installed SimFluidity preset and probes 1–30. A disables all four CAS optimizations. B enables all four.
- Use the same script with `-Launch A` or `-Launch B` for separate isolated sessions. Alternate order. Hold CC, mods, household and camera fixed. Separate cold entry from repeated category switches. Check body, hair, hats, makeup, accessories, pets, age and gender changes, Sim switch, Stylist, exit and reload. Compare order, duplicates, presets, selected buttons and exceptions before interpreting timings.
- Compare probe counts and distributions, including 25, 26, 29 and 30. Fewer queries change the sample mix. Repeat with Wave 1 alone and individual switches before attributing any difference. Check retained memory and the one-class hair case. Reject any mismatch or regression.
