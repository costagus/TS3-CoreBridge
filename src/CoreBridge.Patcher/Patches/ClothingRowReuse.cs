using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.CasPresetPatches;

namespace CoreBridge.Patcher.Patches;

internal static class ClothingRowReuse
{
    private const string Category = "Sims3.UI.CAS.CASClothingCategory";
    private const string Grid = "Sims3.UI.ItemGrid";
    private const string Window = "Sims3.UI.WindowBase";

    internal static bool CanApply(ModuleDefinition module, MethodDefinition? preset)
    {
        var populate = Match(module, Category, "PopulateGrid", "D7A3742A0D6EFF4F90AE1AB0DE87BAFF");
        var begin = Match(module, Grid, "BeginPopulating", "821AACB2BE11571C08C8C6A013D33511");
        var add = Match(module, Category, "AddGridItem", "05EE348802693DC83F7940FD0C8C1728");
        return Match(module, Category, "Unload", "0A86505AFDF402C5C9DB96F03FC619A4") != null &&
            Match(module, Row, "PopulateGrid", "C35662E93BBF269153DB7376030A55D6") != null &&
            Match(module, Row, "Dispose", "B3065ACA31F750B7B05E016B525DB0A5") != null &&
            Match(module, Row, "Init", "5CE5896C3DB83F27B0A0004F6C26DE94") != null &&
            Match(module, Row, "SetWindowData", "1CFA1AE0C834A4D5D3FC0AAF744CCD6A") != null &&
            Match(module, Grid, "AddItem", "D513911305962DDED50C4BD0286F99FE") != null &&
            Match(module, Grid, "LegalToPlaceItem", "96D9E398F27A1F2A6071A796217C0497") != null &&
            Match(module, Grid, "OnPopulateTick", "85451DAC1C25929B17F7CB28CA0844CA") != null &&
            Match(module, Grid, "Clear", "D6876B154FA5E62B22153C258E4896D3") != null &&
            Match(module, Grid, "AbortPopulating", "C8CF2DC4774A8241303834ED9BBFB9D1") != null &&
            Match(module, Grid, "set_SelectedItem", "C54F959307BA33F09045F389C3B7BA19") != null &&
            preset != null && populate != null && add != null && begin is { IsVirtual: false } &&
            populate.Body.Instructions[79].Operand == begin &&
            populate.Body.Instructions[78].OpCode == OpCodes.Ldnull &&
            !begin.DeclaringType.Methods.Any(m => m.Name == "CoreBridge_CAS_BeginPopulating") &&
            Match(module, Row, "CreateGridItems", "40A27A94A23118DC09DA7EF0579F06FD") != null &&
            Match(module, Row, "AddClothingItemAndPresets", "A1F6ABF2F6A36C8982EC712F5EB1AE07", 188, 221, 225) != null &&
            Match(module, Row, "get_SelectedItem", "2A6179E74421AE0D27FD446052692DE5") != null &&
            Match(module, Row, "set_CASPart", "E45EBB61DD2591A50483F093BBF88F22") != null &&
            Match(module, Row, "set_RowController", "AA3D49AD45D97F0EFB7001EB0F401B54") != null &&
            Match(module, Row, "set_UseEp5AsBaseContent", "9BE58F90679563234210D24A0398D0C3") != null &&
            Match(module, Window, "get_Disposed", "1FE4BBD3F71619679C0EE7BE4EEAF738") != null &&
            Match(module, Window, "get_InitCalled", "8708E8C0AAFD37AF553A24F272C4781D") != null;
    }

