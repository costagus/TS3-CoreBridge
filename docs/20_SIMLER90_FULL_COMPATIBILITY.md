# Simler90 Gameplay Core Mod UPDATE242 Retail and CoreBridge

**Offline result, December 22, 2026.** Keep the three UPDATE242 assemblies byte-for-byte intact. Do not use the standalone SimFluidity v1.2.0 ZIP with this core mod. The modular build can still instrument the separate UI and ScriptCore images. No live compatibility claim follows from that separation.

## Inventory and scope

Read-only input under mods-de-outros, "simler90GameplayCoreMod-UPDATE242-Retail.package", 12,807,326 bytes. SHA-256 **B17C42768D04A791EF43A96364CA4E28C9B59922C2AFAE508380129EA00576F0**. All S3SA entries have type 073FAA07 and group 00000000. All three assemblies are version 1.0.0.0, neutral, unsigned.

| Assembly | Instance | Bytes | SHA-256 |
|---|---|---:|---|
| Sims3GameplaySystems.dll | 03D6C8D903CE868C | 13,819,904 | 77E0CDAB38DD74A81FF5BCFB48BB59E2C93B8A22670D0D5644CCEC082AD32882 |
| Sims3GameplayObjects.dll | B9C90FDC6793BC0A | 7,626,752 | E65F65C8773F936B3307410633706C3D28ADEC74DA2EAFFF1EB2A27AED60B4E1 |
| simler90Extras.dll | 60D1716270665BAD | 196,608 | EA2788B0E4FAD1376F2292247B9CAB1A77661A01816D39E0529721A3526D50BE |

The first digest matches the **77E0CDAB** prefix in the December 18 incident report. A prefix cannot authenticate a historical file. Objects differs from the reference despite identical file size. Extras has no vanilla counterpart. No ScriptCore, UI or SimIFace replacement was present. Objects and Extras have no direct write targets in the 58-probe plan.

| Reference in extracted/dlls | Bytes | SHA-256 |
|---|---:|---|
| Sims3GameplaySystems.dll | 13,873,152 | 1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5 |
| Sims3GameplayObjects.dll | 7,626,752 | AC78FB17E0F63092948622D4E7F17423F1DF69D6215F605A0E7732E24EDAE2E2 |

### Comparison method

Run locally from the repository root. Keep the extracted material and generated indexes private.

~~~powershell
$a = 'build/simler90-audit'
python tools/ts3_dbpf.py extract-s3sa mods-de-outros/simler90GameplayCoreMod-UPDATE242-Retail.package "$a/dlls"
dotnet run --project tests/PatcherVerifier -c Release -- audit-simler --input "$a/dlls" --ref-dir extracted/dlls --out "$a/graph"
~~~

[SimlerAudit.cs](../tests/PatcherVerifier/SimlerAudit.cs) emits symbol fingerprints and operand edges per image. Compare the TSV records by full signature. Cecil expands IL macros and maps branch, switch and exception boundaries to instruction positions. The digest includes method attributes, overrides, parameter metadata, local types, initialization, opcodes, scoped member names and literals. Type records include bases, interfaces, layout and ordered fields. Field records include type, attributes, offset and constant. Counts below are structural differences, not counts of gameplay fixes.

| Image | Types / fields / methods in package | Changed common keys T/F/M | Removed keys T/F/M | Added keys T/F/M |
|---|---|---|---|---|
| Systems | 11,087 / 52,197 / 75,877 | 21 / 1 / 656 | 25 / 632 / 37 | 25 / 632 / 37 |
| Objects | 9,842 / 24,091 / 55,581 | 6 / 0 / 248 | 20 / 428 / 34 | 20 / 428 / 35 |
| Extras | 10 / 50 / 247 | no reference | — | all |

The review followed outgoing and incoming references across the union of the two builds, including Extras. A path can include a delegate reference or a removed edge. It shows coupling, not execution frequency. A second pass looked for paths reaching methods referencing Extras. Compiler-generated names, closure numbering, reordered static fields and private data IDs can produce differences without semantic changes. For example:

