using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class HouseboatPatches
{
    internal const string Houseboat = Gameplay + "Objects.Island.Houseboat";

    internal static MethodDefinition MoveToPort(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Gameplay + "Objects.Island.Helm/MoveToPort"), "Run", "System.Boolean");

    internal static void PatchLeavePort(ModuleDefinition module)
    {
        var body = MoveToPort(module).Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var leave = InstanceMethod(module.RequireType(Houseboat), "LeavePort", "System.Boolean", Sim);
        var pop = body.Instructions.Single(i => i.Operand == leave).Next;
        if (pop.OpCode != OpCodes.Pop || !Calls(pop.Next.Next.Next, Houseboat, "SetPortGangway"))
            throw new InvalidDataException("Expected ignored LeavePort result before SetPortGangway.");

        // The existing non-docked branch targets this same success instruction.
        var success = pop.Next;
        pop.OpCode = OpCodes.Brtrue;
        pop.Operand = success;
        var interaction = module.RequireType(Interactions + "InteractionInstance");
        var end = InstanceMethod(interaction, "EndCommodityUpdates", "System.Void", "System.Boolean");
        var exit = InstanceMethod(interaction, "StandardExit", "System.Void", "System.Boolean", "System.Boolean");
        il.InsertBefore(success, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Call, end));
        il.InsertBefore(success, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Call, exit));
        il.InsertBefore(success, il.Create(OpCodes.Ldc_I4_0));
        il.InsertBefore(success, il.Create(OpCodes.Ret));
        body.OptimizeMacros();
    }

    internal static (MethodBody Body, Instruction Result) BoatSkip(ModuleDefinition module)
    {
        var skip = module.RequireType(Gameplay + "Core.Terrain").Methods.Single(m =>
            m.Name == "ShouldSkipTurnJigChecks" && m.IsStatic && m.HasBody &&
            m.ReturnType.MetadataType == MetadataType.Boolean && m.Parameters.Count == 2 &&
            m.Parameters[0].ParameterType.FullName == Sim && m.Parameters[1].ParameterType.MetadataType == MetadataType.Boolean);
        var branch = skip.Body.Instructions.Single(i => i.OpCode == OpCodes.Isinst &&
            ((TypeReference)i.Operand).FullName == Gameplay + "Objects.Vehicles.SittingInBoat").Next;
        if (branch.OpCode.Code is not (Code.Brfalse or Code.Brfalse_S) ||
            (branch.Next.Next.OpCode != OpCodes.Ret && branch.Next.Next.Next.OpCode != OpCodes.Ret))
            throw new InvalidDataException("Unexpected SittingInBoat branch.");
        return (skip.Body, branch.Next);
    }

    internal static void PatchBoatTurnJig(ModuleDefinition module)
    {
        var (body, result) = BoatSkip(module);
        if (result.OpCode != OpCodes.Ldc_I4_0)
            throw new InvalidDataException("Expected false for SittingInBoat.");
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        result.OpCode = OpCodes.Ldarg_0;
        il.InsertAfter(result, il.Create(OpCodes.Call, IndependentNpc(module)));
        body.OptimizeMacros();
    }
}
