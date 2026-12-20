using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher.Patches;

internal static class CasPresetPatches
{
    internal const string Row = "Sims3.UI.CAS.CASClothingRow";
    private const string Filter = "Sims3.UI.CatalogProductFilter";
    private const string Cell = Filter + "/Cell";

    internal static MethodDefinition? Match(ModuleDefinition module, string type, string name, string layout,
        int start = -1, int end = -1, int exit = -1)
    {
        var candidates = module.GetType(type)?.Methods.Where(m => m.Name == name && m.HasBody &&
            !m.HasGenericParameters && CasWaveTwo.HasLayout(m, layout)).ToArray();
        if (candidates is not [var method]) return null;
        var body = method.Body;
        if (start < 0) return body.HasExceptionHandlers ? null : method;
        var c = body.Instructions;
        return body.ExceptionHandlers is [{ HandlerType: ExceptionHandlerType.Finally } h] &&
            h.TryStart == c[start] && h.TryEnd == c[end] && h.HandlerStart == c[end] && h.HandlerEnd == c[exit]
            ? method : null;
    }

    internal static MethodDefinition? Preset(ModuleDefinition module) =>
        Match(module, Row, "AddPresetGridItem", "01D663BFCE7227343BCB35B1BB7F35DD");

    // Keep the public helpers and every non-clothing caller on the original code.
    internal static MethodDefinition Copy(MethodDefinition source)
    {
        var copy = new MethodDefinition("CoreBridge_CAS_" + source.Name,
            MethodAttributes.Assembly | MethodAttributes.HideBySig |
            (source.IsStatic ? MethodAttributes.Static : 0), source.ReturnType);
        source.DeclaringType.Methods.Add(copy);
        foreach (var p in source.Parameters) copy.Parameters.Add(new ParameterDefinition(p.ParameterType));
        var body = copy.Body;
        body.InitLocals = true;
        foreach (var v in source.Body.Variables) body.Variables.Add(new VariableDefinition(v.VariableType));
        var map = source.Body.Instructions.ToDictionary(i => i, _ => Instruction.Create(OpCodes.Nop));
        foreach (var instruction in source.Body.Instructions)
        {
            var i = map[instruction];
            i.OpCode = instruction.OpCode;
            i.Operand = instruction.Operand switch
            {
                Instruction target => map[target],
                Instruction[] targets => targets.Select(t => map[t]).ToArray(),
                VariableDefinition v => body.Variables[v.Index],
                ParameterDefinition p => copy.Parameters[p.Index],
                _ => instruction.Operand
            };
            body.Instructions.Add(i);
        }
        foreach (var h in source.Body.ExceptionHandlers)
            body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
            {
                TryStart = map[h.TryStart], TryEnd = map[h.TryEnd],
                HandlerStart = map[h.HandlerStart], HandlerEnd = map[h.HandlerEnd]
            });
        return copy;
    }

    internal static bool ReuseIndex(ModuleDefinition module, MethodDefinition? preset)
    {
        var source = Match(module, "Sims3.UI.UIUtils", "GetCustomContentType", "BD854ED95FC600BA989819A17FF6DFD3");
        if (preset == null || source == null || preset.Body.Instructions[7].Operand != source ||
            source.DeclaringType.Methods.Any(m => m.Name == "CoreBridge_CAS_GetCustomContentType")) return false;
        var copy = Copy(source);
        var c = copy.Body.Instructions;
        var local = new VariableDefinition(module.TypeSystem.UInt32);
        copy.Body.Variables.Add(local);
        var il = copy.Body.GetILProcessor();
        // The zero-category branch repeats the same index query without changing the designer.
        c[14].OpCode = OpCodes.Ldloc;
        c[14].Operand = local;
        il.Remove(c[15]);
        il.InsertAfter(c[4], il.Create(OpCodes.Dup));
        il.InsertAfter(c[5], il.Create(OpCodes.Stloc, local));
        copy.Body.OptimizeMacros();
        preset.Body.Instructions[7].Operand = copy;
        return true;
    }

    internal static bool ReuseFilter(ModuleDefinition module, MethodDefinition? preset)
    {
        MethodDefinition?[] targets =
        [
            Match(module, Filter, "ObjectMatchesFilter", "AF217C6DD1CC233721DFF9D837DAF5C8"),
            Match(module, Filter, "ObjectMatchesFilter", "E371153B9035A99894F58C4ADBDAA9D1", 4, 25, 29),
            Match(module, Filter, "ShouldEnableFiltersFor", "9E769D622B1E596856CF06F219900269", 4, 20, 24),
            Match(module, Cell, "ShouldEnableFiltersFor", "E05F05F748D3BDA9BE2400F8CB5E2806"),
            Match(module, Cell, "ObjectMatchesFilter", "A063DA7C691E41648E7BE1FC76A7A1D0"),
            Match(module, Cell, "ObjectMatchesFilterInternal", "804702F227E9F86598A250887C025E77")
        ];
        if (preset == null || targets.Any(t => t == null || t.DeclaringType.Methods.Any(m =>
                m.Name.StartsWith("CoreBridge_CAS_", StringComparison.Ordinal))) ||
            preset.Body.Instructions[18].Operand != targets[0] ||
            Match(module, "Sims3.UI.UIUtils", "GetCASCustomContentType", "DC87958F48ED6FB4648E3209828CE9B4") == null)
            return false;

        var copies = targets.ToDictionary(t => t!, t => Copy(t!));
        var root = copies[targets[0]!];
        var leaf = copies[targets[^1]!];
        var category = leaf.Body.Variables[0].VariableType;
        var ready = new VariableDefinition(module.TypeSystem.Boolean);
        var value = new VariableDefinition(category);
        root.Body.Variables.Add(ready);
        root.Body.Variables.Add(value);
        foreach (var method in copies.Values.Where(m => m != root))
        {
            method.Parameters.Add(new ParameterDefinition(new ByReferenceType(ready.VariableType)));
            method.Parameters.Add(new ParameterDefinition(new ByReferenceType(category)));
        }

        // Lazy, per predicate invocation. A rejected cell still performs no lookup.
        var code = leaf.Body.Instructions.ToArray();
        var proc = leaf.Body.GetILProcessor();
        var has = leaf.Parameters[^2];
        var data = leaf.Parameters[^1];
        void Before(int index, Instruction instruction) => proc.InsertBefore(code[index], instruction);
        Before(86, proc.Create(OpCodes.Ldarg, has));
        Before(86, proc.Create(OpCodes.Ldind_U1));
        Before(86, proc.Create(OpCodes.Brfalse, code[86]));
        Before(86, proc.Create(OpCodes.Ldarg, data));
        Before(86, proc.Create(OpCodes.Ldobj, category));
        Before(86, proc.Create(OpCodes.Stloc_0));
        Before(86, proc.Create(OpCodes.Br, code[93]));
        Before(93, proc.Create(OpCodes.Ldarg, data));
        Before(93, proc.Create(OpCodes.Ldloc_0));
        Before(93, proc.Create(OpCodes.Stobj, category));
        Before(93, proc.Create(OpCodes.Ldarg, has));
        Before(93, proc.Create(OpCodes.Ldc_I4_1));
        Before(93, proc.Create(OpCodes.Stind_I1));

        foreach (var method in copies.Values)
        {
            var il = method.Body.GetILProcessor();
            foreach (var call in method.Body.Instructions.ToArray())
            {
                if (call.Operand is not MethodDefinition old || !copies.TryGetValue(old, out var replacement)) continue;
                il.InsertBefore(call, method == root ? il.Create(OpCodes.Ldloca, ready) : il.Create(OpCodes.Ldarg, method.Parameters[^2]));
                il.InsertBefore(call, method == root ? il.Create(OpCodes.Ldloca, value) : il.Create(OpCodes.Ldarg, method.Parameters[^1]));
                call.Operand = replacement;
            }
            method.Body.SimplifyMacros();
            method.Body.OptimizeMacros();
        }
        preset.Body.Instructions[18].Operand = root;
        return true;
    }
}