- The literal field SimClock.kSimulatorTicksPerSimYear decodes in Cecil as 19,656,000 versus approximately 3.1577958e-38. No direct load of that field was found in the modified Systems edge list. Inlining and metadata rewriting preclude attributing any alarm timing to it.
- Terrain.sTerrain moved in the field list. CASLogic has reordered static fields, a changed constructor referencing mCasParts and changed PropagatePhysicalProperties referencing mBuilder. Neither observation proves a broken offset in managed IL.
- Localization.FillInTokens refers to a different generated dictionary owner and token. Treat this as a structural difference only. Shared reads of DateAndTime.Ticks likewise do not establish a different clock algorithm.
- This graph cannot exhaust interface dispatch, virtual overrides, event registration, reflection, generic substitution, native calls, resources, static initialization or save semantics. No independent gameplay method can be released on this evidence alone. A Cecil write of one method reserializes the containing assembly.

## Option matrix

IDENTICAL means equality within the compared signatures, bodies, local and exception layouts and resolved dependency slice. CONFLICT_MODIFIED denotes direct target changes. INDIRECT_RISK denotes dependency, caller, type or shared-state uncertainty. SAFE_BY_DESIGN describes a separate write surface only. The table distinguishes potential eligibility from the configuration for the first live test.

G = Sims3GameplaySystems, S = ScriptCore, U = UI. SRC = SimRoutingComponent, RB = ReactionBroadcaster, CC = CASClothingCategory, Row = CASClothingRow, LS = LoadingScreenController. The [gameplay guard](../src/CoreBridge.Patcher/GameplayGuard.cs) blocks **every G write**, including identical local bodies. All S/U patches remain subject to their own IL guards.

| # | SimFluidity option | Classification | Methods and disposition |
|---:|---|---|---|
| 1 | lowLodSleepTicks | INDIRECT_RISK | G SimUpdate.Simulate references changed Sim.ConsiderStartingClothingReactionBroadcaster. Skip |
| 2 | lowLodSleepJitter | INDIRECT_RISK | Same Simulate sleep path. Skip |
| 3 | motiveLerp | INDIRECT_RISK | G Motives.UpdateMotiveLerp(float) and its explicit callee slice match. Motive.UpdateMotiveLerp depends on a type with changed .cctor private data references. SimUpdate also runs changed helpers. Skip |
| 4 | rainHail | INDIRECT_RISK | G Autonomy.CalculateScoreForObjectInteraction overload ending in ScoreDebugInfo&. Transitive references reach changed relationship scoring, including CalculateLTRState. Skip |
| 5 | offCameraRouteFailSkip | INDIRECT_RISK | G SRC.DoRouteFailureBehavior → DoSingleRoute → changed RoutingComponent.DoRoute. Skip |
| 6 | houseboatHelmLeavePortFix | CONFLICT_MODIFIED | G Helm/MoveToPort.Run already checks LeavePort failure and adds a gangway houseboat check. Skip |
| 7 | boatTurnJigSkip | INDIRECT_RISK | G Terrain.ShouldSkipTurnJigChecks(Sim,bool) body matches, declaring field order differs. Skip |
| 8 | lotReactionsIdleSkip | INDIRECT_RISK | G Lot.Simulate, UpdateReactions, RB.PulseSims. Changed EatHeldFood.Run reaches CreateOneShotPulse through TriggerReactionBroadcaster. Skip |
| 9 | routeStormBackoff | INDIRECT_RISK | G SRC.DoRoute and DoRouteFailureBehavior share the changed base route path. Skip |
| 10 | alarmFrameBudget | INDIRECT_RISK | G AlarmManager.Simulate matches. Extras StoryProgressionStuff.FinalizeSimDeathRelationshipsRomanceFix calls RemoveAlarm on the same manager. Callback and queue behavior unverified. Skip |
| 11 | routePlanStormBreaker | INDIRECT_RISK | G SRC.SimStartup, SimShutdown and GoHome.Run skipped. Callback references reach changed station handling. S Route.Plan, PlanFromPoint, Replan and ReplanFromPoint can accept wrappers but the missing predicate pair passes through. Leave off |
| 12 | routeCallbackFollowerReuse | INDIRECT_RISK | G SRC.AboutToPlanRouteCallback reaches Household.IsGreetedOnLot. PostPlanRouteCallback calls changed CheckAndUpdateRouteForStations. Skip |
| 13 | emptyDelayedBuffsSkip | INDIRECT_RISK | G BuffManager.UpdateBuffs. Transitive path to changed high-LOD autonomy predicate. Skip |
| 14 | emptyOpportunitiesSkip | INDIRECT_RISK | G OpportunityHistory.UpdateRejectedOpportunities matches locally. OpportunityManager.UpdateOpportunities → AddOpportunityNow → IsAvailable → changed Opportunity.CheckAllRequirements. Skip both |
| 15 | nonResidentialLotScanSkip | INDIRECT_RISK | G SimUpdate.CalculateSimEnvironmentScore → Sim.CheckForBeautifulVista → Autonomy.get_IsRunningHighLODSimulation → changed high-LOD predicate. Skip |
| 16 | boundedEnvironmentScores | INDIRECT_RISK | Same G score method. Skip |
| 17 | alarmCatchUp | INDIRECT_RISK | Same G alarm queue and callback boundary. Skip |
| 18 | reactionRoomShortCircuit | INDIRECT_RISK | G RB.GetInRadiusSims called from PulseSims, changed incoming path as in #8. Skip |