    internal static void EnableCounters(ModuleDefinition module)
    {
        var report = module.GetType(Category).Methods.Single(m => m.Name == "CoreBridge_Report");
        var stub = module.GetType(NativeStubEmitter.StubFullName);
        var emit = stub.Methods.Single(m => m.Name == "EmitProfileSample");
        var il = report.Body.GetILProcessor();
        report.Body.Instructions.Clear();
        il.Emit(OpCodes.Ldc_I4, 5500);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Call, emit);
        il.Emit(OpCodes.Ret);
    }

    internal static void Apply(MethodDefinition populate, MethodDefinition add)
    {
        var owner = add.DeclaringType;
        var types = add.Module.TypeSystem;
        var hot = PatchHelpers.Transient(owner, "Hot", types.Boolean);
        var next = PatchHelpers.Transient(owner, "Next", types.Int32);
        var sim = PatchHelpers.Transient(owner, "Sim", types.Object);
        var original = Copy(populate);
        new AttachedRowEmitter(add.Module, (TypeReference)add.Body.Instructions[5].Operand).Install();
        MethodDefinition Helper(string name) => owner.Methods.Single(m => m.Name == "CoreBridge_" + name);

        var unload = owner.Methods.Single(m => m.Name == "Unload");
        var il = unload.Body.GetILProcessor();
        var at = unload.Body.Instructions[10];
        il.InsertBefore(at, il.Create(OpCodes.Ldsfld, owner.Fields.Single(f => f.Name == "gSingleton")));
        il.InsertBefore(at, il.Create(OpCodes.Ldnull));
        il.InsertBefore(at, il.Create(OpCodes.Stfld, sim));

        populate.Body = new MethodBody(populate);
        il = populate.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, Helper("Run"));
        il.Emit(OpCodes.Ret);

        var c = original.Body.Instructions.ToArray();
        il = original.Body.GetILProcessor();
        il.InsertBefore(c[3], il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(c[3], il.Create(OpCodes.Ldfld, hot));
        il.InsertBefore(c[3], il.Create(OpCodes.Brtrue, c[5]));

        var body = add.Body;
        c = body.Instructions.ToArray();
        body.SimplifyMacros();
        il = body.GetILProcessor();
        void WhenHot(int index, params Instruction[] instructions)
        {
            il.InsertBefore(c[index], il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(c[index], il.Create(OpCodes.Ldfld, hot));
            il.InsertBefore(c[index], il.Create(OpCodes.Brfalse, c[index]));
            foreach (var instruction in instructions) il.InsertBefore(c[index], instruction);
        }
        var row = body.Variables[3];
        WhenHot(10, il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, Helper("Take")),
            il.Create(OpCodes.Stloc, row), il.Create(OpCodes.Br, c[18]));
        WhenHot(47, il.Create(OpCodes.Ldloc, row), il.Create(OpCodes.Ldc_I4_1),
            il.Create(OpCodes.Callvirt, add.Module.GetType(Row).Methods.Single(m => m.Name == "PopulateGrid" && m.Parameters.Count == 1)),
            il.Create(OpCodes.Br, c[52]));
        foreach (var index in new[] { 76, 95, 114 })
            WhenHot(index, il.Create(OpCodes.Pop), il.Create(OpCodes.Ldarg_0),
                il.Create(OpCodes.Ldfld, next), il.Create(OpCodes.Br, c[index + 1]));

        var done = (Instruction)c[46].Operand;
        WhenHot(133, il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, next), il.Create(OpCodes.Brtrue, c[133]),
            il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, Helper("EmptyStore")),
            il.Create(OpCodes.Ldc_I4_1), il.Create(OpCodes.Stloc, body.Variables[0]), il.Create(OpCodes.Br, done));

        var grid = add.Module.GetType(Grid);
        WhenHot(166, il.Create(OpCodes.Ldarg_1),
            il.Create(OpCodes.Callvirt, grid.Methods.Single(m => m.Name == "CoreBridge_StartStore")));
        WhenHot(171, il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Ldloc, body.Variables[7]),
            il.Create(OpCodes.Callvirt, grid.Methods.Single(m => m.Name == "CoreBridge_EndStore")));

        // A rejected part changes the prefix length. Restart before the next callback.
        var rejected = il.Create(OpCodes.Ldarg_0);
        c[46].Operand = rejected;
        il.Append(rejected);
        il.Emit(OpCodes.Ldfld, hot);
        il.Emit(OpCodes.Brfalse, done);
        var exception = new TypeReference("System", "InvalidOperationException", add.Module, types.CoreLibrary);
        il.Emit(OpCodes.Newobj, new MethodReference(".ctor", types.Void, exception) { HasThis = true });
        il.Emit(OpCodes.Throw);
        var noOffers = il.Create(OpCodes.Ldarg_0);
        c[165].Operand = noOffers;
        il.Append(noOffers);
        il.Emit(OpCodes.Ldfld, hot);
        il.Emit(OpCodes.Brtrue, rejected);
        il.Emit(OpCodes.Br, c[171]);
        body.OptimizeMacros();
    }
}
