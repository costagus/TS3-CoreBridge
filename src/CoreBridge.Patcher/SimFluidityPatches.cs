using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher;

internal static class SimFluidityPatches
{
    // The audit covers the callees (including virtual factories), not just the
    // patched methods. A different gameplay image needs its own review.
    private const string Gameplay167 = "1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5";
    private const string ScriptCore167 = "D819DF03E3E6D28C5C79334F7A69D92CEF80FE6A98411D1F98F21B6169677F68";
    private const string Planner = "ScriptCore.Route";
    private const string Routing = Gameplay + "Actors.SimRoutingComponent";
    private const string PlanKey = "CoreBridge.SimFluidity.v5.Plan";
    private const string PlanGate = "CoreBridge_BlockPlan";
    private const string PlanHistory = "CoreBridge_PlanHistory";
    private const int JitterRange = 11;
    private const string Gameplay = "Sims3.Gameplay.";
    private const string Autonomy = Gameplay + "Autonomy.";
    private const string Interactions = Gameplay + "Interactions.";
    private const string Sim = Gameplay + "Actors.Sim";
    private const string Houseboat = Gameplay + "Objects.Island.Houseboat";
    private const string Lot = Gameplay + "Core.Lot";
    private const string Broadcaster = Autonomy + "ReactionBroadcaster";
    private const string SimRoute = "Sims3.SimIFace.Route";
    private const string World = "Sims3.SimIFace.World";
    private const string Simulator = "Sims3.SimIFace.Simulator";
    private const string AlarmManager = Gameplay + "Utilities.AlarmManager";
    private const string NpcGuard = "CoreBridge_IsIndependentNpc";
    private const string StormMethod = "CoreBridge_ShouldBackoff";
    private const int OffCameraTicks = 60;
    private const int StormThreshold = 3;
    private const int StormWindowTicks = 900;
    private const int StormSleepTicks = 300;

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
                PatchPlanner(module);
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

