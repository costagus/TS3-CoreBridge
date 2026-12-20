using System.Collections.Frozen;

namespace Companion64.Telemetry;

public sealed record ProbeDefinition(
    uint ProbeId,
    string Name,
    string Group,
    string Assembly,
    string TypeName,
    string MethodSignature,
    string HookMode);

public static class ProbeRegistry
{
    private static readonly FrozenDictionary<uint, ProbeDefinition> s_probes = new Dictionary<uint, ProbeDefinition>
    {
        [1] = new(1, "AlarmManager.Simulate", "Tick & Alarms", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Utilities.AlarmManager", "System.Void Simulate()", "MethodTiming"),
        [2] = new(2, "LotManager.CleanUpLotsAndInventories", "Tick & Alarms", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Core.LotManager", "System.Void CleanUpLotsAndInventories()", "MethodTiming"),
        [3] = new(3, "EventTracker.ProcessEvent", "Tick & Alarms", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.EventSystem.EventTracker", "System.Void ProcessEvent(Sims3.Gameplay.EventSystem.Event)", "MethodTiming"),
        [4] = new(4, "Motives.UpdateMotiveLerp", "GC Churn 30Hz", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Autonomy.Motives", "System.Void UpdateMotiveLerp(System.Single)", "MethodTiming"),
        [5] = new(5, "Lot.UpdateReactions", "GC Churn 30Hz", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Core.Lot", "System.Void UpdateReactions(System.Single,System.Boolean)", "MethodTiming"),
        [6] = new(6, "ReactionBroadcaster.PulseSims", "GC Churn 30Hz", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Autonomy.ReactionBroadcaster", "System.Void PulseSims(System.Single,System.Boolean)", "MethodTiming"),
        [7] = new(7, "Autonomy.Update", "GC Churn 6Hz", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Autonomy.Autonomy", "System.Void Update()", "MethodTiming"),
        [8] = new(8, "SimUpdate.Simulate (Sleep Loop)", "Autonomy/Sim", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Actors.SimUpdate", "System.Void Simulate()", "LoopIteration"),
        [9] = new(9, "SimUpdate.CalculateSimEnvironmentScore", "Autonomy/Sim", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Actors.SimUpdate", "System.Void CalculateSimEnvironmentScore()", "MethodTiming"),
        [10] = new(10, "Autonomy.ScoreInteractionsForLocalAutonomy", "Autonomy/Local", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Autonomy.Autonomy", "System.Void ScoreInteractionsForLocalAutonomy(Sims3.Gameplay.Autonomy.CommodityKind)", "MethodTiming"),
        [11] = new(11, "ActionData.Test", "Autonomy/Social", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Socializing.ActionData",
            "Sims3.Gameplay.Interactions.InteractionTestResult Test(Sims3.Gameplay.Actors.Sim,Sims3.Gameplay.Actors.Sim,System.Boolean,Sims3.Gameplay.Socializing.ActiveTopic,Sims3.SimIFace.GreyedOutTooltipCallback&,Sims3.Gameplay.Socializing.ActionData/ChecksToSkip,System.Boolean)",
            "MethodTiming"),
        [12] = new(12, "Queries.GetObjects(Type)", "Queries", "ScriptCore.dll",
            "ScriptCore.Queries", "System.Array GetObjects(System.Type)", "QueryHistogram"),
        [13] = new(13, "Queries.GetObjects(Type,UInt64,Int32)", "Queries", "ScriptCore.dll",
            "ScriptCore.Queries", "System.Array GetObjects(System.Type,System.UInt64,System.Int32)", "QueryHistogram"),
        [14] = new(14, "Queries.GetObjects(Type,Vector3,Single)", "Queries", "ScriptCore.dll",
            "ScriptCore.Queries", "System.Array GetObjects(System.Type,Sims3.SimIFace.Vector3,System.Single)", "QueryHistogram"),
        [15] = new(15, "Queries.GetGlobalObjects(Type)", "Queries", "ScriptCore.dll",
            "ScriptCore.Queries", "System.Array GetGlobalObjects(System.Type)", "QueryHistogram"),
        [16] = new(16, "Route.Plan", "Routing", "ScriptCore.dll",
            "ScriptCore.Route", "Sims3.SimIFace.RoutePlanResult Plan()", "RoutePlan"),
        [17] = new(17, "Route.PlanFromPoint", "Routing", "ScriptCore.dll",
            "ScriptCore.Route", "Sims3.SimIFace.RoutePlanResult PlanFromPoint(Sims3.SimIFace.Vector3)", "RoutePlan"),
        [18] = new(18, "Route.Replan", "Routing", "ScriptCore.dll",
            "ScriptCore.Route", "Sims3.SimIFace.RoutePlanResult Replan()", "RoutePlan"),
        [19] = new(19, "Route.ReplanFromPoint", "Routing", "ScriptCore.dll",
            "ScriptCore.Route", "Sims3.SimIFace.RoutePlanResult ReplanFromPoint(Sims3.SimIFace.Vector3)", "RoutePlan"),
        [20] = new(20, "SimRoutingComponent.CheckAndUpdateForHouseboats", "Routing/IP", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Actors.SimRoutingComponent", "System.Void CheckAndUpdateForHouseboats(Sims3.SimIFace.Route)", "RouteEvent"),
        [21] = new(21, "SimRoutingComponent.CheckAndUpdateRouteForStations", "Routing/Subway", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Actors.SimRoutingComponent", "System.Void CheckAndUpdateRouteForStations(Sims3.SimIFace.Route)", "RouteEvent"),
        [22] = new(22, "SimRoutingComponent.DoRouteFailureBehavior", "Routing/Fail", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Actors.SimRoutingComponent", "System.Void DoRouteFailureBehavior(Sims3.SimIFace.Route)", "RouteEvent"),
        [23] = new(23, "GoHome.Run", "Routing/GoHome", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Core.GoHome", "System.Boolean Run()", "RouteEvent"),
        [24] = new(24, "ElevatorPortalComponent.OnPortalStart", "Elevators", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.Objects.Elevator.ElevatorInterior/ElevatorPortalComponent", "System.Boolean OnPortalStart(Sims3.Gameplay.Actors.Sim)", "SpinWait"),
        [25] = new(25, "CASLogic.GetVisibleCASParts", "CAS", "Sims3GameplaySystems.dll",
            "Sims3.Gameplay.CAS.CASLogic", "System.Collections.ArrayList GetVisibleCASParts(Sims3.SimIFace.CAS.BodyTypes,System.UInt32)", "MethodTiming"),
        [26] = new(26, "CASClothingCategory.SetTypeCategory", "CAS", "UI.dll",
            "Sims3.UI.CAS.CASClothingCategory", "System.Void SetTypeCategory(Category,System.Boolean)", "MethodTiming"),
        [27] = new(27, "CASClothingCategory.LoadParts", "CAS", "UI.dll",
            "Sims3.UI.CAS.CASClothingCategory", "System.Void LoadParts()", "MethodTiming"),
        [28] = new(28, "CASClothingCategory.PopulateGrid", "CAS", "UI.dll",
            "Sims3.UI.CAS.CASClothingCategory", "System.Void PopulateGrid()", "MethodTiming"),
        [29] = new(29, "CASClothingCategory.HideUnusedIcons", "CAS", "UI.dll",
            "Sims3.UI.CAS.CASClothingCategory", "System.Void HideUnusedIcons()", "MethodTiming"),
        [30] = new(30, "CASHair.HideUnusedIcons", "CAS", "UI.dll",
            "Sims3.UI.CAS.CASHair", "System.Void HideUnusedIcons()", "MethodTiming"),
        [31] = new(31, "ClothingGrid.Clear", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "Clear", "MethodTiming"),
        [32] = new(32, "ClothingGrid.BeginPopulating", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "BeginPopulating", "MethodTiming"),
        [33] = new(33, "ClothingGrid.AddGridItem", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "AddGridItem", "MethodTiming"),
        [34] = new(34, "ClothingGrid.LoadLayout", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "LoadLayout", "MethodTiming"),
        [35] = new(35, "ClothingGrid.CreateGridItems", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "CreateGridItems", "MethodTiming"),
        [36] = new(36, "ClothingGrid.AddItem", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "AddItem", "MethodTiming"),
        [37] = new(37, "ClothingGrid.LoadXMLString", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "LoadXMLString", "MethodTiming"),
        [38] = new(38, "ClothingGrid.PartDataGetPreset", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "PartDataGetPreset", "MethodTiming"),
        [39] = new(39, "ClothingGrid.AddPresetGridItem", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "AddPresetGridItem", "MethodTiming"),
        [40] = new(40, "ClothingGrid.GetCASThumbnailImage", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "GetCASThumbnailImage", "MethodTiming"),
        [41] = new(41, "ClothingGrid.ObjectMatchesFilter", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "ObjectMatchesFilter", "MethodTiming"),
        [42] = new(42, "ClothingGrid.GetCustomContentType", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "GetCustomContentType", "MethodTiming"),
        [43] = new(43, "ClothingGrid.GetDesignPreset", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "GetDesignPreset", "MethodTiming"),
        [44] = new(44, "ClothingGrid.SetCASPart", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "SetCASPart", "MethodTiming"),
        [45] = new(45, "ClothingGrid.PartDataNumPresets", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "PartDataNumPresets", "MethodTiming"),
        [46] = new(46, "ClothingGrid.PartDataGetPresetId", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "PartDataGetPresetId", "MethodTiming"),
        [47] = new(47, "ClothingGrid.GetUIImageFromThumbnailKey", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "GetUIImageFromThumbnailKey", "MethodTiming"),
        [48] = new(48, "ClothingGrid.ActiveWardrobeContains", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "ActiveWardrobeContains", "MethodTiming"),
        [49] = new(49, "ClothingGrid.GetWornPart", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "GetWornPart", "MethodTiming"),
        [50] = new(50, "ClothingGrid.DesignPresetCompare", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingRow", "DesignPresetCompare", "MethodTiming"),
        [51] = new(51, "ClothingGrid.GetWindowByExportID", "CAS", "UI.dll", "Sims3.UI.CAS.CASClothingCategory", "GetWindowByExportID", "MethodTiming"),
        [52] = new(52, "ClothingGrid.UpdateScrollbar", "CAS", "UI.dll", "Sims3.UI.ItemGrid", "UpdateScrollbar", "MethodTiming"),
        [53] = new(53, "ClothingGrid.Refresh", "CAS", "UI.dll", "Sims3.UI.ItemGrid", "Refresh", "MethodTiming"),
        [54] = new(54, "ClothingGrid.ItemRowsChanged", "CAS", "UI.dll", "Sims3.UI.ItemGrid", "ItemRowsChanged", "MethodTiming"),
    }.ToFrozenDictionary();

    public static IReadOnlyDictionary<uint, ProbeDefinition> All => s_probes;

    public static ProbeDefinition Resolve(uint probeId)
    {
        if (s_probes.TryGetValue(probeId, out var def))
            return def;

        return new ProbeDefinition(
            probeId,
            $"Probe_{probeId}",
            "Custom",
            string.Empty,
            string.Empty,
            string.Empty,
            "Custom");
    }
}
