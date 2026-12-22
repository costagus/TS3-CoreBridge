using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace PatcherVerifier;

// Offline inventory only. Resolve edges by symbolic signature across the two gameplay images.
internal static class SimlerAudit
{
    public static int Run(Dictionary<string,string> args)
    {
        string dir = args["out"];
        Directory.CreateDirectory(dir);
        foreach (string name in new[] { "Sims3GameplaySystems", "Sims3GameplayObjects", "simler90Extras" })
        {
            string input = Path.Combine(args["input"],name+".dll");
            string stock = Path.Combine(args["ref-dir"],name+".dll");
            if (File.Exists(stock)) Dump(stock,Path.Combine(dir,name+".stock"));
            Dump(input,Path.Combine(dir,name+".mod"));
        }
        return 0;
    }

    static void Dump(string path, string output)
    {
        using var module = ModuleDefinition.ReadModule(path);
        using var list = File.CreateText(output + ".tsv");
        using var edges = File.CreateText(output + ".edges");
        var text = new StringBuilder();
        void Record(string kind,string id)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
            list.WriteLine($"{kind}\t{id}\t{hash}");
            text.Clear();
        }
        foreach (var type in module.GetTypes())
        {
            text.AppendLine($"{type.Attributes}|{type.BaseType}|{type.ClassSize}|{type.PackingSize}");
            foreach (var contract in type.Interfaces) text.AppendLine(contract.InterfaceType.FullName);
            foreach (var field in type.Fields) text.AppendLine($"{field.FullName}|{field.Attributes}|{field.Offset}");
            Record("T",type.FullName);
            foreach (var field in type.Fields)
            {
                text.Append($"{field.Attributes}|{field.Constant}|{field.Offset}|{field.FieldType.Scope}");
                Record("F",field.FullName);
            }
            foreach (var method in type.Methods)
            {
                string key = method.FullName;
                text.AppendLine($"{method.Attributes}|{method.ImplAttributes}|{method.CallingConvention}|{method.HasThis}|{method.ReturnType.Scope}");
                foreach (var p in method.Parameters) text.AppendLine($"{p.Attributes}|{p.Constant}|{p.ParameterType.Scope}");
                foreach (var o in method.Overrides) text.AppendLine(o.FullName);
                if (method.HasBody)
                {
                    var body = method.Body;
                    body.SimplifyMacros();
                    text.AppendLine($"locals:{body.InitLocals}");
                    foreach (var v in body.Variables) text.AppendLine($"{v.VariableType}|{v.VariableType.Scope}");
                    var positions = body.Instructions.Select((i,n) => (i,n)).ToDictionary(pair => pair.i,pair => pair.n);
                    int At(Instruction? i) => i == null ? -1 : positions[i];
                    foreach (var eh in body.ExceptionHandlers)
                        text.AppendLine($"{eh.HandlerType}:{eh.CatchType}:{At(eh.TryStart)}:{At(eh.TryEnd)}:{At(eh.HandlerStart)}:{At(eh.HandlerEnd)}:{At(eh.FilterStart)}");
                    foreach (var i in body.Instructions)
                    {
                        var op = i.Operand;
                        if (op is MethodReference or FieldReference)
                        {
                            var target = op is GenericInstanceMethod g ? g.ElementMethod : (MemberReference)op;
                            edges.WriteLine($"{key}\t{target.FullName}");
                        }
                        string operand = op switch
                        {
                            Instruction dest => At(dest).ToString(),
                            Instruction[] sw => string.Join(",",sw.Select(At)),
                            ParameterDefinition p => p.Index.ToString(),
                            VariableDefinition v => v.Index.ToString(),
                            TypeReference t => $"{t.FullName}|{t.Scope}",
                            MemberReference r => $"{r.FullName}|{r.DeclaringType.Scope}",
                            float f => BitConverter.SingleToInt32Bits(f).ToString(),
                            double d => BitConverter.DoubleToInt64Bits(d).ToString(),
                            _ => op?.ToString() ?? ""
                        };
                        text.AppendLine($"{i.OpCode.Code}:{operand.Length}:{operand}");
                    }
                }
                Record("M",key);
            }
        }
    }
}
