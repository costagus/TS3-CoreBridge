using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class LowLodPatches
{
    private const int JitterRange = 11;

    internal static void PatchLowLod(ModuleDefinition module, uint ticks, bool jitter)
    {
        var type = module.RequireType(Gameplay + "Actors.SimUpdate");
        var body = InstanceMethod(type, "Simulate", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var high = code.Single(i => Calls(i, Autonomy + "Autonomy", "get_IsRunningHighLODSimulation"));
        var activeBranch = code.Single(i => Calls(i, Sim, "get_IsActiveSim")).Next;
        var sleeps = code.Where(i => Calls(i, Simulator, "Sleep")).ToArray();
        if (high.Next.OpCode != OpCodes.Brfalse || activeBranch.OpCode != OpCodes.Brfalse ||
            sleeps.Length != 2 || activeBranch.Operand != sleeps[1].Previous ||
            sleeps[1].Previous.OpCode != OpCodes.Ldloc ||
            sleeps[1].Previous.Operand is not VariableDefinition delay ||
            delay.VariableType.MetadataType != MetadataType.UInt32)
            throw new InvalidDataException("Unexpected SimUpdate sleep branches.");

        var simField = type.Fields.Single(f => f.Name == "mSim" && f.FieldType.FullName == Sim);
        var routing = (MethodReference)code.Single(i => Calls(i, Sim, "get_IsRouting")).Operand;
        var isHigh = new VariableDefinition(module.TypeSystem.Boolean);
        body.Variables.Add(isHigh);
        var il = body.GetILProcessor();
        // Save the original decision on every iteration, including HighLOD over quota.
        var lodBranch = high.Next;
        il.InsertBefore(lodBranch, il.Create(OpCodes.Dup));
        il.InsertBefore(lodBranch, il.Create(OpCodes.Stloc, isHigh));

        var loadDelay = sleeps[1].Previous;
        var guard = il.Create(OpCodes.Ldloc, isHigh);
        activeBranch.Operand = guard;
        il.InsertBefore(loadDelay, guard);
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldloc, delay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Call, IndependentNpc(module)));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brfalse, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Callvirt, routing));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Brtrue, loadDelay));
        il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, unchecked((int)ticks)));
        if (jitter)
        {
            // A fixed per-actor offset still collapses into two groups at +10 ticks/frame.
            // Mix the iteration's tick with the GUID, without touching the simulation RNG.
            var tick = (VariableDefinition)code.First(i => Calls(i, Simulator, "TicksElapsed")).Next.Operand;
            var id = InstanceMethod(module.RequireType(Gameplay + "Abstracts.ScriptObject"), "get_ObjectId",
                "Sims3.SimIFace.ObjectGuid");
            var value = module.GetMemberReferences().OfType<FieldReference>().Single(f =>
                f.DeclaringType.FullName == id.ReturnType.FullName && f.Name == "mValue");
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, simField));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Callvirt, id));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldfld, value));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldloc, tick));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Xor));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I8, unchecked((long)0x9E3779B97F4A7C15UL)));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Mul));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, 32));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Shr_Un));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Conv_U4));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Ldc_I4, (int)Math.Min(JitterRange, 1L + uint.MaxValue - ticks)));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Rem_Un));
            il.InsertBefore(loadDelay, il.Create(OpCodes.Add));
        }
        il.InsertBefore(loadDelay, il.Create(OpCodes.Stloc, delay));
        body.OptimizeMacros();
    }
}