        if (options.LowLodSleepTicks != 0 || options.LowLodSleepJitter)
        {
            uint ticks = options.LowLodSleepTicks == 0 ? 15u : options.LowLodSleepTicks;
            PatchLowLod(module, ticks, options.LowLodSleepJitter);
            applied.Add($"lowLodSleepTicks={ticks}" + (options.LowLodSleepJitter ? " + lowLodSleepJitter" : ""));
        }
        if (options.MotiveLerp)
        {
            PatchMotiveLerp(module);
            applied.Add("motiveLerp");
        }
        if (options.RainHail)
        {
            PatchRainHail(module);
            applied.Add("rainHail");
        }
        if (options.OffCameraRouteFailSkip)
        {
            PatchRouteFailure(module);
            applied.Add("offCameraRouteFailSkip");
        }
        if (options.RouteStormBackoff)
        {
            PatchRouteStorm(module);
            applied.Add("routeStormBackoff");
        }
        if (options.HouseboatHelmLeavePortFix)
        {
            PatchLeavePort(module);
            applied.Add("houseboatHelmLeavePortFix");
        }
        if (options.BoatTurnJigSkip)
        {
            var result = BoatSkipResult(module);
            if (result.OpCode != OpCodes.Ldc_I4_0)
                throw new InvalidDataException("Expected false for SittingInBoat.");
            var body = module.GetType(Gameplay + "Core.Terrain").Methods.Single(m =>
                m.Name == "ShouldSkipTurnJigChecks").Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            result.OpCode = OpCodes.Ldarg_0;
            il.InsertAfter(result, il.Create(OpCodes.Call, IndependentNpc(module)));
            body.OptimizeMacros();
            applied.Add("boatTurnJigSkip");
        }
        if (options.LotReactionsIdleSkip)
        {
            PatchLotReactions(module);
            PatchIdlePulse(module);
            applied.Add("lotReactionsIdleSkip");
        }
        if (options.AlarmFrameBudget)
        {
            PatchAlarmBudget(module, NativeStubEmitter.EnsureNativeStub(module, resolver));
            applied.Add("alarmFrameBudget");
        }
        if (options.RouteCallbackFollowerReuse)
        {
            PatchRouteCallbacks(module);
            applied.Add("routeCallbackFollowerReuse");
        }
        if (options.EmptyDelayedBuffsSkip)
        {
            PatchDelayedBuffs(module);
            applied.Add("emptyDelayedBuffsSkip");
        }
        if (options.EmptyOpportunitiesSkip)
        {
            PatchOpportunities(module);
            applied.Add("emptyOpportunitiesSkip");
        }
        if (options.RoutePlanStormBreaker)
        {
            PatchPlanHistory(module);
            applied.Add("routePlanStormBreaker (gameplay)");
        }
        return applied;
    }

    private static MethodDefinition InstanceMethod(TypeDefinition type, string name, string result,
        params string[] parameters) =>
        type.Methods.Single(m => m.HasThis && m.HasBody && !m.HasGenericParameters &&
            m.Name == name && m.ReturnType.FullName == result &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));

    private static bool Calls(Instruction i, string type, string name) =>
        i.OpCode.Code is Code.Call or Code.Callvirt && i.Operand is MethodReference method &&
        method.DeclaringType.FullName == type && method.Name == name;

    // Read the serialized instructions after profiling. A broken branch can be
    // encoded without an exception from Cecil and resolve to null on the next read.
    public static void Validate(ModuleDefinition module, PatchManifest options)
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
            var component = module.GetType(Routing);
            Check(component.Methods.Single(m => m.Name == PlanGate), Routing, PlanHistory, 1);
            Check(component.Methods.Single(m => m.Name == "CoreBridge_RecordPlan"), Routing, PlanHistory, 1);
            Check(component.Methods.Single(m => m.Name == "SimStartup"), "System.AppDomain", "SetData", 1);
            var run = InstanceMethod(module.GetType(Gameplay + "Core.GoHome"), "Run", "System.Boolean");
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
            var sim = InstanceMethod(module.GetType(Gameplay + "Actors.SimUpdate"), "Simulate", "System.Void");
            Check(sim, "Sims3.SimIFace.Simulator", "Sleep", 2);
            Check(sim, Gameplay + "Actors.Sim", "get_IsRouting", 2);
            if (options.LowLodSleepJitter && !sim.Body.Instructions.Any(i => i.OpCode == OpCodes.Rem_Un))
                throw new InvalidDataException("Missing LowLOD jitter.");
        }
        if (options.MotiveLerp)
        {
            var lerp = InstanceMethod(module.GetType(Autonomy + "Motives"), "UpdateMotiveLerp",
                "System.Void", "System.Single");
            Check(lerp, Autonomy + "Motive", "UpdateMotiveLerp", 11);
            if (lerp.Body.Instructions.Any(i => i.OpCode.Code is Code.Newobj or Code.Newarr or Code.Box))
                throw new InvalidDataException("Unexpected allocation in UpdateMotiveLerp.");
        }
        if (options.RainHail)
        {
            var score = InstanceMethod(module.GetType(Autonomy + "Autonomy"), "CalculateScoreForObjectInteraction",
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
            var manager = module.GetType(AlarmManager);
            var simulate = InstanceMethod(manager, "Simulate", "System.Void");
            Check(simulate, AlarmManager, "CoreBridge_TryStartAlarm", 1);
            Check(simulate, "Sims3.Collections.PriorityQueue", "RemoveAt", 3);
            Check(simulate, "Sims3.Collections.PriorityQueue", "Add", 1);
            Check(simulate, AlarmManager, "InvokeYieldingAlarm", 1);
            Check(simulate, Gameplay + "Utilities.AlarmTimerCallback", "Invoke", 1);
            Check(InstanceMethod(manager, "CoreBridge_TryStartAlarm", "System.Boolean", AlarmManager + "/Timer"),
                NativeStubEmitter.StubFullName, "QpcFrequency", 1);
            Check(InstanceMethod(module.GetType(Lot), "Simulate", "System.Void"), AlarmManager, "Simulate", 1);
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
        if (options.BoatTurnJigSkip && !Calls(BoatSkipResult(module).Next, Sim, NpcGuard))
            throw new InvalidDataException("Missing player guard for SittingInBoat.");
        if (options.LotReactionsIdleSkip)
        {
            Check(InstanceMethod(module.GetType(Lot), "Simulate", "System.Void"), Lot, "UpdateReactions", 2);
            var update = Reactions(module);
            var list = update.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
                .Single(m => m.Name == "ToArray").DeclaringType;
            Check(update, list.FullName, "get_Item", 1);
            Check(Pulse(module), Broadcaster, "GetInRadiusSims", 1);
            Check(Pulse(module), Broadcaster, "get_NumSimsReacting", 1);
        }
    }

    // Selection is not reliable during startup, teardown or Sim replacement.
    // Fail open to EA behavior. No HasBeenDestroyed call (it dereferences
    // mSimDescription and makes a native proxy lookup on every plan).
    private static MethodDefinition IndependentNpc(ModuleDefinition module)
    {
        var sim = module.GetType(Sim);
        var existing = sim.Methods.SingleOrDefault(m => m.Name == NpcGuard);
        if (existing != null) return existing;
        var guard = new MethodDefinition(NpcGuard, MethodAttributes.Assembly | MethodAttributes.Static,
            module.TypeSystem.Boolean);
        guard.Parameters.Add(new ParameterDefinition(sim));
        sim.Methods.Add(guard);
        var il = guard.Body.GetILProcessor();
        var reject = il.Create(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Call, sim.Methods.Single(m => m.Name == "get_ActiveActor" && m.IsStatic));
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, InstanceMethod(module.GetType(Gameplay + "Abstracts.ScriptObject"),
            "get_Proxy", "Sims3.SimIFace.IScriptProxy"));
        il.Emit(OpCodes.Brfalse, reject);
        var description = module.GetType(Gameplay + "CAS.SimDescription");
        var getDescription = InstanceMethod(sim, "get_SimDescription", description.FullName);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getDescription);
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getDescription);
        il.Emit(OpCodes.Callvirt, InstanceMethod(description, "get_CreatedSim", Sim));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Bne_Un, reject);
        foreach (string name in new[] { "get_IsActiveSim", "get_IsSelectable",
            "get_IsInRidingPosture", "get_IsInBeingRiddenPosture" })
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, InstanceMethod(sim, name, "System.Boolean"));
            il.Emit(OpCodes.Brtrue, reject);
        }
        // A GoHome leader may be planning for a selectable follower.
        var goHome = module.GetType(Gameplay + "Core.GoHome");
        var group = new VariableDefinition(goHome);
        guard.Body.Variables.Add(group);
        var allow = il.Create(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, InstanceMethod(sim, "get_CurrentInteraction", Interactions + "InteractionInstance"));
        il.Emit(OpCodes.Isinst, goHome);
        il.Emit(OpCodes.Stloc, group);
        il.Emit(OpCodes.Ldloc, group);
        il.Emit(OpCodes.Brfalse, allow);
        il.Emit(OpCodes.Ldloc, group);
        il.Emit(OpCodes.Ldfld, goHome.Fields.Single(f => f.Name == "SimFollowers"));
        il.Emit(OpCodes.Brtrue, reject);
        il.Append(allow);
        il.Emit(OpCodes.Ret);
        il.Append(reject);
        il.Emit(OpCodes.Ret);
        guard.Body.OptimizeMacros();
        return guard;
    }

    private static MethodDefinition RouteFailure(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Gameplay + "Actors.SimRoutingComponent"),
            "DoRouteFailureBehavior", "System.Void", SimRoute);

    private static void PatchRouteFailure(ModuleDefinition module)
    {
        var method = RouteFailure(module);
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var branch = body.Instructions.Single(i => Calls(i, Sim, "CheckPlayRouteFailFrequency")).Next;
        if (branch.OpCode != OpCodes.Brtrue || branch.Next.OpCode != OpCodes.Ret ||
            branch.Operand is not Instruction original || original != branch.Next.Next)
            throw new InvalidDataException("Unexpected route failure entry guard.");

        var sim = module.GetType(Sim);
        var owner = method.DeclaringType.Fields.Single(f => f.Name == "mOwnerSim" && f.FieldType == sim);
        var autonomy = module.GetType(Autonomy + "Autonomy");
        var high = InstanceMethod(autonomy, "get_IsSufficientlyOnScreenForHighLODSimulation", "System.Boolean");
        var onScreen = high.Body.Instructions.Single(i => Calls(i, World, "IsObjectOnScreen"));
        var local = new VariableDefinition(autonomy);
        body.Variables.Add(local);
        var first = il.Create(OpCodes.Ldarg_0);
        branch.Operand = first;
        void Insert(Instruction i) => il.InsertBefore(original, i);
        Insert(first);
        Insert(il.Create(OpCodes.Ldfld, owner));
        Insert(il.Create(OpCodes.Call, IndependentNpc(module)));
        Insert(il.Create(OpCodes.Brfalse, original));
        Insert(il.Create(OpCodes.Ldarg_0));
        Insert(il.Create(OpCodes.Ldfld, owner));
        Insert(il.Create(OpCodes.Callvirt, InstanceMethod(sim, "get_Autonomy", autonomy.FullName)));
        Insert(il.Create(OpCodes.Stloc, local));
        Insert(il.Create(OpCodes.Ldloc, local));
        Insert(il.Create(OpCodes.Brfalse, original));
        Insert(il.Create(OpCodes.Ldloc, local));
        Insert(il.Create(OpCodes.Callvirt, high));
        Insert(il.Create(OpCodes.Brtrue, original));
        // LOD can be cached for 60 ticks. Protect newly visible NPCs after a camera pan.
        Insert(il.Create(OpCodes.Ldarg_0));
        Insert(il.Create(OpCodes.Ldfld, owner));
        Insert(il.Create(OpCodes.Callvirt, (MethodReference)onScreen.Previous.Operand));
        Insert(il.Create(OpCodes.Call, (MethodReference)onScreen.Operand));
        Insert(il.Create(OpCodes.Brtrue, original));
        // A non-yielding task must retain the original failure behavior.
        Insert(il.Create(OpCodes.Ldc_I4_0));
        Insert(il.Create(OpCodes.Call, SimulatorCall(module, "CheckYieldingContext", "System.Boolean", "System.Boolean")));
        Insert(il.Create(OpCodes.Brfalse, original));
        Insert(il.Create(OpCodes.Ldc_I4, OffCameraTicks));
        Insert(il.Create(OpCodes.Call, SimulatorCall(module, "Sleep", "System.Void", "System.UInt32")));
        Insert(il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    private static MethodReference SimulatorCall(ModuleDefinition module, string name, string result,
        params string[] parameters) => module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.DeclaringType.FullName == Simulator && m.Name == name && !m.HasThis &&
            m.ReturnType.FullName == result &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));

    internal static FieldDefinition Transient(TypeDefinition owner, string name, TypeReference type,
        FieldAttributes attributes = FieldAttributes.Private)
    {
        var module = owner.Module;
        var constructor = module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.DeclaringType.FullName == "Sims3.SimIFace.PersistableAttribute" && m.Name == ".ctor" &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.Boolean);
        var attribute = new CustomAttribute(constructor);
        attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Boolean, false));
        var field = new FieldDefinition("CoreBridge_" + name, attributes, type);
        field.CustomAttributes.Add(attribute);
        owner.Fields.Add(field);
        return field;
    }

    private static void PatchRouteStorm(ModuleDefinition module)
    {
        var failure = RouteFailure(module);
        var component = failure.DeclaringType;
        var streak = Transient(component, "FailedPlans", module.TypeSystem.Int32);
        var shouldWait = EmitStormCheck(module, failure, streak);

        // DoRoute calls the failure handler even when GoHome suppresses animations.
        // Clear the streak on the other edge of the initial PlanResult.Succeeded().
        var route = InstanceMethod(component, "DoRoute", "System.Boolean", SimRoute).Body;
        route.SimplifyMacros();
        var success = route.Instructions.First(i => Calls(i, "Sims3.SimIFace.RoutePlanResult", "Succeeded")).Next;
        if (success.OpCode != OpCodes.Brtrue || success.Operand is not Instruction accepted ||
            !Calls(success.Next.Next.Next, component.FullName, failure.Name))
            throw new InvalidDataException("Unexpected initial DoRoute success branch.");
        var il = route.GetILProcessor();
        var reset = il.Create(OpCodes.Ldarg_0);
        success.Operand = reset;
        il.InsertBefore(accepted, reset);
        il.InsertBefore(accepted, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(accepted, il.Create(OpCodes.Stfld, streak));
        route.OptimizeMacros();

        // Prefix the original DoRouteFail guard. A storm consumes the entire delay
        // here, so the off-camera path can never add another 60 ticks.
        var body = failure.Body;
        body.SimplifyMacros();
        il = body.GetILProcessor();
        var original = body.Instructions[0];
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(original, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(original, il.Create(OpCodes.Call, shouldWait));
        il.InsertBefore(original, il.Create(OpCodes.Brfalse, original));
        il.InsertBefore(original, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(original, il.Create(OpCodes.Call,
            SimulatorCall(module, "CheckYieldingContext", "System.Boolean", "System.Boolean")));
        il.InsertBefore(original, il.Create(OpCodes.Brfalse, original));
        il.InsertBefore(original, il.Create(OpCodes.Ldc_I4, StormSleepTicks));
        il.InsertBefore(original, il.Create(OpCodes.Call, SimulatorCall(module, "Sleep", "System.Void", "System.UInt32")));
        il.InsertBefore(original, il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    private static void GuardDestination(ILProcessor il, VariableDefinition point, Instruction invalid)
    {
        var module = il.Body.Method.Module;
        var vector = point.VariableType.FullName;
        var squared = new VariableDefinition(module.TypeSystem.Single);
        il.Body.Variables.Add(squared);
        il.Emit(OpCodes.Ldloca, point);
        il.Emit(OpCodes.Call, Member(module, vector, "LengthSqr"));
        il.Emit(OpCodes.Stloc, squared);
        il.Emit(OpCodes.Ldloc, squared);
        il.Emit(OpCodes.Ldc_R4, 0f);
        il.Emit(OpCodes.Ble_Un, invalid);
        il.Emit(OpCodes.Ldloc, squared);
        il.Emit(OpCodes.Ldc_R4, float.MaxValue);
        il.Emit(OpCodes.Bgt_Un, invalid);
        il.Emit(OpCodes.Ldloc, point);
        il.Emit(OpCodes.Ldsfld, module.GetMemberReferences().OfType<FieldReference>().Single(f =>
            f.DeclaringType.FullName == vector && f.Name == "OutOfWorld"));
        il.Emit(OpCodes.Call, Member(module, vector, "op_Equality"));
        il.Emit(OpCodes.Brtrue, invalid);
    }

    private static MethodDefinition EmitStormCheck(ModuleDefinition module, MethodDefinition failure, FieldDefinition streak)
    {
        // One slot per routing component. No route, Sim or Lot references survive a call.
        var component = failure.DeclaringType;
        var owner = component.Fields.Single(f => f.Name == "mOwnerSim");
        var destination = (MethodReference)failure.Body.Instructions.First(i =>
            Calls(i, SimRoute, "GetApproximateOriginalDestination")).Operand;
        var vector = destination.ReturnType;
        var lot = module.GetType(Lot);
        var lookup = module.GetType(Gameplay + "Core.LotManager").Methods.Single(m =>
            m.IsStatic && m.Name == "GetLotAtPoint" && m.ReturnType == lot &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == vector.FullName);
        var members = module.GetMemberReferences().Where(m => m.DeclaringType?.FullName == vector.FullName).ToList();
        var equal = members.OfType<MethodReference>().Single(m => m.Name == "op_Equality");
        var lastPoint = Transient(component, "FailedPoint", vector);
        var lastLot = Transient(component, "FailedLot", module.TypeSystem.UInt64);
        var lastTick = Transient(component, "FailedTick", module.TypeSystem.Int64);
        var check = new MethodDefinition(StormMethod, MethodAttributes.Private | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        check.Parameters.Add(new ParameterDefinition(failure.Parameters[0].ParameterType));
        component.Methods.Add(check);
        var body = check.Body;
        body.InitLocals = true;
        var point = new VariableDefinition(vector);
        var target = new VariableDefinition(lot);
        var key = new VariableDefinition(module.TypeSystem.UInt64);
        var now = new VariableDefinition(module.TypeSystem.Int64);
        foreach (var local in new[] { point, target, key, now }) body.Variables.Add(local);
        var il = body.GetILProcessor();
        var clear = il.Create(OpCodes.Ldarg_0);
        var compare = il.Create(OpCodes.Call, SimulatorCall(module, "TicksElapsed", "System.Int64"));
        var restart = il.Create(OpCodes.Ldarg_0);
        var increment = il.Create(OpCodes.Ldarg_0);
        var record = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, owner);
        il.Emit(OpCodes.Call, IndependentNpc(module));
        il.Emit(OpCodes.Brfalse, clear);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse, clear);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Callvirt, destination);
        il.Emit(OpCodes.Stloc, point);
        // Reject zero, NaN, infinities and the engine's OutOfWorld sentinel
        // before passing coordinates to World.GetLotLocation.
        GuardDestination(il, point, clear);
        il.Emit(OpCodes.Ldloc, point);
        il.Emit(OpCodes.Call, lookup);
        il.Emit(OpCodes.Stloc, target);
        il.Emit(OpCodes.Ldloc, target);
        il.Emit(OpCodes.Brfalse, compare);
        il.Emit(OpCodes.Ldloc, target);
        il.Emit(OpCodes.Callvirt, InstanceMethod(lot, "get_IsWorldLot", "System.Boolean"));
        il.Emit(OpCodes.Brtrue, compare);
        il.Emit(OpCodes.Ldloc, target);
        il.Emit(OpCodes.Callvirt, InstanceMethod(lot, "get_LotId", "System.UInt64"));
        il.Emit(OpCodes.Stloc, key);

        il.Append(compare);
        il.Emit(OpCodes.Stloc, now);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, lastTick);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_I8, (long)StormWindowTicks);
        il.Emit(OpCodes.Bgt_Un, restart); // also rejects clock rollback
        il.Emit(OpCodes.Ldloc, key);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, lastLot);
        il.Emit(OpCodes.Bne_Un, restart);
        // Roads and sea share the world lot. Require the exact point there.
        il.Emit(OpCodes.Ldloc, key);
        il.Emit(OpCodes.Brtrue, increment);
        il.Emit(OpCodes.Ldloc, point);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, lastPoint);
        il.Emit(OpCodes.Call, equal);
        il.Emit(OpCodes.Brtrue, increment);

        il.Append(restart);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, streak);
        il.Append(increment);
        il.Emit(OpCodes.Ldfld, streak);
        il.Emit(OpCodes.Ldc_I4, StormThreshold);
        il.Emit(OpCodes.Bge, record);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, streak);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stfld, streak);
        il.Append(record);
        il.Emit(OpCodes.Ldloc, now);
        il.Emit(OpCodes.Stfld, lastTick);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, key);
        il.Emit(OpCodes.Stfld, lastLot);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, point);
        il.Emit(OpCodes.Stfld, lastPoint);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, streak);
        il.Emit(OpCodes.Ldc_I4, StormThreshold);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ret);
        il.Append(clear);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, streak);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        body.OptimizeMacros();
        return check;
    }

    private static void PatchAlarmBudget(ModuleDefinition module, NativeStubMethods stub)
    {
        var manager = module.GetType(AlarmManager);
        var deadlineTick = Transient(manager, "BudgetTick", module.TypeSystem.Int64,
            FieldAttributes.Private | FieldAttributes.Static);
        var remaining = Transient(manager, "BudgetRemaining", module.TypeSystem.Int64,
            FieldAttributes.Private | FieldAttributes.Static);
        var deferred = Transient(manager, "Deferred", module.TypeSystem.Int32, FieldAttributes.Assembly);
        var tryStart = EmitAlarmGate(manager, stub, deadlineTick, remaining, deferred);
        var body = InstanceMethod(manager, "Simulate", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var il = body.GetILProcessor();
        var started = new VariableDefinition(module.TypeSystem.Int64);
        body.Variables.Add(started);
        body.InitLocals = true;

        // Gate the three paths that mutate the queue: tombstone, missing callback,
        // or due timer. A future head still returns without consuming any budget.
        var cleared = code.Single(i => Calls(i, AlarmManager + "/Timer", "get_Cleared")).Next;
        var missing = code.First(i => i.Operand is FieldReference { Name: "CallBack" }).Next;
        var due = code.Single(i => Calls(i, Gameplay + "Utilities.DateAndTime", "CompareTo")).Next.Next;
        var loop = code.Single(i => Calls(i, "Sims3.Collections.PriorityQueue", "get_Count")).Previous.Previous;
        if (cleared.OpCode != OpCodes.Brfalse || missing.OpCode != OpCodes.Brtrue ||
            due.OpCode != OpCodes.Blt || due.Operand is not Instruction remove ||
            due.Next.OpCode != OpCodes.Ret || code.Last().OpCode != OpCodes.Ret || loop.OpCode != OpCodes.Ldarg ||
            !body.ExceptionHandlers.Any(h => h.HandlerEnd == loop))
            throw new InvalidDataException("Unexpected AlarmManager drain loop.");

        // A timer can be cancelled or moved between ticks. Clear stale deferrals
        // on both natural exits, otherwise an inactive lot might never sleep again.
        var deferredReturn = due.Next;
        foreach (var exit in new[] { deferredReturn, code.Last() })
        {
            il.InsertBefore(exit, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(exit, il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(exit, il.Create(OpCodes.Stfld, deferred));
        }
        // Share one gate, with a local continuation index. No Timer has been
        // removed at this point. Keep all original queue operations and handlers.
        var continuation = new VariableDefinition(module.TypeSystem.Int32);
        body.Variables.Add(continuation);
        var gate = il.Create(OpCodes.Ldarg_0);
        var discard = cleared.Next;
        var cancel = missing.Next;
        void Redirect(Instruction before, int path)
        {
            il.InsertBefore(before, il.Create(OpCodes.Ldc_I4, path));
            il.InsertBefore(before, il.Create(OpCodes.Stloc, continuation));
            il.InsertBefore(before, il.Create(OpCodes.Br, gate));
        }
        Redirect(discard, 0);
        Redirect(cancel, 1);
        var dispatch = il.Create(OpCodes.Ldc_I4_2);
        due.Operand = dispatch;
        il.InsertBefore(remove, dispatch);
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, continuation));
        il.InsertBefore(remove, gate);
        var head = (VariableDefinition)cleared.Previous.Previous.Operand;
        if (head.VariableType != tryStart.Parameters[0].ParameterType)
            throw new InvalidDataException("Unexpected alarm head.");
        il.InsertBefore(remove, il.Create(OpCodes.Ldloc, head));
        il.InsertBefore(remove, il.Create(OpCodes.Call, tryStart));
        il.InsertBefore(remove, il.Create(OpCodes.Brfalse, deferredReturn));
        var epoch = new VariableDefinition(module.TypeSystem.Int64);
        body.Variables.Add(epoch);
        il.InsertBefore(remove, il.Create(OpCodes.Ldsfld, deadlineTick));
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, epoch));
        il.InsertBefore(remove, il.Create(OpCodes.Call, stub.QpcNowTicks));
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, started));
        il.InsertBefore(remove, il.Create(OpCodes.Ldloc, continuation));
        il.InsertBefore(remove, il.Create(OpCodes.Switch, new[] { discard, cancel }));

        // The loop test is also the end of the final catch. Mutate its first
        // instruction in place so every continue and leave pays for the last item,
        // including the last timer of a now-empty lot. Never yield inside a callback.
        var loadQueue = loop.Next;
        loop.OpCode = OpCodes.Ldloc;
        loop.Operand = started;
        var resume = il.Create(OpCodes.Ldarg_0);
        il.InsertBefore(loadQueue, il.Create(OpCodes.Brfalse, resume));
        // A callback may resume after another manager opened a new tick.
        // Do not debit that manager for time spent suspended.
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldloc, epoch));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldsfld, deadlineTick));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Bne_Un, resume));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldsfld, remaining));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Call, stub.QpcNowTicks));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldloc, started));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Sub));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Sub));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Stsfld, remaining));
        il.InsertBefore(loadQueue, resume);
        body.OptimizeMacros();

        // Inactive lots normally sleep 30 extra ticks. On deferral keep only
        // the existing end-of-loop Sleep(0), so the next tick retries the queue.
        var lot = module.GetType(Lot);
        var simulate = InstanceMethod(lot, "Simulate", "System.Void").Body;
        simulate.SimplifyMacros();
        var delay = simulate.Instructions.Single(i => i.Operand is FieldReference { Name: "kInactiveLotSleepTicks" });
        var alarm = simulate.Instructions.Single(i => Calls(i, AlarmManager, "Simulate"));
        if (!Calls(delay.Next, Simulator, "Sleep") || !Calls(delay.Next.Next.Next, Simulator, "Sleep"))
            throw new InvalidDataException("Unexpected Lot.Simulate inactive yield.");
        var outer = simulate.GetILProcessor();
        var sleep = delay.Next;
        var skip = sleep.Next;
        var ticks = (FieldReference)delay.Operand;
        delay.OpCode = OpCodes.Ldarg_0;
        delay.Operand = null;
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, (FieldReference)alarm.Previous.Previous.Operand));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, (FieldReference)alarm.Previous.Operand));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, deferred));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Brtrue, skip));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldsfld, ticks));
        simulate.OptimizeMacros();
    }

    private static MethodDefinition EmitAlarmGate(TypeDefinition manager, NativeStubMethods stub,
        FieldDefinition deadlineTick, FieldDefinition remaining, FieldDefinition deferred)
    {
        var module = manager.Module;
        var gate = new MethodDefinition("CoreBridge_TryStartAlarm",
            MethodAttributes.Private | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
        var timer = manager.NestedTypes.Single(t => t.Name == "Timer");
        gate.Parameters.Add(new ParameterDefinition(timer));
        manager.Methods.Add(gate);
        var il = gate.Body.GetILProcessor();
        var tick = new VariableDefinition(module.TypeSystem.Int64);
        gate.Body.Variables.Add(tick);
        var test = il.Create(OpCodes.Ldsfld, remaining);
        var allow = il.Create(OpCodes.Ldarg_0);
        // Use tick+1 to distinguish the initial zero-initialized field at tick 0.
        il.Emit(OpCodes.Call, SimulatorCall(module, "TicksElapsed", "System.Int64"));
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, tick);
        il.Emit(OpCodes.Ldloc, tick);
        il.Emit(OpCodes.Ldsfld, deadlineTick);
        il.Emit(OpCodes.Beq, test);
        il.Emit(OpCodes.Ldloc, tick);
        il.Emit(OpCodes.Stsfld, deadlineTick);
        il.Emit(OpCodes.Call, stub.QpcFrequency);
        il.Emit(OpCodes.Ldc_I8, 64L); // 15.625 ms per simulation tick
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Stsfld, remaining);
        il.Append(test);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Bgt, allow);
        // When over budget, do not defer a head owned by a controlled Sim,
        // its description, or a callback bound directly to that Sim.
        var sim = module.GetType(Sim);
        var description = module.GetType(Gameplay + "CAS.SimDescription");
        var owner = timer.Fields.Single(f => f.Name == "ObjectRef");
        var callback = timer.Fields.Single(f => f.Name == "CallBack");
        var callbackTarget = (MethodReference)InstanceMethod(manager, "Simulate", "System.Void")
            .Body.Instructions.Single(i => Calls(i, "System.Delegate", "get_Target")).Operand;
        var actor = new VariableDefinition(sim);
        var desc = new VariableDefinition(description);
        gate.Body.Variables.Add(actor);
        gate.Body.Variables.Add(desc);
        void CheckSim()
        {
            var next = il.Create(OpCodes.Nop);
            il.Emit(OpCodes.Stloc, actor);
            il.Emit(OpCodes.Ldloc, actor);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, actor);
            il.Emit(OpCodes.Call, IndependentNpc(module));
            il.Emit(OpCodes.Brfalse, allow);
            il.Append(next);
        }
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, owner);
        il.Emit(OpCodes.Isinst, sim);
        CheckSim();
        var checkCallback = il.Create(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, owner);
        il.Emit(OpCodes.Isinst, description);
        il.Emit(OpCodes.Stloc, desc);
        il.Emit(OpCodes.Ldloc, desc);
        il.Emit(OpCodes.Brfalse, checkCallback);
        il.Emit(OpCodes.Ldloc, desc);
        il.Emit(OpCodes.Callvirt, InstanceMethod(description, "get_CreatedSim", Sim));
        CheckSim();
        il.Append(checkCallback);
        il.Emit(OpCodes.Ldfld, callback);
        il.Emit(OpCodes.Brfalse, allow); // remove tombstones without delaying the queue
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, callback);
        il.Emit(OpCodes.Callvirt, callbackTarget);
        il.Emit(OpCodes.Isinst, sim);
        CheckSim();
        // Bound consecutive deferrals for each manager independently.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, deferred);
        il.Emit(OpCodes.Ldc_I4_3);
        il.Emit(OpCodes.Bge, allow);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, deferred);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stfld, deferred);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(allow);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, deferred);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        gate.Body.OptimizeMacros();
        return gate;
    }

    private static IEnumerable<MethodDefinition> PlanCallbacks(ModuleDefinition module)
    {
        var component = module.GetType(Routing);
        foreach (string name in new[] { "AboutToPlanRouteCallback", "PostPlanRouteCallback" })
            yield return component.Methods.Single(m => m.IsStatic && m.Name == name && m.HasBody);
    }

    private static void PatchRouteCallbacks(ModuleDefinition module)
    {
        // Follower goes through Simulator_GetTaskImpl. Only share the value between
        // the adjacent casts, never across gameplay calls, yields or the native plan.
        foreach (var method in PlanCallbacks(module))
        {
            var body = method.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var code = body.Instructions;
            var reads = code.Where(i => Calls(i, SimRoute, "get_Follower")).ToArray();
            if (reads.Length != (method.Name == "PostPlanRouteCallback" ? 3 : 4) ||
                code[1] != reads[0] || code[2].OpCode != OpCodes.Brfalse ||
                code[2].Operand is not Instruction { OpCode.Code: Code.Ret } ||
                reads.Skip(1).Where((r, n) => r != code[4 + 5 * n] ||
                    !Calls(r.Next, "Sims3.SimIFace.IScriptProxy", "get_Target") ||
                    r.Next.Next.OpCode != OpCodes.Isinst || r.Next.Next.Next.OpCode != OpCodes.Stloc).Any())
                throw new InvalidDataException($"Unexpected follower reads in {method.Name}.");

            // Keep proxy on the stack after the null test. Each isinst consumes one
            // copy of Target. The last cast empties the stack, as in the original.
            var target = reads[1].Next;
            il.InsertBefore(code[2], il.Create(OpCodes.Dup));
            var test = reads[0].Next.Next;
            test.OpCode = OpCodes.Brtrue;
            test.Operand = target;
            reads[1].Previous.OpCode = OpCodes.Pop;
            reads[1].Previous.Operand = null;
            reads[1].OpCode = OpCodes.Ret;
            reads[1].Operand = null;
            foreach (var read in reads.Skip(2))
            {
                il.Remove(read.Previous);
                il.Remove(read.Next);
                il.Remove(read);
                il.InsertAfter(target, il.Create(OpCodes.Dup));
            }
            body.OptimizeMacros();
        }
    }

    private const string Opportunities = Gameplay + "Opportunities.";
    private static MethodDefinition BuffUpdate(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Gameplay + "ActorSystems.BuffManager"), "UpdateBuffs", "System.Void", "System.Single");

    private static void PatchDelayedBuffs(ModuleDefinition module)
    {
        var body = BuffUpdate(module).Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var first = body.Instructions[0];
        var resume = body.ExceptionHandlers.First().HandlerEnd;
        if (first.Next.Operand is not FieldReference { Name: "mDelayedBuffs" } delayed ||
            first.Next.Next.OpCode != OpCodes.Newobj ||
            resume.Next.Operand is not FieldReference { Name: "mBuffCountList" })
            throw new InvalidDataException("Unexpected delayed buff snapshot.");
        // ListSorted<T>.Count is a field, not a property. Never skip source
        // timeouts or the active buffs loop, even if the delay queue is empty.
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld, delayed));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld,
            new FieldReference("Count", module.TypeSystem.Int32, delayed.FieldType)));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, resume));
        body.OptimizeMacros();
    }

    private static MethodDefinition OpportunityUpdate(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Opportunities + "OpportunityManager"), "UpdateOpportunities", "System.Void");

    private static MethodDefinition RejectionUpdate(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Opportunities + "OpportunityHistory"), "UpdateRejectedOpportunities", "System.Void");

    private static void PatchOpportunities(ModuleDefinition module)
    {
        MethodReference Count(TypeReference t) => new("get_Count", module.TypeSystem.Int32, t) { HasThis = true };
        var method = OpportunityUpdate(module);
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var allocations = code.First(i => i.OpCode == OpCodes.Newobj);
        var travel = method.DeclaringType.Fields.Single(f => f.Name == "mOppsRemovedDuringTravelBecauseOfNullSourceOrTarget");
        var history = code.Single(i => i.Operand == RejectionUpdate(module)).Previous.Previous.Previous.Previous;
        if (code.TakeWhile(i => i.Operand != travel).Count(i => i.OpCode == OpCodes.Newobj) != 7 ||
            history.OpCode != OpCodes.Ldarg || !Calls(history.Next, method.DeclaringType.FullName, "get_Actor") ||
            !code.Any(i => Calls(i, method.DeclaringType.BaseType.FullName, "get_List")))
            throw new InvalidDataException("Unexpected opportunity update loop.");
        // Both flags have been initialized to false. Travel callbacks can add
        // opportunities, so keep the original path if either collection has work.
        var il = body.GetILProcessor();
        il.InsertBefore(allocations, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(allocations, il.Create(OpCodes.Ldfld, travel));
        il.InsertBefore(allocations, il.Create(OpCodes.Callvirt, Count(travel.FieldType)));
        il.InsertBefore(allocations, il.Create(OpCodes.Brtrue, allocations));
        il.InsertBefore(allocations, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(allocations, il.Create(OpCodes.Call, Count(method.DeclaringType.BaseType)));
        il.InsertBefore(allocations, il.Create(OpCodes.Brfalse, history));
        body.OptimizeMacros();

        body = RejectionUpdate(module).Body;
        body.SimplifyMacros();
        var rejected = body.Method.DeclaringType.Fields.Single(f => f.Name == "mUserRejectedOpportunities");
        var first = body.Instructions.First();
        var end = body.Instructions.Last();
        if (first.OpCode != OpCodes.Newobj || end.OpCode != OpCodes.Ret)
            throw new InvalidDataException("Unexpected rejected opportunity snapshot.");
        il = body.GetILProcessor();
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld, rejected));
        il.InsertBefore(first, il.Create(OpCodes.Callvirt, Count(rejected.FieldType)));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, end));
        body.OptimizeMacros();
    }

    private static string NativePlanName(string name) =>
        name == "ReplanFromPoint" ? "Route_ReplanFromPosition" : "Route_" + name;

    private static IEnumerable<MethodDefinition> PlanMethods(ModuleDefinition module)
    {
        var type = module.GetType(Planner);
        const string result = "Sims3.SimIFace.RoutePlanResult";
        const string vector = "Sims3.SimIFace.Vector3";
        yield return InstanceMethod(type, "Plan", result);
        yield return InstanceMethod(type, "PlanFromPoint", result, vector);
        yield return InstanceMethod(type, "Replan", result);
        yield return InstanceMethod(type, "ReplanFromPoint", result, vector);
    }

    // ScriptCore cannot reference GameplaySystems. Both already use the CLR 2
    // AppDomain registry. Publish two Predicate<Route> delegates per world, once.
    private static GenericInstanceType PlanPredicate(ModuleDefinition module, TypeReference route)
    {
        var type = new TypeReference("System", "Predicate`1", module, module.TypeSystem.CoreLibrary);
        type.GenericParameters.Add(new GenericParameter("T", type));
        var predicate = new GenericInstanceType(type);
        predicate.GenericArguments.Add(route);
        return predicate;
    }

    private static MethodReference Member(ModuleDefinition module, string type, string name) =>
        module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.DeclaringType.FullName == type && m.Name == name);

    private static void PatchPlanner(ModuleDefinition module)
    {
        var type = module.GetType(Planner);
        var result = type.Fields.Single(f => f.Name == "mRoutePlanResult");
        var predicate = PlanPredicate(module, type.BaseType);
        var callbacks = new ArrayType(predicate);
        var invoke = new MethodReference("Invoke", module.TypeSystem.Boolean, predicate) { HasThis = true };
        invoke.Parameters.Add(new ParameterDefinition(predicate.ElementType.GenericParameters[0]));
        var domain = Member(module, "System.AppDomain", "get_CurrentDomain");
        var get = Member(module, "System.AppDomain", "GetData");
        // The registry is shared with other scripts. Treat a malformed pair as
        // absent on both the lookup and recording paths.
        var resolve = new MethodDefinition("CoreBridge_GetPlanCallbacks",
            MethodAttributes.Private | MethodAttributes.Static, callbacks);
        type.Methods.Add(resolve);
        var reader = resolve.Body.GetILProcessor();
        var pairLocal = new VariableDefinition(callbacks);
        resolve.Body.Variables.Add(pairLocal);
        var unavailable = reader.Create(OpCodes.Ldnull);
        reader.Emit(OpCodes.Call, domain);
        reader.Emit(OpCodes.Ldstr, PlanKey);
        reader.Emit(OpCodes.Callvirt, get);
        reader.Emit(OpCodes.Isinst, callbacks);
        reader.Emit(OpCodes.Stloc, pairLocal);
        reader.Emit(OpCodes.Ldloc, pairLocal);
        reader.Emit(OpCodes.Brfalse, unavailable);
        reader.Emit(OpCodes.Ldloc, pairLocal);
        reader.Emit(OpCodes.Ldlen);
        reader.Emit(OpCodes.Conv_I4);
        reader.Emit(OpCodes.Ldc_I4_2);
        reader.Emit(OpCodes.Bne_Un, unavailable);
        for (int index = 0; index < 2; index++)
        {
            reader.Emit(OpCodes.Ldloc, pairLocal);
            reader.Emit(OpCodes.Ldc_I4, index);
            reader.Emit(OpCodes.Ldelem_Ref);
            reader.Emit(OpCodes.Brfalse, unavailable);
        }
        reader.Emit(OpCodes.Ldloc, pairLocal);
        reader.Emit(OpCodes.Ret);
        reader.Append(unavailable);
        reader.Emit(OpCodes.Ret);
        resolve.Body.OptimizeMacros();
        var gate = new MethodDefinition(PlanGate, MethodAttributes.Private | MethodAttributes.HideBySig,
            module.TypeSystem.Boolean);
        gate.Parameters.Add(new ParameterDefinition(callbacks));
        type.Methods.Add(gate);
        var g = gate.Body.GetILProcessor();
        var pass = g.Create(OpCodes.Ldc_I4_0);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Brfalse, pass);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldc_I4_0);
        g.Emit(OpCodes.Ldelem_Ref);
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Callvirt, invoke);
        g.Emit(OpCodes.Brfalse, pass);
        // Mirror the engine's invalid-destination return, without permanently
        // marking the destination invalid or leaving a previous success in PlanResult.
        var abort = type.Methods.Single(m => m.Name == "IsDestObjectInvalid").Body.Instructions
            .Single(i => i.Operand is FieldReference { Name: "mType" });
        if (abort.Previous.OpCode != OpCodes.Ldc_I4_3)
            throw new InvalidDataException("Unexpected FailedBecausePlannerAborted value.");
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Ldflda, result);
        g.Emit(OpCodes.Initobj, result.FieldType);
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Ldflda, result);
        g.Emit(OpCodes.Ldc_I4_3);
        g.Emit(OpCodes.Stfld, (FieldReference)abort.Operand);
        g.Emit(OpCodes.Ldc_I4_1);
        g.Emit(OpCodes.Ret);
        g.Append(pass);
        g.Emit(OpCodes.Ret);
        foreach (var method in PlanMethods(module))
        {
            var body = method.Body;
            body.SimplifyMacros();
            var il = body.GetILProcessor();
            var code = body.Instructions;
            var valid = code.Single(i => Calls(i, Planner, "IsDestObjectInvalid")).Next;
            var tail = code.Last().Previous.Previous;
            if (valid.OpCode != OpCodes.Brfalse || valid.Operand is not Instruction original ||
                valid.Next.Next.Operand != result || tail.Next.Operand != result ||
                code.Count(i => Calls(i, Planner, NativePlanName(method.Name))) != 1)
                throw new InvalidDataException($"Unexpected route flow in {method.Name}.");
            var pair = new VariableDefinition(callbacks);
            body.Variables.Add(pair);
            var read = il.Create(OpCodes.Call, resolve);
            valid.Operand = read;
            il.InsertBefore(original, read);
            il.InsertBefore(original, il.Create(OpCodes.Stloc, pair));
            il.InsertBefore(original, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(original, il.Create(OpCodes.Ldloc, pair));
            il.InsertBefore(original, il.Create(OpCodes.Call, gate));
            il.InsertBefore(original, il.Create(OpCodes.Brtrue, valid.Next));

            // Record only real attempts, after the original houseboat/station
            // callbacks had a chance to repair the result. Cache hits bypass both.
            var load = tail.Next;
            tail.OpCode = OpCodes.Ldloc;
            tail.Operand = pair;
            var done = il.Create(OpCodes.Ldarg_0);
            il.InsertBefore(load, il.Create(OpCodes.Brfalse, done));
            il.InsertBefore(load, il.Create(OpCodes.Ldloc, pair));
            il.InsertBefore(load, il.Create(OpCodes.Ldc_I4_1));
            il.InsertBefore(load, il.Create(OpCodes.Ldelem_Ref));
            il.InsertBefore(load, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(load, il.Create(OpCodes.Callvirt, invoke));
            il.InsertBefore(load, il.Create(OpCodes.Pop));
            il.InsertBefore(load, done);
            body.OptimizeMacros();
        }
    }

    private static void PatchPlanHistory(ModuleDefinition module)
    {
        var component = module.GetType(Routing);
        var route = RouteFailure(module).Parameters[0].ParameterType;
        var history = EmitPlanHistory(module, component, route);
        var predicate = PlanPredicate(module, route);
        var ctor = new MethodReference(".ctor", module.TypeSystem.Void, predicate) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
        ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.IntPtr));
        var domain = Member(module, "System.AppDomain", "get_CurrentDomain");
        var set = Member(module, "System.AppDomain", "SetData");
        var startup = component.Methods.Single(m => m.Name == "SimStartup").Body;
        var il = startup.GetILProcessor();
        var ret = startup.Instructions.Last();
        void Add(Instruction i) => il.InsertBefore(ret, i);
        Add(il.Create(OpCodes.Call, domain));
        Add(il.Create(OpCodes.Ldstr, PlanKey));
        Add(il.Create(OpCodes.Ldc_I4_2));
        Add(il.Create(OpCodes.Newarr, predicate));
        foreach (bool completed in new[] { false, true })
        {
            var callback = new MethodDefinition(completed ? "CoreBridge_RecordPlan" : PlanGate,
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
            callback.Parameters.Add(new ParameterDefinition(route));
            component.Methods.Add(callback);
            var cb = callback.Body.GetILProcessor();
            cb.Emit(OpCodes.Ldarg_0);
            cb.Emit(completed ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            cb.Emit(OpCodes.Call, history);
            cb.Emit(OpCodes.Ret);
            Add(il.Create(OpCodes.Dup));
            Add(il.Create(completed ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
            Add(il.Create(OpCodes.Ldnull));
            Add(il.Create(OpCodes.Ldftn, callback));
            Add(il.Create(OpCodes.Newobj, ctor));
            Add(il.Create(OpCodes.Stelem_Ref));
            if (!completed) PatchGoHomeRetries(module, callback);
        }
        Add(il.Create(OpCodes.Callvirt, set));
        var shutdown = component.Methods.Single(m => m.Name == "SimShutdown").Body;
        var end = shutdown.Instructions.Last();
        var exit = shutdown.GetILProcessor();
        exit.InsertBefore(end, exit.Create(OpCodes.Call, domain));
        exit.InsertBefore(end, exit.Create(OpCodes.Ldstr, PlanKey));
        exit.InsertBefore(end, exit.Create(OpCodes.Ldnull));
        exit.InsertBefore(end, exit.Create(OpCodes.Callvirt, set));
    }

    private static MethodDefinition EmitPlanHistory(ModuleDefinition module, TypeDefinition component, TypeReference route)
    {
        // Two bounded areas per follower allow alternating retries without retaining
        // any actor, route or lot references. A hit never advances either timestamp.
        var slots = Enumerable.Range(0, 2).Select(n => new
        {
            Count = Transient(component, $"PlanFailures{n}", module.TypeSystem.Int32),
            Since = Transient(component, $"PlanSince{n}", module.TypeSystem.Int64),
            Point = Transient(component, $"PlanPoint{n}", Member(module, SimRoute, "GetApproximateOriginalDestination").ReturnType)
        }).ToArray();
        var actorId = Transient(component, "PlanFollower", module.TypeSystem.UInt64);
        var method = new MethodDefinition(PlanHistory, MethodAttributes.Static | MethodAttributes.Private,
            module.TypeSystem.Boolean);
        method.Parameters.Add(new ParameterDefinition(route));
        method.Parameters.Add(new ParameterDefinition(module.TypeSystem.Boolean)); // completed
        component.Methods.Add(method);
        var body = method.Body;
        body.InitLocals = true;
        var il = body.GetILProcessor();
        VariableDefinition Local(TypeReference t)
        {
            var v = new VariableDefinition(t);
            body.Variables.Add(v);
            return v;
        }
        var sim = module.GetType(Sim);
        var follower = Member(module, SimRoute, "get_Follower");
        var result = Member(module, SimRoute, "get_PlanResult");
        var proxy = Local(follower.ReturnType);
        var actor = Local(sim);
        var state = Local(component);
        var id = Local(module.TypeSystem.UInt64);
        var point = Local(slots[0].Point.FieldType);
        var delta = Local(point.VariableType);
        var now = Local(module.TypeSystem.Int64);
        var plan = Local(result.ReturnType);
        var success = Local(module.TypeSystem.Boolean);
        var pass = il.Create(OpCodes.Ldc_I4_0);
        var clear = il.Create(OpCodes.Nop);
        var read = il.Create(OpCodes.Nop);
        var value = module.GetMemberReferences().OfType<FieldReference>()
            .Single(f => f.DeclaringType.FullName == "Sims3.SimIFace.ObjectGuid" && f.Name == "mValue");
        void Load(FieldDefinition f)
        {
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldfld, f);
        }
        void Reset(FieldDefinition f)
        {
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stfld, f);
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, pass);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, follower);
        il.Emit(OpCodes.Stloc, proxy);
        il.Emit(OpCodes.Ldloc, proxy);
        il.Emit(OpCodes.Brfalse, pass);
        il.Emit(OpCodes.Ldloc, proxy);
        il.Emit(OpCodes.Callvirt, Member(module, "Sims3.SimIFace.IScriptProxy", "get_Target"));
        il.Emit(OpCodes.Isinst, sim);
        il.Emit(OpCodes.Stloc, actor);
        il.Emit(OpCodes.Ldloc, actor);
        il.Emit(OpCodes.Brfalse, pass);
        il.Emit(OpCodes.Ldloc, actor);
        il.Emit(OpCodes.Callvirt, InstanceMethod(sim, "get_SimRoutingComponent", Routing));
        il.Emit(OpCodes.Stloc, state);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Brfalse, pass);
        Load(component.Fields.Single(f => f.Name == "mOwnerSim"));
        il.Emit(OpCodes.Ldloc, actor);
        il.Emit(OpCodes.Bne_Un, pass);
        // With no recorded failures a lookup cannot block. Always check the
        // completed attempt, since it may need to create the first slot.
        var checkActor = il.Create(OpCodes.Ldloc, actor);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brtrue, checkActor);
        Load(slots[0].Count);
        Load(slots[1].Count);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Brfalse, pass);
        il.Append(checkActor);
        il.Emit(OpCodes.Call, IndependentNpc(module));
        il.Emit(OpCodes.Brfalse, clear);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, Member(module, SimRoute, "GetGangwayRouteState"));
        il.Emit(OpCodes.Brtrue, pass); // never suppress an in-progress gangway fixup
        il.Emit(OpCodes.Ldloc, actor);
        il.Emit(OpCodes.Callvirt, InstanceMethod(module.GetType(Gameplay + "Abstracts.ScriptObject"),
            "get_ObjectId", "Sims3.SimIFace.ObjectGuid"));
        il.Emit(OpCodes.Ldfld, value);
        il.Emit(OpCodes.Stloc, id);
        il.Emit(OpCodes.Ldloc, id);
        il.Emit(OpCodes.Brfalse, clear);
        Load(actorId);
        il.Emit(OpCodes.Ldloc, id);
        il.Emit(OpCodes.Beq, read);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldloc, id);
        il.Emit(OpCodes.Stfld, actorId);
        foreach (var slot in slots) Reset(slot.Count);
        il.Append(read);
        var inspect = il.Create(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse, inspect);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, result);
        il.Emit(OpCodes.Stloc, plan);
        il.Emit(OpCodes.Ldloca, plan);
        il.Emit(OpCodes.Call, Member(module, result.ReturnType.FullName, "Succeeded"));
        il.Emit(OpCodes.Stloc, success);
        il.Emit(OpCodes.Ldloc, success);
        il.Emit(OpCodes.Brfalse, inspect);
        Load(slots[0].Count);
        Load(slots[1].Count);
        il.Emit(OpCodes.Or);
        il.Emit(OpCodes.Brfalse, pass);
        il.Append(inspect);
        il.Emit(OpCodes.Callvirt, Member(module, SimRoute, "GetApproximateOriginalDestination"));
        il.Emit(OpCodes.Stloc, point);
        var vector = point.VariableType.FullName;
        var length = Member(module, vector, "LengthSqr");
        var subtract = module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.DeclaringType.FullName == vector && m.Name == "op_Subtraction" &&
            m.Parameters[1].ParameterType.FullName == vector);
        GuardDestination(il, point, pass);
        il.Emit(OpCodes.Call, SimulatorCall(module, "TicksElapsed", "System.Int64"));
        il.Emit(OpCodes.Stloc, now);
        foreach (var slot in slots)
        {
            var next = il.Create(OpCodes.Nop);
            var expire = il.Create(OpCodes.Nop);
            var hit = il.Create(OpCodes.Ldc_I4_1);
            var increment = il.Create(OpCodes.Ldarg_1);
            var age = Local(module.TypeSystem.Int64);
            Load(slot.Count);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, now);
            Load(slot.Since);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Stloc, age);
            il.Emit(OpCodes.Ldloc, age);
            il.Emit(OpCodes.Ldc_I8, (long)StormWindowTicks);
            il.Emit(OpCodes.Bgt_Un, expire);
            il.Emit(OpCodes.Ldloc, point);
            Load(slot.Point);
            il.Emit(OpCodes.Call, subtract);
            il.Emit(OpCodes.Stloc, delta);
            il.Emit(OpCodes.Ldloca, delta);
            il.Emit(OpCodes.Call, length);
            il.Emit(OpCodes.Ldc_R4, 64f); // radius 8, anchored at the first failure
            il.Emit(OpCodes.Bgt_Un, next);
            il.Emit(OpCodes.Ldloc, success);
            il.Emit(OpCodes.Brtrue, expire);
            Load(slot.Count);
            il.Emit(OpCodes.Ldc_I4, StormThreshold);
            il.Emit(OpCodes.Blt, increment);
            il.Emit(OpCodes.Ldloc, age);
            il.Emit(OpCodes.Ldc_I8, (long)StormSleepTicks);
            il.Emit(OpCodes.Blt, hit);
            il.Emit(OpCodes.Br, expire);
            il.Append(hit);
            il.Emit(OpCodes.Ret);
            il.Append(increment);
            il.Emit(OpCodes.Brfalse, pass);
            il.Emit(OpCodes.Ldloc, state);
            Load(slot.Count);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stfld, slot.Count);
            Load(slot.Count);
            il.Emit(OpCodes.Ldc_I4, StormThreshold);
            il.Emit(OpCodes.Blt, pass);
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldloc, now);
            il.Emit(OpCodes.Stfld, slot.Since);
            il.Emit(OpCodes.Br, pass);
            il.Append(expire);
            Reset(slot.Count);
            il.Append(next);
        }
        // Record a new failed area in an empty slot, otherwise evict the oldest.
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Brfalse, pass);
        il.Emit(OpCodes.Ldloc, success);
        il.Emit(OpCodes.Brtrue, pass);
        var first = il.Create(OpCodes.Nop);
        var second = il.Create(OpCodes.Nop);
        Load(slots[0].Count);
        il.Emit(OpCodes.Brfalse, first);
        Load(slots[1].Count);
        il.Emit(OpCodes.Brfalse, second);
        Load(slots[0].Since);
        Load(slots[1].Since);
        il.Emit(OpCodes.Bgt, second);
        for (int n = 0; n < slots.Length; n++)
        {
            il.Append(n == 0 ? first : second);
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Stfld, slots[n].Count);
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldloc, now);
            il.Emit(OpCodes.Stfld, slots[n].Since);
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldloc, point);
            il.Emit(OpCodes.Stfld, slots[n].Point);
            il.Emit(OpCodes.Br, pass);
        }
        il.Append(clear);
        foreach (var slot in slots) Reset(slot.Count);
        il.Append(pass);
        il.Emit(OpCodes.Ret);
        body.OptimizeMacros();
        return method;
    }

    private static void PatchGoHomeRetries(ModuleDefinition module, MethodDefinition gate)
    {
        var body = InstanceMethod(module.GetType(Gameplay + "Core.GoHome"), "Run", "System.Boolean").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var attempts = code.Where(i => Calls(i, Sim, "DoRouteWithFollowers")).ToArray();
        var cancelled = code.Single(i => Calls(i, Sim, "HasExitReason")).Next;
        if (attempts.Length != 3 || cancelled.OpCode != OpCodes.Brfalse ||
            cancelled.Operand is not Instruction retry || attempts[2].Next.OpCode != OpCodes.Brfalse ||
            attempts[2].Next.Operand is not Instruction failed)
            throw new InvalidDataException("Unexpected GoHome retry flow.");
        var actor = (FieldReference)attempts[0].Previous.Previous.Previous.Previous.Operand;
        var route = (VariableDefinition)attempts[0].Previous.Previous.Previous.Operand;
        var il = body.GetILProcessor();
        var start = il.Create(OpCodes.Ldarg_0);
        cancelled.Operand = start;
        void Add(Instruction i) => il.InsertBefore(retry, i);
        Add(start);
        Add(il.Create(OpCodes.Ldfld, (FieldReference)attempts[0].Previous.Operand));
        Add(il.Create(OpCodes.Brtrue, retry));
        Add(il.Create(OpCodes.Ldarg_0));
        Add(il.Create(OpCodes.Ldfld, actor));
        Add(il.Create(OpCodes.Call, IndependentNpc(module)));
        Add(il.Create(OpCodes.Brfalse, retry));
        Add(il.Create(OpCodes.Ldloc, route));
        Add(il.Create(OpCodes.Call, gate));
        Add(il.Create(OpCodes.Brtrue, failed));
        body.OptimizeMacros();
    }

    private static MethodDefinition MoveToPort(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Gameplay + "Objects.Island.Helm/MoveToPort"), "Run", "System.Boolean");

    private static void PatchLeavePort(ModuleDefinition module)
    {
        var body = MoveToPort(module).Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var leave = InstanceMethod(module.GetType(Houseboat), "LeavePort", "System.Boolean", Sim);
        var pop = body.Instructions.Single(i => i.Operand == leave).Next;
        if (pop.OpCode != OpCodes.Pop || !Calls(pop.Next.Next.Next, Houseboat, "SetPortGangway"))
            throw new InvalidDataException("Expected ignored LeavePort result before SetPortGangway.");

        // The existing non-docked branch targets this same success instruction.
        var success = pop.Next;
        pop.OpCode = OpCodes.Brtrue;
        pop.Operand = success;
        var interaction = module.GetType(Interactions + "InteractionInstance");
        var end = InstanceMethod(interaction, "EndCommodityUpdates", "System.Void", "System.Boolean");
        var exit = InstanceMethod(interaction, "StandardExit", "System.Void", "System.Boolean", "System.Boolean");
        il.InsertBefore(success, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Call, end));
        il.InsertBefore(success, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Call, exit));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    private static Instruction BoatSkipResult(ModuleDefinition module)
    {
        var skip = module.GetType(Gameplay + "Core.Terrain").Methods.Single(m =>
            m.Name == "ShouldSkipTurnJigChecks" && m.IsStatic && m.HasBody &&
            m.ReturnType.MetadataType == MetadataType.Boolean && m.Parameters.Count == 2 &&
            m.Parameters[0].ParameterType.FullName == Sim && m.Parameters[1].ParameterType.MetadataType == MetadataType.Boolean);
        var branch = skip.Body.Instructions.Single(i => i.OpCode == OpCodes.Isinst &&
            ((TypeReference)i.Operand).FullName == Gameplay + "Objects.Vehicles.SittingInBoat").Next;
        if (branch.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) ||
            (branch.Next.Next.OpCode != OpCodes.Ret && branch.Next.Next.Next.OpCode != OpCodes.Ret))
            throw new InvalidDataException("Unexpected SittingInBoat branch.");
        return branch.Next;
    }

    private static MethodDefinition Reactions(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Lot), "UpdateReactions", "System.Void", "System.Single", "System.Boolean");

    private static MethodDefinition Pulse(ModuleDefinition module) =>
        InstanceMethod(module.GetType(Broadcaster), "PulseSims", "System.Void", "System.Single", "System.Boolean");

    private static void PatchLotReactions(ModuleDefinition module)
    {
        var body = Reactions(module).Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var array = code.Single(i => i.Operand is MethodReference { Name: "ToArray" });
        var list = ((MethodReference)array.Operand).DeclaringType;
        var count = (MethodReference)code.Single(i => Calls(i, list.FullName, "get_Count")).Operand;
        var item = module.GetMemberReferences().OfType<MethodReference>()
            .Single(m => m.Name == "get_Item" && m.DeclaringType.FullName == list.FullName);
        var reactions = code.Single(i => i.Operand is FieldReference { Name: "mReactions" });

        // Lot.Simulate already checks mBroadcastersWithSims in partial simulation.
        // Guard only the full call, after updating mLastTime and before the EP7 work.
        var loop = InstanceMethod(module.GetType(Lot), "Simulate", "System.Void").Body;
        loop.SimplifyMacros();
        var call = loop.Instructions.Single(i => Calls(i, Lot, "UpdateReactions") &&
            i.Previous.OpCode == OpCodes.Ldc_I4 && (int)i.Previous.Operand == 1);
        var start = call.Previous.Previous.Previous;
        var outer = loop.GetILProcessor();
        outer.InsertBefore(start, outer.Create(OpCodes.Ldarg_0));
        outer.InsertBefore(start, outer.Create(OpCodes.Ldfld, (FieldReference)reactions.Previous.Operand));
        outer.InsertBefore(start, outer.Create(OpCodes.Ldfld, (FieldReference)reactions.Operand));
        outer.InsertBefore(start, outer.Create(OpCodes.Callvirt, count));
        outer.InsertBefore(start, outer.Create(OpCodes.Brfalse, call.Next));
        loop.OptimizeMacros();

        // UpdateReactions already returns for Count == 0. For one item a scalar
        // snapshot is sufficient even when the callback removes or adds broadcasters.
        var load = array.Previous;
        var storeItem = code.Single(i => i.OpCode == OpCodes.Ldelem_Ref).Next;
        var increment = code.Single(i => Calls(i, Broadcaster, "Simulate")).Next;
        var cleanup = code.Single(i => i.OpCode == OpCodes.Blt).Next;
        if (load.Operand is not VariableDefinition selected || array.Next.Operand is not VariableDefinition snapshot ||
            storeItem.OpCode != OpCodes.Stloc || increment.OpCode != OpCodes.Ldloc)
            throw new InvalidDataException("Unexpected Lot.UpdateReactions snapshot loop.");

        var il = body.GetILProcessor();
        il.InsertBefore(load, il.Create(OpCodes.Ldloc, selected));
        il.InsertBefore(load, il.Create(OpCodes.Callvirt, count));
        il.InsertBefore(load, il.Create(OpCodes.Ldc_I4_1));
        il.InsertBefore(load, il.Create(OpCodes.Bne_Un, load));
        il.InsertBefore(load, il.Create(OpCodes.Ldnull));
        il.InsertBefore(load, il.Create(OpCodes.Stloc, snapshot));
        il.InsertBefore(load, il.Create(OpCodes.Ldloc, selected));
        il.InsertBefore(load, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(load, il.Create(OpCodes.Callvirt, item));
        il.InsertBefore(load, il.Create(OpCodes.Br, storeItem));

        // All continuations, including invalid/expired entries, target increment.
        var index = (VariableDefinition)increment.Operand;
        increment.Operand = snapshot;
        var test = il.Create(OpCodes.Brfalse, cleanup);
        il.InsertAfter(increment, test);
        il.InsertAfter(test, il.Create(OpCodes.Ldloc, index));
        body.OptimizeMacros();
    }

    private static void PatchIdlePulse(ModuleDefinition module)
    {
        var method = Pulse(module);
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var refresh = body.Instructions.Single(i => Calls(i, Broadcaster, "GetInRadiusSims")).Next;
        var draw = body.Instructions.Single(i => Calls(i, Broadcaster, "DrawDebug")).Previous.Previous.Previous;
        if (refresh.OpCode != OpCodes.Stfld || refresh.Operand is not FieldReference { Name: "mInRadiusSims" } radius)
            throw new InvalidDataException("Unexpected PulseSims refresh.");
        var considered = method.DeclaringType.Fields.Single(f => f.Name == "SimsAlreadyConsidered");
        var reacting = InstanceMethod(method.DeclaringType, "get_NumSimsReacting", "System.Int32");
        var copy = refresh.Next;
        // A prior empty radius is not evidence of current emptiness. Refresh first;
        // retain partial batches, exit callbacks and destroyed-Sim cleanup.
        // GetInRadiusSims can run virtual RoomCheck. Dispose clears the dictionary.
        il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(copy, il.Create(OpCodes.Ldfld, considered));
        il.InsertBefore(copy, il.Create(OpCodes.Brfalse, body.Instructions.Last()));
        foreach (var field in new FieldReference[] { radius, considered })
        {
            var count = new MethodReference("get_Count", module.TypeSystem.Int32, field.FieldType) { HasThis = true };
            il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(copy, il.Create(OpCodes.Ldfld, field));
            il.InsertBefore(copy, il.Create(OpCodes.Callvirt, count));
            il.InsertBefore(copy, il.Create(OpCodes.Brtrue, copy));
        }
        il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(copy, il.Create(OpCodes.Call, reacting));
        il.InsertBefore(copy, il.Create(OpCodes.Brfalse, draw));
        body.OptimizeMacros();
    }

    private static void PatchLowLod(ModuleDefinition module, uint ticks, bool jitter)
    {
        const string sim = Gameplay + "Actors.Sim";
        var type = module.GetType(Gameplay + "Actors.SimUpdate");
        var body = InstanceMethod(type, "Simulate", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var high = code.Single(i => Calls(i, Autonomy + "Autonomy", "get_IsRunningHighLODSimulation"));
        var activeBranch = code.Single(i => Calls(i, sim, "get_IsActiveSim")).Next;
        var sleeps = code.Where(i => Calls(i, "Sims3.SimIFace.Simulator", "Sleep")).ToArray();
        if (high.Next.OpCode != OpCodes.Brfalse || activeBranch.OpCode != OpCodes.Brfalse ||
            sleeps.Length != 2 || activeBranch.Operand != sleeps[1].Previous ||
            sleeps[1].Previous.OpCode != OpCodes.Ldloc ||
            sleeps[1].Previous.Operand is not VariableDefinition delay ||
            delay.VariableType.MetadataType != MetadataType.UInt32)
            throw new InvalidDataException("Unexpected SimUpdate sleep branches.");

        var simField = type.Fields.Single(f => f.Name == "mSim" && f.FieldType.FullName == sim);
        var routing = (MethodReference)code.Single(i => Calls(i, sim, "get_IsRouting")).Operand;
        var isHigh = new VariableDefinition(module.TypeSystem.Boolean);
        body.Variables.Add(isHigh);
        var il = body.GetILProcessor();
        // Save the original decision on every iteration, including HighLOD over quota.
        var lodBranch = high.Next;
        il.InsertBefore(lodBranch, il.Create(OpCodes.Dup));
        il.InsertBefore(lodBranch, il.Create(OpCodes.Stloc, isHigh));

        var loadDelay = sleeps[1].Previous;
        var guard = il.Create(OpCodes.Ldloc, isHigh);
        activeBranch.Operand = guard;
        il.InsertBefore(loadDelay, guard);
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldloc, delay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Call, IndependentNpc(module)));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brfalse, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Callvirt, routing));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, unchecked((int)ticks)));
        if (jitter)
        {
            // A fixed per-actor offset still collapses into two groups at +10 ticks/frame.
            // Mix the iteration's tick with the GUID, without touching the simulation RNG.
            var tick = (VariableDefinition)code.First(i => Calls(i, Simulator, "TicksElapsed")).Next.Operand;
            var id = InstanceMethod(module.GetType(Gameplay + "Abstracts.ScriptObject"), "get_ObjectId",
                "Sims3.SimIFace.ObjectGuid");
            var value = module.GetMemberReferences().OfType<FieldReference>().Single(f =>
                f.DeclaringType.FullName == id.ReturnType.FullName && f.Name == "mValue");
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Callvirt, id));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, value));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldloc, tick));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Xor));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I8, unchecked((long)0x9E3779B97F4A7C15UL)));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Mul));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, 32));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Shr_Un));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Conv_U4));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, (int)Math.Min(JitterRange, 1L + uint.MaxValue - ticks)));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Rem_Un));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Add));
        }
        il.InsertBefore(loadDelay, il.Create(OpCodes.Stloc, delay));
        body.OptimizeMacros();
    }

    private static void PatchMotiveLerp(ModuleDefinition module)
    {
        var type = module.GetType(Autonomy + "Motives");
        var method = InstanceMethod(type, "UpdateMotiveLerp", "System.Void", "System.Single");
        var field = type.Fields.Single(f => f.Name == "mMotives");
        var motive = module.GetType(Autonomy + "Motive");
        var update = InstanceMethod(motive, "UpdateMotiveLerp", "System.Void", "System.Single");
        var kind = module.GetType(Autonomy + "CommodityKind");
        string[] names = { "Bladder", "Hunger", "Energy", "Hygiene", "Fun", "Social",
            "MagicFatigue", "VampireThirst", "AlienBrainPower", "MermaidDermalHydration", "AuraPower" };
        var keys = names.Select(name => (int)kind.Fields.Single(f => f.Name == name).Constant).ToArray();
        if (keys.Distinct().Count() != keys.Length)
            throw new InvalidDataException("Duplicate motive keys.");

        // Reuse the closed Dictionary<int,Motive> member reference from the CLR 2 image.
        var getValue = InstanceMethod(type, "GetValue", "System.Single", kind.FullName);
        var lookup = (MethodReference)getValue.Body.Instructions
            .Single(i => Calls(i, field.FieldType.FullName, "TryGetValue")).Operand;
        // The old finally disposes only the discarded list enumerator.
        var body = new MethodBody(method) { InitLocals = true };
        var item = new VariableDefinition(motive);
        var table = new VariableDefinition(field.FieldType);
        body.Variables.Add(item);
        body.Variables.Add(table);
        var il = body.GetILProcessor();
        var done = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, table);
        il.Emit(OpCodes.Ldloc, table);
        il.Emit(OpCodes.Brfalse, done);
        var load = il.Create(OpCodes.Ldloc, table);
        foreach (int key in keys)
        {
            il.Append(load);
            var next = key == keys[^1] ? done : il.Create(OpCodes.Ldloc, table);
            il.Emit(OpCodes.Ldc_I4, key);
            il.Emit(OpCodes.Ldloca, item);
            il.Emit(OpCodes.Callvirt, lookup);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, update);
            load = next;
        }
        il.Append(done);
        body.OptimizeMacros();
        method.Body = body;
    }

    private static void PatchRainHail(ModuleDefinition module)
    {
        const string iop = Autonomy + "InteractionObjectPair";
        const string seasons = Gameplay + "Seasons.SeasonsManager";
        var method = InstanceMethod(module.GetType(Autonomy + "Autonomy"), "CalculateScoreForObjectInteraction",
            "System.Single", iop, Autonomy + "ScoreDebugInfo&");
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var shelter = code.Single(i => Calls(i, seasons, "IsShelteredFromPrecipitation") &&
            ((MethodReference)i.Operand).Parameters.Count == 2);
        var plain = (MethodReference)code.Single(i => Calls(i, seasons, "IsShelteredFromPrecipitation") &&
            ((MethodReference)i.Operand).Parameters.Count == 1).Operand;
        var getter = code.TakeWhile(i => i != shelter).Last(i => Calls(i, iop, "get_InteractionDefinition"));
        var original = getter.Previous.Previous;
        if (!method.Parameters[1].IsOut || !Calls(shelter.Previous, Interactions + "InteractionDefinition", "CreateInstance") ||
            original.OpCode != OpCodes.Ldloc || original.Operand is not VariableDefinition target ||
            target.VariableType.FullName != plain.Parameters[0].ParameterType.FullName ||
            shelter.Next.OpCode != OpCodes.Brtrue)
            throw new InvalidDataException("Unexpected precipitation scoring expression.");

        // Only sealed definitions with the default factory and side-effect-free
        // derived initializers on this build. TerrainInteraction copies hit/destination.
        string[] audited =
        {
            "Core.Terrain/CatFishHere", "Core.Terrain/DogPeeHere", "Core.Terrain/CatPeeHere",
            "Objects.Gardening.DroopingFlower/CollectDew", "Core.Mailbox/WriteLoveLetterMailboxInteraction",
            "Objects.Bookshelf_ReadSomething", "Objects.Bookshelf_GetBook",
            "ObjectComponents.ComeAndSeeComponent/ComeAndSee", "Actors.Sim/TraitInteractions"
        };
        var il = body.GetILProcessor();
        var indoor = module.GetType(Gameplay + "Interfaces.ICanCountAsBeingIndoors");
        var getDefinition = (MethodReference)getter.Operand;
        var definition = new VariableDefinition(getDefinition.ReturnType);
        body.Variables.Add(definition);
        var eligible = il.Create(OpCodes.Ldarg_0);
        void Insert(Instruction instruction) => il.InsertBefore(original, instruction);

        // The original weather, search, outside and non-Sim guards dominate this point.
        Insert(il.Create(OpCodes.Ldloc, target));
        Insert(il.Create(OpCodes.Isinst, indoor));
        Insert(il.Create(OpCodes.Brtrue, original));
        Insert(il.Create(OpCodes.Ldarg_1));
        Insert(il.Create(OpCodes.Callvirt, getDefinition));
        Insert(il.Create(OpCodes.Stloc, definition));
        foreach (string name in audited)
        {
            var type = module.GetType(Gameplay + name + "/Definition");
            if (!type.IsSealed || type.BaseType is not GenericInstanceType factory)
                throw new InvalidDataException($"Unexpected interaction definition: {name}.");
            var next = il.Create(OpCodes.Nop);
            Insert(il.Create(OpCodes.Ldloc, definition));
            Insert(il.Create(OpCodes.Isinst, type));
            Insert(il.Create(OpCodes.Brfalse, next));
            // Preserve the original generic Init cast/failure for incompatible targets.
            Insert(il.Create(OpCodes.Ldloc, target));
            Insert(il.Create(OpCodes.Isinst, factory.GenericArguments[1]));
            Insert(il.Create(OpCodes.Brtrue, eligible));
            Insert(il.Create(OpCodes.Br, original));
            Insert(next);
        }
        Insert(il.Create(OpCodes.Br, original));
        // Only pay for the NPC check on an audited factory/target match.
        Insert(eligible);
        Insert(il.Create(OpCodes.Ldfld, method.DeclaringType.Fields.Single(f => f.Name == "mActor")));
        Insert(il.Create(OpCodes.Call, IndependentNpc(module)));
        Insert(il.Create(OpCodes.Brfalse, original));
        Insert(il.Create(OpCodes.Call, AddIdReservation(module)));
        Insert(il.Create(OpCodes.Ldloc, target));
        Insert(il.Create(OpCodes.Call, plain));
        Insert(il.Create(OpCodes.Br, shelter.Next));
        body.OptimizeMacros();
    }

    private static MethodDefinition AddIdReservation(ModuleDefinition module)
    {
        // InteractionInstance.Init consumes an ID even for discarded instances.
        // Keep private field access inside its declaring type.
        var type = module.GetType(Interactions + "InteractionInstance");
        var nextId = type.Fields.Single(f => f.IsStatic && f.Name == "sNextId" &&
            f.FieldType.MetadataType == MetadataType.UInt64);
        var method = new MethodDefinition("CoreBridge_ReserveInteractionId",
            MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        type.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, nextId);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, nextId);
        il.Emit(OpCodes.Ret);
        return method;
    }
}
