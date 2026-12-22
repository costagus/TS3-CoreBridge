using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static Mono.Cecil.Cil.Instruction;
using static Mono.Cecil.Cil.OpCodes;

namespace CoreBridge.Patcher.Patches;

internal static partial class FastLoadPatches
{
    const string Model = "Sims3.Gameplay.UI.InteractiveLoadingScreenModel";
    const string Screen = "Sims3.UI.LoadingScreenController";
    const string Exit = "Sims3.UI.CAS.CASExitLoadScreen";
    const string Parse = "ParseInteractiveLoadingData";
    const string Choose = "CreateInteractiveLoadingScreenIfEnabled";

    internal static IEnumerable<ProbeDefinition> Probes()
    {
        static ProbeDefinition Timer(uint id, string type, string name, params string[] args) => new()
        {
            Group = "FastLoad", ProbeId = id, TypeName = type, MethodName = name,
            Assembly = id == 55 ? "Sims3GameplaySystems.dll" : "UI.dll",
            ParameterTypes = [..args], ProbeKind = ProbeKind.MethodTiming
        };
        yield return Timer(55, Model, Parse);
        yield return Timer(56, Screen, "Init");
        yield return Timer(57, Screen, "Unload");
        yield return Timer(58, Exit, ".ctor", "System.Boolean");
    }

