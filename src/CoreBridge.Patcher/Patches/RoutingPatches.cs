using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.LotPatches;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class RoutingPatches
{
    internal const string Routing = Gameplay + "Actors.SimRoutingComponent";

    internal const string StormMethod = "CoreBridge_ShouldBackoff";
    private const int OffCameraTicks = 60;
    internal const int StormThreshold = 3;
    internal const int StormWindowTicks = 900;
    internal const int StormSleepTicks = 300;

    internal static MethodDefinition RouteFailure(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Routing), "DoRouteFailureBehavior", "System.Void", SimRoute);

    internal static void PatchRouteFailure(ModuleDefinition module)
    {
        var method = RouteFailure(module);
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var branch = body.Instructions.Single(i => Calls(i, Sim, "CheckPlayRouteFailFrequency")).Next;
        if (branch.OpCode != OpCodes.Brtrue || branch.Next.OpCode != OpCodes.Ret ||
            branch.Operand is not Instruction original || original != branch.Next.Next)
            throw new InvalidDataException("Unexpected route failure entry guard.");

        var sim = module.RequireType(Sim);
        var owner = method.DeclaringType.Fields.Single(f => f.Name == "mOwnerSim" && f.FieldType == sim);
        var autonomy = module.RequireType(Autonomy + "Autonomy");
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

    internal static void PatchRouteStorm(ModuleDefinition module)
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

    internal static void GuardDestination(ILProcessor il, VariableDefinition point, Instruction invalid)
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
        var lot = module.RequireType(Lot);
        var lookup = module.RequireType(Gameplay + "Core.LotManager").Methods.Single(m =>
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

    internal static IEnumerable<MethodDefinition> PlanCallbacks(ModuleDefinition module)
    {
        var component = module.RequireType(Routing);
        foreach (string name in new[] { "AboutToPlanRouteCallback", "PostPlanRouteCallback" })
            yield return component.Methods.Single(m => m.IsStatic && m.Name == name && m.HasBody);
    }

    internal static void PatchRouteCallbacks(ModuleDefinition module)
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
}
