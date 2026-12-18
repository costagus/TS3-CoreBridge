using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class EnvironmentScorePatches
{
    private const string Update = Gameplay + "Actors.SimUpdate";
    private const string Tuning = Gameplay + "Abstracts.EnvironmentScore";

    private static int ScoreLimit(int count, float floor, float contribution)
    {
        if (floor != 0f || count <= 0 || !(contribution > 0f && contribution <= float.MaxValue))
            return 0;
        // A tuned coefficient can round up at index K. Never discard a contributing term.
        float last = -contribution * count / count + contribution;
        return last <= 0f && last >= -float.MaxValue ? count : 0;
    }

    private static void RetainScores(List<float> scores, int limit, int before, float value, uint copies)
    {
        // The public object scorer has already appended zero or one positive value.
        if (before >= 0)
        {
            if (limit == 0 || before == scores.Count) return;
            value = scores[before];
            if (before == limit) scores.RemoveAt(before);
        }

        // The smallest retained score is the root. Equal copies keep their multiplicity.
        while (copies > 0)
        {
            copies--;
            int index = before >= 0 ? before : scores.Count;
            if (index < limit)
            {
                if (before < 0) scores.Add(value);
                while (index > 0)
                {
                    int parent = (index - 1) / 2;
                    if (value.CompareTo(scores[parent]) >= 0) break;
                    scores[index] = scores[parent];
                    index = parent;
                }
            }
            else
            {
                if (value.CompareTo(scores[0]) <= 0) break;
                index = 0;
                while (index < limit / 2)
                {
                    int child = 2 * index + 1;
                    if (child + 1 < limit && scores[child + 1].CompareTo(scores[child]) < 0)
                        child++;
                    if (value.CompareTo(scores[child]) <= 0) break;
                    scores[index] = scores[child];
                    index = child;
                }
            }
            scores[index] = value;
        }
    }

    // Match the public helpers read-only. Other callers observe the entire sorted list.
    private static void CheckScorers(MethodDefinition scorer, MethodDefinition sum)
    {
        if (!scorer.IsStatic || !scorer.HasBody || !sum.IsStatic || !sum.HasBody)
            throw new InvalidDataException("Missing environment score helpers.");
        var append = scorer.Body.Instructions.Single(i => Calls(i, GameplayKernel.Scores, "Add"));
        if (append.Previous?.OpCode != OpCodes.Ldloc_0 || append.Previous.Previous?.OpCode != OpCodes.Ldarg_2 ||
            append.Previous.Previous.Previous?.OpCode != OpCodes.Ble_Un_S ||
            !Equals(append.Previous.Previous.Previous.Previous?.Operand, 0f) || append.Next?.OpCode != OpCodes.Ret)
            throw new InvalidDataException("Unexpected positive score append.");

        var code = sum.Body.Instructions;
        Code[] head =
        {
            Code.Ldarg_0, Code.Callvirt, Code.Ldarg_0, Code.Callvirt, Code.Ldc_I4_0, Code.Stloc_0,
            Code.Call, Code.Stloc_1, Code.Ldarg_S, Code.Brfalse_S, Code.Call, Code.Stloc_2, Code.Call, Code.Stloc_3, Code.Br
        };
        if (!code.Take(head.Length).Select(i => i.OpCode.Code).SequenceEqual(head) ||
            !Calls(code[1], GameplayKernel.Scores, "Sort") || !Calls(code[3], GameplayKernel.Scores, "Reverse") ||
            !Calls(code[6], Tuning, "get_MinimumContributionPercentage") ||
            !Calls(code[10], Tuning, "get_ContributionPercentageOutside") ||
            !Calls(code[12], Tuning, "get_NumberOfObjectsOutside") ||
            code[8].Operand is not ParameterDefinition { Index: 4 } || code[14].Operand is not Instruction iterate)
            throw new InvalidDataException("Unexpected outdoor contribution settings.");

        Code[] weights =
        {
            Code.Ldarg_0, Code.Callvirt, Code.Stloc_S, Code.Br_S, Code.Ldloca_S, Code.Call, Code.Conv_R4, Code.Stloc_S,
            Code.Ldloc_2, Code.Neg, Code.Ldloc_0, Code.Conv_R_Un, Code.Conv_R4, Code.Mul, Code.Ldloc_3,
            Code.Conv_R4, Code.Div, Code.Ldloc_2, Code.Add, Code.Ldloc_1, Code.Call, Code.Stloc_S,
            Code.Ldloc_S, Code.Ldc_R4, Code.Beq_S, Code.Ldarg_1, Code.Dup, Code.Ldind_R4, Code.Ldloc_S,
            Code.Ldloc_S, Code.Mul, Code.Add, Code.Stind_R4, Code.Ldloc_0, Code.Ldc_I4_1, Code.Add,
            Code.Stloc_0, Code.Ldloca_S, Code.Call, Code.Brtrue_S, Code.Leave_S
        };
        var loop = code.Skip(code.IndexOf(iterate)).Take(weights.Length).ToArray();
        if (!loop.Select(i => i.OpCode.Code).SequenceEqual(weights) ||
            !Calls(loop[1], GameplayKernel.Scores, "GetEnumerator") || loop[3].Operand != loop[37] ||
            loop[20].Operand is not MethodReference { FullName: "System.Single System.Math::Max(System.Single,System.Single)" } ||
            loop[21].Operand != loop[22].Operand || !Equals(loop[23].Operand, 0f) || loop[24].Operand != loop[40] ||
            loop[28].Operand != loop[7].Operand || loop[29].Operand != loop[21].Operand || loop[39].Operand != loop[4])
            throw new InvalidDataException("Unexpected environment contribution loop.");
    }

    internal static void PatchBoundedScores(ModuleDefinition module)
    {
        var owner = module.RequireType(Update);
        var method = InstanceMethod(owner, "CalculateSimEnvironmentScore", "System.Void");
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var outside = code.First(i => Calls(i, Gameplay + "Abstracts.GameObject", "get_IsOutside")).Next;
        var score = code.First(i => Calls(i, Update, "CalculateObjectEnvironmentScore"));
        var finish = code.Single(i => Calls(i, Update, "CalculateContributingObjectScore") &&
            i.Previous.OpCode == OpCodes.Ldc_I4 && Equals(i.Previous.Operand, 1));
        var load = score.Previous?.Previous?.Previous?.Previous;
        if (!method.IsPrivate || outside?.OpCode != OpCodes.Brfalse || outside.Operand is not Instruction indoor ||
            outside.Offset >= score.Offset || score.Offset >= finish.Offset || finish.Offset >= indoor.Offset ||
            load?.OpCode != OpCodes.Ldloc || load.Operand is not VariableDefinition { VariableType.FullName: GameplayKernel.Scores } scores ||
            score.Operand is not MethodDefinition objectScorer || finish.Operand is not MethodDefinition sum ||
            finish.Previous.Previous?.Previous?.Previous?.Previous?.Operand != scores ||
            load.Next.OpCode != OpCodes.Ldloca || load.Next.Next.OpCode != OpCodes.Ldloca ||
            load.Next.Next.Next.OpCode != OpCodes.Ldloca ||
            code.Count(i => Calls(i, Update, "CalculateObjectEnvironmentScore") && i.Offset < finish.Offset) != 1)
            throw new InvalidDataException("Unexpected outdoor environment score path.");
        CheckScorers(objectScorer, sum);

        var tree = code.Single(i => Calls(i, World, "TreesWithinRadialRange"));
        var start = code.IndexOf(tree) + 1;
        var loop = code.Skip(start).Take(28).ToArray();
        Code[] expected =
        {
            Code.Stloc, Code.Ldloc, Code.Ldc_R4, Code.Bge_Un,
            Code.Ldloc, Code.Ldloc, Code.Conv_R_Un, Code.Conv_R4, Code.Ldloc, Code.Mul, Code.Add, Code.Stloc, Code.Br,
            Code.Ldc_I4, Code.Stloc, Code.Br, Code.Ldloc, Code.Ldloc, Code.Callvirt,
            Code.Ldloc, Code.Ldc_I4, Code.Add, Code.Stloc, Code.Ldloc, Code.Conv_I8, Code.Ldloc, Code.Conv_U8, Code.Blt
        };
        if (!loop.Select(i => i.OpCode.Code).SequenceEqual(expected) ||
            tree.Offset <= score.Offset || tree.Offset >= finish.Offset ||
            loop[0].Operand is not VariableDefinition { VariableType.MetadataType: MetadataType.UInt32 } copies ||
            loop[1].Operand is not VariableDefinition { VariableType.MetadataType: MetadataType.Single } value ||
            !Equals(loop[2].Operand, 0f) || loop[3].Operand != loop[13] || loop[12].Operand != loop[27].Next ||
            loop[4].Operand != load.Next.Next.Operand || loop[5].Operand != copies ||
            loop[8].Operand != value || loop[11].Operand != loop[4].Operand ||
            !Equals(loop[13].Operand, 0) || loop[15].Operand != loop[23] || loop[16].Operand != scores ||
            loop[17].Operand != value || !Calls(loop[18], GameplayKernel.Scores, "Add") ||
            !Equals(loop[20].Operand, 1) || loop[25].Operand != copies || loop[27].Operand != loop[16] ||
            loop[14].Operand != loop[19].Operand || loop[14].Operand != loop[22].Operand || loop[14].Operand != loop[23].Operand ||
            code.Where(i => i.Offset > outside.Offset && i.Offset < finish.Offset && i.Operand == scores).Count() != 3)
            throw new InvalidDataException("Unexpected tree score expansion.");

        var tuning = sum.Body.Instructions;
        MethodDefinition Getter(string name, MetadataType result)
        {
            var call = tuning.Single(i => Calls(i, Tuning, "get_" + name));
            if (call.Operand is not MethodDefinition { HasBody: true } getter ||
                !getter.IsStatic || getter.HasParameters || getter.ReturnType.MetadataType != result ||
                getter.Body.Instructions.Count != 2 || getter.Body.Instructions[0].OpCode != OpCodes.Ldsfld ||
                getter.Body.Instructions[0].Operand is not FieldReference field ||
                field.DeclaringType.FullName != Tuning || field.Name != "k" + name || field.FieldType.MetadataType != result ||
                getter.Body.Instructions[1].OpCode != OpCodes.Ret)
                throw new InvalidDataException($"Unexpected environment tuning getter {name}.");
            return getter;
        }
        var count = Getter("NumberOfObjectsOutside", MetadataType.Int32);
        var floor = Getter("MinimumContributionPercentage", MetadataType.Single);
        var factor = Getter("ContributionPercentageOutside", MetadataType.Single);

        var getLimit = GameplayKernel.Emit(owner, typeof(EnvironmentScorePatches), nameof(ScoreLimit));
        var retain = GameplayKernel.Emit(owner, typeof(EnvironmentScorePatches), nameof(RetainScores));
        var limit = new VariableDefinition(module.TypeSystem.Int32);
        var before = new VariableDefinition(module.TypeSystem.Int32);
        body.Variables.Add(limit);
        body.Variables.Add(before);
        var il = body.GetILProcessor();
        void At(Instruction target, params Instruction[] additions)
        {
            foreach (var i in additions) il.InsertBefore(target, i);
        }

        At(outside.Next, il.Create(OpCodes.Call, count), il.Create(OpCodes.Call, floor),
            il.Create(OpCodes.Call, factor), il.Create(OpCodes.Call, getLimit), il.Create(OpCodes.Stloc, limit));
        At(load.Next, il.Create(OpCodes.Dup), il.Create(OpCodes.Callvirt, Member(module, GameplayKernel.Scores, "get_Count")),
            il.Create(OpCodes.Stloc, before));
        At(score.Next, il.Create(OpCodes.Ldloc, scores), il.Create(OpCodes.Ldloc, limit),
            il.Create(OpCodes.Ldloc, before), il.Create(OpCodes.Ldc_R4, 0f), il.Create(OpCodes.Ldc_I4_1),
            il.Create(OpCodes.Call, retain));

        // Keep the negative branch and stock expansion intact for unsupported tuning.
        var check = il.Create(OpCodes.Ldloc, limit);
        loop[3].Operand = check;
        At(loop[13], check, il.Create(OpCodes.Brfalse, loop[13]), il.Create(OpCodes.Ldloc, scores),
            il.Create(OpCodes.Ldloc, limit), il.Create(OpCodes.Ldc_I4_M1), il.Create(OpCodes.Ldloc, value),
            il.Create(OpCodes.Ldloc, copies), il.Create(OpCodes.Call, retain), il.Create(OpCodes.Br, loop[27].Next));
        body.OptimizeMacros();
    }
}

