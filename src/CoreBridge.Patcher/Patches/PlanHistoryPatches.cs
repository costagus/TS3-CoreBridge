using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;
using static CoreBridge.Patcher.Patches.RoutePlanner;
using static CoreBridge.Patcher.Patches.RoutingPatches;

namespace CoreBridge.Patcher.Patches;

internal static class PlanHistoryPatches
{
    internal const string PlanHistory = "CoreBridge_PlanHistory";

    internal static void PatchPlanHistory(ModuleDefinition module)
    {
        var component = module.RequireType(Routing);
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
        var sim = module.RequireType(Sim);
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
        il.Emit(OpCodes.Callvirt, InstanceMethod(module.RequireType(Gameplay + "Abstracts.ScriptObject"),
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
        var body = InstanceMethod(module.RequireType(Gameplay + "Core.GoHome"), "Run", "System.Boolean").Body;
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
}
