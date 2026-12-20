# CAS Index 0.1 — ordered category lookups

Wave 1 is opt-in. There are no live CAS results yet. The scope is the two-argument EA clothing lookup and synchronous timing. No changes to the search handle, presets, thumbnails, Store content, camera, UI layout or native rendering.

## Evidence and lifetime

Paths below are relative to `decompiled/cs/`.

* `Sims3GameplaySystems/Sims3/Gameplay/CAS/CASLogic.cs` 7108 and 8120–8152. LoadDB clears an ArrayList, applies visibility/unlock tests and sorts the surviving boxed parts. The index builds lazily from that list after filtering, never from the unfiltered database.
* `SimIFace/Sims3/SimIFace/CAS/PartSearch.cs` 8–41 and `ScriptCore/ScriptCore/CASUtils.cs` 15–26, 741–751. Enumeration uses a native handle. The index neither owns nor extends its lifetime.
* `CASLogic.cs` 13146–13173. The one-argument overload delegates to the two-argument overload. The latter adjusts the category mask, allocates a fresh result and tests BodyType before PartMatchesSim. Only the list read by Count and both indexers changes. The original loop, predicate, category adjustment and output allocation remain. The same boxed objects are appended in source order, including duplicate keys. No cached Sim eligibility or preset selection.
* `UI/Sims3/UI/CAS/CASClothingCategory.cs` 465–547, 548–574, 1083–1112 and 1262–1312. SetTypeCategory can call HideUnusedIcons, LoadParts and PopulateTypesGrid. Accessories concatenate multiple lookups. PopulateGrid clears and starts filling the grid. The handler can return early or schedule further work.
* `SimIFace/Sims3/SimIFace/CAS/BodyTypes.cs` uses unsigned values below Last (60). Collar and bridle share 51. Unknown requests and derived ArrayLists use the original scan. The emitted helper maps the test part field to the real CASPart.BodyType and uses only CLR 2 references.

Each CASLogic owns a nonpersistent field. One pass builds ordered buckets and reverse links to source positions. Empty buckets share one empty list. A warm request checks only the requested bucket's positions, then the EA loop scans that bucket. Cost is O(N) on rebuild, O(B) per warm request and O(N + 60) additional references/indices. The result list still costs what EA allocates. Additional retained memory and cold work must be measured.

LoadDB, CleanBuilder (also reached by Dispose) and set_CASMode drop the field at entry. Before reuse, compare catalog, builder and current Sim identity, mode, age, gender and species. See CASLogic 7427–7476, 7635–7644, 8082–8091, 13677–13684 and SimBuilder.cs 38–76. A different context rebuilds on demand. A changed category alone reuses the bucket and reruns the mask and predicate.

The extracted `mscorlib.dll` ArrayList.SimpleEnumerator.Reset checks _version. Add, Clear and set_Item change it. Sort(IComparer) and Sort(Int32,Int32,IComparer) can reorder without incrementing it. The position links check boxed identity for every retained occurrence of the requested type. A pure permutation preserves multiplicity, so matching all those positions is sufficient. The first mismatch rebuilds. This assumes ordinary list operations and immutable boxed part records. A mod writing directly into private backing storage, changing a boxed BodyType in place or mutating during the predicate is outside that contract. Disable bodyTypeIndex in those environments.

## Configuration and cache

Under Game/Bin, the new native build prefers `CoreBridge/base.json`, otherwise `corebridge_patches.json`. TS3_COREBRIDGE_MANIFEST takes priority. The CLI uses the path passed to --manifest. Only a file named base.json triggers module resolution. Explicit legacy files remain isolated, including their raw-byte cache keys. No descriptor by itself enables patching.

```json
{
  "schemaVersion": 1,
  "enabled": true,
  "enabledModules": ["simfluidity", "casindex"],
  "telemetry": { "enabled": true },
  "cache": { "enabled": true }
}
```

`CoreBridge/modules/casindex.json`

```json
{
  "schemaVersion": 1,
  "id": "casindex",
  "revision": 1,
  "options": { "bodyTypeIndex": false, "timing": false }
}
```

