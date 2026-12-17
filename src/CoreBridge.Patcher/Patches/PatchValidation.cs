using Mono.Cecil;
using Mono.Cecil.Cil;
using static CoreBridge.Patcher.Patches.AlarmPatches;
using static CoreBridge.Patcher.Patches.GcChurnPatches;
using static CoreBridge.Patcher.Patches.HouseboatPatches;
using static CoreBridge.Patcher.Patches.LotPatches;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;
using static CoreBridge.Patcher.Patches.PlanHistoryPatches;
using static CoreBridge.Patcher.Patches.RoutePlanner;
using static CoreBridge.Patcher.Patches.RoutingPatches;

namespace CoreBridge.Patcher.Patches;

internal static class PatchValidation
{
    // Read the serialized instructions after profiling. A broken branch can be
    // encoded without an exception from Cecil and resolve to null on the next read.
    internal static void Validate(ModuleDefinition module, PatchManifest options)
    {
        static void Check(MethodDefinition method, string type, string name, int count)
        {
            var code = method.Body.Instructions;
            if (code.Count(i => Calls(i, type, name)) != count ||
                code.Any(i => i.OpCode.OperandType switch
                {
                    OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget => i.Operand is not Instruction,
                    OperandType.InlineSwitch => ((Instruction[])i.Operand).Any(t => t is null),
                    _ => false
                }))
                throw new InvalidDataException($"Invalid branches or call count for {name} in {method.FullName}.");
        }

        if (module.Assembly.Name.Name == "ScriptCore")
        {
            if (options.RoutePlanStormBreaker)
            {
                foreach (var method in PlanMethods(module))
                {
                    Check(method, Planner, "CoreBridge_GetPlanCallbacks", 1);
                    Check(method, Planner, PlanGate, 1);
                    Check(method, Planner, NativePlanName(method.Name), 1);
                }
            }
            return;
        }
        if (options.RoutePlanStormBreaker)
        {
            var component = module.RequireType(Routing);
            Check(component.Methods.Single(m => m.Name == PlanGate), Routing, PlanHistory, 1);
            Check(component.Methods.Single(m => m.Name == "CoreBridge_RecordPlan"), Routing, PlanHistory, 1);
            Check(component.Methods.Single(m => m.Name == "SimStartup"), "System.AppDomain", "SetData", 1);
            var run = InstanceMethod(module.RequireType(Gameplay + "Core.GoHome"), "Run", "System.Boolean");
            Check(run, Routing, PlanGate, 1);
            var code = run.Body.Instructions;
            var blocked = code.Single(i => Calls(i, Routing, PlanGate)).Next;
            var failed = code.Last(i => Calls(i, Sim, "DoRouteWithFollowers")).Next;
            if (blocked.OpCode.Code is not (Code.Brtrue or Code.Brtrue_S) ||
                blocked.Operand != failed.Operand || blocked.Operand is not Instruction target ||
                !Calls(target.Next.Next, Sim, "get_ExitReason"))
                throw new InvalidDataException("GoHome must share the original failure path.");
        }
        if (options.RouteCallbackFollowerReuse)
        {
            foreach (var callback in PlanCallbacks(module))
            {
                Check(callback, SimRoute, "get_Follower", 1);
                Check(callback, "Sims3.SimIFace.IScriptProxy", "get_Target", 1);
            }
        }
        if (options.EmptyDelayedBuffsSkip)
        {
            var buffs = BuffUpdate(module);
            Check(buffs, buffs.DeclaringType.FullName, "AddDelayedElement", 1);
            if (buffs.Body.Instructions[3].Operand != buffs.Body.ExceptionHandlers[0].HandlerEnd)
                throw new InvalidDataException("Invalid empty delayed buff continuation.");
        }
        if (options.EmptyOpportunitiesSkip)
        {
            var update = OpportunityUpdate(module);
            Check(update, update.DeclaringType.BaseType.FullName, "get_Count", 1);
            Check(update, Opportunities + "OpportunityHistory", "UpdateRejectedOpportunities", 1);
            var rejected = RejectionUpdate(module);
            Check(rejected, rejected.DeclaringType.Fields.Single(f => f.Name == "mUserRejectedOpportunities")
                .FieldType.FullName, "get_Count", 1);
        }
        if (options.LowLodSleepTicks != 0 || options.LowLodSleepJitter)
        {
            var sim = InstanceMethod(module.RequireType(Gameplay + "Actors.SimUpdate"), "Simulate", "System.Void");
            Check(sim, "Sims3.SimIFace.Simulator", "Sleep", 2);
            Check(sim, Sim, "get_IsRouting", 2);
            if (options.LowLodSleepJitter && !sim.Body.Instructions.Any(i => i.OpCode == OpCodes.Rem_Un))
                throw new InvalidDataException("Missing LowLOD jitter.");
        }
        if (options.MotiveLerp)
        {
            var lerp = InstanceMethod(module.RequireType(Autonomy + "Motives"), "UpdateMotiveLerp",
                "System.Void", "System.Single");
            Check(lerp, Autonomy + "Motive", "UpdateMotiveLerp", 11);
            if (lerp.Body.Instructions.Any(i => i.OpCode.Code is Code.Newobj or Code.Newarr or Code.Box))
                throw new InvalidDataException("Unexpected allocation in UpdateMotiveLerp.");
        }
        if (options.RainHail)
        {
            var score = InstanceMethod(module.RequireType(Autonomy + "Autonomy"), "CalculateScoreForObjectInteraction",
                "System.Single", Autonomy + "InteractionObjectPair", Autonomy + "ScoreDebugInfo&");
            Check(score, Interactions + "InteractionInstance", "CoreBridge_ReserveInteractionId", 1);
            Check(score, Interactions + "InteractionDefinition", "CreateInstance", 1);
        }
        if (options.OffCameraRouteFailSkip)
            Check(RouteFailure(module), World, "IsObjectOnScreen", 1);
        if (options.OffCameraRouteFailSkip || options.RouteStormBackoff)
        {
            int paths = (options.OffCameraRouteFailSkip ? 1 : 0) + (options.RouteStormBackoff ? 1 : 0);
            var failure = RouteFailure(module);
            Check(failure, Simulator, "Sleep", paths);
            Check(failure, Simulator, "CheckYieldingContext", paths);
            if (options.RouteStormBackoff)
            {
                var component = failure.DeclaringType;
                Check(failure, component.FullName, StormMethod, 1);
                Check(InstanceMethod(component, StormMethod, "System.Boolean", SimRoute),
                    SimRoute, "GetApproximateOriginalDestination", 1);
                Check(InstanceMethod(component, "DoRoute", "System.Boolean", SimRoute),
                    component.FullName, "DoRouteFailureBehavior", 1);
            }
        }
        if (options.AlarmFrameBudget)
        {
            var manager = module.RequireType(AlarmManager);
            var simulate = InstanceMethod(manager, "Simulate", "System.Void");
            Check(simulate, AlarmManager, "CoreBridge_TryStartAlarm", 1);
            Check(simulate, "Sims3.Collections.PriorityQueue", "RemoveAt", 3);
            Check(simulate, "Sims3.Collections.PriorityQueue", "Add", 1);
            Check(simulate, AlarmManager, "InvokeYieldingAlarm", 1);
            Check(simulate, Gameplay + "Utilities.AlarmTimerCallback", "Invoke", 1);
            Check(InstanceMethod(manager, "CoreBridge_TryStartAlarm", "System.Boolean", AlarmManager + "/Timer"),
                NativeStubEmitter.StubFullName, "QpcFrequency", 1);
            Check(InstanceMethod(module.RequireType(Lot), "Simulate", "System.Void"), AlarmManager, "Simulate", 1);
        }
        if (options.HouseboatHelmLeavePortFix)
        {
            var run = MoveToPort(module);
            Check(run, Houseboat, "LeavePort", 1);
            Check(run, Interactions + "InteractionInstance", "EndCommodityUpdates", 2);
            Check(run, Interactions + "InteractionInstance", "StandardExit", 2);
            if (run.Body.Instructions.Single(i => Calls(i, Houseboat, "LeavePort")).Next.OpCode.Code
                is not (Code.Brtrue or Code.Brtrue_S))
                throw new InvalidDataException("LeavePort result not consumed.");
        }
        if (options.BoatTurnJigSkip && !Calls(BoatSkip(module).Result.Next, Sim, NpcGuard))
            throw new InvalidDataException("Missing player guard for SittingInBoat.");
        if (options.LotReactionsIdleSkip)
        {
            Check(InstanceMethod(module.RequireType(Lot), "Simulate", "System.Void"), Lot, "UpdateReactions", 2);
            var update = Reactions(module);
            var list = update.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
                .Single(m => m.Name == "ToArray").DeclaringType;
            Check(update, list.FullName, "get_Item", 1);
            Check(Pulse(module), Broadcaster, "GetInRadiusSims", 1);
            Check(Pulse(module), Broadcaster, "get_NumSimsReacting", 1);
        }
    }
}
