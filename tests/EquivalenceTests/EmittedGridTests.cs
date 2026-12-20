using Mono.Cecil;
using Mono.Cecil.Cil;

// Run the emitted index helper with integer keys and deterministic designer calls.
public static class EmittedGridTests
{
    private static uint index, category;
    private static int reads;
    private static bool user;
    public static uint GetDesignPresetIndexFromId(uint id) { reads++; return index; }
    public static uint GetPresetContentCategory(uint slot) => slot == index ? category : throw new Exception("Wrong category slot");
    public static bool IsUserDesignPreset(uint slot) => slot == index ? user : throw new Exception("Wrong user slot");
    public static uint GetEPContentType(uint key) => key;
    public static uint GetCustomContentType(uint key) => key | 1;

    public static void Run(string path)
    {
        using var image = ModuleDefinition.ReadModule(path);
        using var test = ModuleDefinition.CreateModule("GridIndexTests", ModuleKind.Dll);
        var owner = new TypeDefinition("Test", "Index", TypeAttributes.Public, test.TypeSystem.Object);
        test.Types.Add(owner);
        var utils = image.GetType("Sims3.UI.UIUtils");
        var method = utils.Methods.Single(m => m.Name == "CoreBridge_CAS_GetCustomContentType");
        var body = method.Body;
        foreach (var i in body.Instructions)
        {
            if (i.Operand is MethodReference call)
                i.Operand = test.ImportReference(typeof(EmittedGridTests).GetMethod(call.Name)!);
            else if (i.Operand is MemberReference) throw new Exception("Unexpected external dependency");
        }
        foreach (var v in body.Variables) v.VariableType = test.TypeSystem.UInt32;
        foreach (var p in method.Parameters) p.ParameterType = test.TypeSystem.UInt32;
        method.ReturnType = test.TypeSystem.UInt32;
        method.Attributes = MethodAttributes.Public | MethodAttributes.Static;
        utils.Methods.Remove(method);
        owner.Methods.Add(method);
        using var stream = new MemoryStream();
        test.Write(stream);
        var run = System.Reflection.Assembly.Load(stream.ToArray()).GetType("Test.Index")!
            .GetMethod(method.Name)!.CreateDelegate<Func<uint, uint, uint>>();
        foreach (uint id in new uint[] { 0, 17, uint.MaxValue })
        foreach (uint slot in new uint[] { 0, 12, uint.MaxValue })
        foreach (uint content in new uint[] { 0, 2, 8 })
        foreach (bool custom in new[] { true, false })
        {
            (index, category, user, reads) = (slot, content, custom, 0);
            uint expected = id == uint.MaxValue ? 1u : content != 0 ? content : custom ? 4u : 1u;
            if (run(256, id) != (256 | expected) || reads != (id == uint.MaxValue ? 0 : 1))
                throw new Exception("Incorrect emitted preset index lookup");
        }
        Console.WriteLine("PASS emitted UI preset index IL with designer stubs");
    }
}
