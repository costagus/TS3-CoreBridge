using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class GcChurnPatches
{
    internal const string Opportunities = Gameplay + "Opportunities.";

    internal static MethodDefinition BuffUpdate(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Gameplay + "ActorSystems.BuffManager"), "UpdateBuffs", "System.Void", "System.Single");

    internal static void PatchDelayedBuffs(ModuleDefinition module)
    {
        var body = BuffUpdate(module).Body;
        body.SimplifyMacros();
        var il = body.GetILProcessor();
        var first = body.Instructions[0];
        var resume = body.ExceptionHandlers.First().HandlerEnd;
        if (first.Next.Operand is not FieldReference { Name: "mDelayedBuffs" } delayed ||
            first.Next.Next.OpCode != OpCodes.Newobj ||
            resume.Next.Operand is not FieldReference { Name: "mBuffCountList" })
            throw new InvalidDataException("Unexpected delayed buff snapshot.");
        // ListSorted<T>.Count is a field, not a property. Never skip source
        // timeouts or the active buffs loop, even if the delay queue is empty.
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld, delayed));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld,
            new FieldReference("Count", module.TypeSystem.Int32, delayed.FieldType)));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, resume));
        body.OptimizeMacros();
    }

    internal static MethodDefinition OpportunityUpdate(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Opportunities + "OpportunityManager"), "UpdateOpportunities", "System.Void");

    internal static MethodDefinition RejectionUpdate(ModuleDefinition module) =>
        InstanceMethod(module.RequireType(Opportunities + "OpportunityHistory"), "UpdateRejectedOpportunities", "System.Void");

    internal static void PatchOpportunities(ModuleDefinition module)
    {
        MethodReference Count(TypeReference t) => new("get_Count", module.TypeSystem.Int32, t) { HasThis = true };
        var method = OpportunityUpdate(module);
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var allocations = code.First(i => i.OpCode == OpCodes.Newobj);
        var travel = method.DeclaringType.Fields.Single(f => f.Name == "mOppsRemovedDuringTravelBecauseOfNullSourceOrTarget");
        var rejection = RejectionUpdate(module);
        var history = code.Single(i => i.Operand == rejection).Previous.Previous.Previous.Previous;
        if (code.TakeWhile(i => i.Operand != travel).Count(i => i.OpCode == OpCodes.Newobj) != 7 ||
            history.OpCode != OpCodes.Ldarg || !Calls(history.Next, method.DeclaringType.FullName, "get_Actor") ||
            !code.Any(i => Calls(i, method.DeclaringType.BaseType.FullName, "get_List")))
            throw new InvalidDataException("Unexpected opportunity update loop.");
        // Both flags have been initialized to false. Travel callbacks can add
        // opportunities, so keep the original path if either collection has work.
        var il = body.GetILProcessor();
        il.InsertBefore(allocations, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(allocations, il.Create(OpCodes.Ldfld, travel));
        il.InsertBefore(allocations, il.Create(OpCodes.Callvirt, Count(travel.FieldType)));
        il.InsertBefore(allocations, il.Create(OpCodes.Brtrue, allocations));
        il.InsertBefore(allocations, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(allocations, il.Create(OpCodes.Call, Count(method.DeclaringType.BaseType)));
        il.InsertBefore(allocations, il.Create(OpCodes.Brfalse, history));
        body.OptimizeMacros();

        body = rejection.Body;
        body.SimplifyMacros();
        var rejected = body.Method.DeclaringType.Fields.Single(f => f.Name == "mUserRejectedOpportunities");
        var first = body.Instructions.First();
        var end = body.Instructions.Last();
        if (first.OpCode != OpCodes.Newobj || end.OpCode != OpCodes.Ret)
            throw new InvalidDataException("Unexpected rejected opportunity snapshot.");
        il = body.GetILProcessor();
        il.InsertBefore(first, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(first, il.Create(OpCodes.Ldfld, rejected));
        il.InsertBefore(first, il.Create(OpCodes.Callvirt, Count(rejected.FieldType)));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, end));
        body.OptimizeMacros();
    }

    internal static void PatchMotiveLerp(ModuleDefinition module)
    {
        var type = module.RequireType(Autonomy + "Motives");
        var method = InstanceMethod(type, "UpdateMotiveLerp", "System.Void", "System.Single");
        var field = type.Fields.Single(f => f.Name == "mMotives");
        var motive = module.RequireType(Autonomy + "Motive");
        var update = InstanceMethod(motive, "UpdateMotiveLerp", "System.Void", "System.Single");
        var kind = module.RequireType(Autonomy + "CommodityKind");
        string[] names = { "Bladder", "Hunger", "Energy", "Hygiene", "Fun", "Social",
            "MagicFatigue", "VampireThirst", "AlienBrainPower", "MermaidDermalHydration", "AuraPower" };
        var keys = names.Select(name => (int)kind.Fields.Single(f => f.Name == name).Constant).ToArray();
        GameplayGuards.CheckMotiveLoop(method, update, keys);

        // Reuse the closed Dictionary<int,Motive> member reference from the CLR 2 image.
        var getValue = InstanceMethod(type, "GetValue", "System.Single", kind.FullName);
        var lookup = (MethodReference)getValue.Body.Instructions
            .Single(i => Calls(i, field.FieldType.FullName, "TryGetValue")).Operand;
        // The old finally disposes only the discarded list enumerator.
        var body = new MethodBody(method) { InitLocals = true };
        var item = new VariableDefinition(motive);
        var table = new VariableDefinition(field.FieldType);
        body.Variables.Add(item);
        body.Variables.Add(table);
        var il = body.GetILProcessor();
        var done = il.Create(OpCodes.Ret);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Stloc, table);
        il.Emit(OpCodes.Ldloc, table);
        il.Emit(OpCodes.Brfalse, done);
        var load = il.Create(OpCodes.Ldloc, table);
        foreach (int key in keys)
        {
            il.Append(load);
            var next = key == keys[^1] ? done : il.Create(OpCodes.Ldloc, table);
            il.Emit(OpCodes.Ldc_I4, key);
            il.Emit(OpCodes.Ldloca, item);
            il.Emit(OpCodes.Callvirt, lookup);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, item);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, update);
            load = next;
        }
        il.Append(done);
        body.OptimizeMacros();
        method.Body = body;
    }

    internal static void PatchRainHail(ModuleDefinition module)
    {
        const string iop = Autonomy + "InteractionObjectPair";
        const string seasons = Gameplay + "Seasons.SeasonsManager";
        var method = InstanceMethod(module.RequireType(Autonomy + "Autonomy"), "CalculateScoreForObjectInteraction",
            "System.Single", iop, Autonomy + "ScoreDebugInfo&");
        var body = method.Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var shelter = code.Single(i => Calls(i, seasons, "IsShelteredFromPrecipitation") &&
            ((MethodReference)i.Operand).Parameters.Count == 2);
        var plain = (MethodReference)code.Single(i => Calls(i, seasons, "IsShelteredFromPrecipitation") &&
            ((MethodReference)i.Operand).Parameters.Count == 1).Operand;
        var getter = code.TakeWhile(i => i != shelter).Last(i => Calls(i, iop, "get_InteractionDefinition"));
        var original = getter.Previous.Previous;
        if (!method.Parameters[1].IsOut || !Calls(shelter.Previous, Interactions + "InteractionDefinition", "CreateInstance") ||
            original.OpCode != OpCodes.Ldloc || original.Operand is not VariableDefinition target ||
            target.VariableType.FullName != plain.Parameters[0].ParameterType.FullName ||
            shelter.Next.OpCode != OpCodes.Brtrue)
            throw new InvalidDataException("Unexpected precipitation scoring expression.");

        // Only sealed definitions with the default factory and side-effect-free
        // derived initializers on this build. TerrainInteraction copies hit/destination.
        string[] audited =
        {
            "Core.Terrain/CatFishHere", "Core.Terrain/DogPeeHere", "Core.Terrain/CatPeeHere",
            "Objects.Gardening.DroopingFlower/CollectDew", "Core.Mailbox/WriteLoveLetterMailboxInteraction",
            "Objects.Bookshelf_ReadSomething", "Objects.Bookshelf_GetBook",
            "ObjectComponents.ComeAndSeeComponent/ComeAndSee", "Actors.Sim/TraitInteractions"
        };
        var il = body.GetILProcessor();
        var indoor = module.RequireType(Gameplay + "Interfaces.ICanCountAsBeingIndoors");
        var getDefinition = (MethodReference)getter.Operand;
        var definition = new VariableDefinition(getDefinition.ReturnType);
        body.Variables.Add(definition);
        var eligible = il.Create(OpCodes.Ldarg_0);
        void Insert(Instruction instruction) => il.InsertBefore(original, instruction);

        // The original weather, search, outside and non-Sim guards dominate this point.
        Insert(il.Create(OpCodes.Ldloc, target));
        Insert(il.Create(OpCodes.Isinst, indoor));
        Insert(il.Create(OpCodes.Brtrue, original));
        Insert(il.Create(OpCodes.Ldarg_1));
        Insert(il.Create(OpCodes.Callvirt, getDefinition));
        Insert(il.Create(OpCodes.Stloc, definition));
        foreach (string name in audited)
        {
            var type = module.RequireType(Gameplay + name + "/Definition");
            var factory = GameplayGuards.CheckFactory(type, Gameplay + name);
            var next = il.Create(OpCodes.Nop);
            Insert(il.Create(OpCodes.Ldloc, definition));
            Insert(il.Create(OpCodes.Isinst, type));
            Insert(il.Create(OpCodes.Brfalse, next));
            // Preserve the original generic Init cast/failure for incompatible targets.
            Insert(il.Create(OpCodes.Ldloc, target));
            Insert(il.Create(OpCodes.Isinst, factory.GenericArguments[1]));
            Insert(il.Create(OpCodes.Brtrue, eligible));
            Insert(il.Create(OpCodes.Br, original));
            Insert(next);
        }
        Insert(il.Create(OpCodes.Br, original));
        // Only pay for the NPC check on an audited factory/target match.
        Insert(eligible);
        Insert(il.Create(OpCodes.Ldfld, method.DeclaringType.Fields.Single(f => f.Name == "mActor")));
        Insert(il.Create(OpCodes.Call, IndependentNpc(module)));
        Insert(il.Create(OpCodes.Brfalse, original));
        Insert(il.Create(OpCodes.Call, AddIdReservation(module)));
        Insert(il.Create(OpCodes.Ldloc, target));
        Insert(il.Create(OpCodes.Call, plain));
        Insert(il.Create(OpCodes.Br, shelter.Next));
        body.OptimizeMacros();
    }

    private static MethodDefinition AddIdReservation(ModuleDefinition module)
    {
        // InteractionInstance.Init consumes an ID even for discarded instances.
        // Keep private field access inside its declaring type.
        var type = module.RequireType(Interactions + "InteractionInstance");
        var nextId = type.Fields.Single(f => f.IsStatic && f.Name == "sNextId" &&
            f.FieldType.MetadataType == MetadataType.UInt64);
        var init = InstanceMethod(type, "Init", "System.Void", Interactions + "InteractionInstanceParameters&");
        var write = init.Body.Instructions.Single(i => i.OpCode == OpCodes.Stsfld && i.Operand == nextId);
        if (write.Previous?.OpCode != OpCodes.Add || write.Previous.Previous?.OpCode != OpCodes.Conv_I8 ||
            write.Previous.Previous.Previous?.OpCode != OpCodes.Ldc_I4_1)
            throw new InvalidDataException("Unexpected interaction ID increment.");
        var method = new MethodDefinition("CoreBridge_ReserveInteractionId",
            MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.Void);
        type.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        il.Emit(OpCodes.Ldsfld, nextId);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Conv_U8);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stsfld, nextId);
        il.Emit(OpCodes.Ret);
        return method;
    }
}
