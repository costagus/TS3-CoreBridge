using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class ReactionPatches
{
    // GetInRadiusSims evaluates the room test, line of sight and could-see test into three
    // locals, then combines them with &&. A failed room test still pays for two world
    // raycasts per Sim. Sim.CanSeeObject and Sim.CouldSeeObject are read-only queries
    // (vision cone, slot position, World.CanSeeObject, parent recursion), so skipping them
    // when the result cannot matter keeps the outcome and only drops the raycasts.
    internal static void PatchRoomShortCircuit(ModuleDefinition module)
    {
        var type = module.RequireType(LotPatches.Broadcaster);
        var method = type.Methods.Single(m => m.Name == "GetInRadiusSims" && m.HasBody && m.Parameters.Count == 1);
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;

        var room = StoreAfter(code, code.Single(i => Calls(i, LotPatches.Broadcaster, "RoomCheck")));
        var sight = StoreAfter(code, code.Single(i => Calls(i, Sim, "CanSeeObject")));
        var could = StoreAfter(code, code.Single(i => Calls(i, Sim, "CouldSeeObject")));
        var condition = could.Next;
        if (code.IndexOf(room) >= code.IndexOf(sight) || code.IndexOf(sight) >= code.IndexOf(could))
            throw new InvalidDataException("Unexpected visibility order in GetInRadiusSims.");

        // Each flag is read once, by the final && chain, which tests room before sight
        // before could-see. Jumping to that chain leaves later flags unread.
        var flags = new[] { room, sight, could }.Select(s => (VariableDefinition)s.Operand).ToArray();
        var reads = flags.Select(v => code.Where(i => i.OpCode == OpCodes.Ldloc && i.Operand == v).ToArray()).ToArray();
        if (reads.Any(r => r.Length != 1 || r[0].Next.OpCode != OpCodes.Brfalse) ||
            code.IndexOf(reads[0][0]) < code.IndexOf(condition) ||
            code.IndexOf(reads[0][0]) > code.IndexOf(reads[1][0]) ||
            code.IndexOf(reads[1][0]) > code.IndexOf(reads[2][0]))
            throw new InvalidDataException("Unexpected reaction eligibility chain in GetInRadiusSims.");

        var il = body.GetILProcessor();
        foreach (var store in new[] { room, sight })
        {
            var gate = il.Create(OpCodes.Brfalse, condition);
            il.InsertAfter(store, gate);
            il.InsertAfter(store, il.Create(OpCodes.Ldloc, (VariableDefinition)store.Operand));
        }
        body.OptimizeMacros();
    }

    private static Instruction StoreAfter(IList<Instruction> code, Instruction call)
    {
        var store = code.Skip(code.IndexOf(call)).FirstOrDefault(i => i.OpCode == OpCodes.Stloc);
        if (store?.Operand is not VariableDefinition variable || variable.VariableType.MetadataType != MetadataType.Boolean)
            throw new InvalidDataException("Unexpected visibility flag in GetInRadiusSims.");
        return store;
    }
}