| # | CAS Index option | Classification | Methods and disposition |
|---:|---|---|---|
| 1 | bodyTypeIndex | INDIRECT_RISK | G CASLogic.GetVisibleCASParts(BodyTypes,uint), LoadDB, CleanBuilder and set_CASMode match locally. Constructor, mCasParts and mBuilder context changed. Skip |
| 2 | ageGenderIndex | INDIRECT_RISK | Same G targets plus get_Age, get_Gender and OutfitUtils.PartMatchesSim (3 and 4 parameters). PropagatePhysicalProperties changed on the caller side. Skip |
| 3 | inactiveCategorySkip | SAFE_BY_DESIGN | U CC.HideUnusedIcons, IsValidClothingCategory and GetBodyTypeFromCategory. Eligible |
| 4 | hairIconEarlyExit | SAFE_BY_DESIGN | U CASHair.HideUnusedIcons and PartIsHat. Eligible |
| 5 | presetIndexReuse | SAFE_BY_DESIGN | U Row.AddPresetGridItem and private copy of UIUtils.GetCustomContentType. Eligible |
| 6 | presetFilterReuse | SAFE_BY_DESIGN | U same preset caller, CatalogProductFilter.ObjectMatchesFilter overloads, ShouldEnableFiltersFor, Cell filter methods and UIUtils.GetCASCustomContentType. Eligible |
| 7 | clothingRowReuse | SAFE_BY_DESIGN | U CC.PopulateGrid, AddGridItem, Unload and ItemGrid.BeginPopulating copy. Row and grid lifetime guards still apply. Experimental |

See [ClothingRowReuse.cs](../src/CoreBridge.Patcher/Patches/ClothingRowReuse.cs) for the complete UI contracts, including Row.Init, Dispose, SetWindowData, PopulateGrid, CreateGridItems, AddClothingItemAndPresets, setters, ItemGrid.Clear, AbortPopulating, OnPopulateTick, AddItem, LegalToPlaceItem and selection. Unchanged UI code can still receive different game objects.

| # | FastLoad option | Classification | Methods and disposition |
|---:|---|---|---|
| 1 | forceStaticLoading | SAFE_BY_DESIGN | U LS.CreateInteractiveLoadingScreenIfEnabled. Eligible, removes the interactive game and reward opportunity |
| 2 | skipUnusedInteractiveData | INDIRECT_RISK | G InteractiveLoadingScreenModel.ParseInteractiveLoadingData → LocalizeString → FillInTokens metadata drift. G parse remains stock. U LS.CreateInteractiveLoadingScreenIfEnabled and SetNextLoadingScreen can receive the loader without a matching deferral. Leave off |
| 3 | shortenLoadDismissal | SAFE_BY_DESIGN | U LS.OnTick with Unload and Dispose guards. Eligible |
| 4 | shortenCasExitMinimum | SAFE_BY_DESIGN | U CASExitLoadScreen.ctor(bool) with WaitCloseTask, OnFadeTick and Dispose checks. Eligible |
| 5 | skipIntroMovies | SAFE_BY_DESIGN | Native TS3W initial queue only. Existing [binary and override checks](18_FASTLOAD_WAVE2_NOINTRO.md) still apply. Excluded from these runs. No 1.69 support |

