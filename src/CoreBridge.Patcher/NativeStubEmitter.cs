using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace CoreBridge.Patcher;

public sealed class NativeStubMethods
{
    public required TypeDefinition StubType { get; init; }
    public required MethodDefinition QpcNowTicks { get; init; }
    public required MethodDefinition QpcFrequency { get; init; }
    public required MethodDefinition IsProfilerEnabled { get; init; }
    public required MethodDefinition EmitProfileSample { get; init; }
    public required MethodDefinition EmitRouteEvent { get; init; }
    public required MethodDefinition EmitFrameTick { get; init; }
    public required MethodDefinition GetProcessMemoryStats32 { get; init; }
    public required MethodDefinition HashTypeName { get; init; }
}

public static class NativeStubEmitter
{
    public const string StubNamespace = "CoreBridge.Injected";
    public const string StubTypeName = "NativeStub";
    public const string StubFullName = "CoreBridge.Injected.NativeStub";

    public static NativeStubMethods EnsureNativeStub(ModuleDefinition module, Clr2AssemblyResolver resolver)
    {
        TypeDefinition? stubType = module.GetType(StubFullName);
        if (stubType is null)
        {
            stubType = new TypeDefinition(
                StubNamespace,
                StubTypeName,
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed |
                TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                module.TypeSystem.Object);
            module.Types.Add(stubType);
        }

        MethodDefinition qpcNowTicks = EnsureInternalCall(
            stubType,
            "QpcNowTicks",
            module.TypeSystem.Int64);

        MethodDefinition qpcFrequency = EnsureInternalCall(
            stubType,
            "QpcFrequency",
            module.TypeSystem.Int64);

        MethodDefinition isProfilerEnabled = EnsureInternalCall(
            stubType,
            "IsProfilerEnabled",
            module.TypeSystem.Int32);

        MethodDefinition emitProfileSample = EnsureInternalCall(
            stubType,
            "EmitProfileSample",
            module.TypeSystem.Void,
            ("probeId", module.TypeSystem.UInt32, ParameterAttributes.None),
            ("startTicks", module.TypeSystem.Int64, ParameterAttributes.None),
            ("endTicks", module.TypeSystem.Int64, ParameterAttributes.None),
            ("tag", module.TypeSystem.UInt64, ParameterAttributes.None),
            ("flags", module.TypeSystem.UInt32, ParameterAttributes.None));

        MethodDefinition emitRouteEvent = EnsureInternalCall(
            stubType,
            "EmitRouteEvent",
            module.TypeSystem.Void,
            ("eventKind", module.TypeSystem.UInt32, ParameterAttributes.None),
            ("resultType", module.TypeSystem.UInt32, ParameterAttributes.None),
            ("durationTicks", module.TypeSystem.Int64, ParameterAttributes.None),
            ("actorId", module.TypeSystem.UInt64, ParameterAttributes.None),
            ("lotId", module.TypeSystem.UInt64, ParameterAttributes.None),
            ("flags", module.TypeSystem.UInt32, ParameterAttributes.None));

        MethodDefinition emitFrameTick = EnsureInternalCall(
            stubType,
            "EmitFrameTick",
            module.TypeSystem.Void,
            ("simTickCount", module.TypeSystem.Int64, ParameterAttributes.None),
            ("qpcTicks", module.TypeSystem.Int64, ParameterAttributes.None));

        MethodDefinition getProcessMemoryStats32 = EnsureInternalCall(
            stubType,
            "GetProcessMemoryStats32",
            module.TypeSystem.Void,
            ("totalVaKb", new ByReferenceType(module.TypeSystem.UInt32), ParameterAttributes.Out),
            ("committedVaKb", new ByReferenceType(module.TypeSystem.UInt32), ParameterAttributes.Out),
            ("largestFreeKb", new ByReferenceType(module.TypeSystem.UInt32), ParameterAttributes.Out),
            ("totalFreeKb", new ByReferenceType(module.TypeSystem.UInt32), ParameterAttributes.Out),
            ("monoUsedBytes", new ByReferenceType(module.TypeSystem.Int64), ParameterAttributes.Out));

        MethodDefinition hashTypeName = EnsureHashTypeNameHelper(module, stubType, resolver);

        return new NativeStubMethods
        {
            StubType = stubType,
            QpcNowTicks = qpcNowTicks,
            QpcFrequency = qpcFrequency,
            IsProfilerEnabled = isProfilerEnabled,
            EmitProfileSample = emitProfileSample,
            EmitRouteEvent = emitRouteEvent,
            EmitFrameTick = emitFrameTick,
            GetProcessMemoryStats32 = getProcessMemoryStats32,
            HashTypeName = hashTypeName
        };
    }