    // Fingerprint pristine signatures, locals, opcodes, targets, member scopes and exception regions.
    static MethodDefinition? Match(TypeDefinition? owner, string name, string expected)
    {
        var methods = owner?.Methods.Where(m => m.Name == name).ToArray();
        if (methods is not [var method] || !method.HasBody || method.HasGenericParameters) return null;
        string layout = string.Join("\n", GameplayGuard.Layout(method).Select(line =>
            line.Contains(": ldc.r", StringComparison.Ordinal) ? line.Replace(',', '.') : line));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(layout))).StartsWith(expected, StringComparison.Ordinal)
            ? method : null;
    }

    static void Before(MethodDefinition method, Instruction at, params Instruction[] code)
    {
        var il = method.Body.GetILProcessor();
        foreach (var i in code) il.InsertBefore(at, i);
    }

    static FieldDefinition Field(TypeDefinition t, string name) => t.Fields.Single(f => f.Name == name);

    internal static Dictionary<uint, bool> Apply(ModuleDefinition module, PatchManifest plan,
        List<ProbeDefinition> probes, List<string> applied, Action<string> reject, Func<NativeStubMethods> stub)
    {
        var handled = new Dictionary<uint, bool>();
        bool Timing(uint id) => probes.Any(p => p.Group == "FastLoad" && p.ProbeId == id);
        void Flag(bool enabled, string name, bool valid, Action patch)
        {
            if (!enabled) return;
            if (!valid) { reject(name); return; }
            patch();
            applied.Add(name);
        }

        if (module.Assembly.Name.Name == GameplayGuard.Name && (plan.SkipUnusedInteractiveData || Timing(55)))
        {
            var parse = Match(module.GetType(Model), Parse, "360438BE0619137D5D2AB6C6");
            if (Timing(55) && parse == null) { handled[55] = false; reject("probe 55"); }
            Flag(plan.SkipUnusedInteractiveData, "skipUnusedInteractiveData", parse != null &&
                parse.DeclaringType.Methods.All(m => m.Name != "CoreBridge_ReadInteractiveData") &&
                module.AssemblyReferences.Count(a => a.Name == "SimIFace") == 1,
                () => Defer(parse!, plan.ForceStaticLoading));
        }
        if (module.Assembly.Name.Name != "UI" || !(plan.SkipUnusedInteractiveData || plan.ForceStaticLoading ||
            plan.ShortenLoadDismissal || plan.ShortenCasExitMinimum || probes.Any(p => p.Group == "FastLoad"))) return handled;

        bool transient = module.GetMemberReferences().OfType<MethodReference>().Count(m =>
            m.DeclaringType.FullName == "Sims3.SimIFace.PersistableAttribute" && m.Name == ".ctor" &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.MetadataType == MetadataType.Boolean) == 1;
        var screen = module.GetType(Screen);
        var exit = module.GetType(Exit);
        var choose = Match(screen, Choose, "5119D32945D0717994E4139F");
        var next = Match(screen, "SetNextLoadingScreen", "CC1A5C3760AF4291448C0BC0");
        var tick = Match(screen, "OnTick", "FA93CBADD5E489B8C027FEF1");
        var unload = Match(screen, "Unload", "C6B062D0D4F7E4030ECD2084");
        var init = Match(screen, "Init", "7C9D2F5FE4AA516E72362072");
        var dispose = Match(screen, "Dispose", "6906E39E3C3BF75493811CDB");
        var ctor = Match(exit, ".ctor", "BD69F8DDC87CB5A136F1250D");
        var close = Match(exit, "Dispose", "80286363E68E6CD9BC489960");
        var wait = Match(exit, "WaitCloseTask", "9DCE27C97A84CB2E54FD2E26");
        var fade = Match(exit, "OnFadeTick", "9AA225056DDAA00A1213EABB");

        var callback = module.GetType("Sims3.UI.Function");
        bool slotAvailable = transient && callback?.Methods.Count(m => m.Name == "Invoke" &&
            m.HasThis && m.ReturnType.MetadataType == MetadataType.Void && m.Parameters.Count == 0) == 1 &&
            screen != null && screen.Fields.All(f => f.Name != "CoreBridge_" + Slot(plan.ForceStaticLoading)) &&
            screen.Fields.Any(f => f.Name == "sInteractiveLoadScreens" && f.IsPublic && f.IsStatic) &&
            screen.Methods.All(m => m.Name != "CoreBridge_EnsureInteractiveData");
        Flag(plan.SkipUnusedInteractiveData, "skipUnusedInteractiveData", choose != null && next != null && slotAvailable,
            () => InstallLoader(choose!, next!, plan.ForceStaticLoading));
        Flag(plan.ForceStaticLoading, "forceStaticLoading", choose != null, () =>
        {
            var read = choose!.Body.Instructions.Single(i => i.Offset == 0x0c);
            Before(choose, read.Next, Create(Ldc_I4_0), Create(Stloc_0));
        });
        if (choose != null && (plan.ForceStaticLoading || plan.SkipUnusedInteractiveData))
        {
            choose.Body.SimplifyMacros();
            choose.Body.OptimizeMacros();
        }
        Flag(plan.ShortenLoadDismissal, "shortenLoadDismissal", tick != null && unload != null && dispose != null &&
            screen!.Fields.Any(f => f.Name == "sbLoadingSaveGame" && f.IsStatic && f.FieldType.MetadataType == MetadataType.Boolean),
            () => ShortenDismissal(tick!));
        Flag(plan.ShortenCasExitMinimum, "shortenCasExitMinimum", ctor != null && wait != null && fade != null && close != null,
            () =>
            {
                // Keep the full deadline for household creation, which has no lot barrier.
                var seconds = ctor!.Body.Instructions.Single(i => i.Offset == 0xaa);
                Before(ctor, seconds, Create(Ldarg_1), Create(Brfalse, seconds), Create(Ldc_R8, 1d), Create(Br, seconds.Next));
            });

        void Span(uint id, MethodDefinition? start, MethodDefinition? end)
        {
            if (!Timing(id)) return;
            handled[id] = transient && start != null && end != null &&
                !start.DeclaringType.Fields.Any(f => f.Name == "CoreBridge_LoadStart" + id);
            if (!handled[id]) { reject($"probe {id}"); return; }
            Measure(id, start!, end!, stub());
        }
        Span(56, init, dispose);
        Span(57, unload, dispose);
        Span(58, ctor, close);
        return handled;
    }

    static void ShortenDismissal(MethodDefinition tick)
    {
        var owner = tick.DeclaringType;
        var seconds = tick.Body.Instructions.Single(i => i.Offset == 0x1ad);
        // Only ordinary static save loads. Preserve the five ticks and asynchronous teardown.
        Before(tick, seconds,
            Create(Ldsfld, Field(owner, "sbLoadingSaveGame")), Create(Brfalse, seconds),
            Create(Ldsfld, Field(owner, "sChosenLoadScreen")), Create(Ldc_I4_M1), Create(Bne_Un, seconds),
            Create(Ldsfld, Field(owner, "mSwapCallback")), Create(Brtrue, seconds),
            Create(Ldc_R4, .1f), Create(Br, seconds.Next));
        tick.Body.SimplifyMacros();
        tick.Body.OptimizeMacros();
    }

    static void Measure(uint id, MethodDefinition start, MethodDefinition end, NativeStubMethods stub)
    {
        var owner = start.DeclaringType;
        var field = PatchHelpers.Transient(owner, "LoadStart" + id, owner.Module.TypeSystem.Int64);
        var entry = id == 58 ? start.Body.Instructions.Single(i => i.Offset == 0x1a) : start.Body.Instructions[0];
        var code = new List<Instruction>();
        if (id == 57)
        {
            var current = Field(owner, "sInstance");
            code.AddRange([Create(Ldsfld, current), Create(Brfalse, entry),
                Create(Ldsfld, Field(owner, "sbRequestShutdownSet")), Create(Brtrue, entry)]);
        }
        code.Add(Create(Call, stub.IsProfilerEnabled));
        code.Add(Create(Brfalse, entry));
        code.Add(id == 57 ? Create(Ldsfld, Field(owner, "sInstance")) : Create(Ldarg_0));
        code.Add(Create(Call, stub.QpcNowTicks));
        code.Add(Create(Stfld, field));
        Before(start, entry, [..code]);

        var ret = end.Body.Instructions.Single(i => i.OpCode == Ret);
        var done = Create(Ret);
        // Retarget the previous span's fall-through as well as branches to the old return.
        ret.OpCode = Nop;
        var il = end.Body.GetILProcessor();
        foreach (var i in new[] { Create(Ldarg_0), Create(Ldfld, field), Create(Brfalse, done),
            Create(Call, stub.IsProfilerEnabled), Create(Brfalse, done), Create(Ldc_I4, (int)id),
            Create(Ldarg_0), Create(Ldfld, field), Create(Call, stub.QpcNowTicks),
            Create(Ldc_I4_0), Create(Conv_U8), Create(Ldc_I4_0), Create(Call, stub.EmitProfileSample), done })
            il.Append(i);
        end.Body.SimplifyMacros();
        end.Body.OptimizeMacros();
    }
}
