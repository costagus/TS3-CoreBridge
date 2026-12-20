using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class EmittedRowTests
{
    public static void Run(string path)
    {
        using var source = ModuleDefinition.ReadModule(path);
        var category = source.GetType("Sims3.UI.CAS.CASClothingCategory");
        var add = category.Methods.Single(m => m.Name == "AddGridItem");
        var code = add.Body.Instructions;
        foreach (var name in new[] { "CoreBridge_Take", "PopulateGrid", "CoreBridge_EmptyStore" })
        {
            var call = code.Single(i => i.Operand is MethodReference m && m.Name == name);
            var branch = code.Skip(code.IndexOf(call)).First(i => i.OpCode.FlowControl == FlowControl.Branch);
            var target = (Instruction)branch.Operand;
            if (target.Offset <= branch.Offset || code.Skip(code.IndexOf(branch)).TakeWhile(i => i != target)
                .Any(i => i.Operand is MethodReference m && m.Name is "CoreBridge_Grid_34" or "CoreBridge_Grid_36") == false)
                throw new Exception("Invalid hot bypass " + name);
        }
        var cursor = code.Where(i => i.Operand is FieldReference { Name: "CoreBridge_Next" }).ToArray();
        if (cursor.Length != 4 || cursor.Count(i => i.Next.OpCode.FlowControl == FlowControl.Branch) != 3 ||
            cursor.Count(i => i.Next.OpCode.Code is Code.Brtrue or Code.Brtrue_S) != 1)
            throw new Exception("Expected three selection offsets and one Store branch");
        if (source.AssemblyReferences.Any(r => r.Name is "CoreBridge.Patcher" or "System.Private.CoreLib" or "System.Runtime"))
            throw new Exception("CLR 2 binding mismatch");
        Console.WriteLine("PASS emitted attached row bypass and selection");
    }
}