    private static MethodDefinition EnsureInternalCall(
        TypeDefinition stubType,
        string name,
        TypeReference returnType,
        params (string Name, TypeReference Type, ParameterAttributes Attributes)[] parameters)
    {
        MethodDefinition? existing = stubType.Methods.FirstOrDefault(m =>
            m.Name == name && m.Parameters.Count == parameters.Length);
        if (existing is not null)
        {
            return existing;
        }

        var method = new MethodDefinition(
            name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            returnType)
        {
            ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.InternalCall
        };

        foreach (var (paramName, paramType, paramAttrs) in parameters)
        {
            method.Parameters.Add(new ParameterDefinition(paramName, paramAttrs, paramType));
        }

        stubType.Methods.Add(method);
        return method;
    }

    private static MethodDefinition EnsureHashTypeNameHelper(
        ModuleDefinition module,
        TypeDefinition stubType,
        Clr2AssemblyResolver resolver)
    {
        MethodDefinition? existing = stubType.Methods.FirstOrDefault(m =>
            m.Name == "HashTypeName" && m.Parameters.Count == 1);
        if (existing is not null)
        {
            return existing;
        }

        TypeReference systemTypeRef = ResolveCoreLibType(module, resolver, "System", "Type");
        MethodReference getFullNameRef = ResolveCoreLibMethod(
            module, resolver, "System", "Type", "get_FullName", module.TypeSystem.String, hasThis: true);
        MethodReference getLengthRef = ResolveCoreLibMethod(
            module, resolver, "System", "String", "get_Length", module.TypeSystem.Int32, hasThis: true);
        MethodReference getCharsRef = ResolveCoreLibMethod(
            module, resolver, "System", "String", "get_Chars", module.TypeSystem.Char, hasThis: true, module.TypeSystem.Int32);

        var method = new MethodDefinition(
            "HashTypeName",
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            module.TypeSystem.UInt64)
        {
            ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed
        };
        method.Parameters.Add(new ParameterDefinition("type", ParameterAttributes.None, systemTypeRef));

        var body = method.Body;
        body.InitLocals = true;

        var fullNameVar = new VariableDefinition(module.TypeSystem.String);
        var hashVar = new VariableDefinition(module.TypeSystem.UInt64);
        var indexVar = new VariableDefinition(module.TypeSystem.Int32);
        var lenVar = new VariableDefinition(module.TypeSystem.Int32);
        body.Variables.Add(fullNameVar);
        body.Variables.Add(hashVar);
        body.Variables.Add(indexVar);
        body.Variables.Add(lenVar);

        var il = body.GetILProcessor();

        Instruction hasType = il.Create(OpCodes.Ldarg_0);
        Instruction hasName = il.Create(OpCodes.Ldc_I8, unchecked((long)14695981039346656037UL));
        Instruction loopBody = il.Create(OpCodes.Ldloc, hashVar);
        Instruction loopCond = il.Create(OpCodes.Ldloc, indexVar);

        // if (type == null) return 0UL;
        il.Append(il.Create(OpCodes.Ldarg_0));
        il.Append(il.Create(OpCodes.Brtrue, hasType));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Conv_U8));
        il.Append(il.Create(OpCodes.Ret));

        // string fullName = type.FullName; if (fullName == null) return 0UL;
        il.Append(hasType);
        il.Append(il.Create(OpCodes.Callvirt, getFullNameRef));
        il.Append(il.Create(OpCodes.Stloc, fullNameVar));
        il.Append(il.Create(OpCodes.Ldloc, fullNameVar));
        il.Append(il.Create(OpCodes.Brtrue, hasName));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Conv_U8));
        il.Append(il.Create(OpCodes.Ret));

        // ulong hash = 14695981039346656037UL;
        il.Append(hasName);
        il.Append(il.Create(OpCodes.Stloc, hashVar));
        il.Append(il.Create(OpCodes.Ldloc, fullNameVar));
        il.Append(il.Create(OpCodes.Callvirt, getLengthRef));
        il.Append(il.Create(OpCodes.Stloc, lenVar));
        il.Append(il.Create(OpCodes.Ldc_I4_0));
        il.Append(il.Create(OpCodes.Stloc, indexVar));
        il.Append(il.Create(OpCodes.Br, loopCond));

        // loop body: hash = (hash ^ (ulong)fullName[i]) * 1099511628211UL; i++;
        il.Append(loopBody);
        il.Append(il.Create(OpCodes.Ldloc, fullNameVar));
        il.Append(il.Create(OpCodes.Ldloc, indexVar));
        il.Append(il.Create(OpCodes.Callvirt, getCharsRef));
        il.Append(il.Create(OpCodes.Conv_U8));
        il.Append(il.Create(OpCodes.Xor));
        il.Append(il.Create(OpCodes.Ldc_I8, 1099511628211L));
        il.Append(il.Create(OpCodes.Mul));
        il.Append(il.Create(OpCodes.Stloc, hashVar));

        il.Append(il.Create(OpCodes.Ldloc, indexVar));
        il.Append(il.Create(OpCodes.Ldc_I4_1));
        il.Append(il.Create(OpCodes.Add));
        il.Append(il.Create(OpCodes.Stloc, indexVar));

        // loop cond: i < len
        il.Append(loopCond);
        il.Append(il.Create(OpCodes.Ldloc, lenVar));
        il.Append(il.Create(OpCodes.Blt, loopBody));

        il.Append(il.Create(OpCodes.Ldloc, hashVar));
        il.Append(il.Create(OpCodes.Ret));

        body.OptimizeMacros();
        stubType.Methods.Add(method);
        return method;
    }

    public static TypeReference ResolveCoreLibType(
        ModuleDefinition module,
        Clr2AssemblyResolver resolver,
        string @namespace,
        string name)
    {
        AssemblyDefinition? mscorlib = resolver.TryResolve("mscorlib");
        if (mscorlib is not null)
        {
            TypeDefinition? td = mscorlib.MainModule.GetType(@namespace, name);
            if (td is not null)
            {
                return module.ImportReference(td);
            }
        }

        return new TypeReference(@namespace, name, module, module.TypeSystem.CoreLibrary);
    }

    public static MethodReference ResolveCoreLibMethod(
        ModuleDefinition module,
        Clr2AssemblyResolver resolver,
        string @namespace,
        string typeName,
        string methodName,
        TypeReference returnType,
        bool hasThis,
        params TypeReference[] paramTypes)
    {
        AssemblyDefinition? mscorlib = resolver.TryResolve("mscorlib");
        if (mscorlib is not null)
        {
            TypeDefinition? td = mscorlib.MainModule.GetType(@namespace, typeName);
            if (td is not null)
            {
                MethodDefinition? md = td.Methods.FirstOrDefault(m =>
                    m.Name == methodName &&
                    m.Parameters.Count == paramTypes.Length &&
                    m.Parameters.Select(p => p.ParameterType.FullName)
                        .SequenceEqual(paramTypes.Select(p => p.FullName)));
                if (md is not null)
                {
                    return module.ImportReference(md);
                }
            }
        }

        TypeReference declaringType = new TypeReference(@namespace, typeName, module, module.TypeSystem.CoreLibrary);
        var methodRef = new MethodReference(methodName, returnType, declaringType)
        {
            HasThis = hasThis
        };
        foreach (TypeReference p in paramTypes)
        {
            methodRef.Parameters.Add(new ParameterDefinition(p));
        }
        return methodRef;
    }
}
