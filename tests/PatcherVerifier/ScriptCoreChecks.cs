using Mono.Cecil;
using Mono.Cecil.Cil;

namespace PatcherVerifier;

internal static class ScriptCoreChecks
{
    internal static void VerifyPlanner(ModuleDefinition module, bool enabled)
    {
        var route = module.GetType("ScriptCore.Route");
        var helpers = route.Methods.Where(m => m.Name.StartsWith("CoreBridge_")).ToArray();
        if (helpers.Length != (enabled ? 2 : 0))
            throw new InvalidDataException("Unexpected number of route helpers.");

        foreach (var name in new[] { "Plan", "PlanFromPoint", "Replan", "ReplanFromPoint" })
        {
            var code = route.Methods.Single(m => m.Name == name).Body.Instructions;
            var calls = code.Where(i => i.OpCode.Code is Code.Call or Code.Callvirt)
                .Select(i => (MethodReference)i.Operand).ToList();
            int Position(string owner, string method) =>
                calls.IndexOf(calls.Single(m => m.DeclaringType.FullName == owner && m.Name == method));

            int pre = Position("Sims3.SimIFace.Route/AboutToPlanDelegate", "Invoke");
            int plan = Position("ScriptCore.Route", name == "ReplanFromPoint" ? "Route_ReplanFromPosition" : "Route_" + name);
            int post = Position("Sims3.SimIFace.Route/PostPlanDelegate", "Invoke");
            if (!(pre < plan && plan < post))
                throw new InvalidDataException($"Callback order changed in {name}.");
            if (!enabled) continue;

            int lookup = Position("ScriptCore.Route", "CoreBridge_GetPlanCallbacks");
            int gate = Position("ScriptCore.Route", "CoreBridge_BlockPlan");
            int record = Position("System.Predicate`1<Sims3.SimIFace.Route>", "Invoke");
            if (!(lookup < gate && gate < pre && post < record))
                throw new InvalidDataException($"Invalid gate or recording order in {name}.");
        }
    }

    internal static void VerifyErrorTrap(ModuleDefinition source, ModuleDefinition output)
    {
        static IEnumerable<string> TrapCode(ModuleDefinition module) =>
            module.GetType("ScriptCore.ExceptionTrap").Methods.Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions.Select(i => m.FullName + " " + i));

        static IEnumerable<string> TrapReferences(ModuleDefinition module) =>
            from type in module.GetTypes()
            from method in type.Methods
            where method.HasBody
            from instruction in method.Body.Instructions
            where instruction.Operand is MemberReference member &&
                  member.DeclaringType?.FullName == "ScriptCore.ExceptionTrap"
            select $"{method.FullName} {instruction.OpCode} {instruction.Operand}";

        var references = TrapReferences(source).ToArray();
        if (!references.Any(r => r.Contains("ExceptionTrap::Exception(")) ||
            !references.SequenceEqual(TrapReferences(output)) ||
            !TrapCode(source).SequenceEqual(TrapCode(output)))
            throw new InvalidDataException("ErrorTrap handlers or their call sites changed.");
        Console.WriteLine($"[PASS] Preserved ErrorTrap handlers and {references.Length} references.");
    }
}