## Probe matrix

The mixed plan contains 58 IDs. Eighteen G probes are excluded. The eight S and 32 U probes are eligible for isolated testing. Sites 31–54 are the CAS call sites or wrappers in [CasGridTiming.cs](../src/CoreBridge.Patcher/Patches/CasGridTiming.cs), not global instrumentation of the named callees. The arrows show the containing method and the timed call, or the two ends of a span.

| ID | Image | Method or site | Classification | Disposition / evidence |
|---:|---|---|---|---|
| 1 | G | AlarmManager.Simulate() | INDIRECT_RISK | Skip. Shared alarm manager and dynamic callbacks, see options 10 and 17 |
| 2 | G | LotManager.CleanUpLotsAndInventories() | CONFLICT_MODIFIED | Skip. Added WorldMaintenance calls for electronics, inactive youngsters, aging and missing Sims |
| 3 | G | EventTracker.ProcessEvent(Event) | INDIRECT_RISK | Skip. Changed caller path through Pregnancy.CreateNewborns |
| 4 | G | Motives.UpdateMotiveLerp(Single) | INDIRECT_RISK | Skip. Motive initializer context as above |
| 5 | G | Lot.UpdateReactions(Single,Boolean) | INDIRECT_RISK | Skip. Incoming reaction chain and changed indirect helpers |
| 6 | G | ReactionBroadcaster.PulseSims(Single,Boolean) | INDIRECT_RISK | Skip. Changed EatHeldFood.Run caller chain |
| 7 | G | Autonomy.Update() | INDIRECT_RISK | Skip. UpdateMotives → Motive.Update → high-LOD predicate |
| 8 | G | SimUpdate.Simulate() | INDIRECT_RISK | Skip. Changed clothing reaction helper |
| 9 | G | SimUpdate.CalculateSimEnvironmentScore() | INDIRECT_RISK | Skip. BeautifulVista / high-LOD path |
| 10 | G | Autonomy.ScoreInteractionsForLocalAutonomy(CommodityKind) | INDIRECT_RISK | Skip. Changed caller path from BabysitterSituationBase/Babysitting.CheckForChild |
| 11 | G | ActionData.Test(Sim,Sim,Boolean,ActiveTopic,GreyedOutTooltipCallback&,ActionData/ChecksToSkip,Boolean) | INDIRECT_RISK | Skip. Relationship helpers and incoming Sim.GetAllInteractionsForActor path |
| 12 | S | Queries.GetObjects(Type) | SAFE_BY_DESIGN | Eligible |
| 13 | S | Queries.GetObjects(Type,UInt64,Int32) | SAFE_BY_DESIGN | Eligible |
| 14 | S | Queries.GetObjects(Type,Vector3,Single) | SAFE_BY_DESIGN | Eligible |
| 15 | S | Queries.GetGlobalObjects(Type) | SAFE_BY_DESIGN | Eligible |
| 16 | S | Route.Plan() | SAFE_BY_DESIGN | Eligible |
| 17 | S | Route.PlanFromPoint(Vector3) | SAFE_BY_DESIGN | Eligible |
| 18 | S | Route.Replan() | SAFE_BY_DESIGN | Eligible |
| 19 | S | Route.ReplanFromPoint(Vector3) | SAFE_BY_DESIGN | Eligible |
| 20 | G | SimRoutingComponent.CheckAndUpdateForHouseboats(Route) | INDIRECT_RISK | Skip. EnterHouseboatThroughGangway now consults Extras.Other.HouseboatRoutingShouldPreventSwimming at IL_0026 |
| 21 | G | SimRoutingComponent.CheckAndUpdateRouteForStations(Route) | CONFLICT_MODIFIED | Skip. Vehicle selection and release logic replaced by Extras.Other.GetOwnedAndUsableVehicleForStations at IL_004A |
| 22 | G | SimRoutingComponent.DoRouteFailureBehavior(Route) | INDIRECT_RISK | Skip. DoSingleRoute → base DoRoute |
| 23 | G | GoHome.Run() | INDIRECT_RISK | Skip. VisitSituation.OnSimLeavingLot → Sim.get_IsOnAGreetedLot → Household.IsGreetedOnLot |
| 24 | G | ElevatorInterior/ElevatorPortalComponent.OnPortalStart(Sim) | INDIRECT_RISK | Skip. Transitive path to high-LOD helper, no direct edit |
| 25 | G | CASLogic.GetVisibleCASParts(BodyTypes,UInt32) | INDIRECT_RISK | Skip. CASLogic fields and constructor |
| 26 | U | CASClothingCategory.SetTypeCategory(CASClothingCategory/Category,Boolean) | SAFE_BY_DESIGN | Eligible |
| 27 | U | CASClothingCategory.LoadParts() | SAFE_BY_DESIGN | Eligible |
| 28 | U | CASClothingCategory.PopulateGrid() | SAFE_BY_DESIGN | Eligible |
| 29 | U | CASClothingCategory.HideUnusedIcons() | SAFE_BY_DESIGN | Eligible |
| 30 | U | CASHair.HideUnusedIcons() | SAFE_BY_DESIGN | Eligible |
| 31 | U | CC.PopulateGrid → Clear | SAFE_BY_DESIGN | Eligible |
| 32 | U | CC.PopulateGrid → BeginPopulating | SAFE_BY_DESIGN | Eligible |
| 33 | U | CC.AddGridItem | SAFE_BY_DESIGN | Eligible |
| 34 | U | CC.AddGridItem → LoadLayout | SAFE_BY_DESIGN | Eligible |
| 35 | U | CC.AddGridItem → CreateGridItems | SAFE_BY_DESIGN | Eligible |
| 36 | U | CC.AddGridItem → AddItem | SAFE_BY_DESIGN | Eligible |
| 37 | U | Row.AddClothingItemAndPresets → LoadXMLString | SAFE_BY_DESIGN | Eligible |
| 38 | U | Row.AddClothingItemAndPresets → PartDataGetPreset | SAFE_BY_DESIGN | Eligible |
| 39 | U | Row.AddClothingItemAndPresets → AddPresetGridItem | SAFE_BY_DESIGN | Eligible |
| 40 | U | Row.AddPresetGridItem → GetCASThumbnailImage | SAFE_BY_DESIGN | Eligible |
| 41 | U | Row.AddPresetGridItem → ObjectMatchesFilter | SAFE_BY_DESIGN | Eligible |
| 42 | U | Row.AddPresetGridItem → GetCustomContentType | SAFE_BY_DESIGN | Eligible |
| 43 | U | Row.AddClothingItemAndPresets → GetDesignPreset | SAFE_BY_DESIGN | Eligible |
| 44 | U | Row.AddClothingItemAndPresets → SetCASPart | SAFE_BY_DESIGN | Eligible |
| 45 | U | Row.AddClothingItemAndPresets → PartDataNumPresets | SAFE_BY_DESIGN | Eligible |
| 46 | U | Row.AddClothingItemAndPresets → PartDataGetPresetId | SAFE_BY_DESIGN | Eligible |
| 47 | U | Row.AddClothingItemAndPresets → GetUIImageFromThumbnailKey | SAFE_BY_DESIGN | Eligible |
| 48 | U | Row.AddClothingItemAndPresets → ActiveWardrobeContains | SAFE_BY_DESIGN | Eligible |
| 49 | U | Row.AddClothingItemAndPresets → GetWornPart | SAFE_BY_DESIGN | Eligible |
| 50 | U | Row.AddClothingItemAndPresets → DesignPresetCompare | SAFE_BY_DESIGN | Eligible |
| 51 | U | CC.AddGridItem → GetWindowByExportID | SAFE_BY_DESIGN | Eligible |
| 52 | U | ItemGrid.BeginPopulating copy → UpdateScrollbar | SAFE_BY_DESIGN | Eligible |
| 53 | U | ItemGrid.BeginPopulating copy → Refresh | SAFE_BY_DESIGN | Eligible |
| 54 | U | ItemGrid.BeginPopulating copy → Invoke | SAFE_BY_DESIGN | Eligible |
| 55 | G | InteractiveLoadingScreenModel.ParseInteractiveLoadingData() | INDIRECT_RISK | Skip. Generated localization fields and shared XML data. Parser body matches |
| 56 | U | LoadingScreenController.Init() → Dispose | SAFE_BY_DESIGN | Eligible |
| 57 | U | LoadingScreenController.Unload() → Dispose | SAFE_BY_DESIGN | Eligible |
| 58 | U | CASExitLoadScreen.ctor(Boolean) → Dispose | SAFE_BY_DESIGN | Eligible |

