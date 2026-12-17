using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class RoutePlanner
{
    internal const string Planner = "ScriptCore.Route";
    private const string Result = "Sims3.SimIFace.RoutePlanResult";
    internal const string PlanKey = "CoreBridge.SimFluidity.v5.Plan";
    internal const string PlanGate = "CoreBridge_BlockPlan";

    internal static string NativePlanName(string name) =>
        name == "ReplanFromPoint" ? "Route_ReplanFromPosition" : "Route_" + name;

    internal static IEnumerable<MethodDefinition> PlanMethods(ModuleDefinition module)
    {
        var type = module.RequireType(Planner);
        const string vector = "Sims3.SimIFace.Vector3";
        yield return InstanceMethod(type, "Plan", Result);
        yield return InstanceMethod(type, "PlanFromPoint", Result, vector);
        yield return InstanceMethod(type, "Replan", Result);
        yield return InstanceMethod(type, "ReplanFromPoint", Result, vector);
    }

    // ScriptCore cannot reference GameplaySystems. Both already use the CLR 2
    // AppDomain registry. Publish two Predicate<Route> delegates per world, once.
    internal static GenericInstanceType PlanPredicate(ModuleDefinition module, TypeReference route)
    {
        var type = new TypeReference("System", "Predicate`1", module, module.TypeSystem.CoreLibrary);
        type.GenericParameters.Add(new GenericParameter("T", type));
        var predicate = new GenericInstanceType(type);
        predicate.GenericArguments.Add(route);
        return predicate;
    }

    internal static void PatchPlanner(ModuleDefinition module)
    {
        var type = module.RequireType(Planner);
        if (type.BaseType?.FullName != SimRoute || type.BaseType.Scope.Name != "SimIFace" ||
            type.Methods.Any(m => m.Name is PlanGate or "CoreBridge_GetPlanCallbacks"))
            throw new InvalidDataException("Unexpected ScriptCore.Route base or existing gate.");

        var result = type.Fields.Single(f => f.Name == "mRoutePlanResult" && !f.IsStatic &&
            f.FieldType.FullName == Result && f.FieldType.IsValueType);
        var methods = PlanMethods(module).ToArray();
        foreach (var method in methods)
            CheckFlow(method, result);

        var predicate = PlanPredicate(module, type.BaseType);
        var callbacks = new ArrayType(predicate);
        var invoke = new MethodReference("Invoke", module.TypeSystem.Boolean, predicate) { HasThis = true };
        invoke.Parameters.Add(new ParameterDefinition(predicate.ElementType.GenericParameters[0]));
        var resolve = EmitLookup(type, callbacks);
        var gate = EmitGate(type, result, callbacks, invoke);
        foreach (var method in methods)
            WrapPlan(method, resolve, gate, invoke);
    }

    private static void CheckFlow(MethodDefinition method, FieldDefinition result)
    {
        var body = method.Body;
        var code = body.Instructions;
        string native = NativePlanName(method.Name);
        var call = code.Single(i => Calls(i, Planner, native));
        var before = code.Single(i => Calls(i, SimRoute + "/AboutToPlanDelegate", "Invoke"));
        var after = code.Single(i => Calls(i, SimRoute + "/PostPlanDelegate", "Invoke"));
        var post = code.First(i => i.OpCode == OpCodes.Ldsfld && i.Operand is FieldReference { Name: "PostPlanCallback" });

        // Both exits return the same field. Only a completed native attempt reaches the second.
        if (body.HasExceptionHandlers || code.Count < 10 ||
            code[0].OpCode != OpCodes.Ldarg_0 || !Calls(code[1], Planner, "IsDestObjectInvalid") ||
            code[2].OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) || code[2].Operand != code[6] ||
            code[3].OpCode != OpCodes.Ldarg_0 || code[4].OpCode != OpCodes.Ldfld || code[4].Operand != result ||
            code[5].OpCode != OpCodes.Ret || code.Count(i => i.OpCode == OpCodes.Ret) != 2 ||
            code[6].OpCode != OpCodes.Ldsfld || code[6].Operand is not FieldReference { Name: "AboutToPlanCallback" } ||
            code[7].OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) || code[7].Operand != before.Next ||
            before.Offset >= call.Offset || call.Offset >= post.Offset || post.Offset >= after.Offset ||
            post.Next.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) || post.Next.Operand != code[^3] ||
            call.Operand is not MethodDefinition { IsStatic: true, IsPInvokeImpl: true } binding ||
            binding.PInvokeInfo?.EntryPoint != native || binding.PInvokeInfo.Module.Name != "Sims3Common.dll" ||
            binding.ReturnType.FullName != Result || call.Next?.OpCode != OpCodes.Stfld ||
            call.Next.Operand != result || after.Next != code[^3] ||
            code[^3].OpCode != OpCodes.Ldarg_0 || code[^2].OpCode != OpCodes.Ldfld ||
            code[^2].Operand != result || code[^1].OpCode != OpCodes.Ret)
            throw new InvalidDataException($"Unexpected route flow in {method.Name}.");
    }

    private static MethodDefinition EmitLookup(TypeDefinition type, ArrayType callbacks)
    {
        var module = type.Module;
        var domain = Member(module, "System.AppDomain", "get_CurrentDomain");
        var get = Member(module, "System.AppDomain", "GetData");
        if (domain.FullName != "System.AppDomain System.AppDomain::get_CurrentDomain()" || domain.HasThis ||
            get.FullName != "System.Object System.AppDomain::GetData(System.String)" || !get.HasThis)
            throw new InvalidDataException("Unexpected AppDomain accessors.");

        // Other scripts share the registry. Ignore incomplete callback pairs.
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
        return resolve;
    }

    private static MethodDefinition EmitGate(TypeDefinition type, FieldDefinition result,
        ArrayType callbacks, MethodReference invoke)
    {
        var module = type.Module;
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
        // Use EA's abort result without permanently invalidating the destination.
        var abort = InstanceMethod(type, "IsDestObjectInvalid", "System.Boolean").Body.Instructions
            .Single(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference { Name: "mType" });
        if (abort.Operand is not FieldReference { DeclaringType.FullName: Result,
                FieldType.FullName: "Sims3.SimIFace.RoutePlanResultType" } status ||
            abort.Previous?.OpCode != OpCodes.Ldc_I4_3 || abort.Previous.Previous?.OpCode != OpCodes.Ldflda ||
            abort.Previous.Previous.Operand != result)
            throw new InvalidDataException("Unexpected FailedBecausePlannerAborted assignment.");
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Ldflda, result);
        g.Emit(OpCodes.Initobj, result.FieldType);
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Ldflda, result);
        g.Emit(OpCodes.Ldc_I4_3);
        g.Emit(OpCodes.Stfld, status);
        g.Emit(OpCodes.Ldc_I4_1);
        g.Emit(OpCodes.Ret);
        g.Append(pass);
        g.Emit(OpCodes.Ret);
        return gate;
    }

    private static void WrapPlan(MethodDefinition method, MethodDefinition resolve,
        MethodDefinition gate, MethodReference invoke)
    {
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var valid = body.Instructions[2];
        var original = (Instruction)valid.Operand;
        var tail = body.Instructions[^3];
        var pair = new VariableDefinition(resolve.ReturnType);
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
