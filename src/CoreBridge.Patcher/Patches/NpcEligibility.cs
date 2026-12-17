using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class NpcEligibility
{
    internal const string NpcGuard = "CoreBridge_IsIndependentNpc";

    // Keep EA behavior while selection or the SimDescription link is unstable.
    internal static MethodDefinition IndependentNpc(ModuleDefinition module)
    {
        var sim = module.RequireType(Sim);
        var existing = sim.Methods.SingleOrDefault(m => m.Name == NpcGuard);
        if (existing != null) return existing;
        var guard = new MethodDefinition(NpcGuard, MethodAttributes.Assembly | MethodAttributes.Static,
            module.TypeSystem.Boolean);
        guard.Parameters.Add(new ParameterDefinition(sim));
        sim.Methods.Add(guard);
        var il = guard.Body.GetILProcessor();
        var reject = il.Create(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Call, sim.Methods.Single(m => m.Name == "get_ActiveActor" && m.IsStatic));
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, InstanceMethod(module.RequireType(Gameplay + "Abstracts.ScriptObject"),
            "get_Proxy", "Sims3.SimIFace.IScriptProxy"));
        il.Emit(OpCodes.Brfalse, reject);
        var description = module.RequireType(Gameplay + "CAS.SimDescription");
        var getDescription = InstanceMethod(sim, "get_SimDescription", description.FullName);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getDescription);
        il.Emit(OpCodes.Brfalse, reject);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, getDescription);
        il.Emit(OpCodes.Callvirt, InstanceMethod(description, "get_CreatedSim", Sim));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Bne_Un, reject);
        foreach (string name in new[] { "get_IsActiveSim", "get_IsSelectable",
            "get_IsInRidingPosture", "get_IsInBeingRiddenPosture" })
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, InstanceMethod(sim, name, "System.Boolean"));
            il.Emit(OpCodes.Brtrue, reject);
        }
        // A GoHome leader may be planning for a selectable follower.
        var goHome = module.RequireType(Gameplay + "Core.GoHome");
        var group = new VariableDefinition(goHome);
        guard.Body.Variables.Add(group);
        var allow = il.Create(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Callvirt, InstanceMethod(sim, "get_CurrentInteraction", Interactions + "InteractionInstance"));
        il.Emit(OpCodes.Isinst, goHome);
        il.Emit(OpCodes.Stloc, group);
        il.Emit(OpCodes.Ldloc, group);
        il.Emit(OpCodes.Brfalse, allow);
        il.Emit(OpCodes.Ldloc, group);
        il.Emit(OpCodes.Ldfld, goHome.Fields.Single(f => f.Name == "SimFollowers"));
        il.Emit(OpCodes.Brtrue, reject);
        il.Append(allow);
        il.Emit(OpCodes.Ret);
        il.Append(reject);
        il.Emit(OpCodes.Ret);
        guard.Body.OptimizeMacros();
        return guard;
    }
}
