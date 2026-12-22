using Mono.Cecil;
using Mono.Cecil.Cil;

// Execute both emitted sides of the handshake without loading the game's runtime.
public static class FastLoadTests
{
    public static Action? CoreBridge_FastLoadLazyV1;
    public static Action? CoreBridge_FastLoadStaticV1;
    public static List<int>? sInteractiveLoadScreens;
    static int reads;
    static uint option;
    static bool available;
    public static bool GetOption(string name, out uint value)
    {
        value = option;
        return available && name == "EnableInteractiveLoading";
    }
    public static void Read()
    {
        reads++;
        sInteractiveLoadScreens = [3, 1, 3];
    }
    public static int IsProfilerEnabled() => 0;
    public static long QpcNowTicks() => throw new Exception("Disabled timer");
    public static void EmitProfileSample(uint id, long start, long end, ulong tag, uint flags) => throw new Exception("Disabled emission");

    public static void Run(string dir)
    {
        foreach (bool pinned in new[] { false, true })
        foreach (bool stockUi in new[] { false, true })
        {
            var prefix = Path.Combine(dir, "load-" + (pinned ? "all" : "skipUnusedInteractiveData") + "-");
            using var game = ModuleDefinition.ReadModule(prefix + "Sims3GameplaySystems.dll");
            using var ui = ModuleDefinition.ReadModule(prefix + "UI.dll");
            using var test = ModuleDefinition.CreateModule("FastLoad" + Guid.NewGuid().ToString("N"), ModuleKind.Dll);
            var host = typeof(FastLoadTests);
            var owner = new TypeDefinition("Test", "Load", TypeAttributes.Public, test.TypeSystem.Object);
            test.Types.Add(owner);
            void Copy(TypeDefinition source, string name)
            {
                var m = source.Methods.Single(x => x.Name == name);
                foreach (var i in m.Body.Instructions)
                {
                    if (i.Operand is FieldReference f)
                        i.Operand = test.ImportReference(host.GetField(f.Name)!);
                    else if (i.Operand is TypeReference)
                        i.Operand = test.ImportReference(stockUi ? typeof(object) : host);
                    else if (i.Operand is MethodReference call)
                    {
                        i.Operand = call.Name switch
                        {
                            ".ctor" when call.DeclaringType.Name == "Function" => test.ImportReference(typeof(Action).GetConstructors().Single()),
                            ".ctor" => test.ImportReference(typeof(List<int>).GetConstructor(Type.EmptyTypes)!),
                            "Invoke" => test.ImportReference(typeof(Action).GetMethod("Invoke")!),
                            "get_Count" => test.ImportReference(typeof(List<int>).GetMethod("get_Count")!),
                            "CoreBridge_ReadInteractiveData" => test.ImportReference(host.GetMethod("Read")!),
                            "GetTypeFromHandle" or "GetField" or "SetValue" => test.ImportReference(call),
                            _ => test.ImportReference(host.GetMethod(call.Name)!)
                        };
                    }
                }
                foreach (var v in m.Body.Variables) v.VariableType = test.ImportReference(v.VariableType);
                foreach (var h in m.Body.ExceptionHandlers)
                    if (h.CatchType != null) h.CatchType = test.ImportReference(h.CatchType);
                m.ReturnType = test.ImportReference(m.ReturnType);
                m.Attributes = MethodAttributes.Public | MethodAttributes.Static;
                source.Methods.Remove(m);
                owner.Methods.Add(m);
            }
            Copy(game.GetType("Sims3.Gameplay.UI.InteractiveLoadingScreenModel"), "ParseInteractiveLoadingData");
            Copy(ui.GetType("Sims3.UI.LoadingScreenController"), "CoreBridge_EnsureInteractiveData");
            using var stream = new MemoryStream();
            test.Write(stream);
            var type = System.Reflection.Assembly.Load(stream.ToArray()).GetType("Test.Load")!;
            var startup = type.GetMethod("ParseInteractiveLoadingData")!.CreateDelegate<Action>();
            var ensure = type.GetMethod("CoreBridge_EnsureInteractiveData")!.CreateDelegate<Func<bool>>();
            foreach (var value in new uint[] { 0, 1, 2 })
            {
                option = value;
                available = value != 2;
                CoreBridge_FastLoadLazyV1 = CoreBridge_FastLoadStaticV1 = null;
                sInteractiveLoadScreens = null;
                reads = 0;
                if (ensure()) throw new Exception("Null catalog selected");
                startup();
                bool deferred = !stockUi && (pinned || value == 0);
                if (sInteractiveLoadScreens == null || reads != (deferred ? 0 : 1) ||
                    deferred && sInteractiveLoadScreens.Count != 0) throw new Exception("Unexpected boot state");
                if (!pinned || stockUi)
                {
                    option = 1;
                    if (!ensure() || !ensure() || reads != 1 || !sInteractiveLoadScreens.SequenceEqual(new[] { 3, 1, 3 }))
                        throw new Exception("Lazy reload mismatch");
                    sInteractiveLoadScreens.Clear();
                    if (ensure()) throw new Exception("Empty catalog selected");
                }
            }
        }
        Console.WriteLine("PASS FastLoad emitted startup and lazy catalog IL");
    }
}
