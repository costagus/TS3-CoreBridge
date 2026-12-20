using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher.Patches;

internal sealed class AttachedRowEmitter(ModuleDefinition ui, TypeReference part)
{
    private TypeReference Bind(TypeReference t)
    {
        if (t.MetadataType == MetadataType.Void) return ui.TypeSystem.Void;
        if (t.MetadataType == MetadataType.Int32) return ui.TypeSystem.Int32;
        if (t.MetadataType == MetadataType.Object) return ui.TypeSystem.Object;
        if (t.MetadataType == MetadataType.Boolean) return ui.TypeSystem.Boolean;
        if (t.MetadataType == MetadataType.String) return ui.TypeSystem.String;
        if (t.Namespace.StartsWith("System", StringComparison.Ordinal))
            return new TypeReference(t.Namespace, t.Name, ui, ui.TypeSystem.CoreLibrary, t.IsValueType);
        return t.Name switch
        {
            "CASPart" => part,
            "ClothingThumbnail" => ui.GetType(CasPresetPatches.Row + "/ClothingThumbnail"),
            _ => ui.GetType("Sims3.UI.CAS." + t.Name) ?? ui.GetType("Sims3.UI." + t.Name)
                ?? throw new InvalidDataException(t.FullName)
        };
    }

    private MethodReference BindMethod(MethodReference m)
    {
        if (!m.DeclaringType.Namespace.StartsWith("System", StringComparison.Ordinal))
        {
            var owner = (TypeDefinition)Bind(m.DeclaringType);
            return owner.Methods.SingleOrDefault(x => x.Name == m.Name && x.HasThis == m.HasThis &&
                x.Parameters.Count == m.Parameters.Count) ?? throw new InvalidDataException(m.FullName);
        }
        var result = new MethodReference(m.Name, Bind(m.ReturnType), Bind(m.DeclaringType)) { HasThis = m.HasThis };
        foreach (var p in m.Parameters) result.Parameters.Add(new ParameterDefinition(Bind(p.ParameterType)));
        return result;
    }

    internal void Install()
    {
        using var source = ModuleDefinition.ReadModule(typeof(AttachedRowEmitter).Assembly.Location);
        var pairs = new Dictionary<MethodDefinition, MethodDefinition>();
        foreach (var t in source.Types.Where(t => t.Namespace == typeof(Attached.ItemGrid).Namespace))
        foreach (var m in t.Methods.Where(m => m.Name.StartsWith("CoreBridge_") && m.Name != "CoreBridge_CAS_PopulateGrid"))
        {
            var owner = (TypeDefinition)Bind(t);
            var dest = new MethodDefinition(m.Name, MethodAttributes.Assembly | MethodAttributes.HideBySig, Bind(m.ReturnType));
            owner.Methods.Add(dest);
            foreach (var p in m.Parameters) dest.Parameters.Add(new ParameterDefinition(Bind(p.ParameterType)));
            pairs.Add(m, dest);
        }
        foreach (var (src, dest) in pairs)
        {
            var body = dest.Body;
            body.InitLocals = true;
            src.Body.SimplifyMacros();
            foreach (var v in src.Body.Variables) body.Variables.Add(new VariableDefinition(Bind(v.VariableType)));
            var map = src.Body.Instructions.ToDictionary(i => i, i => Instruction.Create(OpCodes.Nop));
            foreach (var (i, copy) in map)
            {
                copy.OpCode = i.OpCode;
                copy.Operand = i.Operand switch
                {
                    Instruction target => map[target],
                    MethodReference m => BindMethod(m),
                    FieldReference f => ((TypeDefinition)Bind(f.DeclaringType)).Fields.Single(x => x.Name == f.Name),
                    TypeReference t => Bind(t),
                    VariableDefinition v => body.Variables[v.Index],
                    ParameterDefinition p => p.Index < 0 ? body.ThisParameter : dest.Parameters[p.Index],
                    _ => i.Operand
                };
                body.Instructions.Add(copy);
            }
            foreach (var h in src.Body.ExceptionHandlers)
                body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
                {
                    TryStart = map[h.TryStart], TryEnd = map[h.TryEnd],
                    HandlerStart = map[h.HandlerStart], HandlerEnd = map[h.HandlerEnd], CatchType = Bind(h.CatchType)
                });
            body.OptimizeMacros();
        }
    }
}
