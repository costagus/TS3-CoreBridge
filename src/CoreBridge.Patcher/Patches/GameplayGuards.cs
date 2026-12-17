using Mono.Cecil;
using Mono.Cecil.Cil;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class GameplayGuards
{
    // Replacing the whole loop would erase extra callbacks or newly supported motives.
    internal static void CheckMotiveLoop(MethodDefinition method, MethodDefinition update, int[] keys)
    {
        var body = method.Body;
        var code = body.Instructions;
        var calls = code.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name);
        string[] expected = { "get_Values", ".ctor", "GetEnumerator", "get_Current", "UpdateMotiveLerp", "MoveNext", "Dispose" };
        if (!calls.SequenceEqual(expected) || body.ExceptionHandlers.Count != 1 ||
            body.ExceptionHandlers[0].HandlerType != ExceptionHandlerType.Finally ||
            code.Any(i => i.OpCode.Code is Code.Stfld or Code.Stsfld))
            throw new InvalidDataException("Unexpected motive update loop.");

        var target = code.Single(i => i.Operand == update).Previous?.Previous;
        var table = code.Single(i => i.OpCode == OpCodes.Switch);
        if (target?.OpCode != OpCodes.Ldloc_1 || table.Previous?.OpCode != OpCodes.Sub ||
            table.Previous.Previous?.Operand is not int first || table.Operand is not Instruction[] cases)
            throw new InvalidDataException("Unexpected motive dispatch.");

        var selected = new HashSet<int>();
        for (int i = 0; i < cases.Length; i++)
            if (cases[i] == target) selected.Add(first + i);

        foreach (var i in code)
        {
            if ((i.OpCode.Code is Code.Beq or Code.Beq_S && i.Operand == target) ||
                (i.OpCode.Code is Code.Bne_Un or Code.Bne_Un_S && i.Next == target))
            {
                if (i.Previous?.Operand is not int key)
                    throw new InvalidDataException("Expected a constant motive key.");
                selected.Add(key);
            }
        }
        if (selected.Count != keys.Length || !selected.SetEquals(keys))
            throw new InvalidDataException("Motive dispatch differs from the audited set.");
    }

    internal static GenericInstanceType CheckFactory(TypeDefinition definition, string interaction)
    {
        var type = definition.DeclaringType;
        if (type?.FullName != interaction || !definition.IsSealed ||
            definition.BaseType is not GenericInstanceType factory ||
            factory.ElementType.FullName != Interactions + "InteractionDefinition`3" ||
            factory.GenericArguments.Count != 3 || factory.GenericArguments[2].FullName != interaction ||
            definition.Methods.Any(m => m.Name == "CreateInstance") || type.Methods.Any(m => m.Name == "Init"))
            throw new InvalidDataException($"Unexpected interaction factory for {interaction}.");

        var ctor = InstanceMethod(type, ".ctor", "System.Void").Body.Instructions;
        if (ctor.Count != 3 || ctor[0].OpCode != OpCodes.Ldarg_0 ||
            !Calls(ctor[1], type.BaseType.FullName, ".ctor") || ctor[2].OpCode != OpCodes.Ret)
            throw new InvalidDataException($"Unexpected initializer for {interaction}.");
        return factory;
    }
}
