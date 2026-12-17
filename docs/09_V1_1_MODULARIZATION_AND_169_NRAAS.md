# SimFluidity v1.1 compatibility notes

## Scope

The local game is Steam 1.67.2.024037. The 1.69 input was the ScriptCore replacement from NRaas ErrorTrap P169 V100. We paired it with the local 1.67 GameplaySystems and reference assemblies for offline verification. A full EA App installation and live play on 1.69 remain untested.

## Live check on 1.67

The [Isla Paradiso comparison](../release/branding/benchmark_v1_1_nraas.svg) uses `baseline_isla_A` at Speed 3 for three minutes per run. With ErrorTrap v100, Overwatch v123 and MasterController v135, v1.1 averaged 50.36 ms per interval. The global 1% low was 791.9 ms. ErrorTrap logged zero script exceptions and the save reloaded successfully. The v1.0 run used no NRaas mods, so the difference between the two runs cannot isolate the cost of the refactor.

## Patcher

`SimFluidityPatches.Apply` selects the assembly and enabled options. The emitters live in `src/CoreBridge.Patcher/Patches/`.

| Module | Responsibility |
| --- | --- |
| PatchHelpers, NpcEligibility | Resolve CLR 2 members, create transient fields and guard NPC-only paths |
| LowLodPatches, AlarmPatches | Sim sleep and timer dispatch |
| RoutingPatches, HouseboatPatches, LotPatches | Route failures, callback lookups, maritime interactions and lot reactions |
| RoutePlanner, PlanHistoryPatches | ScriptCore plan wrappers and GameplaySystems per-Sim history |
| GcChurnPatches, GameplayGuards | Check and simplify motive, precipitation, buff and opportunity paths |
| PatchValidation | Reopen emitted IL and verify call counts, branch targets and the GoHome failure path |

The module split alone produced byte-identical outputs for all six inputs and presets in the matrix below. After the compatibility changes, vanilla IL still matched. Three bytes in the all-on GameplaySystems binary differed in alignment padding between method bodies. The intended IL change is confined to the all-on ErrorTrap ScriptCore.

The old assembly hash check skipped the planner on ErrorTrap even when all eight ScriptCore probes succeeded. The four plan methods and `IsDestObjectInvalid` matched vanilla IL. The patcher now checks assembly identity, method signatures, the invalid-destination exit, callback branches, native entry points in `Sims3Common.dll` and the result field. For example, `ReplanFromPoint` must call `Route_ReplanFromPosition`. Gameplay guards also check the motive dispatch keys and the interaction factories that the weather fast path bypasses.

If a structural check fails, the patcher reopens the original input for profiling only. Strict mode bypasses cache reads and rejects skipped probes or a rollback before writing output. SHA-256 still identifies cache entries. Use **manifest revision 6** when upgrading an existing preset so an old profiler-only result cannot mask the fix. Development defaults remain off. The v1.0 packager still emits revision 5.

## NRaas review

We used `tools/ts3_dbpf.py list` and `extract-s3sa` on read-only inputs. The extracted assemblies stayed under the system temporary directory. The three source package hashes were unchanged.

* **ErrorTrap P169 V100** contains `NRaasErrorTrap.dll` and `ScriptCore.dll`. The latter is S3SA instance `0x78CF6CF5304D0C4F`, 430,080 bytes, SHA-256 `03389AA74092C0C12D04930DCE8698BBDF59418DFFC4BBACACA4D4F44E18463D`. The verifier compared the bodies of `ScriptCore.ExceptionTrap` and all 46 references to it in both presets.
* **Overwatch V123** and **MasterController V135** each ship their own script assembly. Neither replaces ScriptCore or GameplaySystems. Review of their member references found no direct replacement of the 14 optimization targets.

| Interaction | What to watch during play |
| --- | --- |
| Route planning | Overwatch `StuckCheck.OnPreLoad` subscribes to `Route.PostPlanCallback`. Real attempts retain pre-plan, native call and post-plan order. Blocked attempts return EA's abort result before callbacks. Fewer observed failures can delay the stuck counter. Overwatch's `SimEx.IsPointInLotSafelyRoutable` also reads a result after `PlanFromPoint`. |
| Alarms | Overwatch `YieldAllAlarms.OnYieldAll` marks non-repeating global timers as yielding. The budget check runs before removal, preserves dispatch and permits at most three consecutive deferrals per manager. Cleanup and MasterController alarms can run later. |
| Houseboats | No competing helm rewrite was found. A failed `LeavePort` ends the interaction before gangway changes. Check resets during failed departures. |
| Low LOD | No competing `SimUpdate.Simulate` rewrite was found. The sleep guard excludes active, selectable and routing Sims and rejects stale SimDescription links. Check transitions after a MasterController reset and household switch. |

## Windows hosts

The proxy continues to forward system version exports. It loads the ASI only for `TS3W.exe` and `TS3.exe`. The ASI checks the host independently for third-party loaders. The scanner uses the current process image and requires unique matches for the Mono hooks. All three signatures matched once in the local 1.67 `TS3W.exe`. The small Steam `TS3.exe` bootstrapper cannot validate EA App signatures.

The installer already accepts either executable through `Get-GameBin` in `tools/release_v1/scripts/common.ps1`. Tests cover game root, Bin and executable paths. The isolated launcher uses `skuversion.txt` to select `TS3.exe` for 1.69 and prefers `TS3W.exe` on Steam. Both layouts were simulated in temporary folders.

## Reproduction

Place the optional package at `mods-de-outros/NRaas_ErrorTrap_P169_V100/NRaas_ErrorTrap.package`. Git ignores this directory. Without the fixture the test reports a skip and still exercises synthetic incompatible assemblies. Build the native, managed and companion prerequisites in [the build guide](03_PHASE1_COREBRIDGE_GUIDE.md).

```powershell
dotnet build src/CoreBridge.Patcher/CoreBridge.Patcher.csproj -c Release
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/run_all_tests.ps1
```

| Strict input | All off | All on (15 ticks and 13 switches) |
| --- | --- | --- |
| Steam ScriptCore | 8/8 probes, no gate | 8/8 probes, four wrappers |
| ErrorTrap P169 ScriptCore | 8/8 probes, no gate | 8/8 probes, four wrappers |
| Steam GameplaySystems | 16/16 probes | 16/16 probes, all gameplay checks passed |

PatcherVerifier passed all four 24-probe pairings. Negative cases cover a missing plan method, a changed native binding, cached fallback, an unrelated assembly and a corrupt PE. Release build had zero warnings and errors. Offline patching, Companion64 end-to-end and native smoke tests passed (3/3).

Before claiming live 1.69 support, scan the actual EA App executable and repeat the matrix with its own assemblies. Then run a disposable profile with ErrorTrap, Overwatch and MasterController. Check host logs, repeated failed routes, overnight cleanup, houseboat departures, resets, household changes and save/reload. Compare script errors and timing against the same profile with all switches off.