### What the guard actually enforces

- [AssemblyPatcher.cs](../src/CoreBridge.Patcher/AssemblyPatcher.cs) checks the metadata identity and exact digest before opening these three images for rewriting. The CLI bypasses its read cache for them. The native bridge routes gameplay and modular plans through managed validation and compares equal output bytes before loading the original buffer. Objects and Extras normally are not requested by the native manifest at all.
- The UPDATE242 decision wins under both skip and verifyMethods, including when the vanilla reference is present. Exact matches log the hash, skipped gameplay flags and affected IDs. Unknown gameplay defaults to skip. The existing marker/prefix denial remains conservative. Explicit verifyMethods on other unmarked builds still requires the pinned vanilla reference and is not recommended for users.
- The CLI reports flags by assembly. Native diagnostics include applied IL options on a fresh patch. A cache hit is not a fresh layout check. A planner wrapper or UI lazy-loader entry in the log says nothing about its missing gameplay counterpart. In [RoutePlanner.cs](../src/CoreBridge.Patcher/Patches/RoutePlanner.cs) a missing AppDomain pair returns the normal pass-through value. In [FastLoadCatalog.cs](../src/CoreBridge.Patcher/Patches/FastLoadCatalog.cs) the UI can only invoke a deferred catalog reader if gameplay published one.
- Keep strict mode strict. A mixed request for all 58 **must fail** when 18 requested probes and gameplay changes cannot be delivered. No output file should be published. Normal mode returns identical bytes. A scoped strict plan requests only S and U work and succeeds for all five inputs. No new thread-static storage, persistence fields or loader hooks were added.
- The Configurator detects names in Mods/Packages and warns about the disabled gameplay path. Only the patcher checks assembly contents. Renaming or merging packages can defeat the UI hint.

