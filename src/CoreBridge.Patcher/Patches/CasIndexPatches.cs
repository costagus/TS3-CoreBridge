using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class CasIndexPatches
{
    const string Logic = Gameplay + "CAS.CASLogic";
    const string Clothing = "Sims3.UI.CAS.CASClothingCategory";
    const string Body = "Sims3.SimIFace.CAS.BodyTypes";
    const string Part = "Sims3.SimIFace.CAS.CASPart";
    const string List = "System.Collections.ArrayList";
    const string Select = "CoreBridge_SelectParts";

    internal static IEnumerable<ProbeDefinition> Probes()
    {
        static ProbeDefinition Timing(uint id, string name, params string[] args) => new()
        {
            ProbeId = id, Group = "CAS", TypeName = id == 25 ? Logic : id == 30 ? "Sims3.UI.CAS.CASHair" : Clothing,
            Assembly = id == 25 ? "Sims3GameplaySystems.dll" : "UI.dll",
            MethodName = name, ParameterTypes = [..args], ProbeKind = ProbeKind.MethodTiming
        };
        yield return Timing(25, "GetVisibleCASParts", Body, "System.UInt32");
        yield return Timing(26, "SetTypeCategory", Clothing + "/Category", "System.Boolean");
        yield return Timing(27, "LoadParts");
        yield return Timing(28, "PopulateGrid");
        yield return Timing(29, "HideUnusedIcons");
        yield return Timing(30, "HideUnusedIcons");
    }

    internal static void Validate(ModuleDefinition module, bool indexed, bool timing)
    {
        var ui = module.Assembly.Name.Name == "UI";
        var owner = module.RequireType(ui ? Clothing : Logic);
        foreach (var probe in Probes().Where(p => p.ProbeId <= 28 && p.TypeName == owner.FullName))
        {
            var method = InstanceMethod(owner, probe.MethodName, ui ? "System.Void" : List, probe.ParameterTypes.ToArray());
            var code = method.Body.Instructions;
            if (code.Any(i => i.OpCode.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget &&
                    i.Operand is not Instruction) ||
                code.Count(i => Calls(i, NativeStubEmitter.StubFullName, "EmitProfileSample")) != (timing ? 1 : 0) ||
                (!ui && (code.Count(i => Calls(i, Logic, Select)) != (indexed ? 1 : 0) ||
                    code.Count(i => Calls(i, Gameplay + "CAS.OutfitUtils", "PartMatchesSim")) != 1)))
                throw new InvalidDataException($"Invalid CAS output for {method.Name}");
        }
    }

    internal static void GuardUI(ModuleDefinition module)
    {
        var type = module.RequireType(Clothing);
        var set = InstanceMethod(type, "SetTypeCategory", "System.Void", Clothing + "/Category", "System.Boolean");
        var load = InstanceMethod(type, "LoadParts", "System.Void");
        var grid = InstanceMethod(type, "PopulateGrid", "System.Void");
        if (!set.Body.Instructions.Any(i => Calls(i, Clothing, "LoadParts")) ||
            load.Body.Instructions.Count(i => Calls(i, "Sims3.UI.CAS.ICASModel", "GetVisibleCASParts")) != 4 ||
            !grid.Body.Instructions.Any(i => Calls(i, "Sims3.UI.ItemGrid", "Clear")))
            throw new InvalidDataException("Unexpected CAS clothing flow.");
    }

    internal static void Apply(ModuleDefinition module, bool byBody, bool byAgeGender)
    {
        var owner = module.RequireType(Logic);
        var method = InstanceMethod(owner, "GetVisibleCASParts", List, Body, "System.UInt32");
        var c = method.Body.Instructions;
        Code[] expected = [
            Code.Ldarg_0, Code.Ldfld, Code.Callvirt, Code.Stloc_1, Code.Ldarg_0, Code.Ldarga_S, Code.Call,
            Code.Newobj, Code.Stloc_2, Code.Ldc_I4_0, Code.Stloc_0, Code.Br_S,
            Code.Ldarg_0, Code.Ldfld, Code.Ldloc_0, Code.Callvirt, Code.Unbox_Any, Code.Stloc_3,
            Code.Ldloca_S, Code.Ldfld, Code.Ldarg_1, Code.Bne_Un_S, Code.Ldarg_0, Code.Ldfld,
            Code.Ldarg_2, Code.Ldloc_3, Code.Call, Code.Brfalse_S, Code.Ldloc_2, Code.Ldarg_0,
            Code.Ldfld, Code.Ldloc_0, Code.Callvirt, Code.Callvirt, Code.Pop, Code.Ldloc_0, Code.Ldc_I4_1,
            Code.Add, Code.Stloc_0, Code.Ldloc_0, Code.Ldloc_1, Code.Blt_S, Code.Ldloc_2, Code.Ret ];
        if (method.Body.Variables.Count != 4 || method.Body.HasExceptionHandlers || !c.Select(i => i.OpCode.Code).SequenceEqual(expected) ||
            c[1].Operand is not FieldDefinition { Name: "mCasParts", FieldType.FullName: List } source ||
            c[13].Operand != source || c[30].Operand != source || c[11].Operand != c[39] ||
            c[21].Operand != c[35] || c[27].Operand != c[35] || c[41].Operand != c[12] ||
            c[5].Operand != method.Parameters[1] || c[18].Operand != method.Body.Variables[3] ||
            !Calls(c[2], List, "get_Count") ||
            c[6].Operand is not MethodReference { FullName: "System.Void " + Logic + "::AdjustAvailableCategoriesForCASMode(System.UInt32&)" } ||
            c[7].Operand is not MethodReference { FullName: "System.Void " + List + "::.ctor()" } ||
            !Calls(c[15], List, "get_Item") || c[32].Operand != c[15].Operand || !Calls(c[33], List, "Add") ||
            c[16].Operand is not TypeReference { FullName: Part } part ||
            c[19].Operand is not FieldReference { Name: "BodyType", FieldType.FullName: Body, DeclaringType.FullName: Part } body ||
            c[23].Operand is not FieldDefinition { Name: "mBuilder", FieldType.FullName: "Sims3.SimIFace.CAS.SimBuilder" } builder ||
            c[26].Operand is not MethodReference { FullName: "System.Boolean " + Gameplay + "CAS.OutfitUtils::PartMatchesSim(Sims3.SimIFace.CAS.SimBuilder,System.UInt32," + Part + ")" })
            throw new InvalidDataException("Unrecognized CAS catalog scan.");
        if (!byBody && !byAgeGender) return;

        var load = InstanceMethod(owner, "LoadDB", "System.Void");
        if (!load.Body.Instructions.Any(i => Calls(i, List, "Sort") && i.Previous?.Previous?.Operand == source) ||
            owner.Methods.Any(m => m.Name == Select))
            throw new InvalidDataException("Unexpected CAS catalog loader.");
        var cache = Transient(owner, "CasIndex", new ArrayType(module.TypeSystem.Object));
        foreach (var reset in new[] { load, InstanceMethod(owner, "CleanBuilder", "System.Void"),
                     InstanceMethod(owner, "set_CASMode", "System.Void", "Sims3.UI.CAS.CASMode") })
        {
            var proc = reset.Body.GetILProcessor();
            var first = reset.Body.Instructions.First();
            proc.InsertBefore(first, proc.Create(OpCodes.Ldarg_0));
            proc.InsertBefore(first, proc.Create(OpCodes.Ldnull));
            proc.InsertBefore(first, proc.Create(OpCodes.Stfld, cache));
        }

        var select = Emit(owner, part, body);
        var selected = new VariableDefinition(source.FieldType);
        method.Body.Variables.Add(selected);
        var il = method.Body.GetILProcessor();
        var firstLoad = c[0];
        // Keep both original reads (including the boxed result) and the entire predicate loop.
        foreach (int offset in new[] { 0, 12, 29 })
        {
            c[offset].OpCode = OpCodes.Ldloc;
            c[offset].Operand = selected;
            c[offset + 1].OpCode = OpCodes.Nop;
            c[offset + 1].Operand = null;
        }
        void Push(Instruction i) => il.InsertBefore(firstLoad, i);
        void Field(FieldDefinition f, bool address = false)
        {
            Push(il.Create(OpCodes.Ldarg_0));
            Push(il.Create(address ? OpCodes.Ldflda : OpCodes.Ldfld, f));
        }
        Field(source);
        Push(il.Create(OpCodes.Stloc, selected));
        Field(builder);
        Push(il.Create(OpCodes.Brfalse, firstLoad));
        Field(source);
        Push(il.Create(OpCodes.Ldarg_1));
        Field(cache, true);
        Field(builder);
        Field(owner.Fields.Single(f => f.Name == "mCurrentSimData" && f.FieldType.FullName == Gameplay + "CAS.SimDescriptionCore"));
        Field(owner.Fields.Single(f => f.Name == "mCASMode" && f.FieldType.FullName == "Sims3.UI.CAS.CASMode"));
        foreach (var prop in new[] { "Age", "Gender", "Species" })
        {
            Push(il.Create(OpCodes.Ldarg_0));
            Push(il.Create(OpCodes.Call, InstanceMethod(owner, "get_" + prop, "Sims3.SimIFace.CAS.CASAgeGenderFlags")));
        }
        Push(il.Create(byBody ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        Push(il.Create(byAgeGender ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        Push(il.Create(OpCodes.Call, select));
        Push(il.Create(OpCodes.Stloc, selected));
        method.Body.OptimizeMacros();
    }

    // Rebind the compiled, tested loop to the target's CLR 2 types. No patcher reference at runtime.
    private static MethodDefinition Emit(TypeDefinition owner, TypeReference part, FieldReference body)
    {
        var module = owner.Module;
        var types = module.TypeSystem;
        using var image = ModuleDefinition.ReadModule(typeof(CasBuckets).Assembly.Location);
        var input = image.GetType(typeof(CasBuckets).FullName).Methods.Single(m => m.Name == "Select");
        input.Body.SimplifyMacros();
        var list = owner.Fields.Single(f => f.Name == "mCasParts").FieldType;
        TypeReference Map(TypeReference t) => t switch
        {
            ArrayType a => new ArrayType(Map(a.ElementType)),
            ByReferenceType r => new ByReferenceType(Map(r.ElementType)),
            _ when t.FullName == typeof(CatalogPart).FullName => part,
            _ when t.FullName == List => list,
            _ when t.FullName is "System.Type" or "System.RuntimeTypeHandle" or "System.Collections.IEnumerator"
                or "System.InvalidOperationException" => new TypeReference(t.Namespace, t.Name, module, types.CoreLibrary, t.IsValueType),
            _ => t.MetadataType switch
            {
                MetadataType.Object => types.Object, MetadataType.Void => types.Void,
                MetadataType.Int32 => types.Int32, MetadataType.UInt32 => types.UInt32,
                MetadataType.Boolean => types.Boolean,
                _ => throw new InvalidDataException($"Unknown CAS helper type {t}")
            }
        };
        MethodReference Call(MethodReference m)
        {
            if (m.Name is not ("GetType" or "GetTypeFromHandle" or "GetEnumerator" or "Reset" or
                ".ctor" or "get_Count" or "get_Item" or "Add"))
                throw new InvalidDataException($"Unknown CAS helper call {m}");
            var call = new MethodReference(m.Name, Map(m.ReturnType), Map(m.DeclaringType)) { HasThis = m.HasThis };
            foreach (var p in m.Parameters) call.Parameters.Add(new ParameterDefinition(Map(p.ParameterType)));
            return call;
        }
        var method = new MethodDefinition(Select, MethodAttributes.Private | MethodAttributes.Static, Map(input.ReturnType));
        owner.Methods.Add(method);
        foreach (var p in input.Parameters) method.Parameters.Add(new ParameterDefinition(Map(p.ParameterType)));
        method.Body.InitLocals = true;
        foreach (var v in input.Body.Variables) method.Body.Variables.Add(new VariableDefinition(Map(v.VariableType)));
        foreach (var i in input.Body.Instructions)
        {
            i.Operand = i.Operand switch
            {
                VariableDefinition v => method.Body.Variables[v.Index],
                ParameterDefinition p => method.Parameters[p.Index],
                MethodReference m => Call(m),
                FieldReference { Name: "BodyType" } => body,
                FieldReference { Name: "AgeGenderSpecies" } => new FieldReference("AgeGenderSpecies",
                    owner.Methods.Single(m => m.Name == "get_Age").ReturnType, part),
                TypeReference t => Map(t),
                null or int or Instruction => i.Operand,
                _ => throw new InvalidDataException($"Unexpected CAS helper instruction {i}")
            };
            method.Body.Instructions.Add(i);
        }
        foreach (var h in input.Body.ExceptionHandlers)
        {
            h.CatchType = Map(h.CatchType);
            method.Body.ExceptionHandlers.Add(h);
        }
        method.Body.OptimizeMacros();
        return method;
    }
}
