using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher.Patches;

internal static class CasWaveTwo
{
    // Pin individual method layouts, including branch targets and locals, independent of metadata tokens.
    private static MethodDefinition? Match(TypeDefinition? type, string name, string layout, int parameters = 0)
    {
        var methods = type?.Methods.Where(m => m.Name == name && m.Parameters.Count == parameters).ToArray();
        if (methods is not [{ HasBody: true } method]) return null;
        var body = method.Body;
        if (name != "HideUnusedIcons" && body.HasExceptionHandlers) return null;
        return HasLayout(method, layout) ? method : null;
    }

    internal static bool HasLayout(MethodDefinition method, string layout)
    {
        var body = method.Body;
        var rows = new[] { method.FullName }.Concat(body.Instructions.Select(i => i.ToString()))
            .Concat(body.Variables.Select(v => v.VariableType.FullName));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows)));
        return Convert.ToHexString(hash.AsSpan(0, 16)) == layout;
    }

    internal static bool CanFilter(ModuleDefinition module)
    {
        var logic = module.GetType("Sims3.Gameplay.CAS.CASLogic");
        var utils = module.GetType("Sims3.Gameplay.CAS.OutfitUtils");
        return Match(logic, "get_Age", "74BDD3CE9F996EDB16E29083B4EE5788") != null &&
               Match(logic, "get_Gender", "D6EB6899E7CCAE73585ACBE3223E33E6") != null &&
               Match(utils, "PartMatchesSim", "160DC27050E1BB05F8AA32F47EE5EC03", 3) != null &&
               Match(utils, "PartMatchesSim", "7EB5DA6580365129646F266F0F98995F", 4) != null;
    }

    internal static MethodDefinition? Icons(ModuleDefinition module, bool hair)
    {
        var type = module.GetType(hair ? "Sims3.UI.CAS.CASHair" : "Sims3.UI.CAS.CASClothingCategory");
        var method = Match(type, "HideUnusedIcons", hair ? "8B9055F5C5CE0F7C6277AFF43CC64ED0" : "ACCB833E8F2584A095025B1CD62589D6");
        if (method == null || method.IsStatic || method.Body.ExceptionHandlers.Count != 2) return null;
        var body = method.Body;
        bool Finally(int index, int start, int end, int exit)
        {
            var h = body.ExceptionHandlers[index];
            var c = body.Instructions;
            return h.HandlerType == ExceptionHandlerType.Finally && h.TryStart == c[start] &&
                h.TryEnd == c[end] && h.HandlerStart == c[end] && h.HandlerEnd == c[exit];
        }
        bool valid = hair
            ? Finally(0, 16, 37, 45) && Finally(1, 108, 127, 131) &&
              Match(type, "PartIsHat", "211F8E45D5D25483C5631E52D6BFC412", 1) != null
            : Finally(0, 84, 116, 124) && Finally(1, 183, 202, 206) &&
              Match(type, "IsValidClothingCategory", "3223ACBD1302516022162678986B2822", 1) != null &&
              Match(type, "GetBodyTypeFromCategory", "C12EED293A1661F3F7AB3B300DC90715", 1) != null;
        return valid ? method : null;
    }

    // UI has no Gameplay assembly reference. Preserve proxy calls and custom enumeration.
    private static void IsStockModel(ILProcessor il, Instruction resume, params Instruction[] model)
    {
        var module = il.Body.Method.Module;
        var t = module.TypeSystem;
        var type = new TypeReference("System", "Type", module, t.CoreLibrary);
        var lookup = new MethodReference("GetType", type, type);
        lookup.Parameters.Add(new ParameterDefinition(t.String));
        lookup.Parameters.Add(new ParameterDefinition(t.Boolean));
        void Push(Instruction i) => il.InsertBefore(resume, i);
        foreach (var i in model) Push(i);
        Push(il.Create(OpCodes.Callvirt, new MethodReference("GetType", type, t.Object) { HasThis = true }));
        Push(il.Create(OpCodes.Ldstr, "Sims3.Gameplay.CAS.CASLogic, Sims3GameplaySystems"));
        Push(il.Create(OpCodes.Ldc_I4_0));
        Push(il.Create(OpCodes.Call, lookup));
        Push(il.Create(OpCodes.Ceq));
    }

    internal static void SkipInactive(MethodDefinition method)
    {
        var il = method.Body.GetILProcessor();
        var c = method.Body.Instructions.ToArray();
        var resume = c[57];
        void Push(Instruction i) => il.InsertBefore(resume, i);
        Push(il.Create(OpCodes.Ldarg_0));
        Push(il.Create(OpCodes.Ldloc, method.Body.Variables[4]));
        Push(il.Create(OpCodes.Call, (MethodReference)c[134].Operand));
        Push(il.Create(OpCodes.Brtrue, resume));
        IsStockModel(il, resume, il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, (FieldReference)c[64].Operand));
        Push(il.Create(OpCodes.Brfalse, resume));
        // Join the original hidden-button path, including selection repair.
        Push(il.Create(OpCodes.Ldloc_1));
        Push(il.Create(OpCodes.Ldloc, method.Body.Variables[4]));
        Push(il.Create(OpCodes.Ldelem_Ref));
        Push(il.Create(OpCodes.Stloc, method.Body.Variables[8]));
        Push(il.Create(OpCodes.Br, c[143]));
        method.Body.SimplifyMacros();
        method.Body.OptimizeMacros();
    }

    internal static void StopHairCount(MethodDefinition method)
    {
        var il = method.Body.GetILProcessor();
        var c = method.Body.Instructions.ToArray();
        var stock = new VariableDefinition(method.Module.TypeSystem.Boolean);
        method.Body.Variables.Add(stock);
        IsStockModel(il, c[13], il.Create(OpCodes.Ldloc_3));
        il.InsertBefore(c[13], il.Create(OpCodes.Stloc, stock));
        var check = il.Create(OpCodes.Ldloc, stock);
        il.InsertBefore(c[28], il.Create(OpCodes.Ldloc_1));
        il.InsertBefore(c[28], il.Create(OpCodes.Brtrue, check));
        il.InsertBefore(c[33], il.Create(OpCodes.Ldloc_2));
        il.InsertBefore(c[33], il.Create(OpCodes.Brfalse, c[33]));
        il.InsertBefore(c[33], check);
        il.InsertBefore(c[33], il.Create(OpCodes.Brtrue, c[36])); // leave runs the enumerator finally
        method.Body.SimplifyMacros();
        method.Body.OptimizeMacros();
    }
}