## December 18 incident

Replayed the existing release/TS3_CoreBridge_SimFluidity_v1.2/Manual_Install/Game/Bin payload offline, with its own manifest and metadata refs. Patcher DLL SHA-256 A14E0AFA9E022F62848D4E0AE44E07A2311CD1256D77913BD34F82883954E192. This is a reproduction with the local distribution, not proof of which executable or cache entry ran on December 18.

1. Vanilla Helm/MoveToPort.Run calls Houseboat.LeavePort at IL_00B1 and discards its Boolean at IL_00B6. The UPDATE242 call at IL_00BA is followed by brfalse.s IL_00DD at IL_00BF. Success reaches SetPortGangway at IL_00C5. The [patch contract](../src/CoreBridge.Patcher/Patches/HouseboatPatches.cs) requires pop. Applying the old assumption here would conflict with the mod.
2. Release strict rejected that layout. Normal v1.2 logged “Expected ignored LeavePort result before SetPortGangway”, reverted the gameplay optimization group, then wrote 16 profiler sites into a new 13,552,640-byte image. The observed output hash was E0DD779888333C4E70BB6CB5E998B1EAE7CA022D2C7A7CD3262B2FD162EBA4B9. It did **not** apply the Helm fix. It did instrument changed targets 2 and 21. ScriptCore accepted the separate planner and eight probes.
3. PatcherVerifier verify-patched passed the 24-site CLR 2.0, stub, round-trip, branch and handler checks. A separate offline worklist walked all 16 rewritten G bodies from entry and exception roots, comparing stack depths at merges, pops, call arity, returns and maximum depth. All instructions in those bodies were visited, no depth errors found. This checks heights, not stack types or Mono runtime metadata. PEVerify was unavailable. No observed InvalidProgramException or evidence tying a particular probe to the crash.
4. Read-only disassembly of the local TS3W.exe shows 0x00E52019 loading ECX from [EDI+0xBC], then 0x00E5201F reading [ECX+EAX*4]. Neither the table base nor index is known for the incident. At 0x0058D9B0 the code pushes ECX, writes 0xA7 to [ESP+3], executes INT 3 at 0x0058D9B6, pops ECX and returns. That breakpoint alone cannot identify a CRT abort, a managed exception or a specific bad method. No matching December 18 crash context or dump was available in the inspected workspace. The cause remains unresolved.

