using Mono.Cecil;
using Mono.Cecil.Cil;
using static CoreBridge.Patcher.Patches.CasPresetPatches;

namespace CoreBridge.Patcher.Patches;

internal static class CasGridTiming
{
    private const string Clothing = "Sims3.UI.CAS.CASClothingCategory";
    private enum Caller { Category, Add, Row, Preset, Grid }
    private record Site(uint Id, Caller Owner, string Name, params int[] Offsets);

    // Instruction indices refer to the guarded original bodies, before profiling.
    private static readonly Site[] Sites =
    [
        new(31, Caller.Category, "Clear", 4),
        new(32, Caller.Category, "BeginPopulating", 79),
        new(33, Caller.Add, "AddGridItem"),
        new(34, Caller.Add, "LoadLayout", 11, 134),
        new(35, Caller.Add, "CreateGridItems", 30, 149),
        new(36, Caller.Add, "AddItem", 51, 170),
        new(37, Caller.Row, "LoadXMLString", 40),
        new(38, Caller.Row, "PartDataGetPreset", 117),
        new(39, Caller.Row, "AddPresetGridItem", 96, 127),
        new(40, Caller.Preset, "GetCASThumbnailImage", 60),
        new(41, Caller.Preset, "ObjectMatchesFilter", 18),
        new(42, Caller.Preset, "GetCustomContentType", 7),
        new(43, Caller.Row, "GetDesignPreset", 60),
        new(44, Caller.Row, "SetCASPart", 10),
        new(45, Caller.Row, "PartDataNumPresets", 104),
        new(46, Caller.Row, "PartDataGetPresetId", 113),
        new(47, Caller.Row, "GetUIImageFromThumbnailKey", 210),
        new(48, Caller.Row, "ActiveWardrobeContains", 28),
        new(49, Caller.Row, "GetWornPart", 15),
        new(50, Caller.Row, "DesignPresetCompare", 83, 136),
        new(51, Caller.Add, "GetWindowByExportID", 15, 138),
        new(52, Caller.Grid, "UpdateScrollbar", 86),
        new(53, Caller.Grid, "Refresh", 89),
        new(54, Caller.Grid, "Invoke", 95),
    ];

    internal static IEnumerable<ProbeDefinition> Probes() => Sites.Select(site => new ProbeDefinition
    {
        ProbeId = site.Id, Group = "CAS", Assembly = "UI.dll", ProbeKind = ProbeKind.MethodTiming,
        TypeName = site.Owner switch
        {
            Caller.Category or Caller.Add => Clothing, Caller.Grid => "Sims3.UI.ItemGrid", _ => Row
        },
        MethodName = site.Name
    });

    internal static Dictionary<uint, MethodDefinition> Prepare(ModuleDefinition module, MethodDefinition? preset,
        List<ProbeDefinition> probes, Action<string> reject, out FieldDefinition? scope, bool reuse)
    {
        var methods = new Dictionary<uint, MethodDefinition>();
        var category = Match(module, Clothing, "PopulateGrid", "D7A3742A0D6EFF4F90AE1AB0DE87BAFF");
        var add = Match(module, Clothing, "AddGridItem", "05EE348802693DC83F7940FD0C8C1728");
        var row = Match(module, Row, "AddClothingItemAndPresets", "A1F6ABF2F6A36C8982EC712F5EB1AE07", 188, 221, 225);
        MethodDefinition? grid = null;
        scope = null;
        bool Requested(uint id) => probes.Any(p => p.Group == "CAS" && p.ProbeId == id);
        if (category?.DeclaringType.Fields.Any(f => f.Name == "CoreBridge_GridDepth") == true ||
            new[] { Clothing, Row, "Sims3.UI.ItemGrid" }.Any(type => module.GetType(type)?.Methods
                .Any(m => m.Name.StartsWith("CoreBridge_Grid_", StringComparison.Ordinal)) == true))
        {
            reject("existing grid instrumentation");
            probes.RemoveAll(p => p.Group == "CAS" && p.ProbeId is >= 31 and <= 54);
            return methods;
        }
        if (category != null && (reuse || Requested(32)))
        {
            // Time the CAS call path without adding any probes to other ItemGrid callers.
            var begin = Match(module, "Sims3.UI.ItemGrid", "BeginPopulating", "821AACB2BE11571C08C8C6A013D33511");
            if (begin != null && !begin.IsVirtual && category.Body.Instructions[79].Operand == begin &&
                !begin.DeclaringType.Methods.Any(m => m.Name == "CoreBridge_CAS_BeginPopulating") &&
                (reuse || Sites.Any(s => s.Owner == Caller.Grid && Requested(s.Id))))
            {
                grid = Copy(begin);
                category.Body.Instructions[79].Operand = grid;
            }
            // CAS widgets run on the UI path. TS3's Mono can resolve thread statics
            // with a null TLS record, even before a managed null check could run.
            if (Requested(32))
                scope = PatchHelpers.Transient(category.DeclaringType, "GridDepth", module.TypeSystem.Int32,
                FieldAttributes.Static | FieldAttributes.Assembly);
        }
        foreach (var site in Sites)
        {
            if (!Requested(site.Id)) continue;
            var caller = site.Owner switch
            {
                Caller.Category => category, Caller.Add => add, Caller.Row => row, Caller.Grid => grid, _ => preset
            };
            if (caller == null || site.Id >= 32 && scope == null)
            {
                reject($"probe {site.Id} ({site.Name})");
                probes.RemoveAll(p => p.Group == "CAS" && p.ProbeId == site.Id);
                continue;
            }
            methods.Add(site.Id, site.Id == 33 ? caller : WrapSite(caller, site));
        }
        if (reuse) ClothingRowReuse.Apply(category!, add!);
        return methods;
    }

    // Static shims consume the same stack as the original call, including its receiver.
    private static MethodDefinition WrapSite(MethodDefinition caller, Site site)
    {
        var calls = site.Offsets.Select(index => caller.Body.Instructions[index]).ToArray();
        var target = (MethodReference)calls[0].Operand;
        if (calls.Any(c => c.Operand != target || c.OpCode != calls[0].OpCode) ||
            target.Name != site.Name && target.Name != "CoreBridge_CAS_" + site.Name)
            throw new InvalidDataException($"Unexpected clothing call for {site.Id}");
        var method = new MethodDefinition("CoreBridge_Grid_" + site.Id,
            MethodAttributes.Private | MethodAttributes.Static, target.ReturnType);
        caller.DeclaringType.Methods.Add(method);
        if (target.HasThis) method.Parameters.Add(new ParameterDefinition(target.DeclaringType));
        foreach (var p in target.Parameters) method.Parameters.Add(new ParameterDefinition(p.ParameterType));
        var il = method.Body.GetILProcessor();
        foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
        il.Emit(calls[0].OpCode, target);
        il.Emit(OpCodes.Ret);
        foreach (var call in calls)
        {
            call.OpCode = OpCodes.Call;
            call.Operand = method;
        }
        return method;
    }
}