* The other descriptor is `modules/simfluidity.json` with id simfluidity and revision 1. Its options accept the existing 17 switches and lowLodSleepTicks. Development explicitly sets all to false or zero. Use an empty options object to inherit an installed preset. Omitted modules do not apply optimizations. Without a sibling legacy file in Game/Bin the embedded development manifest supplies the original probe definitions and defaults.
* Legacy enabled=false or base enabled=false vetoes patching. Base telemetry=false removes patcher probes, including CAS. Cache=false bypasses managed image caching in modular mode. Neither setting shuts down the companion or unrelated native telemetry. Keep both profiling runs on the same policy.
* Use UTF-8 without BOM. Base and selected descriptors require schema 1. The two compiled module IDs have independent owners and no dependencies. Unknown or duplicate IDs, duplicate keys, unsupported revisions, unknown switches, bad types and missing selected files fail resolution. The loader stays on original images if resolution fails. No plugin discovery or executable paths in descriptors.
* The native bridge resolves once on first non-BCL load to a process-specific snapshot. It passes its SHA-256 to the patcher, bypasses the legacy native DLL cache and delegates to the managed modules-v1 cache. The effective plan includes emitter MVID, ordered module IDs/revisions, options, targets and probes. The key combines original image and plan hashes. Restart to change configuration. Clear the staging cache after replacing host/reference files independently of the input image. Host/reference fingerprinting and general third-party dependency resolution from the roadmap are future work.
* Guards check the pristine scan, fields, branches, signatures, sort and UI call sites. A mismatch retries the affected image from its original bytes without the CAS group, retaining eligible SimFluidity edits. Strict mode rejects a reverted plan. The managed cache skips partial results. Gameplay and UI have no mutual runtime dependency. Check both images before interpreting measurements.

## Probes and compatibility

IDs 1–24 remain unchanged. Timing uses the existing MethodTiming QPC prologue and finally block, numeric locals and fixed ProfileSample payload. No per-call managed allocation is added by the probes. Index construction, invalidation and original gameplay allocations are separate.

| ID | Method | Scope |
|---|---|---|
| 25 | CASLogic.GetVisibleCASParts(BodyTypes, UInt32) | Lookup including index build or validation and predicate |
| 26 | CASClothingCategory.SetTypeCategory(Category, Boolean) | Synchronous switch including nested calls |
| 27 | CASClothingCategory.LoadParts() | List assembly and Store queries |
| 28 | CASClothingCategory.PopulateGrid() | Synchronous grid setup |

Times overlap. Do not add them or equate them to time until the last thumbnail appears. An older Companion64 can receive numeric IDs. The updated registry supplies names and the dashboard requests 28 entries.

Inspected the S3SA in NRaas_MasterController_V135.zip. CASBase.InitAvailableParts stores a new mCasParts at IL_0135. Reference replacement is covered. MasterControllerSpace.Proxies.CASModelProxy.GetVisibleCASParts calls SubGetVisibleCASParts, and CASHairEx has its own filter. Those routes may bypass probe 25 or EA clothing methods entirely. No separate Integration or Smooth Patch CAS binary was available for validation. Test each separately. ErrorTrap P169 offline ScriptCore checks do not establish CAS compatibility. Disable the index for discrepancies, substitutions or incompatible catalog writers.

## Reproduction

From the repository root, build CoreBridge.Patcher and Companion64 in Release. Run `powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1`. The offline suite covers legacy, inheritance, overrides, duplicate options, independent index/timing combinations, cache separation, CLR 2, mutation fallback and ordered identity checks. The equivalence test links the same bucket source the emitter uses. It does not run the game.

For this workspace the installed v1.2 native bridge already supports explicit manifest, patcher, reference and cache overrides. The staging script resolves two flat plans for it. This tests the CAS transforms independently of automatic native discovery. No installation or ZIP is required.

```powershell
powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1
dotnet src/Companion64/bin/Release/net8.0/Companion64.dll
# In another PowerShell window, run one case per fresh game process.
powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1 -Launch A
# Exit the game, export the run and restart the companion before B.
powershell -ExecutionPolicy Bypass -File tools/stage_cas_index.ps1 -Launch B
```

1. Verify the isolated benchmark profile, loader and installed preset first. Staging reads the installed revision 7 configuration and writes only under build/cas-dev/benchmark. Launch uses tools/launch_isolated.ps1 and _test_profile/benchmark. Keep the actual mod set and CC identical. No NRaas packages are added automatically.
2. A enables CAS timing only. B enables the same timing plus indexing. Use the same Sim, outfit, save, camera and catalog. Record first entry separately. Repeat tops, bottoms, outfits, shoes and accessories in the same order. Repeat in reverse A/B order across fresh processes.
3. Inspect http://127.0.0.1:5064/api/telemetry?topN=28 and export each run before closing. Check nonzero calls for the exercised methods, counts, total/average/max time and retained address space. Inspect cache-A or cache-B logs for fallback. Discard runs missing expected probes.
4. Compare ordered parts, presets, duplicates, custom content, filter on/off, age, gender, species, switching Sims, Stylist, leaving and re-entering CAS, reload and save/reload. Repeat with MasterController CAS and Smooth Patch separately. Stop on any mismatch, script error, growing retained state or unstable cold cost. Keep the feature off until measured.
