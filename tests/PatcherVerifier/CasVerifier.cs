using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace PatcherVerifier;

internal static class CasVerifier
{
    internal static int Check(Dictionary<string, string> args)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(args["input"])));
        using var image = ModuleDefinition.ReadModule(args["input"], new ReaderParameters { AssemblyResolver = resolver });
        if (args.TryGetValue("fixture", out var output))
        {
            var (owner, target, count) = args.GetValueOrDefault("change") switch
            {
                "alarm" or "simler" => ("Sims3.Gameplay.Utilities.AlarmManager", "Simulate", 0),
                "age" => ("Sims3.Gameplay.CAS.OutfitUtils", "PartMatchesSim", 4),
                "presetIndex" => ("Sims3.UI.UIUtils", "GetCustomContentType", 2),
                "presetFilter" => ("Sims3.UI.CatalogProductFilter/Cell", "ObjectMatchesFilterInternal", 2),
                "reset" => ("Sims3.UI.CAS.CASClothingRow", "SetWindowData", 3),
                "reuse" => ("Sims3.UI.CAS.CASClothingRow", "CreateGridItems", 1),
                "hair" => ("Sims3.UI.CAS.CASHair", "HideUnusedIcons", 0),
                "clothing" => ("Sims3.UI.CAS.CASClothingCategory", "HideUnusedIcons", 0),
                _ => ("Sims3.Gameplay.CAS.CASLogic", "GetVisibleCASParts", 2)
            };
            var method = image.GetType(owner).Methods.Single(m => m.Name == target && m.Parameters.Count == count);
            method.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Nop));
            if (args.GetValueOrDefault("change") == "simler")
                image.Types.Add(new TypeDefinition("Ts3Fixes", "simler90Extras", TypeAttributes.Public, image.TypeSystem.Object));
            image.Write(output);
            return 0;
        }
        if (args.ContainsKey("guarded"))
        {
            var alarm = image.GetType("Sims3.Gameplay.Utilities.AlarmManager").Methods.Single(m => m.Name == "Simulate");
            using var original = ModuleDefinition.ReadModule(args["guarded"]);
            var before = original.GetType(alarm.DeclaringType.FullName).Methods.Single(m => m.Name == "Simulate");
            if (!alarm.Body.Instructions.Select(i => i.ToString()).SequenceEqual(before.Body.Instructions.Select(i => i.ToString())) ||
                alarm.Body.ExceptionHandlers.Count != before.Body.ExceptionHandlers.Count ||
                !image.GetType("Sims3.Gameplay.Actors.SimUpdate").Methods.Single(m => m.Name == "Simulate")
                    .Body.Instructions.Any(i => i.Operand is MethodReference { Name: "EmitProfileSample" }))
                throw new InvalidDataException("Divergent alarm was rewritten or independent instrumentation was lost.");
            return 0;
        }
        bool byBody = bool.Parse(args["index"]);
        bool age = bool.Parse(args["age"]);
        bool indexed = byBody || age;
        bool timing = bool.Parse(args["timing"]);
        bool ui = image.Name == "UI.dll";
        var type = image.GetType(ui ? "Sims3.UI.CAS.CASClothingCategory" : "Sims3.Gameplay.CAS.CASLogic");
        if (image.Runtime != TargetRuntime.Net_2_0 ||
            image.AssemblyReferences.Any(a => a.Name is "System.Runtime" or "System.Private.CoreLib" or "CoreBridge.Patcher"))
            throw new InvalidDataException("CAS image is not CLR 2 compatible.");

        void Verify(string name, int parameters, int id)
        {
            var method = type.Methods.Single(m => m.Name == name && m.Parameters.Count == parameters);
            method.Body.SimplifyMacros();
            var code = method.Body.Instructions;
            int Calls(string target) => code.Count(i => i.Operand is MethodReference m && m.Name == target);
            if (Calls("EmitProfileSample") != (timing ? 1 : 0) ||
                timing && (!code.Any(i => i.OpCode == OpCodes.Ldc_I4 && Equals(i.Operand, id)) ||
                !method.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Finally)) ||
                code.Any(i => i.OpCode.OperandType == OperandType.InlineBrTarget && i.Operand is not Instruction))
                throw new InvalidDataException($"Unexpected probe {id} in {name}");
            if (id is 29 or 30)
            {
                bool enabled = bool.Parse(args[id == 29 ? "clothing" : "hair"]);
                if (Calls("GetType") != (enabled ? 2 : 0) ||
                    method.Body.ExceptionHandlers.Count(h => h.HandlerType == ExceptionHandlerType.Finally) < 2 ||
                    id == 29 && Calls("IsValidClothingCategory") != (enabled ? 2 : 1) ||
                    id == 30 && code.Any(i => i.OpCode == OpCodes.Brtrue &&
                        i.Operand is Instruction { OpCode.Code: Code.Leave }) != enabled)
                    throw new InvalidDataException($"Bad icon guard {id}");
            }
            if (!ui && indexed)
            {
                var call = code.Single(i => i.Operand is MethodReference { Name: "CoreBridge_SelectParts" });
                if (!Equals(call.Previous.Operand, age ? 1 : 0) || !Equals(call.Previous.Previous.Operand, byBody ? 1 : 0))
                    throw new InvalidDataException("Incorrect bucket flags");
            }
            if (!ui && (Calls("CoreBridge_SelectParts") != (indexed ? 1 : 0) ||
                Calls("AdjustAvailableCategoriesForCASMode") != 1 || Calls("PartMatchesSim") != 1))
                throw new InvalidDataException("CAS filter changed");
        }
        if (ui)
        {
            GridVerifier.Check(image, timing, bool.Parse(args["presetIndex"]), bool.Parse(args["presetFilter"]), bool.Parse(args.GetValueOrDefault("reuse", "false")));
            Verify("SetTypeCategory", 2, 26);
            Verify("LoadParts", 0, 27);
            Verify("PopulateGrid", 0, 28);
            Verify("HideUnusedIcons", 0, 29);
            type = image.GetType("Sims3.UI.CAS.CASHair");
            Verify("HideUnusedIcons", 0, 30);
        }
        else
        {
            Verify("GetVisibleCASParts", 2, 25);
            if (type.Fields.Any(f => f.Name == "CoreBridge_CasIndex") != indexed)
                throw new InvalidDataException("Unexpected cache field");
            if (indexed)
            {
                var field = type.Fields.Single(f => f.Name == "CoreBridge_CasIndex");
                if (field.IsStatic || !field.CustomAttributes.Any(a => a.AttributeType.Name == "PersistableAttribute" &&
                        Equals(a.ConstructorArguments[0].Value, false))) throw new InvalidDataException("Persistent CAS state");
                foreach (string name in new[] { "LoadDB", "CleanBuilder", "set_CASMode" })
                    if (!type.Methods.Single(m => m.Name == name).Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && i.Operand == field))
                        throw new InvalidDataException($"Missing invalidation in {name}");
                var select = type.Methods.Single(m => m.Name == "CoreBridge_SelectParts");
                if (!select.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "Reset" }) ||
                    select.Body.ExceptionHandlers.Single().CatchType.FullName != "System.InvalidOperationException")
                    throw new InvalidDataException("Missing version guard");
            }
        }
        Console.WriteLine($"[PASS] {image.Name} CAS index={indexed}, timing={timing}");
        return 0;
    }
}
