using CoreBridge.Patcher.Patches;
using Mono.Cecil;

namespace CoreBridge.Patcher;

internal static class SimFluidityPatches
{
    internal static List<string> Apply(ModuleDefinition module, PatchManifest options, Clr2AssemblyResolver resolver)
    {
        var applied = new List<string>();
        if (module.Assembly.Name.Name == "ScriptCore")
        {
            ApplyIf(options.RoutePlanStormBreaker, "routePlanStormBreaker (planner)", RoutePlanner.PatchPlanner);
            return applied;
        }
        if (module.Assembly.Name.Name != "Sims3GameplaySystems")
            return applied;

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
        ApplyIf(options.AlarmCatchUp, "alarmCatchUp", AlarmPatches.PatchAlarmCatchUp);
        ApplyIf(options.BoundedEnvironmentScores, "boundedEnvironmentScores", EnvironmentScorePatches.PatchBoundedScores);
        ApplyIf(options.AlarmFrameBudget, "alarmFrameBudget",
            m => AlarmPatches.PatchAlarmBudget(m, NativeStubEmitter.EnsureNativeStub(m, resolver)));
        ApplyIf(options.RouteCallbackFollowerReuse, "routeCallbackFollowerReuse", RoutingPatches.PatchRouteCallbacks);
        ApplyIf(options.EmptyDelayedBuffsSkip, "emptyDelayedBuffsSkip", GcChurnPatches.PatchDelayedBuffs);
        ApplyIf(options.EmptyOpportunitiesSkip, "emptyOpportunitiesSkip", GcChurnPatches.PatchOpportunities);
        ApplyIf(options.RoutePlanStormBreaker, "routePlanStormBreaker (gameplay)", PlanHistoryPatches.PatchPlanHistory);
        ApplyIf(options.NonResidentialLotScanSkip, "nonResidentialLotScanSkip", LotScanPatches.PatchNonResidentialScan);
        ApplyIf(options.ReactionRoomShortCircuit, "reactionRoomShortCircuit", ReactionPatches.PatchRoomShortCircuit);
        return applied;
    }
}
