using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher;

public sealed class MethodInstrumenter
{
    private const uint OffCameraFlag = 0x10000U;

    private readonly ModuleDefinition _module;
    private readonly Clr2AssemblyResolver _resolver;
    private readonly NativeStubMethods _stub;
    private readonly Action<string> _warn;

    public MethodInstrumenter(
        ModuleDefinition module,
        Clr2AssemblyResolver resolver,
        NativeStubMethods stub,
        Action<string> warn)
    {
        _module = module;
        _resolver = resolver;
        _stub = stub;
        _warn = warn;
    }

    public bool Instrument(MethodDefinition method, ProbeDefinition probe)
    {
        if (!method.HasBody)
        {
            _warn($"[Probe {probe.ProbeId}] Method '{method.FullName}' has no IL body; skipping.");
            return false;
        }

        return probe.ProbeKind switch
        {
            ProbeKind.MethodTiming => InstrumentMethodTiming(method, probe),
            ProbeKind.LoopIteration => InstrumentLoopIteration(method, probe),
            ProbeKind.QueryHistogram => InstrumentQueryHistogram(method, probe),
            ProbeKind.RoutePlan => InstrumentRoutePlan(method, probe),
            ProbeKind.RouteEvent => InstrumentRouteEvent(method, probe),
            ProbeKind.SpinWait => InstrumentSpinWait(method, probe),
            _ => UnsupportedKind(probe)
        };
    }

    private bool UnsupportedKind(ProbeDefinition probe)
    {
        _warn($"[Probe {probe.ProbeId}] Unsupported probeKind '{probe.ProbeKind}'; skipping.");
        return false;
    }

