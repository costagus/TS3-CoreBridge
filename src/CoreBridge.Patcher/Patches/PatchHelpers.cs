using Mono.Cecil;
using Mono.Cecil.Cil;

namespace CoreBridge.Patcher.Patches;

internal static class PatchHelpers
{
    internal const string Gameplay = "Sims3.Gameplay.";
    internal const string Autonomy = Gameplay + "Autonomy.";
    internal const string Interactions = Gameplay + "Interactions.";
    internal const string Sim = Gameplay + "Actors.Sim";
    internal const string SimRoute = "Sims3.SimIFace.Route";
    internal const string World = "Sims3.SimIFace.World";
    internal const string Simulator = "Sims3.SimIFace.Simulator";

    internal static TypeDefinition RequireType(this ModuleDefinition module, string name) =>
        module.GetType(name) ?? throw new InvalidDataException($"Missing patch target {name}.");

    internal static MethodDefinition InstanceMethod(TypeDefinition type, string name, string result,
        params string[] parameters) =>
        type.Methods.Single(m => m.HasThis && m.HasBody && !m.HasGenericParameters &&
            m.Name == name && m.ReturnType.FullName == result &&
            m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters));

    internal static bool Calls(Instruction i, string type, string name) =>
        i.OpCode.Code is Code.Call or Code.Callvirt && i.Operand is MethodReference method &&
        method.DeclaringType.FullName == type && method.Name == name;

    internal static MethodReference SimulatorCall(ModuleDefinition module, string name, string result,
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

    internal static MethodReference Member(ModuleDefinition module, string type, string name) =>
        module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.DeclaringType.FullName == type && m.Name == name);
}
