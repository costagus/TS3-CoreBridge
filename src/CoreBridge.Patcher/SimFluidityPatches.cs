using System.Security.Cryptography;
using CoreBridge.Patcher.Patches;
using Mono.Cecil;

namespace CoreBridge.Patcher;

internal static class SimFluidityPatches
{
    // The audit covers the callees (including virtual factories), not just the
    // patched methods. A different gameplay image needs its own review.
    private const string Gameplay167 = "1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5";
    private const string ScriptCore167 = "D819DF03E3E6D28C5C79334F7A69D92CEF80FE6A98411D1F98F21B6169677F68";

    public static List<string> Apply(ModuleDefinition module, string assemblyName, byte[] input,
        PatchManifest options, List<string> warnings, Clr2AssemblyResolver resolver)
    {
        var applied = new List<string>();
        if (options.RoutePlanStormBreaker && PatchManifest.AssemblyNameMatches("ScriptCore.dll", assemblyName))
        {
            if (Convert.ToHexString(SHA256.HashData(input)) != ScriptCore167)
                warnings.Add("[SimFluidity] Unreviewed ScriptCore image; leaving native plan calls unchanged.");
            else
            {
                RoutePlanner.PatchPlanner(module);
                applied.Add("routePlanStormBreaker (planner)");
            }
            return applied;
        }
        if (!PatchManifest.AssemblyNameMatches("Sims3GameplaySystems.dll", assemblyName))
            return applied;

        string hash = Convert.ToHexString(SHA256.HashData(input));
        if (hash != Gameplay167)
        {
            warnings.Add($"[SimFluidity] Unreviewed gameplay image {hash}; skipping Tier 1 optimizations.");
            return applied;
        }

        void ApplyIf(bool enabled, string name, Action<ModuleDefinition> patch)
        {
            if (!enabled) return;
            patch(module);
            applied.Add(name);
        }

        if (options.LowLodSleepTicks != 0 || options.LowLodSleepJitter)
        {
            uint ticks = options.LowLodSleepTicks == 0 ? 15u : options.LowLodSleepTicks;
            LowLodPatches.PatchLowLod(module, ticks, options.LowLodSleepJitter);
            applied.Add($"lowLodSleepTicks={ticks}" + (options.LowLodSleepJitter ? " + lowLodSleepJitter" : ""));
        }

        ApplyIf(options.MotiveLerp, "motiveLerp", GcChurnPatches.PatchMotiveLerp);
        ApplyIf(options.RainHail, "rainHail", GcChurnPatches.PatchRainHail);
        ApplyIf(options.OffCameraRouteFailSkip, "offCameraRouteFailSkip", RoutingPatches.PatchRouteFailure);
        ApplyIf(options.RouteStormBackoff, "routeStormBackoff", RoutingPatches.PatchRouteStorm);
        ApplyIf(options.HouseboatHelmLeavePortFix, "houseboatHelmLeavePortFix", HouseboatPatches.PatchLeavePort);
        ApplyIf(options.BoatTurnJigSkip, "boatTurnJigSkip", HouseboatPatches.PatchBoatTurnJig);
        ApplyIf(options.LotReactionsIdleSkip, "lotReactionsIdleSkip", LotPatches.PatchLotReactions);
        ApplyIf(options.AlarmFrameBudget, "alarmFrameBudget",
            m => AlarmPatches.PatchAlarmBudget(m, NativeStubEmitter.EnsureNativeStub(m, resolver)));
        ApplyIf(options.RouteCallbackFollowerReuse, "routeCallbackFollowerReuse", RoutingPatches.PatchRouteCallbacks);
        ApplyIf(options.EmptyDelayedBuffsSkip, "emptyDelayedBuffsSkip", GcChurnPatches.PatchDelayedBuffs);
        ApplyIf(options.EmptyOpportunitiesSkip, "emptyOpportunitiesSkip", GcChurnPatches.PatchOpportunities);
        ApplyIf(options.RoutePlanStormBreaker, "routePlanStormBreaker (gameplay)", PlanHistoryPatches.PatchPlanHistory);
        return applied;
    }
}