    internal bool InstrumentMethodTiming(MethodDefinition method, ProbeDefinition probe, FieldDefinition? gridDepth = null)
    {
        bool emitFrameTick = probe.ProbeId == 1 ||
            (string.Equals(probe.TypeName, "Sims3.Gameplay.Utilities.AlarmManager", StringComparison.Ordinal) &&
             string.Equals(probe.MethodName, "Simulate", StringComparison.Ordinal));

        MethodReference? ticksElapsedRef = null;
        if (emitFrameTick)
        {
            ticksElapsedRef = ResolveSimIFaceMethod("Sims3.SimIFace", "Simulator", "TicksElapsed", _module.TypeSystem.Int64, hasThis: false);
            if (ticksElapsedRef is null)
            {
                _warn($"[Probe {probe.ProbeId}] Could not resolve Sims3.SimIFace.Simulator.TicksElapsed(); FrameTick skipped.");
                emitFrameTick = false;
            }
        }

        var enabledVar = new VariableDefinition(_module.TypeSystem.Int32);
        var startTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        method.Body.Variables.Add(enabledVar);
        method.Body.Variables.Add(startTicksVar);

        WrapInTryFinally(
            method,
            preTransform: null,
            emitPrologue: (il, beforeInst) =>
            {
                // Only count work on the synchronous BeginPopulating stack, never deferred ticks.
                if (gridDepth != null && probe.ProbeId == 32)
                {
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldsfld, gridDepth));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_1));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Add));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Stsfld, gridDepth));
                }
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
                if (gridDepth != null && probe.ProbeId > 32)
                {
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldsfld, gridDepth));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Cgt));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.And));
                }
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, enabledVar));

                if (emitFrameTick && ticksElapsedRef is not null)
                {
                    // Always record QPC & emit FrameTick at AlarmManager.Simulate entry
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Call, ticksElapsedRef));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldloc, startTicksVar));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.EmitFrameTick));
                }
                else
                {
                    Instruction skipQpc = il.Create(OpCodes.Nop);
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Conv_I8));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Ldloc, enabledVar));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Brfalse, skipQpc));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
                    InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                    InsertBefore(il, beforeInst, skipQpc);
                }
            },
            emitFinally: (il, endFinallyTarget) =>
            {
                if (gridDepth != null && probe.ProbeId == 32)
                {
                    il.Append(il.Create(OpCodes.Ldsfld, gridDepth));
                    il.Append(il.Create(OpCodes.Ldc_I4_1));
                    il.Append(il.Create(OpCodes.Sub));
                    il.Append(il.Create(OpCodes.Stsfld, gridDepth));
                }
                il.Append(il.Create(OpCodes.Ldloc, enabledVar));
                il.Append(il.Create(OpCodes.Brfalse, endFinallyTarget));
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Call, _stub.EmitProfileSample));
            });

        return true;
    }

    private bool InstrumentQueryHistogram(MethodDefinition method, ProbeDefinition probe)
    {
        if (method.Parameters.Count < 1)
        {
            _warn($"[Probe {probe.ProbeId}] QueryHistogram method '{method.FullName}' has no parameters; skipping.");
            return false;
        }

        var enabledVar = new VariableDefinition(_module.TypeSystem.Int32);
        var startTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var tagVar = new VariableDefinition(_module.TypeSystem.UInt64);
        method.Body.Variables.Add(enabledVar);
        method.Body.Variables.Add(startTicksVar);
        method.Body.Variables.Add(tagVar);

        ParameterDefinition typeParam = method.Parameters[0];

        WrapInTryFinally(
            method,
            preTransform: null,
            emitPrologue: (il, beforeInst) =>
            {
                Instruction skipPrologue = il.Create(OpCodes.Nop);

                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Conv_I8));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Conv_U8));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, tagVar));

                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Brfalse, skipPrologue));

                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldarg, typeParam));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.HashTypeName));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, tagVar));

                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, skipPrologue);
            },
            emitFinally: (il, endFinallyTarget) =>
            {
                il.Append(il.Create(OpCodes.Ldloc, enabledVar));
                il.Append(il.Create(OpCodes.Brfalse, endFinallyTarget));
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                il.Append(il.Create(OpCodes.Ldloc, tagVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Call, _stub.EmitProfileSample));
            });

        return true;
    }

    private bool InstrumentLoopIteration(MethodDefinition method, ProbeDefinition probe)
    {
        MethodBody body = method.Body;
        if (body.Instructions.Count == 0)
        {
            _warn($"[Probe {probe.ProbeId}] Empty body in '{method.FullName}'; skipping.");
            return false;
        }

        body.SimplifyMacros();
        body.InitLocals = true;

        List<Instruction> sleepCalls = FindSimulatorSleepCalls(body);
        if (sleepCalls.Count == 0)
        {
            body.OptimizeMacros();
            _warn($"[Probe {probe.ProbeId}] No Simulator.Sleep(uint) callsites found in '{method.FullName}'; skipping.");
            return false;
        }

        var iterStartVar = new VariableDefinition(_module.TypeSystem.Int64);
        var sleepTicksVar = new VariableDefinition(_module.TypeSystem.UInt32);
        var lodFlagVar = new VariableDefinition(_module.TypeSystem.UInt64);
        body.Variables.Add(iterStartVar);
        body.Variables.Add(sleepTicksVar);
        body.Variables.Add(lodFlagVar);

        // Resolve this.mSim.Autonomy.GetCachedHighLODValue safely
        FieldDefinition? mSimField = method.DeclaringType.Fields.FirstOrDefault(f => f.Name == "mSim");
        TypeDefinition? simType = SafeResolve(mSimField?.FieldType);
        MethodDefinition? getAutonomy = simType is not null ? FindMethodInHierarchy(simType, "get_Autonomy", 0) : null;
        TypeDefinition? autonomyType = SafeResolve(getAutonomy?.ReturnType);
        MethodDefinition? getHighLod = autonomyType is not null ? FindMethodInHierarchy(autonomyType, "get_GetCachedHighLODValue", 0) : null;

        VariableDefinition? simLocal = null;
        VariableDefinition? autonomyLocal = null;
        bool canReadHighLod = method.HasThis && mSimField is not null && getAutonomy is not null && getHighLod is not null;
        if (canReadHighLod)
        {
            simLocal = new VariableDefinition(mSimField!.FieldType);
            autonomyLocal = new VariableDefinition(getAutonomy!.ReturnType);
            body.Variables.Add(simLocal);
            body.Variables.Add(autonomyLocal);
        }
        else
        {
            _warn($"[Probe {probe.ProbeId}] Could not resolve mSim.Autonomy.GetCachedHighLODValue on '{method.DeclaringType.FullName}'; tag will default to 0.");
        }

        var il = body.GetILProcessor();
        Instruction originalFirst = body.Instructions[0];

        // Entry: initialize iterStartVar = IsProfilerEnabled() != 0 ? QpcNowTicks() : 0L;
        Instruction skipEntryInit = il.Create(OpCodes.Nop);
        InsertBefore(il, originalFirst, il.Create(OpCodes.Ldc_I4_0));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Conv_I8));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Stloc, iterStartVar));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Brfalse, skipEntryInit));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
        InsertBefore(il, originalFirst, il.Create(OpCodes.Stloc, iterStartVar));
        InsertBefore(il, originalFirst, skipEntryInit);

        foreach (Instruction callInst in sleepCalls)
        {
            MethodReference sleepTarget = (MethodReference)callInst.Operand;

            // Mutate callInst in-place to stloc sleepTicksVar so any branch targets remain valid
            callInst.OpCode = OpCodes.Stloc;
            callInst.Operand = sleepTicksVar;

            var seq = new List<Instruction>();
            Instruction doSleep = il.Create(OpCodes.Ldloc, sleepTicksVar);
            Instruction afterSleep = il.Create(OpCodes.Nop);
            Instruction skipResetStart = il.Create(OpCodes.Ldc_I4_0);

            // if (NativeStub.IsProfilerEnabled() != 0 && iterStartVar != 0) { emit sample }
            seq.Add(il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
            seq.Add(il.Create(OpCodes.Brfalse, doSleep));
            seq.Add(il.Create(OpCodes.Ldloc, iterStartVar));
            seq.Add(il.Create(OpCodes.Ldc_I4_0));
            seq.Add(il.Create(OpCodes.Conv_I8));
            seq.Add(il.Create(OpCodes.Beq, doSleep));

            // Compute lodFlagVar
            seq.Add(il.Create(OpCodes.Ldc_I4_0));
            seq.Add(il.Create(OpCodes.Conv_U8));
            seq.Add(il.Create(OpCodes.Stloc, lodFlagVar));

            if (canReadHighLod && mSimField is not null && getAutonomy is not null && getHighLod is not null && simLocal is not null && autonomyLocal is not null)
            {
                Instruction afterLodCheck = il.Create(OpCodes.Nop);
                seq.Add(il.Create(OpCodes.Ldarg_0));
                seq.Add(il.Create(OpCodes.Ldfld, mSimField));
                seq.Add(il.Create(OpCodes.Stloc, simLocal));
                seq.Add(il.Create(OpCodes.Ldloc, simLocal));
                seq.Add(il.Create(OpCodes.Brfalse, afterLodCheck));

                seq.Add(il.Create(OpCodes.Ldloc, simLocal));
                seq.Add(il.Create(OpCodes.Callvirt, _module.ImportReference(getAutonomy)));
                seq.Add(il.Create(OpCodes.Stloc, autonomyLocal));
                seq.Add(il.Create(OpCodes.Ldloc, autonomyLocal));
                seq.Add(il.Create(OpCodes.Brfalse, afterLodCheck));

                seq.Add(il.Create(OpCodes.Ldloc, autonomyLocal));
                seq.Add(il.Create(OpCodes.Callvirt, _module.ImportReference(getHighLod)));
                seq.Add(il.Create(OpCodes.Brfalse, afterLodCheck));

                seq.Add(il.Create(OpCodes.Ldc_I4_1));
                seq.Add(il.Create(OpCodes.Conv_U8));
                seq.Add(il.Create(OpCodes.Stloc, lodFlagVar));
                seq.Add(afterLodCheck);
            }

            // EmitProfileSample(probeId, iterStartVar, QpcNowTicks(), lodFlagVar, 0)
            seq.Add(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
            seq.Add(il.Create(OpCodes.Ldloc, iterStartVar));
            seq.Add(il.Create(OpCodes.Call, _stub.QpcNowTicks));
            seq.Add(il.Create(OpCodes.Ldloc, lodFlagVar));
            seq.Add(il.Create(OpCodes.Ldc_I4_0));
            seq.Add(il.Create(OpCodes.Call, _stub.EmitProfileSample));

            // Execute original Simulator.Sleep(sleepTicksVar)
            seq.Add(doSleep);
            seq.Add(il.Create(OpCodes.Call, sleepTarget));

            // After Sleep returns: reset iterStartVar
            seq.Add(il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
            seq.Add(il.Create(OpCodes.Brfalse, skipResetStart));
            seq.Add(il.Create(OpCodes.Call, _stub.QpcNowTicks));
            seq.Add(il.Create(OpCodes.Stloc, iterStartVar));
            seq.Add(il.Create(OpCodes.Br, afterSleep));

            seq.Add(skipResetStart);
            seq.Add(il.Create(OpCodes.Conv_I8));
            seq.Add(il.Create(OpCodes.Stloc, iterStartVar));
            seq.Add(afterSleep);

            InsertAfterSequence(il, callInst, seq);
        }

        body.OptimizeMacros();
        return true;
    }

    private bool InstrumentRoutePlan(MethodDefinition method, ProbeDefinition probe)
    {
        var enabledVar = new VariableDefinition(_module.TypeSystem.Int32);
        var startTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var endTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var resultTypeVar = new VariableDefinition(_module.TypeSystem.UInt32);
        var actorIdVar = new VariableDefinition(_module.TypeSystem.UInt64);
        method.Body.Variables.Add(enabledVar);
        method.Body.Variables.Add(startTicksVar);
        method.Body.Variables.Add(endTicksVar);
        method.Body.Variables.Add(resultTypeVar);
        method.Body.Variables.Add(actorIdVar);

        FieldDefinition? mFollowerIdField = method.HasThis
            ? FindFieldInHierarchy(method.DeclaringType, "mFollowerId")
            : null;
        FieldReference? mValueField = mFollowerIdField is not null
            ? ResolveFieldOnType(mFollowerIdField.FieldType, "mValue", _module.TypeSystem.UInt64)
            : null;

        IMetadataScope? simIFaceScope = _module.AssemblyReferences.FirstOrDefault(r =>
            string.Equals(r.Name, "SimIFace", StringComparison.OrdinalIgnoreCase));
        TypeReference? routePlanResultTypeFallback = simIFaceScope is not null
            ? new TypeReference("Sims3.SimIFace", "RoutePlanResultType", _module, simIFaceScope) { IsValueType = true }
            : null;

        TypeReference? routePlanResultTypeRef = method.ReturnType.FullName != "System.Void" ? method.ReturnType : null;
        FieldReference? mTypeField = routePlanResultTypeRef is not null
            ? ResolveFieldOnType(routePlanResultTypeRef, "mType", routePlanResultTypeFallback)
            : null;

        VariableDefinition? capturedReturnVar = null;

        WrapInTryFinally(
            method,
            preTransform: (retVar) => capturedReturnVar = retVar,
            emitPrologue: (il, beforeInst) =>
            {
                Instruction skipQpc = il.Create(OpCodes.Nop);
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Conv_I8));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Brfalse, skipQpc));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, skipQpc);
            },
            emitFinally: (il, endFinallyTarget) =>
            {
                il.Append(il.Create(OpCodes.Ldloc, enabledVar));
                il.Append(il.Create(OpCodes.Brfalse, endFinallyTarget));

                il.Append(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                il.Append(il.Create(OpCodes.Stloc, endTicksVar));

                // resultTypeVar = (uint)returnVar.mType
                if (capturedReturnVar is not null && mTypeField is not null)
                {
                    il.Append(il.Create(OpCodes.Ldloca, capturedReturnVar));
                    il.Append(il.Create(OpCodes.Ldfld, mTypeField));
                    il.Append(il.Create(OpCodes.Conv_U4));
                    il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                }
                else
                {
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                }

                // actorIdVar = this.mFollowerId.mValue
                if (mFollowerIdField is not null && mValueField is not null)
                {
                    il.Append(il.Create(OpCodes.Ldarg_0));
                    il.Append(il.Create(OpCodes.Ldflda, mFollowerIdField));
                    il.Append(il.Create(OpCodes.Ldfld, mValueField));
                    il.Append(il.Create(OpCodes.Stloc, actorIdVar));
                }
                else
                {
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    il.Append(il.Create(OpCodes.Conv_U8));
                    il.Append(il.Create(OpCodes.Stloc, actorIdVar));
                }

                // EmitRouteEvent(eventKind, resultType, endTicks - startTicks, actorId, 0UL, 0U)
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.RouteEventKind)));
                il.Append(il.Create(OpCodes.Ldloc, resultTypeVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Sub));
                il.Append(il.Create(OpCodes.Ldloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Call, _stub.EmitRouteEvent));

                // EmitProfileSample(probeId, startTicks, endTicks, (ulong)resultType, 0U)
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, resultTypeVar));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Call, _stub.EmitProfileSample));
            });

        return true;
    }

    internal static void ValidateGoHome(ModuleDefinition module)
    {
        var body = module.GetType("Sims3.Gameplay.Core.GoHome").Methods
            .Single(m => m.Name == "Run" && !m.HasParameters).Body;
        body.SimplifyMacros(); // Inspection only, on the reopened image.
        var code = body.Instructions;
        var outer = body.ExceptionHandlers.Last();
        var exit = outer.HandlerEnd;
        var end = exit.Previous;
        bool Stub(Instruction i, string name) => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference m && m.DeclaringType.FullName == NativeStubEmitter.StubFullName && m.Name == name;
        var clocks = code.Where(i => Stub(i, "QpcNowTicks")).ToArray();
        var sample = code.Single(i => Stub(i, "EmitProfileSample"));
        var route = code.Single(i => Stub(i, "EmitRouteEvent"));
        int enter = code.IndexOf(outer.TryStart);
        int handler = code.IndexOf(outer.HandlerStart);
        if (!body.InitLocals || outer.HandlerType != ExceptionHandlerType.Finally ||
            outer.TryEnd != outer.HandlerStart || end.OpCode != OpCodes.Endfinally ||
            exit.OpCode != OpCodes.Ldloc || exit.Next != code.Last() || exit.Next.OpCode != OpCodes.Ret ||
            code.Count(i => i.OpCode == OpCodes.Ret) != 1 || clocks.Length != 2 ||
            clocks[0].Next.OpCode != OpCodes.Stloc || clocks[1].Next.OpCode != OpCodes.Stloc ||
            code.IndexOf(clocks[0].Next) >= enter || code.IndexOf(clocks[1]) < handler ||
            code.IndexOf(route) <= handler || code.IndexOf(sample) <= code.IndexOf(route) || sample.Next != end)
            throw new InvalidDataException("GoHome.Run: invalid profiler boundaries.");

        var start = clocks[0].Next.Operand;
        var finish = clocks[1].Next.Operand;
        var subtract = route.Previous.Previous.Previous.Previous;
        var guard = clocks[1].Next.Next;
        if (start == finish || code.Count(i => i.OpCode == OpCodes.Stloc && i.Operand == start) != 1 ||
            guard.Next.Operand is not FieldReference { Name: "CoreBridge_GoHomeEpoch" } ||
            guard.Next.Next.OpCode != OpCodes.Bne_Un ||
            !code.Skip(code.IndexOf(guard)).Take(12).Where(i => i.Operand == end)
                .Select(i => i.OpCode.Code).SequenceEqual(new[] { Code.Bne_Un, Code.Blt, Code.Ble, Code.Blt }) ||
            subtract.OpCode != OpCodes.Sub || subtract.Previous.Operand != start ||
            subtract.Previous.Previous.Operand != finish || sample.Previous.Previous.Previous.Operand != finish ||
            sample.Previous.Previous.Previous.Previous.Operand != start)
            throw new InvalidDataException("GoHome.Run: inconsistent route and profile clocks.");

        // Every normal exit must store the Boolean and leave through the outer finally.
        int leaves = 0;
        foreach (var i in code.Skip(enter).Take(handler - enter))
        {
            if (i.Operand == exit && i.OpCode == OpCodes.Leave && i.Previous.OpCode == OpCodes.Stloc &&
                i.Previous.Operand == exit.Operand)
            {
                leaves++;
                continue;
            }
            bool Outside(Instruction? target) => target == null || code.IndexOf(target) < enter ||
                code.IndexOf(target) >= handler;
            if (i.OpCode.OperandType switch
                {
                    OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget => Outside(i.Operand as Instruction),
                    OperandType.InlineSwitch => ((Instruction[])i.Operand).Any(Outside),
                    _ => false
                })
                throw new InvalidDataException("GoHome.Run: unexpected branch across profiler boundary.");
        }
        if (leaves == 0)
            throw new InvalidDataException("GoHome.Run: no normal exit.");
    }

    private FieldDefinition CreateGoHomeEpoch()
    {
        // No save data or new native ABI. First enabled entry initializes the stamp,
        // even on a build without the standard routing startup/shutdown hooks.
        var stamp = Patches.PatchHelpers.Transient(_stub.StubType, "GoHomeEpoch", _module.TypeSystem.Int64,
            FieldAttributes.Assembly | FieldAttributes.Static);
        var routing = _module.GetType("Sims3.Gameplay.Actors.SimRoutingComponent");
        if (routing != null)
        {
            foreach (var m in routing.Methods.Where(m => m.HasBody && m.IsStatic &&
                m.Parameters.Count == 0 && m.Name is "SimStartup" or "SimShutdown"))
            {
                var il = m.Body.GetILProcessor();
                var first = m.Body.Instructions[0];
                il.InsertBefore(first, il.Create(OpCodes.Ldc_I8, 0L));
                il.InsertBefore(first, il.Create(OpCodes.Stsfld, stamp));
            }
        }
        return stamp;
    }

    private bool InstrumentRouteEvent(MethodDefinition method, ProbeDefinition probe)
    {
        bool isGoHome = method.FullName == "System.Boolean Sims3.Gameplay.Core.GoHome::Run()";
        // A suspended task can restore locals without running the entry code again.
        // Use the enable slot as a world stamp for GoHome. Zero still means disabled.
        var epoch = isGoHome ? CreateGoHomeEpoch() : null;
        var enabledVar = new VariableDefinition(isGoHome ? _module.TypeSystem.Int64 : _module.TypeSystem.Int32);
        var startTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var endTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var resultTypeVar = new VariableDefinition(_module.TypeSystem.UInt32);
        var actorIdVar = new VariableDefinition(_module.TypeSystem.UInt64);
        var lotIdVar = new VariableDefinition(_module.TypeSystem.UInt64);
        var flagsVar = new VariableDefinition(_module.TypeSystem.UInt32);
        method.Body.Variables.Add(enabledVar);
        method.Body.Variables.Add(startTicksVar);
        method.Body.Variables.Add(endTicksVar);
        method.Body.Variables.Add(resultTypeVar);
        method.Body.Variables.Add(actorIdVar);
        method.Body.Variables.Add(lotIdVar);
        method.Body.Variables.Add(flagsVar);

        ParameterDefinition? routeParam = method.Parameters.FirstOrDefault(p => p.ParameterType.FullName == "Sims3.SimIFace.Route");
        FieldDefinition? mOwnerSimField = method.HasThis ? FindFieldInHierarchy(method.DeclaringType, "mOwnerSim") : null;

        TypeDefinition? simType = _module.GetType("Sims3.Gameplay.Actors.Sim");
        TypeDefinition? lotType = _module.GetType("Sims3.Gameplay.Core.Lot");

        VariableDefinition? capturedReturnVar = null;

        // Pre-resolve helper metadata outside IL emission lambdas
        MethodDefinition? simGetObjectId = simType is not null ? FindMethodInHierarchy(simType, "get_ObjectId", 0) : null;
        MethodDefinition? simGetLotCurrent = simType is not null ? FindMethodInHierarchy(simType, "get_InternalLotCurrent", 0) : null;
        MethodDefinition? simGetAutonomy = simType is not null ? FindMethodInHierarchy(simType, "get_Autonomy", 0) : null;
        TypeDefinition? autonomyType = SafeResolve(simGetAutonomy?.ReturnType);
        MethodDefinition? getHighLod = autonomyType is not null ? FindMethodInHierarchy(autonomyType, "get_GetCachedHighLODValue", 0) : null;
        MethodDefinition? lotGetLotId = lotType is not null ? FindMethodInHierarchy(lotType, "get_LotId", 0) : null;
        FieldReference? objectGuidValueField = simGetObjectId is not null
            ? ResolveFieldOnType(simGetObjectId.ReturnType, "mValue", _module.TypeSystem.UInt64)
            : null;

        IMetadataScope? simIFaceScope = _module.AssemblyReferences.FirstOrDefault(r =>
            string.Equals(r.Name, "SimIFace", StringComparison.OrdinalIgnoreCase));
        TypeReference? fallbackPlanResultType = simIFaceScope is not null
            ? new TypeReference("Sims3.SimIFace", "RoutePlanResult", _module, simIFaceScope) { IsValueType = true }
            : null;
        TypeReference? fallbackPlanResultEnumType = simIFaceScope is not null
            ? new TypeReference("Sims3.SimIFace", "RoutePlanResultType", _module, simIFaceScope) { IsValueType = true }
            : null;
        TypeReference? fallbackProxyType = simIFaceScope is not null
            ? new TypeReference("Sims3.SimIFace", "IScriptProxy", _module, simIFaceScope)
            : null;
        TypeReference? fallbackObjectGuidType = simIFaceScope is not null
            ? new TypeReference("Sims3.SimIFace", "ObjectGuid", _module, simIFaceScope) { IsValueType = true }
            : null;

        MethodReference? routeGetPlanResult = routeParam is not null
            ? ResolveSimIFaceMethod("Sims3.SimIFace", "Route", "get_PlanResult", fallbackPlanResultType, hasThis: true)
            : null;
        FieldReference? planResultTypeField = routeGetPlanResult is not null
            ? ResolveFieldOnType(routeGetPlanResult.ReturnType, "mType", fallbackPlanResultEnumType)
            : null;
        MethodReference? routeGetFollower = routeParam is not null
            ? ResolveSimIFaceMethod("Sims3.SimIFace", "Route", "get_Follower", fallbackProxyType, hasThis: true)
            : null;
        MethodReference? proxyGetTarget = ResolveSimIFaceMethod("Sims3.SimIFace", "IScriptProxy", "get_Target", _module.TypeSystem.Object, hasThis: true);
        MethodReference? proxyGetObjectId = ResolveSimIFaceMethod("Sims3.SimIFace", "IScriptProxy", "get_ObjectId", fallbackObjectGuidType, hasThis: true);

        MethodDefinition? interactionGetActor = isGoHome ? FindMethodInHierarchy(method.DeclaringType, "get_InstanceActor", 0) : null;
        // The base Target getter dereferences InteractionObjectPair even after detach.
        var targetField = isGoHome ? method.Body.Instructions
            .Where(i => i.OpCode == OpCodes.Ldfld).Select(i => i.Operand).OfType<FieldReference>()
            .FirstOrDefault(f => f.Name == "Target" && f.DeclaringType is GenericInstanceType generic &&
                generic.GenericArguments.Count == 2 && generic.GenericArguments[1].FullName == lotType?.FullName) : null;

        VariableDefinition? simLocal = simType is not null ? new VariableDefinition(simType) : null;
        VariableDefinition? lotLocal = lotType is not null ? new VariableDefinition(lotType) : null;
        VariableDefinition? autonomyLocal = autonomyType is not null ? new VariableDefinition(autonomyType) : null;
        VariableDefinition? proxyLocal = routeGetFollower is not null ? new VariableDefinition(routeGetFollower.ReturnType) : null;
        VariableDefinition? objGuidLocal = simGetObjectId is not null ? new VariableDefinition(simGetObjectId.ReturnType) : null;
        VariableDefinition? planResultLocal = routeGetPlanResult is not null ? new VariableDefinition(routeGetPlanResult.ReturnType) : null;

        if (simLocal is not null) method.Body.Variables.Add(simLocal);
        if (lotLocal is not null) method.Body.Variables.Add(lotLocal);
        if (autonomyLocal is not null) method.Body.Variables.Add(autonomyLocal);
        if (proxyLocal is not null) method.Body.Variables.Add(proxyLocal);
        if (objGuidLocal is not null) method.Body.Variables.Add(objGuidLocal);
        if (planResultLocal is not null) method.Body.Variables.Add(planResultLocal);

        WrapInTryFinally(
            method,
            preTransform: (retVar) => capturedReturnVar = retVar,
            emitPrologue: (il, beforeInst) =>
            {
                Instruction skipQpc = il.Create(OpCodes.Nop);
                // InitLocals is set by WrapInTryFinally. The only nonzero start is a QPC read.
                void Add(Instruction i) => il.InsertBefore(beforeInst, i);
                Add(il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
                if (epoch == null)
                {
                    Add(il.Create(OpCodes.Stloc, enabledVar));
                    Add(il.Create(OpCodes.Ldloc, enabledVar));
                }
                Add(il.Create(OpCodes.Brfalse, skipQpc));
                Add(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                Add(il.Create(OpCodes.Stloc, startTicksVar));
                if (epoch != null)
                {
                    var stamp = il.Create(OpCodes.Ldsfld, epoch);
                    Add(il.Create(OpCodes.Ldsfld, epoch));
                    Add(il.Create(OpCodes.Brtrue, stamp));
                    Add(il.Create(OpCodes.Ldloc, startTicksVar));
                    Add(il.Create(OpCodes.Stsfld, epoch));
                    Add(stamp);
                    Add(il.Create(OpCodes.Stloc, enabledVar));
                }
                InsertBefore(il, beforeInst, skipQpc);
            },
            emitFinally: (il, endFinallyTarget) =>
            {
                il.Append(il.Create(OpCodes.Ldloc, enabledVar));
                il.Append(il.Create(OpCodes.Brfalse, endFinallyTarget));

                il.Append(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                il.Append(il.Create(OpCodes.Stloc, endTicksVar));

                // Reject invalid clocks before either packet or any gameplay getter.
                if (epoch != null)
                {
                    il.Emit(OpCodes.Ldloc, enabledVar);
                    il.Emit(OpCodes.Ldsfld, epoch);
                    il.Emit(OpCodes.Bne_Un, endFinallyTarget);
                    il.Emit(OpCodes.Ldloc, startTicksVar);
                    il.Emit(OpCodes.Ldloc, enabledVar);
                    il.Emit(OpCodes.Blt, endFinallyTarget);
                }
                il.Emit(OpCodes.Ldloc, startTicksVar);
                il.Emit(OpCodes.Ldc_I8, 0L);
                il.Emit(OpCodes.Ble, endFinallyTarget);
                il.Emit(OpCodes.Ldloc, endTicksVar);
                il.Emit(OpCodes.Ldloc, startTicksVar);
                il.Emit(OpCodes.Blt, endFinallyTarget);

                // Initialize defaults
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Stloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Stloc, lotIdVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Stloc, flagsVar));

                if (simLocal is not null)
                {
                    il.Append(il.Create(OpCodes.Ldnull));
                    il.Append(il.Create(OpCodes.Stloc, simLocal));
                }

                // Extract resultType from Route or GoHome bool return
                if (isGoHome && capturedReturnVar is not null)
                {
                    // Succeeded = 1, Failed = 2 (matching RoutePlanResultType)
                    Instruction retTrue = il.Create(OpCodes.Ldc_I4_1);
                    Instruction afterRet = il.Create(OpCodes.Nop);
                    il.Append(il.Create(OpCodes.Ldloc, capturedReturnVar));
                    il.Append(il.Create(OpCodes.Brtrue, retTrue));
                    il.Append(il.Create(OpCodes.Ldc_I4_2));
                    il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                    il.Append(il.Create(OpCodes.Br, afterRet));
                    il.Append(retTrue);
                    il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                    il.Append(afterRet);
                }
                else if (routeParam is not null && routeGetPlanResult is not null && planResultLocal is not null && planResultTypeField is not null)
                {
                    Instruction afterPlanResult = il.Create(OpCodes.Nop);
                    il.Append(il.Create(OpCodes.Ldarg, routeParam));
                    il.Append(il.Create(OpCodes.Brfalse, afterPlanResult));
                    il.Append(il.Create(OpCodes.Ldarg, routeParam));
                    il.Append(il.Create(OpCodes.Callvirt, routeGetPlanResult));
                    il.Append(il.Create(OpCodes.Stloc, planResultLocal));
                    il.Append(il.Create(OpCodes.Ldloca, planResultLocal));
                    il.Append(il.Create(OpCodes.Ldfld, planResultTypeField));
                    il.Append(il.Create(OpCodes.Conv_U4));
                    il.Append(il.Create(OpCodes.Stloc, resultTypeVar));
                    il.Append(afterPlanResult);
                }

                // Obtain Sim (for ActorId, LotId, OffCamera flag)
                if (isGoHome && simLocal is not null && interactionGetActor is not null)
                {
                    il.Append(il.Create(OpCodes.Ldarg_0));
                    il.Append(il.Create(OpCodes.Call, _module.ImportReference(interactionGetActor)));
                    il.Append(il.Create(OpCodes.Stloc, simLocal));

                    if (lotLocal is not null && lotType is not null && targetField is not null && lotGetLotId is not null)
                    {
                        Instruction afterTargetLot = il.Create(OpCodes.Nop);
                        il.Append(il.Create(OpCodes.Ldarg_0));
                        il.Append(il.Create(OpCodes.Ldfld, targetField));
                        il.Append(il.Create(OpCodes.Isinst, lotType));
                        il.Append(il.Create(OpCodes.Stloc, lotLocal));
                        il.Append(il.Create(OpCodes.Ldloc, lotLocal));
                        il.Append(il.Create(OpCodes.Brfalse, afterTargetLot));
                        il.Append(il.Create(OpCodes.Ldloc, lotLocal));
                        il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(lotGetLotId)));
                        il.Append(il.Create(OpCodes.Stloc, lotIdVar));
                        il.Append(afterTargetLot);
                    }
                }
                else if (mOwnerSimField is not null && simLocal is not null)
                {
                    il.Append(il.Create(OpCodes.Ldarg_0));
                    il.Append(il.Create(OpCodes.Ldfld, mOwnerSimField));
                    il.Append(il.Create(OpCodes.Stloc, simLocal));
                }
                else if (routeParam is not null && routeGetFollower is not null && proxyLocal is not null)
                {
                    Instruction afterFollower = il.Create(OpCodes.Nop);
                    il.Append(il.Create(OpCodes.Ldarg, routeParam));
                    il.Append(il.Create(OpCodes.Brfalse, afterFollower));
                    il.Append(il.Create(OpCodes.Ldarg, routeParam));
                    il.Append(il.Create(OpCodes.Callvirt, routeGetFollower));
                    il.Append(il.Create(OpCodes.Stloc, proxyLocal));
                    il.Append(il.Create(OpCodes.Ldloc, proxyLocal));
                    il.Append(il.Create(OpCodes.Brfalse, afterFollower));

                    if (proxyGetObjectId is not null && objGuidLocal is not null && objectGuidValueField is not null)
                    {
                        il.Append(il.Create(OpCodes.Ldloc, proxyLocal));
                        il.Append(il.Create(OpCodes.Callvirt, proxyGetObjectId));
                        il.Append(il.Create(OpCodes.Stloc, objGuidLocal));
                        il.Append(il.Create(OpCodes.Ldloca, objGuidLocal));
                        il.Append(il.Create(OpCodes.Ldfld, objectGuidValueField));
                        il.Append(il.Create(OpCodes.Stloc, actorIdVar));
                    }

                    if (simLocal is not null && simType is not null && proxyGetTarget is not null)
                    {
                        il.Append(il.Create(OpCodes.Ldloc, proxyLocal));
                        il.Append(il.Create(OpCodes.Callvirt, proxyGetTarget));
                        il.Append(il.Create(OpCodes.Isinst, simType));
                        il.Append(il.Create(OpCodes.Stloc, simLocal));
                    }
                    il.Append(afterFollower);
                }

                // Populate ActorId, LotId (if still 0), and OffCamera flag from simLocal
                if (simLocal is not null)
                {
                    EmitExtractSimTelemetry(
                        il,
                        simLocal,
                        lotLocal,
                        autonomyLocal,
                        objGuidLocal,
                        actorIdVar,
                        lotIdVar,
                        flagsVar,
                        simGetObjectId,
                        objectGuidValueField,
                        simGetLotCurrent,
                        lotGetLotId,
                        simGetAutonomy,
                        getHighLod);
                }

                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.RouteEventKind)));
                il.Append(il.Create(OpCodes.Ldloc, resultTypeVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Sub));
                il.Append(il.Create(OpCodes.Ldloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldloc, lotIdVar));
                il.Append(il.Create(OpCodes.Ldloc, flagsVar));
                il.Append(il.Create(OpCodes.Call, _stub.EmitRouteEvent));

                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldloc, flagsVar));
                il.Append(il.Create(OpCodes.Call, _stub.EmitProfileSample));
            });

        return true;
    }

    private bool InstrumentSpinWait(MethodDefinition method, ProbeDefinition probe)
    {
        var enabledVar = new VariableDefinition(_module.TypeSystem.Int32);
        var startTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var endTicksVar = new VariableDefinition(_module.TypeSystem.Int64);
        var spinCountVar = new VariableDefinition(_module.TypeSystem.UInt32);
        var sleepArgVar = new VariableDefinition(_module.TypeSystem.UInt32);
        var actorIdVar = new VariableDefinition(_module.TypeSystem.UInt64);
        var lotIdVar = new VariableDefinition(_module.TypeSystem.UInt64);
        var flagsVar = new VariableDefinition(_module.TypeSystem.UInt32);

        method.Body.Variables.Add(enabledVar);
        method.Body.Variables.Add(startTicksVar);
        method.Body.Variables.Add(endTicksVar);
        method.Body.Variables.Add(spinCountVar);
        method.Body.Variables.Add(sleepArgVar);
        method.Body.Variables.Add(actorIdVar);
        method.Body.Variables.Add(lotIdVar);
        method.Body.Variables.Add(flagsVar);

        ParameterDefinition? simParam = method.Parameters.FirstOrDefault(p => p.ParameterType.FullName == "Sims3.Gameplay.Actors.Sim");
        TypeDefinition? simType = SafeResolve(simParam?.ParameterType) ?? _module.GetType("Sims3.Gameplay.Actors.Sim");
        TypeDefinition? lotType = _module.GetType("Sims3.Gameplay.Core.Lot");

        MethodDefinition? simGetObjectId = simType is not null ? FindMethodInHierarchy(simType, "get_ObjectId", 0) : null;
        MethodDefinition? simGetLotCurrent = simType is not null ? FindMethodInHierarchy(simType, "get_InternalLotCurrent", 0) : null;
        MethodDefinition? simGetAutonomy = simType is not null ? FindMethodInHierarchy(simType, "get_Autonomy", 0) : null;
        TypeDefinition? autonomyType = SafeResolve(simGetAutonomy?.ReturnType);
        MethodDefinition? getHighLod = autonomyType is not null ? FindMethodInHierarchy(autonomyType, "get_GetCachedHighLODValue", 0) : null;
        MethodDefinition? lotGetLotId = lotType is not null ? FindMethodInHierarchy(lotType, "get_LotId", 0) : null;
        FieldReference? objectGuidValueField = simGetObjectId is not null
            ? ResolveFieldOnType(simGetObjectId.ReturnType, "mValue", _module.TypeSystem.UInt64)
            : null;

        VariableDefinition? simLocal = simType is not null ? new VariableDefinition(simType) : null;
        VariableDefinition? lotLocal = lotType is not null ? new VariableDefinition(lotType) : null;
        VariableDefinition? autonomyLocal = autonomyType is not null ? new VariableDefinition(autonomyType) : null;
        VariableDefinition? objGuidLocal = simGetObjectId is not null ? new VariableDefinition(simGetObjectId.ReturnType) : null;
        if (simLocal is not null) method.Body.Variables.Add(simLocal);
        if (lotLocal is not null) method.Body.Variables.Add(lotLocal);
        if (autonomyLocal is not null) method.Body.Variables.Add(autonomyLocal);
        if (objGuidLocal is not null) method.Body.Variables.Add(objGuidLocal);

        WrapInTryFinally(
            method,
            preTransform: null,
            emitPrologue: (il, beforeInst) =>
            {
                // Initialize spinCountVar = 0
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, spinCountVar));

                Instruction skipQpc = il.Create(OpCodes.Nop);
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldc_I4_0));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Conv_I8));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.IsProfilerEnabled));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Ldloc, enabledVar));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Brfalse, skipQpc));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Call, _stub.QpcNowTicks));
                InsertBefore(il, beforeInst, il.Create(OpCodes.Stloc, startTicksVar));
                InsertBefore(il, beforeInst, skipQpc);
            },
            emitFinally: (il, endFinallyTarget) =>
            {
                il.Append(il.Create(OpCodes.Ldloc, enabledVar));
                il.Append(il.Create(OpCodes.Brfalse, endFinallyTarget));

                il.Append(il.Create(OpCodes.Call, _stub.QpcNowTicks));
                il.Append(il.Create(OpCodes.Stloc, endTicksVar));

                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Stloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Stloc, lotIdVar));
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                il.Append(il.Create(OpCodes.Stloc, flagsVar));

                if (simParam is not null && simLocal is not null)
                {
                    il.Append(il.Create(OpCodes.Ldarg, simParam));
                    il.Append(il.Create(OpCodes.Stloc, simLocal));
                    EmitExtractSimTelemetry(
                        il,
                        simLocal,
                        lotLocal,
                        autonomyLocal,
                        objGuidLocal,
                        actorIdVar,
                        lotIdVar,
                        flagsVar,
                        simGetObjectId,
                        objectGuidValueField,
                        simGetLotCurrent,
                        lotGetLotId,
                        simGetAutonomy,
                        getHighLod);
                }

                // EmitRouteEvent(7, spinCount, endTicks - startTicks, actorId, lotId, flags)
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.RouteEventKind)));
                il.Append(il.Create(OpCodes.Ldloc, spinCountVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Sub));
                il.Append(il.Create(OpCodes.Ldloc, actorIdVar));
                il.Append(il.Create(OpCodes.Ldloc, lotIdVar));
                il.Append(il.Create(OpCodes.Ldloc, flagsVar));
                il.Append(il.Create(OpCodes.Call, _stub.EmitRouteEvent));

                // EmitProfileSample(24, startTicks, endTicks, (ulong)spinCount, flags)
                il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)probe.ProbeId)));
                il.Append(il.Create(OpCodes.Ldloc, startTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, endTicksVar));
                il.Append(il.Create(OpCodes.Ldloc, spinCountVar));
                il.Append(il.Create(OpCodes.Conv_U8));
                il.Append(il.Create(OpCodes.Ldloc, flagsVar));
                il.Append(il.Create(OpCodes.Call, _stub.EmitProfileSample));
            },
            beforeTryFinallyWrap: (il) =>
            {
                // Count every Simulator.Sleep(0u) inside OnPortalStart
                List<Instruction> sleepCalls = FindSimulatorSleepCalls(method.Body);
                foreach (Instruction callInst in sleepCalls)
                {
                    MethodReference sleepTarget = (MethodReference)callInst.Operand;
                    callInst.OpCode = OpCodes.Stloc;
                    callInst.Operand = sleepArgVar;

                    Instruction doSleep = il.Create(OpCodes.Ldloc, sleepArgVar);
                    var seq = new List<Instruction>
                    {
                        il.Create(OpCodes.Ldloc, sleepArgVar),
                        il.Create(OpCodes.Brtrue, doSleep),
                        il.Create(OpCodes.Ldloc, spinCountVar),
                        il.Create(OpCodes.Ldc_I4_1),
                        il.Create(OpCodes.Add),
                        il.Create(OpCodes.Stloc, spinCountVar),
                        doSleep,
                        il.Create(OpCodes.Call, sleepTarget)
                    };
                    InsertAfterSequence(il, callInst, seq);
                }
            });

        return true;
    }

    private void EmitExtractSimTelemetry(
        ILProcessor il,
        VariableDefinition simLocal,
        VariableDefinition? lotLocal,
        VariableDefinition? autonomyLocal,
        VariableDefinition? objGuidLocal,
        VariableDefinition actorIdVar,
        VariableDefinition lotIdVar,
        VariableDefinition flagsVar,
        MethodDefinition? simGetObjectId,
        FieldReference? objectGuidValueField,
        MethodDefinition? simGetLotCurrent,
        MethodDefinition? lotGetLotId,
        MethodDefinition? simGetAutonomy,
        MethodDefinition? getHighLod)
    {
        Instruction afterSim = il.Create(OpCodes.Nop);
        il.Append(il.Create(OpCodes.Ldloc, simLocal));
        il.Append(il.Create(OpCodes.Brfalse, afterSim));

        if (simGetObjectId is not null && objGuidLocal is not null && objectGuidValueField is not null)
        {
            il.Append(il.Create(OpCodes.Ldloc, simLocal));
            il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(simGetObjectId)));
            il.Append(il.Create(OpCodes.Stloc, objGuidLocal));
            il.Append(il.Create(OpCodes.Ldloca, objGuidLocal));
            il.Append(il.Create(OpCodes.Ldfld, objectGuidValueField));
            il.Append(il.Create(OpCodes.Stloc, actorIdVar));
        }

        if (simGetLotCurrent is not null && lotLocal is not null && lotGetLotId is not null)
        {
            Instruction skipLot = il.Create(OpCodes.Nop);
            il.Append(il.Create(OpCodes.Ldloc, lotIdVar));
            il.Append(il.Create(OpCodes.Ldc_I4_0));
            il.Append(il.Create(OpCodes.Conv_U8));
            il.Append(il.Create(OpCodes.Bne_Un, skipLot));

            il.Append(il.Create(OpCodes.Ldloc, simLocal));
            il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(simGetLotCurrent)));
            il.Append(il.Create(OpCodes.Stloc, lotLocal));
            il.Append(il.Create(OpCodes.Ldloc, lotLocal));
            il.Append(il.Create(OpCodes.Brfalse, skipLot));
            il.Append(il.Create(OpCodes.Ldloc, lotLocal));
            il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(lotGetLotId)));
            il.Append(il.Create(OpCodes.Stloc, lotIdVar));
            il.Append(skipLot);
        }

        if (simGetAutonomy is not null && autonomyLocal is not null && getHighLod is not null)
        {
            Instruction skipOffCam = il.Create(OpCodes.Nop);
            il.Append(il.Create(OpCodes.Ldloc, simLocal));
            il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(simGetAutonomy)));
            il.Append(il.Create(OpCodes.Stloc, autonomyLocal));
            il.Append(il.Create(OpCodes.Ldloc, autonomyLocal));
            il.Append(il.Create(OpCodes.Brfalse, skipOffCam));
            il.Append(il.Create(OpCodes.Ldloc, autonomyLocal));
            il.Append(il.Create(OpCodes.Callvirt, _module.ImportReference(getHighLod)));
            il.Append(il.Create(OpCodes.Brtrue, skipOffCam));
            il.Append(il.Create(OpCodes.Ldc_I4, unchecked((int)OffCameraFlag)));
            il.Append(il.Create(OpCodes.Stloc, flagsVar));
            il.Append(skipOffCam);
        }

        il.Append(afterSim);
    }

    private void WrapInTryFinally(
        MethodDefinition method,
        Action<VariableDefinition?>? preTransform,
        Action<ILProcessor, Instruction> emitPrologue,
        Action<ILProcessor, Instruction> emitFinally,
        Action<ILProcessor>? beforeTryFinallyWrap = null)
    {
        MethodBody body = method.Body;
        body.SimplifyMacros();
        body.InitLocals = true;

        var il = body.GetILProcessor();
        beforeTryFinallyWrap?.Invoke(il);

        if (body.Instructions.Count == 0)
        {
            return;
        }

        bool hasReturn = method.ReturnType.FullName != "System.Void";
        VariableDefinition? returnVar = null;
        if (hasReturn)
        {
            returnVar = new VariableDefinition(method.ReturnType);
            body.Variables.Add(returnVar);
        }

        preTransform?.Invoke(returnVar);

        Instruction epilogueFirst = hasReturn
            ? il.Create(OpCodes.Ldloc, returnVar!)
            : il.Create(OpCodes.Ret);

        Instruction originalFirst = body.Instructions[0];
        List<Instruction> snapshot = body.Instructions.ToList();

        // Rewrite all existing ret instructions in the original body to leave -> epilogueFirst
        foreach (Instruction inst in snapshot)
        {
            if (inst.OpCode != OpCodes.Ret)
            {
                continue;
            }

            if (hasReturn)
            {
                inst.OpCode = OpCodes.Stloc;
                inst.Operand = returnVar;
                il.InsertAfter(inst, il.Create(OpCodes.Leave, epilogueFirst));
            }
            else
            {
                inst.OpCode = OpCodes.Leave;
                inst.Operand = epilogueFirst;
            }
        }

        // Insert prologue before originalFirst (so tryStart = originalFirst)
        emitPrologue(il, originalFirst);

        // Append finally block after the rewritten body
        Instruction finallyFirst = il.Create(OpCodes.Nop);
        Instruction endFinallyTarget = il.Create(OpCodes.Endfinally);

        il.Append(finallyFirst);
        emitFinally(il, endFinallyTarget);
        il.Append(endFinallyTarget);

        // Fix any open-ended existing handlers defensively
        foreach (ExceptionHandler existing in body.ExceptionHandlers)
        {
            existing.TryEnd ??= finallyFirst;
            existing.HandlerEnd ??= finallyFirst;
        }

        // Append epilogue
        il.Append(epilogueFirst);
        if (hasReturn)
        {
            il.Append(il.Create(OpCodes.Ret));
        }

        // Outer finally handler must come after any inner exception handlers
        body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
        {
            TryStart = originalFirst,
            TryEnd = finallyFirst,
            HandlerStart = finallyFirst,
            HandlerEnd = epilogueFirst
        });

        body.OptimizeMacros();
    }

    private static List<Instruction> FindSimulatorSleepCalls(MethodBody body)
    {
        var result = new List<Instruction>();
        foreach (Instruction inst in body.Instructions)
        {
            if ((inst.OpCode == OpCodes.Call || inst.OpCode == OpCodes.Callvirt) &&
                inst.Operand is MethodReference mr &&
                mr.DeclaringType.FullName == "Sims3.SimIFace.Simulator" &&
                mr.Name == "Sleep" &&
                mr.Parameters.Count == 1 &&
                mr.Parameters[0].ParameterType.FullName == "System.UInt32")
            {
                result.Add(inst);
            }
        }
        return result;
    }

    private static void InsertBefore(ILProcessor il, Instruction target, Instruction toInsert)
    {
        il.InsertBefore(target, toInsert);
    }

    private static void InsertAfterSequence(ILProcessor il, Instruction anchor, IReadOnlyList<Instruction> seq)
    {
        Instruction current = anchor;
        foreach (Instruction inst in seq)
        {
            il.InsertAfter(current, inst);
            current = inst;
        }
    }

    private static TypeDefinition? SafeResolve(TypeReference? typeRef)
    {
        if (typeRef is null)
        {
            return null;
        }
        try
        {
            return typeRef.Resolve();
        }
        catch
        {
            return null;
        }
    }

    private static MethodDefinition? FindMethodInHierarchy(TypeDefinition startType, string name, int paramCount)
    {
        TypeDefinition? cur = startType;
        int depth = 0;
        while (cur is not null && depth++ < 16)
        {
            MethodDefinition? match = cur.Methods.FirstOrDefault(m =>
                m.Name == name && m.Parameters.Count == paramCount);
            if (match is not null)
            {
                return match;
            }
            cur = SafeResolve(cur.BaseType);
        }
        return null;
    }

    private static FieldDefinition? FindFieldInHierarchy(TypeDefinition startType, string fieldName)
    {
        TypeDefinition? cur = startType;
        int depth = 0;
        while (cur is not null && depth++ < 16)
        {
            FieldDefinition? match = cur.Fields.FirstOrDefault(f => f.Name == fieldName);
            if (match is not null)
            {
                return match;
            }
            cur = SafeResolve(cur.BaseType);
        }
        return null;
    }

    private FieldReference? ResolveFieldOnType(TypeReference ownerType, string fieldName, TypeReference? fallbackFieldType)
    {
        try
        {
            TypeDefinition? resolved = ownerType.Resolve();
            if (resolved is not null)
            {
                FieldDefinition? fieldDef = resolved.Fields.FirstOrDefault(f => f.Name == fieldName);
                if (fieldDef is not null)
                {
                    return _module.ImportReference(fieldDef);
                }
            }
        }
        catch
        {
            // Fall through to metadata scope fallback if external ref assembly isn't on disk
        }

        if (fallbackFieldType is not null)
        {
            return new FieldReference(fieldName, fallbackFieldType, ownerType);
        }

        return null;
    }

    private MethodReference? ResolveSimIFaceMethod(
        string @namespace,
        string typeName,
        string methodName,
        TypeReference? fallbackReturnType,
        bool hasThis,
        params TypeReference[] paramTypes)
    {
        AssemblyDefinition? simIFace = _resolver.TryResolve("SimIFace");
        if (simIFace is not null)
        {
            TypeDefinition? td = simIFace.MainModule.GetType(@namespace, typeName);
            if (td is not null)
            {
                MethodDefinition? md = td.Methods.FirstOrDefault(m =>
                    m.Name == methodName &&
                    m.Parameters.Count == paramTypes.Length &&
                    m.Parameters.Select(p => p.ParameterType.FullName)
                        .SequenceEqual(paramTypes.Select(p => p.FullName)));
                if (md is not null)
                {
                    return _module.ImportReference(md);
                }
            }
        }

        AssemblyNameReference? scope = _module.AssemblyReferences.FirstOrDefault(r =>
            string.Equals(r.Name, "SimIFace", StringComparison.OrdinalIgnoreCase));
        if (scope is null || fallbackReturnType is null)
        {
            return null;
        }

        var declaringType = new TypeReference(@namespace, typeName, _module, scope);
        var methodRef = new MethodReference(methodName, fallbackReturnType, declaringType)
        {
            HasThis = hasThis
        };
        foreach (TypeReference pt in paramTypes)
        {
            methodRef.Parameters.Add(new ParameterDefinition(pt));
        }
        return methodRef;
    }
}
