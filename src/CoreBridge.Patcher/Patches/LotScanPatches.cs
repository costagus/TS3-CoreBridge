using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class LotScanPatches
{
    private const string SimUpdate = Gameplay + "Actors.SimUpdate";
    private const string Lot = Gameplay + "Core.Lot";
    private const string LotManager = Gameplay + "Core.LotManager";

    // CalculateSimEnvironmentScore builds the outdoor lot list on every update but only
    // reads it when the Sim's current lot is residential. On other lots the loop body is
    // a no-op, so the radial scan over every lot in the world is wasted work.
    internal static void PatchNonResidentialScan(ModuleDefinition module)
    {
        var body = InstanceMethod(module.RequireType(SimUpdate), "CalculateSimEnvironmentScore", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;

        var residentialRead = code.First(i => Calls(i, Lot, "get_IsResidentialLot") &&
            i.Previous.OpCode == OpCodes.Ldloc && i.Next.OpCode == OpCodes.Stloc);
        var residential = (VariableDefinition)residentialRead.Next.Operand;
        var scan = code.Single(i => Calls(i, LotManager, "LotsWithinRadialRange"));
        var scanned = (MethodReference)scan.Operand;
        if (scan.Next.OpCode != OpCodes.Stloc || scanned.Parameters.Count != 2 || scanned.HasThis ||
            scanned.ReturnType is not GenericInstanceType list || list.ElementType.FullName != "System.Collections.Generic.List`1")
            throw new InvalidDataException("Unexpected LotsWithinRadialRange call in CalculateSimEnvironmentScore.");

        // The flag must be the only consumer gate of the scanned lots. Require the stock
        // shape: one read of the flag between the scan and the first per-lot GetObjects call.
        var lots = (VariableDefinition)scan.Next.Operand;
        int start = code.IndexOf(scan);
        int gather = code.IndexOf(code.Skip(start).First(i => Calls(i, Lot, "GetObjects")));
        int gateReads = code.Skip(start).Take(gather - start)
            .Count(i => i.OpCode == OpCodes.Ldloc && i.Operand == residential);
        int lotReads = code.Count(i => i.OpCode == OpCodes.Ldloc && i.Operand == lots);
        if (code.IndexOf(residentialRead) > start || gateReads != 1 || lotReads != 1)
            throw new InvalidDataException("Unexpected residential gate around the outdoor lot scan.");

        // Arguments are still evaluated; only the scan itself is replaced by an empty list.
        var ctor = new MethodReference(".ctor", module.TypeSystem.Void, list) { HasThis = true };
        var store = scan.Next;
        var il = body.GetILProcessor();
        il.InsertBefore(scan, il.Create(OpCodes.Ldloc, residential));
        il.InsertBefore(scan, il.Create(OpCodes.Brtrue, scan));
        il.InsertBefore(scan, il.Create(OpCodes.Pop));
        il.InsertBefore(scan, il.Create(OpCodes.Pop));
        il.InsertBefore(scan, il.Create(OpCodes.Newobj, ctor));
        il.InsertBefore(scan, il.Create(OpCodes.Br, store));
        body.OptimizeMacros();
    }
}
