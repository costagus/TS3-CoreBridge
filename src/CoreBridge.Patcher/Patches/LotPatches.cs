using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class LotPatches
{
    internal const string Lot = Gameplay + "Core.Lot";
    internal const string Broadcaster = Autonomy + "ReactionBroadcaster";

    internal static MethodDefinition Reactions(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Lot), "UpdateReactions", "System.Void", "System.Single", "System.Boolean");

    internal static MethodDefinition Pulse(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Broadcaster), "PulseSims", "System.Void", "System.Single", "System.Boolean");

    internal static void PatchLotReactions(ModuleDefinition module)
    {
        var body = Reactions(module).Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var array = code.Single(i => i.Operand is MethodReference { Name: "ToArray" });
        var list = ((MethodReference)array.Operand).DeclaringType;
        var count = (MethodReference)code.Single(i => Calls(i, list.FullName, "get_Count")).Operand;
        var item = module.GetMemberReferences().OfType<MethodReference>()
            .Single(m => m.Name == "get_Item" && m.DeclaringType.FullName == list.FullName);
        var reactions = code.Single(i => i.Operand is FieldReference { Name: "mReactions" });

        // Lot.Simulate already checks mBroadcastersWithSims in partial simulation.
        // Guard only the full call, after updating mLastTime and before the EP7 work.
        var loop = InstanceMethod(module.RequireType(Lot), "Simulate", "System.Void").Body;
        loop.SimplifyMacros();
        var call = loop.Instructions.Single(i => Calls(i, Lot, "UpdateReactions") &&
            i.Previous.OpCode == OpCodes.Ldc_I4 && (int)i.Previous.Operand == 1);
        var start = call.Previous.Previous.Previous;
        var outer = loop.GetILProcessor();
        outer.InsertBefore(start, outer.Create(OpCodes.Ldarg_0));
        outer.InsertBefore(start, outer.Create(OpCodes.Ldfld, (FieldReference)reactions.Previous.Operand));
        outer.InsertBefore(start, outer.Create(OpCodes.Ldfld, (FieldReference)reactions.Operand));
        outer.InsertBefore(start, outer.Create(OpCodes.Callvirt, count));
        outer.InsertBefore(start, outer.Create(OpCodes.Brfalse, call.Next));
        loop.OptimizeMacros();

        // UpdateReactions already returns for Count == 0. For one item a scalar
        // snapshot is sufficient even when the callback removes or adds broadcasters.
        var load = array.Previous;
        var storeItem = code.Single(i => i.OpCode == OpCodes.Ldelem_Ref).Next;
        var increment = code.Single(i => Calls(i, Broadcaster, "Simulate")).Next;
        var cleanup = code.Single(i => i.OpCode == OpCodes.Blt).Next;
        if (load.Operand is not VariableDefinition selected || array.Next.Operand is not VariableDefinition snapshot ||
            storeItem.OpCode != OpCodes.Stloc || increment.OpCode != OpCodes.Ldloc)
            throw new InvalidDataException("Unexpected Lot.UpdateReactions snapshot loop.");

        var il = body.GetILProcessor();
        il.InsertBefore(load, il.Create(OpCodes.Ldloc, selected));
        il.InsertBefore(load, il.Create(OpCodes.Callvirt, count));
        il.InsertBefore(load, il.Create(OpCodes.Ldc_I4_1));
        il.InsertBefore(load, il.Create(OpCodes.Bne_Un, load));
        il.InsertBefore(load, il.Create(OpCodes.Ldnull));
        il.InsertBefore(load, il.Create(OpCodes.Stloc, snapshot));
        il.InsertBefore(load, il.Create(OpCodes.Ldloc, selected));
        il.InsertBefore(load, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(load, il.Create(OpCodes.Callvirt, item));
        il.InsertBefore(load, il.Create(OpCodes.Br, storeItem));

        // All continuations, including invalid/expired entries, target increment.
        var index = (VariableDefinition)increment.Operand;
        increment.Operand = snapshot;
        var test = il.Create(OpCodes.Brfalse, cleanup);
        il.InsertAfter(increment, test);
        il.InsertAfter(test, il.Create(OpCodes.Ldloc, index));
        body.OptimizeMacros();
        PatchIdlePulse(module);
    }

    private static void PatchIdlePulse(ModuleDefinition module)
    {
        var method = Pulse(module);
        var body = method.Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var refresh = body.Instructions.Single(i => Calls(i, Broadcaster, "GetInRadiusSims")).Next;
        var draw = body.Instructions.Single(i => Calls(i, Broadcaster, "DrawDebug")).Previous.Previous.Previous;
        if (refresh.OpCode != OpCodes.Stfld || refresh.Operand is not FieldReference { Name: "mInRadiusSims" } radius)
            throw new InvalidDataException("Unexpected PulseSims refresh.");
        var considered = method.DeclaringType.Fields.Single(f => f.Name == "SimsAlreadyConsidered");
        var reacting = InstanceMethod(method.DeclaringType, "get_NumSimsReacting", "System.Int32");
        var copy = refresh.Next;
        // A prior empty radius is not evidence of current emptiness. Refresh first;
        // retain partial batches, exit callbacks and destroyed-Sim cleanup.
        // GetInRadiusSims can run virtual RoomCheck. Dispose clears the dictionary.
        il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(copy, il.Create(OpCodes.Ldfld, considered));
        il.InsertBefore(copy, il.Create(OpCodes.Brfalse, body.Instructions.Last()));
        foreach (var field in new FieldReference[] { radius, considered })
        {
            var count = new MethodReference("get_Count", module.TypeSystem.Int32, field.FieldType) { HasThis = true };
            il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(copy, il.Create(OpCodes.Ldfld, field));
            il.InsertBefore(copy, il.Create(OpCodes.Callvirt, count));
            il.InsertBefore(copy, il.Create(OpCodes.Brtrue, copy));
        }
        il.InsertBefore(copy, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(copy, il.Create(OpCodes.Call, reacting));
        il.InsertBefore(copy, il.Create(OpCodes.Brfalse, draw));
        body.OptimizeMacros();
    }
}
