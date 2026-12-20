using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace PatcherVerifier;

internal static class GridVerifier
{
    internal static void Check(ModuleDefinition module, bool timing, bool index, bool filter, bool reuse)
    {
        var category = module.GetType("Sims3.UI.CAS.CASClothingCategory");
        var row = module.GetType("Sims3.UI.CAS.CASClothingRow");
        var utils = module.GetType("Sims3.UI.UIUtils");
        var catalog = module.GetType("Sims3.UI.CatalogProductFilter");
        var cell = module.GetType("Sims3.UI.CatalogProductFilter/Cell");
        var grid = module.GetType("Sims3.UI.ItemGrid");
        var owners = new[] { category, row, utils, catalog, cell, grid };
        var methods = owners.SelectMany(t => t.Methods).Where(m => m.HasBody).ToArray();
        static int Calls(MethodDefinition method, string name) =>
            method.Body.Instructions.Count(i => i.Operand is MethodReference target && target.Name == name);
        static void Require(bool pass, string message)
        {
            if (!pass) throw new InvalidDataException(message);
        }
        var depth = category.Fields.SingleOrDefault(f => f.Name == "CoreBridge_GridDepth");
        Require((depth != null) == timing, "Unexpected scope");
        Require(!module.GetTypes().SelectMany(t => t.Fields).Any(f =>
                f.Name.StartsWith("CoreBridge_", StringComparison.Ordinal) &&
                f.CustomAttributes.Any(a => a.AttributeType.FullName == "System.ThreadStaticAttribute")),
                "Unsafe Mono TLS access in injected UI field");
        if (depth != null)
        {
            Require(depth.IsStatic && depth.FieldType.MetadataType == MetadataType.Int32 &&
                depth.CustomAttributes.Any(a => a.AttributeType.Name == "PersistableAttribute" &&
                    Equals(a.ConstructorArguments[0].Value, false)), "Missing scope attributes");
        }

        foreach (var m in methods.Where(m => m.Name.StartsWith("CoreBridge_") ||
                     m.Name is "AddGridItem" or "AddPresetGridItem" or "AddClothingItemAndPresets"))
            Program.ValidateMethodBodyIL(m, m.FullName);
        for (int id = 31; id <= 54; id++)
        {
            var name = id == 33 ? "AddGridItem" : "CoreBridge_Grid_" + id;
            var m = methods.SingleOrDefault(m => m.Name == name);
            if (!timing)
            {
                Require(id == 33 ? m != null && Calls(m, "EmitProfileSample") == 0 : m == null, $"Unexpected {name}");
                continue;
            }
            if (m == null) throw new InvalidDataException($"Missing {name}");
            m.Body.SimplifyMacros();
            var code = m.Body.Instructions;
            Require(Calls(m, "EmitProfileSample") == 1 && Calls(m, "QpcNowTicks") == 2 &&
                code.Any(i => i.OpCode == OpCodes.Ldc_I4 && Equals(i.Operand, id)) &&
                m.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Finally), $"Invalid timing {id}");
            if (id != 33)
            {
                Require(m.IsStatic && m.Body.InitLocals, $"Invalid timing shim {id}");
                var call = code.Single(i => i.Operand is MethodReference target &&
                    target.DeclaringType.FullName != "CoreBridge.Injected.NativeStub");
                var callee = (MethodReference)call.Operand;
                var args = callee.Parameters.Select(p => p.ParameterType.FullName);
                if (callee.HasThis) args = args.Prepend(callee.DeclaringType.FullName);
                Require(m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(args) &&
                    m.ReturnType.FullName == callee.ReturnType.FullName &&
                    (call.OpCode == OpCodes.Callvirt) == (id is 31 or 32 or 35 or 36 or 41 or 43 or 48 or 51 or 53 or 54),
                    $"Invalid receiver or call signature {id}");
                if (id == 32)
                {
                    var handler = m.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Finally);
                    var writes = code.Where(i => i.OpCode == OpCodes.Stsfld && i.Operand == depth).ToArray();
                    Require(writes.Length == 2 && writes[0].Previous.OpCode == OpCodes.Add &&
                        writes[0].Offset < handler.TryStart.Offset && writes[1].Previous.OpCode == OpCodes.Sub &&
                        writes[1].Offset >= handler.HandlerStart.Offset && writes[1].Offset < handler.HandlerEnd.Offset,
                        "Unbalanced CAS grid scope");
                }
                Require(!code.Any(i => i.OpCode.Code is Code.Newobj or Code.Newarr or Code.Box), $"Allocating shim {id}");
                int sites = id is 34 or 35 or 36 or 39 or 50 or 51 ? 2 : 1;
                Require(methods.Sum(other => Calls(other, name)) == sites, $"Disconnected shim {id}");
            }
            if (id >= 32)
                Require(code.Any(i => i.OpCode == OpCodes.Ldsfld && i.Operand == depth) &&
                    code.Count(i => i.OpCode == OpCodes.Stsfld && i.Operand == depth) == (id == 32 ? 2 : 0), $"Scope error {id}");
        }

        var begin = grid.Methods.Single(m => m.Name == "BeginPopulating");
        var add = category.Methods.Single(m => m.Name == "AddGridItem");
        var batch = grid.Methods.SingleOrDefault(m => m.Name == "CoreBridge_CAS_BeginPopulating");
        Require(Calls(add, "CoreBridge_Take") == (reuse ? 1 : 0), "Unexpected attached row path");
        if (reuse)
        {
            var report = category.Methods.Single(m => m.Name == "CoreBridge_Report");
            Require(Calls(report, "EmitProfileSample") == (timing ? 1 : 0) &&
                !report.Body.Instructions.Any(i => i.OpCode == OpCodes.Box || i.OpCode == OpCodes.Newobj) &&
                Calls(add, "CoreBridge_StartStore") == 1 && Calls(add, "CoreBridge_EndStore") == 1,
                "Missing Store replacement or unexpected counter instrumentation");
            var run = category.Methods.Single(m => m.Name == "CoreBridge_Run");
            var prepare = grid.Methods.Single(m => m.Name == "CoreBridge_Prepare");
            var reset = row.Methods.Single(m => m.Name == "CoreBridge_Reset");
            var ready = row.Methods.Single(m => m.Name == "CoreBridge_Ready");
            Require(Calls(run, "CoreBridge_Report") == 2, "Missing hit or fallback counter");
            Require(batch != null && Calls(run, "CoreBridge_CAS_PopulateGrid") == 2 &&
                run.Body.ExceptionHandlers.Single().HandlerType == ExceptionHandlerType.Catch &&
                Calls(run, "CoreBridge_Abort") == 1 && Calls(run, "get_CurrentSimDescription") == 1,
                "Missing cold replay or Sim guard");
            Require(Calls(prepare, "ClearCell") == 1 && Calls(prepare, "ScrollToCell") == 1 &&
                Calls(prepare, "set_SelectedItem") == 1 && Calls(reset, "Dispose") == 1 &&
                Calls(ready, "get_Disposed") >= 1 && Calls(ready, "get_InitCalled") == 1, "Missing row lifecycle guard");
            foreach (var name in new[] { "Hot", "Next", "Sim" })
            {
                var field = category.Fields.Single(f => f.Name == "CoreBridge_" + name);
                Require(!field.IsStatic && field.CustomAttributes.Any(a => a.AttributeType.Name == "PersistableAttribute" &&
                    Equals(a.ConstructorArguments[0].Value, false)), "Persistent row state");
            }
            Require(Calls(add, timing ? "CoreBridge_Grid_36" : "AddItem") == 2 &&
                Calls(add, "set_SelectedItem") == 3 && Calls(add, "PopulateGrid") == 1 &&
                Calls(add, timing ? "CoreBridge_Grid_34" : "LoadLayout") == 2,
                "Changed insertion, selection or row lifetime");
        }
        Require(Calls(begin, "Refresh") == 1 && Calls(begin, "UpdateScrollbar") == 1, "Shared grid changed");
        Require(grid.Methods.Any(m => m.Name == "CoreBridge_CAS_BeginPopulating") == (timing || reuse), "Missing scoped grid");
        var source = utils.Methods.Single(m => m.Name == "GetCustomContentType" && m.Parameters.Count == 2);
        Require(Calls(source, "GetDesignPresetIndexFromId") == 2, "Public UI helper changed");
        var helper = utils.Methods.SingleOrDefault(m => m.Name == "CoreBridge_CAS_GetCustomContentType");
        Require(index == (helper != null), "Unexpected index helper");
        if (helper != null)
            Require(Calls(helper, "GetDesignPresetIndexFromId") == 1 && Calls(helper, "IsUserDesignPreset") == 1 &&
                methods.Sum(m => Calls(m, helper.Name)) == 1, "Duplicate or missing lookup");

        var clones = catalog.Methods.Concat(cell.Methods).Where(m => m.Name.StartsWith("CoreBridge_CAS_")).ToArray();
        Require(clones.Length == (filter ? 6 : 0), "Unexpected filter helpers");
        if (!filter) return;
        var leaf = clones.Single(m => m.Name.EndsWith("Internal"));
        Require(Calls(leaf, "GetCASCustomContentType") == 1 &&
            leaf.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldind_U1) &&
            leaf.Body.Instructions.Any(i => i.OpCode == OpCodes.Stind_I1), "Missing lazy filter guard");
        foreach (var clone in clones)
        {
            Require(methods.Any(m => m.Body.Instructions.Any(i => i.Operand == clone)), $"Disconnected {clone}");
            Require(clone.Body.InitLocals && clone.Parameters.Count is 2 or 4, "Invalid filter signature");
            if (clone.Parameters.Count == 4)
                Require(clone.Parameters.Skip(2).All(p => p.ParameterType.IsByReference), "Lost filter context");
        }
    }
}
