using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using static CoreBridge.Patcher.Patches.LotPatches;
using static CoreBridge.Patcher.Patches.NpcEligibility;
using static CoreBridge.Patcher.Patches.PatchHelpers;

namespace CoreBridge.Patcher.Patches;

internal static class AlarmPatches
{
    internal const string AlarmManager = Gameplay + "Utilities.AlarmManager";

    // The original first addition is cheap. Only enter this path if another period is due.
    private static long CatchUp(long due, long now, long period)
    {
        if (period <= 0 || due >= now || (due < 0 && now > long.MaxValue + due))
            return due;

        long steps = 1 + (now - due - 1) / period;
        if (steps > long.MaxValue / period)
            return due;
        long advance = steps * period;
        return due > long.MaxValue - advance ? due : due + advance;
    }

    internal static void PatchAlarmCatchUp(ModuleDefinition module)
    {
        const string clock = Gameplay + "Utilities.SimClock";
        const string date = Gameplay + "Utilities.DateAndTime";
        const string timer = AlarmManager + "/Timer";
        const string unit = Gameplay + "Utilities.TimeUnit";
        const string queue = "Sims3.Collections.PriorityQueue";
        var owner = module.RequireType(AlarmManager);
        var body = InstanceMethod(owner, "Simulate", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var convert = code.Single(i => Calls(i, clock, "ConvertToTicks"));
        int start = code.IndexOf(convert) - 4;
        if (start < 5 || start + 32 > code.Count)
            throw new InvalidDataException("Incomplete repeating timer block.");

        var block = code.Skip(start).Take(32).ToArray();
        Code[] expected =
        {
            Code.Ldloc, Code.Ldfld, Code.Ldloc, Code.Callvirt, Code.Call, Code.Stloc,
            Code.Ldloc, Code.Ldflda, Code.Ldfld, Code.Ldloc, Code.Add, Code.Stloc, Code.Br,
            Code.Ldloc, Code.Ldloc, Code.Add, Code.Stloc,
            Code.Ldloc, Code.Ldloca, Code.Ldfld, Code.Blt,
            Code.Ldloc, Code.Ldloc, Code.Newobj, Code.Stfld,
            Code.Ldarg, Code.Ldfld, Code.Ldloc, Code.Ldflda, Code.Ldfld, Code.Ldloc, Code.Callvirt
        };
        bool Same(params int[] indices) => indices.All(i => block[i].Operand == block[indices[0]].Operand);
        if (!block.Select(i => i.OpCode.Code).SequenceEqual(expected) ||
            !Same(0, 2, 6, 21, 27, 30) || !Same(5, 9, 14) || !Same(11, 13, 16, 17, 22) ||
            !Same(7, 24, 28) || !Same(8, 19, 29) ||
            block[12].Operand != block[17] || block[20].Operand != block[13] ||
            code[start - 1].OpCode != OpCodes.Brfalse || !Calls(code[start - 4], timer, "get_Repeating") ||
            code[start - 5].Operand != block[0].Operand ||
            block[0].Operand is not VariableDefinition { VariableType.FullName: timer } alarm ||
            block[1].Operand is not FieldReference { DeclaringType.FullName: timer, Name: "RepeatLength", FieldType.MetadataType: MetadataType.Single } ||
            block[3].Operand is not MethodReference { FullName: unit + " " + timer + "::get_UnitOfTime()" } ||
            convert.Operand is not MethodReference { FullName: "System.Int64 " + clock + "::ConvertToTicks(System.Single," + unit + ")" } ||
            block[5].Operand is not VariableDefinition { VariableType.MetadataType: MetadataType.Int64 } period ||
            block[11].Operand is not VariableDefinition { VariableType.MetadataType: MetadataType.Int64 } next ||
            period == next || block[7].Operand is not FieldReference { DeclaringType.FullName: timer, Name: "AlarmDateAndTime", FieldType.FullName: date } ||
            block[8].Operand is not FieldReference { DeclaringType.FullName: date, Name: "Ticks", FieldType.MetadataType: MetadataType.Int64 } ticks ||
            block[18].Operand is not VariableDefinition { VariableType.FullName: date } now ||
            code[0].OpCode != OpCodes.Call || code[0].Operand is not MethodReference { FullName: date + " " + clock + "::CurrentTime()" } ||
            code[1].OpCode != OpCodes.Stloc || code[1].Operand != now ||
            block[23].Operand is not MethodReference { FullName: "System.Void " + date + "::.ctor(System.Int64)" } ||
            block[25].Operand != body.ThisParameter ||
            block[26].Operand is not FieldReference { DeclaringType.FullName: AlarmManager, Name: "mTimerQueue", FieldType.FullName: queue } ||
            block[31].Operand is not MethodReference { FullName: "System.Void " + queue + "::Add(System.Int64,System.Object)" })
            throw new InvalidDataException("Unexpected repeating alarm loop.");

        var catchUp = GameplayKernel.Emit(owner, typeof(AlarmPatches), nameof(CatchUp));
        var il = body.GetILProcessor();
        var stock = block[12];
        var commit = block[21];
        void Insert(Instruction i) => il.InsertBefore(stock, i);
        Insert(il.Create(OpCodes.Ldloc, next));
        Insert(il.Create(OpCodes.Ldloca, now));
        Insert(il.Create(OpCodes.Ldfld, ticks));
        Insert(il.Create(OpCodes.Bge, commit));

        // Returning the original due tick requests EA's unmodified loop, including bad periods.
        var due = new VariableDefinition(module.TypeSystem.Int64);
        body.Variables.Add(due);
        Insert(il.Create(OpCodes.Ldloc, alarm));
        Insert(il.Create(OpCodes.Ldflda, (FieldReference)block[7].Operand));
        Insert(il.Create(OpCodes.Ldfld, ticks));
        Insert(il.Create(OpCodes.Dup));
        Insert(il.Create(OpCodes.Stloc, due));
        Insert(il.Create(OpCodes.Ldloca, now));
        Insert(il.Create(OpCodes.Ldfld, ticks));
        Insert(il.Create(OpCodes.Ldloc, period));
        Insert(il.Create(OpCodes.Call, catchUp));
        Insert(il.Create(OpCodes.Dup));
        Insert(il.Create(OpCodes.Ldloc, due));
        var success = il.Create(OpCodes.Stloc, next);
        Insert(il.Create(OpCodes.Bne_Un, success));
        Insert(il.Create(OpCodes.Pop));
        Insert(il.Create(OpCodes.Br, stock));
        Insert(success);
        Insert(il.Create(OpCodes.Br, commit));
        body.OptimizeMacros();
    }

    internal static void PatchAlarmBudget(ModuleDefinition module, NativeStubMethods stub)
    {
        var manager = module.RequireType(AlarmManager);
        var deadlineTick = Transient(manager, "BudgetTick", module.TypeSystem.Int64,
            FieldAttributes.Private | FieldAttributes.Static);
        var remaining = Transient(manager, "BudgetRemaining", module.TypeSystem.Int64,
            FieldAttributes.Private | FieldAttributes.Static);
        var deferred = Transient(manager, "Deferred", module.TypeSystem.Int32, FieldAttributes.Assembly);
        var tryStart = EmitAlarmGate(manager, stub, deadlineTick, remaining, deferred);
        var body = InstanceMethod(manager, "Simulate", "System.Void").Body;
        body.SimplifyMacros();
        var code = body.Instructions;
        var il = body.GetILProcessor();
        var started = new VariableDefinition(module.TypeSystem.Int64);
        body.Variables.Add(started);
        body.InitLocals = true;

        // Gate the three paths that mutate the queue: tombstone, missing callback,
        // or due timer. A future head still returns without consuming any budget.
        var cleared = code.Single(i => Calls(i, AlarmManager + "/Timer", "get_Cleared")).Next;
        var missing = code.First(i => i.Operand is FieldReference { Name: "CallBack" }).Next;
        var due = code.Single(i => Calls(i, Gameplay + "Utilities.DateAndTime", "CompareTo")).Next.Next;
        var loop = code.Single(i => Calls(i, "Sims3.Collections.PriorityQueue", "get_Count")).Previous.Previous;
        if (cleared.OpCode != OpCodes.Brfalse || missing.OpCode != OpCodes.Brtrue ||
            due.OpCode != OpCodes.Blt || due.Operand is not Instruction remove ||
            due.Next.OpCode != OpCodes.Ret || code.Last().OpCode != OpCodes.Ret || loop.OpCode != OpCodes.Ldarg ||
            !body.ExceptionHandlers.Any(h => h.HandlerEnd == loop))
            throw new InvalidDataException("Unexpected AlarmManager drain loop.");

        // A timer can be cancelled or moved between ticks. Clear stale deferrals
        // on both natural exits, otherwise an inactive lot might never sleep again.
        var deferredReturn = due.Next;
        foreach (var exit in new[] { deferredReturn, code.Last() })
        {
            il.InsertBefore(exit, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(exit, il.Create(OpCodes.Ldc_I4_0));
            il.InsertBefore(exit, il.Create(OpCodes.Stfld, deferred));
        }
        // Share one gate, with a local continuation index. No Timer has been
        // removed at this point. Keep all original queue operations and handlers.
        var continuation = new VariableDefinition(module.TypeSystem.Int32);
        body.Variables.Add(continuation);
        var gate = il.Create(OpCodes.Ldarg_0);
        var discard = cleared.Next;
        var cancel = missing.Next;
        void Redirect(Instruction before, int path)
        {
            il.InsertBefore(before, il.Create(OpCodes.Ldc_I4, path));
            il.InsertBefore(before, il.Create(OpCodes.Stloc, continuation));
            il.InsertBefore(before, il.Create(OpCodes.Br, gate));
        }
        Redirect(discard, 0);
        Redirect(cancel, 1);
        var dispatch = il.Create(OpCodes.Ldc_I4_2);
        due.Operand = dispatch;
        il.InsertBefore(remove, dispatch);
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, continuation));
        il.InsertBefore(remove, gate);
        var head = (VariableDefinition)cleared.Previous.Previous.Operand;
        if (head.VariableType != tryStart.Parameters[0].ParameterType)
            throw new InvalidDataException("Unexpected alarm head.");
        il.InsertBefore(remove, il.Create(OpCodes.Ldloc, head));
        il.InsertBefore(remove, il.Create(OpCodes.Call, tryStart));
        il.InsertBefore(remove, il.Create(OpCodes.Brfalse, deferredReturn));
        var epoch = new VariableDefinition(module.TypeSystem.Int64);
        body.Variables.Add(epoch);
        il.InsertBefore(remove, il.Create(OpCodes.Ldsfld, deadlineTick));
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, epoch));
        il.InsertBefore(remove, il.Create(OpCodes.Call, stub.QpcNowTicks));
        il.InsertBefore(remove, il.Create(OpCodes.Stloc, started));
        il.InsertBefore(remove, il.Create(OpCodes.Ldloc, continuation));
        il.InsertBefore(remove, il.Create(OpCodes.Switch, new[] { discard, cancel }));

        // The loop test is also the end of the final catch. Mutate its first
        // instruction in place so every continue and leave pays for the last item,
        // including the last timer of a now-empty lot. Never yield inside a callback.
        var loadQueue = loop.Next;
        loop.OpCode = OpCodes.Ldloc;
        loop.Operand = started;
        var resume = il.Create(OpCodes.Ldarg_0);
        il.InsertBefore(loadQueue, il.Create(OpCodes.Brfalse, resume));
        // A callback may resume after another manager opened a new tick.
        // Do not debit that manager for time spent suspended.
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldloc, epoch));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldsfld, deadlineTick));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Bne_Un, resume));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldsfld, remaining));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Call, stub.QpcNowTicks));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Ldloc, started));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Sub));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Sub));
        il.InsertBefore(loadQueue, il.Create(OpCodes.Stsfld, remaining));
        il.InsertBefore(loadQueue, resume);
        body.OptimizeMacros();

        // Inactive lots normally sleep 30 extra ticks. On deferral keep only
        // the existing end-of-loop Sleep(0), so the next tick retries the queue.
        var lot = module.RequireType(Lot);
        var simulate = InstanceMethod(lot, "Simulate", "System.Void").Body;
        simulate.SimplifyMacros();
        var delay = simulate.Instructions.Single(i => i.Operand is FieldReference { Name: "kInactiveLotSleepTicks" });
        var alarm = simulate.Instructions.Single(i => Calls(i, AlarmManager, "Simulate"));
        if (!Calls(delay.Next, Simulator, "Sleep") || !Calls(delay.Next.Next.Next, Simulator, "Sleep"))
            throw new InvalidDataException("Unexpected Lot.Simulate inactive yield.");
        var outer = simulate.GetILProcessor();
        var sleep = delay.Next;
        var skip = sleep.Next;
        var ticks = (FieldReference)delay.Operand;
        delay.OpCode = OpCodes.Ldarg_0;
        delay.Operand = null;
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, (FieldReference)alarm.Previous.Previous.Operand));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, (FieldReference)alarm.Previous.Operand));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldfld, deferred));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Brtrue, skip));
        outer.InsertBefore(sleep, outer.Create(OpCodes.Ldsfld, ticks));
        simulate.OptimizeMacros();
    }

    private static MethodDefinition EmitAlarmGate(TypeDefinition manager, NativeStubMethods stub,
        FieldDefinition deadlineTick, FieldDefinition remaining, FieldDefinition deferred)
    {
        var module = manager.Module;
        var gate = new MethodDefinition("CoreBridge_TryStartAlarm",
            MethodAttributes.Private | MethodAttributes.HideBySig, module.TypeSystem.Boolean);
        var timer = manager.NestedTypes.Single(t => t.Name == "Timer");
        gate.Parameters.Add(new ParameterDefinition(timer));
        manager.Methods.Add(gate);
        var il = gate.Body.GetILProcessor();
        var tick = new VariableDefinition(module.TypeSystem.Int64);
        gate.Body.Variables.Add(tick);
        var test = il.Create(OpCodes.Ldsfld, remaining);
        var allow = il.Create(OpCodes.Ldarg_0);
        // Use tick+1 to distinguish the initial zero-initialized field at tick 0.
        il.Emit(OpCodes.Call, SimulatorCall(module, "TicksElapsed", "System.Int64"));
        il.Emit(OpCodes.Ldc_I8, 1L);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stloc, tick);
        il.Emit(OpCodes.Ldloc, tick);
        il.Emit(OpCodes.Ldsfld, deadlineTick);
        il.Emit(OpCodes.Beq, test);
        il.Emit(OpCodes.Ldloc, tick);
        il.Emit(OpCodes.Stsfld, deadlineTick);
        il.Emit(OpCodes.Call, stub.QpcFrequency);
        il.Emit(OpCodes.Ldc_I8, 64L); // 15.625 ms per simulation tick
        il.Emit(OpCodes.Div);
        il.Emit(OpCodes.Stsfld, remaining);
        il.Append(test);
        il.Emit(OpCodes.Ldc_I8, 0L);
        il.Emit(OpCodes.Bgt, allow);
        // When over budget, do not defer a head owned by a controlled Sim,
        // its description, or a callback bound directly to that Sim.
        var sim = module.RequireType(Sim);
        var description = module.RequireType(Gameplay + "CAS.SimDescription");
        var owner = timer.Fields.Single(f => f.Name == "ObjectRef");
        var callback = timer.Fields.Single(f => f.Name == "CallBack");
        var callbackTarget = (MethodReference)InstanceMethod(manager, "Simulate", "System.Void")
            .Body.Instructions.Single(i => Calls(i, "System.Delegate", "get_Target")).Operand;
        var actor = new VariableDefinition(sim);
        var desc = new VariableDefinition(description);
        gate.Body.Variables.Add(actor);
        gate.Body.Variables.Add(desc);
        void CheckSim()
        {
            var next = il.Create(OpCodes.Nop);
            il.Emit(OpCodes.Stloc, actor);
            il.Emit(OpCodes.Ldloc, actor);
            il.Emit(OpCodes.Brfalse, next);
            il.Emit(OpCodes.Ldloc, actor);
            il.Emit(OpCodes.Call, IndependentNpc(module));
            il.Emit(OpCodes.Brfalse, allow);
            il.Append(next);
        }
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, owner);
        il.Emit(OpCodes.Isinst, sim);
        CheckSim();
        var checkCallback = il.Create(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, owner);
        il.Emit(OpCodes.Isinst, description);
        il.Emit(OpCodes.Stloc, desc);
        il.Emit(OpCodes.Ldloc, desc);
        il.Emit(OpCodes.Brfalse, checkCallback);
        il.Emit(OpCodes.Ldloc, desc);
        il.Emit(OpCodes.Callvirt, InstanceMethod(description, "get_CreatedSim", Sim));
        CheckSim();
        il.Append(checkCallback);
        il.Emit(OpCodes.Ldfld, callback);
        il.Emit(OpCodes.Brfalse, allow); // remove tombstones without delaying the queue
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, callback);
        il.Emit(OpCodes.Callvirt, callbackTarget);
        il.Emit(OpCodes.Isinst, sim);
        CheckSim();
        // Bound consecutive deferrals for each manager independently.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, deferred);
        il.Emit(OpCodes.Ldc_I4_3);
        il.Emit(OpCodes.Bge, allow);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, deferred);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Stfld, deferred);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        il.Append(allow);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, deferred);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        gate.Body.OptimizeMacros();
        return gate;
    }
}