// Only primitive arithmetic and the game's existing List<float> members can cross into CLR 2.
internal static class GameplayKernel
{
    internal const string Scores = "System.Collections.Generic.List`1<System.Single>";

    internal static MethodDefinition Emit(TypeDefinition owner, Type source, string name)
    {
        var module = owner.Module;
        var types = module.TypeSystem;
        using var image = ModuleDefinition.ReadModule(source.Assembly.Location);
        var input = image.GetType(source.FullName).Methods.Single(m => m.Name == name && m.IsStatic);
        input.Body.SimplifyMacros();
        TypeReference Map(TypeReference t) => t.MetadataType switch
        {
            MetadataType.Void => types.Void,
            MetadataType.Boolean => types.Boolean,
            MetadataType.Int32 => types.Int32,
            MetadataType.UInt32 => types.UInt32,
            MetadataType.Int64 => types.Int64,
            MetadataType.Single => types.Single,
            _ when t.FullName == Scores => Member(module, Scores, "Add").DeclaringType,
            _ => throw new InvalidDataException($"Unsupported kernel type {t}.")
        };

        var method = new MethodDefinition("CoreBridge_" + name,
            MethodAttributes.Private | MethodAttributes.Static, Map(input.ReturnType));
        if (input.Body.HasExceptionHandlers || owner.Methods.Any(m => m.Name == method.Name))
            throw new InvalidDataException($"Unexpected kernel layout for {name}.");
        owner.Methods.Add(method);
        foreach (var p in input.Parameters)
            method.Parameters.Add(new ParameterDefinition(Map(p.ParameterType)));
        method.Body.InitLocals = true;
        foreach (var v in input.Body.Variables)
            method.Body.Variables.Add(new VariableDefinition(Map(v.VariableType)));

        var members = module.GetMemberReferences().OfType<MethodReference>()
            .Where(m => m.DeclaringType.FullName == Scores).ToLookup(m => m.FullName);
        // Move the whole instruction graph from the disposable image to keep branch identity.
        foreach (var i in input.Body.Instructions)
        {
            i.Operand = i.Operand switch
            {
                VariableDefinition v => method.Body.Variables[v.Index],
                ParameterDefinition p => method.Parameters[p.Index],
                MethodReference m when m.DeclaringType.FullName == Scores => members[m.FullName].Single(),
                MethodReference { FullName: "System.Int32 System.Single::CompareTo(System.Single)" } =>
                    new MethodReference("CompareTo", types.Int32, types.Single)
                    {
                        HasThis = true, Parameters = { new ParameterDefinition(types.Single) }
                    },
                null or int or long or float or Instruction => i.Operand,
                _ => throw new InvalidDataException($"Unsupported kernel instruction {i}.")
            };
            method.Body.Instructions.Add(i);
        }
        method.Body.OptimizeMacros();
        return method;
    }
}
