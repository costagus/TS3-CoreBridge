using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using System.Text.Json;

namespace PatcherVerifier;

internal static class FastLoadVerifier
{
    public static int Check(Dictionary<string,string> args)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args["input"])));
        using var image = ModuleDefinition.ReadModule(args["input"], new ReaderParameters { AssemblyResolver = resolver });
        var ui = image.Name == "UI.dll";
        var main = image.GetType(ui ? "Sims3.UI.LoadingScreenController" : "Sims3.Gameplay.UI.InteractiveLoadingScreenModel");
        var exit = image.GetType("Sims3.UI.CAS.CASExitLoadScreen");
        const string parse = "ParseInteractiveLoadingData";
        const string choose = "CreateInteractiveLoadingScreenIfEnabled";
        static MethodDefinition Find(TypeDefinition owner, string name) => owner.Methods.Single(m => m.Name == name);
        if (args.TryGetValue("fixture", out var path))
        {
            var method = args["flag"] switch
            {
                "forceStaticLoading" => Find(main, choose),
                "shortenLoadDismissal" => Find(main, "OnTick"),
                "shortenCasExitMinimum" => Find(exit, "WaitCloseTask"),
                _ => Find(main, ui ? "SetNextLoadingScreen" : parse)
            };
            method.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Nop));
            image.Write(path);
            return 0;
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(args["plan"]));
        bool Flag(string key) => doc.RootElement.GetProperty(key).GetBoolean();
        if (!doc.RootElement.GetProperty("planVersion").GetString()!.Split('/').Contains("fastload@2"))
            throw new InvalidDataException("Unexpected FastLoad plan");
        if (Flag("skipIntroMovies") && main.Methods.Any(m => m.Name.Contains("IntroMovies")))
            throw new InvalidDataException("Movie selection must stay native");
        bool timing = doc.RootElement.GetProperty("probes").EnumerateArray().Any(p => p.GetProperty("probeId").GetInt32() == 55);
        bool skip = Flag("skipUnusedInteractiveData");
        static void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidDataException(why);
        }
        Check(image.Runtime == TargetRuntime.Net_2_0 &&
            !image.AssemblyReferences.Any(a => a.Name is "System.Runtime" or "System.Private.CoreLib" or "CoreBridge.Patcher"), "CLR mismatch");
        foreach (var owner in ui ? new[] { main, exit } : new[] { main })
        {
            foreach (var field in owner.Fields.Where(f => f.Name.StartsWith("CoreBridge_")))
                Check(!field.CustomAttributes.Any(a => a.AttributeType.Name == "ThreadStaticAttribute") &&
                    field.CustomAttributes.Any(a => a.AttributeType.Name == "PersistableAttribute" &&
                    a.ConstructorArguments.Single().Value is false), "Persistent or thread static field");
            foreach (var method in owner.Methods.Where(m => m.HasBody))
            {
                method.Body.SimplifyMacros();
                var code = method.Body.Instructions;
                foreach (var i in code)
                    if (i.OperandTypeIsBranch() && (i.Operand is not Instruction target || !code.Contains(target)))
                        throw new InvalidDataException("Invalid branch in " + method.Name);
            }
        }

        static bool Calls(Instruction i, string name) => i.Operand is MethodReference m && m.Name == name;
        void Samples(MethodDefinition m, params int[] ids)
        {
            var code = m.Body.Instructions;
            Check(code.Count(i => Calls(i, "EmitProfileSample")) == (timing ? ids.Length : 0), m.Name + " samples");
            if (timing)
                foreach (int id in ids) Check(code.Any(i => i.OpCode == OpCodes.Ldc_I4 && Equals(i.Operand, id)), "Missing " + id);
        }
        if (!ui)
        {
            var entry = Find(main, parse);
            Samples(entry, 55);
            Check(entry.Body.Instructions.Any(i => Calls(i, "SetValue")) == skip, "Registration mismatch");
            if (skip)
            {
                Check(entry.Body.Instructions.Any(i => i.OpCode == OpCodes.Stsfld && i.Previous.OpCode == OpCodes.Newobj),
                    "Deferred list missing");
                Check(Find(main, "CoreBridge_ReadInteractiveData").Body.Instructions.Count(i => Calls(i,"ReadData")) == 2,
                    "Lost XML reads");
            }
            return 0;
        }

        Samples(Find(main, "Dispose"), 56, 57);
        Samples(Find(exit, "Dispose"), 58);
        var select = Find(main, choose).Body.Instructions;
        var read = select.Single(i => Calls(i, "GetOption"));
        Check((read.Next.Next.OpCode == OpCodes.Ldc_I4 && Equals(read.Next.Next.Operand, 0) &&
            read.Next.Next.Next.OpCode == OpCodes.Stloc) == Flag("forceStaticLoading"), "Bad static override");
        Check(select.Any(i => Calls(i, "CoreBridge_EnsureInteractiveData")) == skip, "Missing catalog check");
        Check(!select.Any(i => Calls(i,"SetOption")), "Options mutation");
        var tick = Find(main,"OnTick").Body.Instructions;
        Check(tick.Any(i => Equals(i.Operand, .1f)) == Flag("shortenLoadDismissal") &&
            tick.Any(i => Calls(i, "UnloadNow")) && tick.Any(i => Calls(i,"AddObject")), "Unsafe dismissal");
        Check(Find(exit,".ctor").Body.Instructions.Any(i => Equals(i.Operand,1d)) == Flag("shortenCasExitMinimum") &&
            Find(exit,"WaitCloseTask").Body.Instructions.Any(i => Calls(i,"WaitForLot")) &&
            Find(exit,"OnFadeTick").Body.Instructions.Any(i => Calls(i,"StopModal")), "CAS barrier");
        return 0;
    }

    static bool OperandTypeIsBranch(this Instruction i) =>
        i.OpCode.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget;
}