## Offline validation and isolated launch

Release builds of CoreBridge.Patcher, Companion64 and CoreBridge.Configurator finished with zero warnings and zero errors. The three regression suites passed (IL/cache 475.18 s, Companion E2E 3.73 s, native smoke 7.74 s). ConfiguratorTests passed 34/34. These are test durations, not game timings.

The optional test in [test_patcher_offline.ps1](../tests/test_patcher_offline.ps1) pins the package, extracts to an ignored run directory, exercises both policies, tests strict rejection and compares the three strict no-write outputs by SHA-256. Without the package the test skips only this fixture. Synthetic drift, marker, reference and stale cache tests remain. ErrorTrap P169 is a separate optional ScriptCore input. Its use here does not establish a supported P169 / Retail game combination.

~~~powershell
dotnet build src/CoreBridge.Patcher -c Release
dotnet build src/Companion64 -c Release
dotnet build src/CoreBridge.Configurator -c Release
dotnet run --project tests/ConfiguratorTests -c Release
powershell -ExecutionPolicy Bypass -File tests/run_all_tests.ps1
powershell -ExecutionPolicy Bypass -File tools/stage_simler90_test.ps1
~~~

The last command only generates plans under build/simler90-audit/stage. Both Timing and UI were also tested offline in strict mode with all three original UPDATE242 images, vanilla UI and the extracted P169 ScriptCore. All three protected hashes matched, 8 S and 32 U sites were instrumented. UI applied the five UI-only CAS changes and three UI-only FastLoad changes. Do not use the old standalone proxy/patcher combination for this test.

### Manual live protocol, pending

Use the isolated 1.67 copy only. If needed, prepare a fresh disposable runtime using [the Wave 2 disk-space instructions](18_FASTLOAD_WAVE2_NOINTRO.md). Check that no unrelated ASI or external override is active. Build the native bridge and managed package first. The profile preparation explicitly copies UPDATE242, CoreBridge.Managed.package and Resource.cfg into a new _test_profile/simler90-242 directory. It refuses to overwrite an existing profile.

~~~powershell
# Only if the separate runtime is absent, requires space for a full copy
powershell -ExecutionPolicy Bypass -File tools/stage_fastload.ps1 -PrepareRuntime
powershell -ExecutionPolicy Bypass -File tools/stage_simler90_test.ps1 -PrepareProfile
powershell -ExecutionPolicy Bypass -File tools/stage_simler90_test.ps1 -Launch Control
# Quit the game before each next command
powershell -ExecutionPolicy Bypass -File tools/stage_simler90_test.ps1 -Launch Timing
powershell -ExecutionPolicy Bypass -File tools/stage_simler90_test.ps1 -Launch UI
~~~

Control disables the patch plan with the loader still present. Timing adds only the 40 eligible probes. UI adds the eight UI options. Start with a new disposable save. Confirm profile redirection, actual loaded mod hash and native log before progressing. Check startup, loading, household control, alarms and overnight cleanup, station routes, docking failures, CAS clothing, Store, return to live mode and save/reload. Repeat in reverse order with the same save copy. Inspect cache-Control, cache-Timing and cache-UI logs. Stop on script exceptions, a missing original-image decision or a crash. Preserve logs, plan, dump and exact binary hashes. Add other mods only after establishing the baseline and match ErrorTrap to the actual game distribution.

## Short public note

> Running Simler90 UPDATE242 Retail? Avoid the legacy SimFluidity v1.2.0 ZIP. The current development build preserves the mod’s gameplay assemblies, so SimFluidity gameplay changes and the CAS catalog indexes stay off. Separate UI and ScriptCore paths passed offline checks. In-game coexistence is still untested.
