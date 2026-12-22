using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace PatcherVerifier;

internal sealed class IsolatedAssemblyResolver : BaseAssemblyResolver
{
    private readonly List<string> _searchDirs = new();

    public IsolatedAssemblyResolver(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                var full = Path.GetFullPath(dir);
                if (!_searchDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                {
                    _searchDirs.Add(full);
                    AddSearchDirectory(full);
                }
            }
        }
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        foreach (var dir in _searchDirs)
        {
            var dll = Path.Combine(dir, name.Name + ".dll");
            if (File.Exists(dll))
            {
                return AssemblyDefinition.ReadAssembly(dll, parameters);
            }
            var exe = Path.Combine(dir, name.Name + ".exe");
            if (File.Exists(exe))
            {
                return AssemblyDefinition.ReadAssembly(exe, parameters);
            }
        }
        throw new AssemblyResolutionException(name);
    }
}

internal static class Program
{
    private static readonly string[] ForbiddenCoreRefs =
    {
        "System.Private.CoreLib",
        "System.Runtime",
        "netstandard"
    };

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: PatcherVerifier <verify-patched|make-defensive-dll|benchmark-cache|verify-managed> [options]");
            return 1;
        }

        try
        {
            return args[0] switch
            {
                "audit-simler" => SimlerAudit.Run(ParseArgs(args.Skip(1).ToArray())),
                "verify-load" => FastLoadVerifier.Check(ParseArgs(args.Skip(1).ToArray())),
                "verify-cas" => CasVerifier.Check(ParseArgs(args.Skip(1).ToArray())),
                "verify-patched" => VerifyPatched(args.Skip(1).ToArray()),
                "make-defensive-dll" => MakeDefensiveDll(args.Skip(1).ToArray()),
                "verify-defensive" => VerifyDefensive(args.Skip(1).ToArray()),
                "benchmark-cache" => BenchmarkCache(args.Skip(1).ToArray()),
                "verify-managed" => VerifyManaged(args.Skip(1).ToArray()),
                _ => throw new ArgumentException($"Unknown command: {args[0]}")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[FAIL] {ex.GetType().Name}: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                string key = args[i][2..];
                string val = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : "true";
                dict[key] = val;
            }
        }
        return dict;
    }

    private static string RequireArg(Dictionary<string, string> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || string.IsNullOrWhiteSpace(val))
            throw new ArgumentException($"Missing required --{key}");
        return val;
    }

    private static void AssertClr20References(AssemblyDefinition asm, string label, bool allowOnlyCoreBridgeManagedRefs = false)
    {
        if (asm.MainModule.Runtime != TargetRuntime.Net_2_0)
        {
            throw new InvalidOperationException($"{label}: Expected TargetRuntime.Net_2_0 (v2.0.50727), got {asm.MainModule.Runtime}");
        }

        var runtimeVer = asm.MainModule.RuntimeVersion ?? "";
        if (!runtimeVer.StartsWith("v2.0", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{label}: Expected CLR runtime version v2.0*, got '{runtimeVer}'");
        }

        bool sawMscorlib = false;
        var allowedManaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mscorlib", "ScriptCore", "SimIFace"
        };

        foreach (var r in asm.MainModule.AssemblyReferences)
        {
            if (ForbiddenCoreRefs.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{label}: Forbidden .NET Core/8 reference detected: {r.FullName}");
            }

            if (r.Name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase))
            {
                sawMscorlib = true;
                if (r.Version != new Version(2, 0, 0, 0))
                {
                    throw new InvalidOperationException($"{label}: mscorlib version must be 2.0.0.0, got {r.Version}");
                }
            }
            else if (r.Version.Major >= 4)
            {
                throw new InvalidOperationException($"{label}: Non-CLR-2.0 assembly reference detected: {r.FullName}");
            }

            if (allowOnlyCoreBridgeManagedRefs && !allowedManaged.Contains(r.Name))
            {
                throw new InvalidOperationException($"{label}: Unexpected assembly reference '{r.FullName}' (expected only mscorlib, ScriptCore, SimIFace)");
            }
        }

        if (!sawMscorlib)
        {
            throw new InvalidOperationException($"{label}: Missing mscorlib 2.0.0.0 reference");
        }
    }

    private static void AssertNativeStubPresent(AssemblyDefinition asm, string label)
    {
        var stub = asm.MainModule.Types.FirstOrDefault(t => t.FullName == "CoreBridge.Injected.NativeStub");
        if (stub == null)
        {
            throw new InvalidOperationException($"{label}: Missing injected type CoreBridge.Injected.NativeStub");
        }

        var requiredMethods = new (string Name, int ParamCount)[]
        {
            ("QpcNowTicks", 0),
            ("IsProfilerEnabled", 0),
            ("EmitProfileSample", 5),
            ("EmitRouteEvent", 6),
            ("EmitFrameTick", 2),
        };

        foreach (var (mName, pCount) in requiredMethods)
        {
            var m = stub.Methods.FirstOrDefault(x => x.Name == mName && x.Parameters.Count == pCount);
            if (m == null)
            {
                throw new InvalidOperationException($"{label}: NativeStub missing method {mName}({pCount} params)");
            }
            if (!m.IsStatic || !m.IsInternalCall)
            {
                throw new InvalidOperationException($"{label}: NativeStub.{mName} must be static InternalCall (IsStatic={m.IsStatic}, IsInternalCall={m.IsInternalCall})");
            }
        }
    }

    private static TypeDefinition? FindType(ModuleDefinition module, string fullName)
    {
        if (!fullName.Contains('/'))
        {
            return module.Types.FirstOrDefault(t => t.FullName == fullName);
        }

        var parts = fullName.Split('/');
        var current = module.Types.FirstOrDefault(t => t.FullName == parts[0]);
        for (int i = 1; i < parts.Length && current != null; i++)
        {
            var nestedName = parts[i];
            current = current.NestedTypes.FirstOrDefault(n => n.Name == nestedName);
        }
        return current;
    }

    private static MethodDefinition? FindMethod(TypeDefinition type, string methodName, string[] paramTypes)
    {
        return type.Methods.FirstOrDefault(m =>
        {
            if (m.Name != methodName || m.Parameters.Count != paramTypes.Length)
                return false;
            for (int i = 0; i < paramTypes.Length; i++)
            {
                if (m.Parameters[i].ParameterType.FullName != paramTypes[i])
                    return false;
            }
            return true;
        });
    }

    private static bool TryGetLdcI4(Instruction instr, out int value)
    {
        switch (instr.OpCode.Code)
        {
            case Code.Ldc_I4_M1: value = -1; return true;
            case Code.Ldc_I4_0: value = 0; return true;
            case Code.Ldc_I4_1: value = 1; return true;
            case Code.Ldc_I4_2: value = 2; return true;
            case Code.Ldc_I4_3: value = 3; return true;
            case Code.Ldc_I4_4: value = 4; return true;
            case Code.Ldc_I4_5: value = 5; return true;
            case Code.Ldc_I4_6: value = 6; return true;
            case Code.Ldc_I4_7: value = 7; return true;
            case Code.Ldc_I4_8: value = 8; return true;
            case Code.Ldc_I4_S: value = (sbyte)instr.Operand; return true;
            case Code.Ldc_I4: value = (int)instr.Operand; return true;
            default: value = 0; return false;
        }
    }

    internal static void ValidateMethodBodyIL(MethodDefinition method, string context)
    {
        if (!method.HasBody || method.Body.Instructions.Count == 0)
            throw new InvalidOperationException($"{context}: Method has empty body");

        var instrSet = new HashSet<Instruction>(method.Body.Instructions);
        foreach (var instr in method.Body.Instructions)
        {
            if (instr.OpCode.OperandType is OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget &&
                (instr.Operand is not Instruction target || !instrSet.Contains(target)))
            {
                throw new InvalidOperationException($"{context}: Branch target instruction not in method body at IL_{instr.Offset:X4}");
            }
            if (instr.Operand is Instruction[] targets)
            {
                foreach (var t in targets)
                {
                    if (!instrSet.Contains(t))
                        throw new InvalidOperationException($"{context}: Switch target instruction not in method body");
                }
            }
        }

        foreach (var eh in method.Body.ExceptionHandlers)
        {
            if (eh.TryStart == null || !instrSet.Contains(eh.TryStart) ||
                eh.HandlerStart == null || !instrSet.Contains(eh.HandlerStart))
            {
                throw new InvalidOperationException($"{context}: Exception handler has invalid TryStart/HandlerStart");
            }
            if (eh.TryEnd != null && !instrSet.Contains(eh.TryEnd))
            {
                throw new InvalidOperationException($"{context}: Exception handler TryEnd not in instruction list");
            }
            if (eh.HandlerEnd != null && !instrSet.Contains(eh.HandlerEnd))
            {
                throw new InvalidOperationException($"{context}: Exception handler HandlerEnd not in instruction list");
            }
        }
    }

    private static int VerifyPatched(string[] rawArgs)
    {
        var args = ParseArgs(rawArgs);
        string scriptCorePath = RequireArg(args, "script-core");
        string gameplayPath = RequireArg(args, "gameplay");
        string manifestPath = RequireArg(args, "manifest");
        string refDir = args.TryGetValue("ref-dir", out var rd) ? rd : Path.GetDirectoryName(scriptCorePath)!;

        using var resolver = new IsolatedAssemblyResolver(
            Path.GetDirectoryName(scriptCorePath)!,
            Path.GetDirectoryName(gameplayPath)!,
            refDir);

        var readerParams = new ReaderParameters { AssemblyResolver = resolver };
        using var scriptCore = AssemblyDefinition.ReadAssembly(scriptCorePath, readerParams);
        using var gameplay = AssemblyDefinition.ReadAssembly(gameplayPath, readerParams);

        AssertClr20References(scriptCore, "ScriptCore.dll");
        AssertClr20References(gameplay, "Sims3GameplaySystems.dll");

        AssertNativeStubPresent(scriptCore, "ScriptCore.dll");
        AssertNativeStubPresent(gameplay, "Sims3GameplaySystems.dll");

        // Round-trip serialize in memory to guarantee PE/CLR metadata + IL integrity
        using (var ms1 = new MemoryStream())
        using (var ms2 = new MemoryStream())
        {
            scriptCore.Write(ms1);
            gameplay.Write(ms2);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = doc.RootElement;
        ScriptCoreChecks.VerifyPlanner(scriptCore.MainModule, root.GetProperty("routePlanStormBreaker").GetBoolean());
        if (args.TryGetValue("errortrap-source", out var source))
        {
            using var original = ModuleDefinition.ReadModule(source, readerParams);
            ScriptCoreChecks.VerifyErrorTrap(original, scriptCore.MainModule);
        }
        var probes = root.GetProperty("probes").EnumerateArray().ToList();
        if (probes.Count != 24)
        {
            throw new InvalidOperationException($"Expected 24 probes in manifest, found {probes.Count}");
        }

        var seenIds = new HashSet<int>();
        foreach (var probe in probes)
        {
            int probeId = probe.GetProperty("probeId").GetInt32();
            string asmName = probe.GetProperty("assembly").GetString()!;
            string typeName = probe.GetProperty("typeName").GetString()!;
            string methodName = probe.GetProperty("methodName").GetString()!;
            string probeKind = probe.GetProperty("probeKind").GetString()!;
            int routeEventKind = probe.TryGetProperty("routeEventKind", out var rek) ? rek.GetInt32() : 0;
            var paramTypes = probe.GetProperty("parameterTypes").EnumerateArray().Select(e => e.GetString()!).ToArray();

            seenIds.Add(probeId);

            var targetAsm = asmName.Equals("ScriptCore.dll", StringComparison.OrdinalIgnoreCase) ? scriptCore
                : asmName.Equals("Sims3GameplaySystems.dll", StringComparison.OrdinalIgnoreCase) ? gameplay
                : throw new InvalidOperationException($"Unexpected target assembly '{asmName}' for ProbeId {probeId}");

            var type = FindType(targetAsm.MainModule, typeName)
                ?? throw new InvalidOperationException($"ProbeId {probeId}: Type '{typeName}' not found in {asmName}");

            var method = FindMethod(type, methodName, paramTypes)
                ?? throw new InvalidOperationException($"ProbeId {probeId}: Method '{typeName}::{methodName}({string.Join(", ", paramTypes)})' not found in {asmName}");

            ValidateMethodBodyIL(method, $"ProbeId {probeId} ({typeName}.{methodName})");

            var calls = method.Body.Instructions
                .Where(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference mr &&
                            mr.DeclaringType.FullName == "CoreBridge.Injected.NativeStub")
                .Select(i => ((MethodReference)i.Operand).Name)
                .ToList();

            bool callsEmitSample = calls.Contains("EmitProfileSample");
            bool callsEmitRoute = calls.Contains("EmitRouteEvent");
            bool callsEmitFrameTick = calls.Contains("EmitFrameTick");

            if (!callsEmitSample && !callsEmitRoute)
            {
                throw new InvalidOperationException($"ProbeId {probeId} ({typeName}.{methodName}): No NativeStub EmitProfileSample/EmitRouteEvent call injected");
            }

            if (probeId == 1 && !callsEmitFrameTick)
            {
                throw new InvalidOperationException($"ProbeId 1 ({typeName}.{methodName}): Missing required NativeStub.EmitFrameTick call");
            }

            var ldcValues = new HashSet<int>();
            foreach (var instr in method.Body.Instructions)
            {
                if (TryGetLdcI4(instr, out int val))
                    ldcValues.Add(val);
            }

            if (callsEmitSample && !ldcValues.Contains(probeId))
            {
                throw new InvalidOperationException($"ProbeId {probeId} ({typeName}.{methodName}): Calls EmitProfileSample but literal probeId={probeId} not found in IL");
            }

            if (callsEmitRoute && routeEventKind > 0 && !ldcValues.Contains(routeEventKind))
            {
                throw new InvalidOperationException($"ProbeId {probeId} ({typeName}.{methodName}): Calls EmitRouteEvent but routeEventKind={routeEventKind} not found in IL");
            }

            if (probeId == 8 && probeKind == "LoopIteration")
            {
                // Ensure SimUpdate.Simulate was NOT wrapped in any try/finally around its infinite coroutine loop
                if (method.Body.ExceptionHandlers.Any(eh => eh.HandlerType == ExceptionHandlerType.Finally))
                {
                    throw new InvalidOperationException("ProbeId 8 (SimUpdate.Simulate): Must NOT contain any finally handler wrapping the infinite coroutine loop");
                }
            }
        }

        for (int id = 1; id <= 24; id++)
        {
            if (!seenIds.Contains(id))
                throw new InvalidOperationException($"Missing ProbeId {id} in manifest");
        }

        Console.WriteLine($"[PASS] Verified patched ScriptCore.dll + Sims3GameplaySystems.dll: CLR 2.0 clean, NativeStub valid, all 24 probes instrumented and IL-verified.");
        return 0;
    }

    private static int MakeDefensiveDll(string[] rawArgs)
    {
        var args = ParseArgs(rawArgs);
        string sourcePath = RequireArg(args, "source");
        string outModified = RequireArg(args, "out-modified");
        string outCustom = RequireArg(args, "out-custom");
        string refDir = args.TryGetValue("ref-dir", out var rd) ? rd : Path.GetDirectoryName(sourcePath)!;

        Directory.CreateDirectory(Path.GetDirectoryName(outModified)!);
        Directory.CreateDirectory(Path.GetDirectoryName(outCustom)!);

        using var resolver = new IsolatedAssemblyResolver(Path.GetDirectoryName(sourcePath)!, refDir);
        using (var asm = AssemblyDefinition.ReadAssembly(sourcePath, new ReaderParameters { AssemblyResolver = resolver }))
        {
            var route = asm.MainModule.GetType("ScriptCore.Route");
            if (args.TryGetValue("out-incompatible", out var incompatible))
            {
                // Keep all probe signatures intact while breaking the last native binding.
                var binding = route.Methods.Single(m => m.Name == "Route_ReplanFromPosition").PInvokeInfo;
                var original = binding.EntryPoint;
                binding.EntryPoint = "OtherPlanner";
                asm.Write(incompatible);
                binding.EntryPoint = original;
            }
            route.Methods.Single(m => m.Name == "Plan" && m.Parameters.Count == 0).Name = "Plan_Removed";
            asm.Write(outModified);
        }

        // Create minimal CLR 2.0 custom mod assembly referencing ONLY mscorlib 2.0.0.0
        var mscorlibPath = Path.Combine(refDir, "mscorlib.dll");
        using var mscorlib = AssemblyDefinition.ReadAssembly(mscorlibPath);
        var customAsm = AssemblyDefinition.CreateAssembly(
            new AssemblyNameDefinition("NRaasErrorTrap", new Version(1, 0, 0, 0)),
            "NRaasErrorTrap.dll",
            new ModuleParameters { Kind = ModuleKind.Dll, Runtime = TargetRuntime.Net_2_0, AssemblyResolver = resolver });

        // Remove any auto-imported corelib refs and import mscorlib 2.0.0.0 Object
        customAsm.MainModule.AssemblyReferences.Clear();
        var mscorlibRef = new AssemblyNameReference("mscorlib", new Version(2, 0, 0, 0))
        {
            PublicKeyToken = mscorlib.Name.PublicKeyToken
        };
        customAsm.MainModule.AssemblyReferences.Add(mscorlibRef);
        var objectRef = new TypeReference("System", "Object", customAsm.MainModule, mscorlibRef);
        var dummyType = new TypeDefinition("NRaas", "ErrorTrapDummy",
            TypeAttributes.Public | TypeAttributes.Class, objectRef);
        customAsm.MainModule.Types.Add(dummyType);
        customAsm.Write(outCustom);

        Console.WriteLine($"[PASS] Generated defensive mod test assemblies: {outModified}, {outCustom}");
        return 0;
    }

    private static int VerifyDefensive(string[] rawArgs)
    {
        var args = ParseArgs(rawArgs);
        string modifiedPath = RequireArg(args, "modified");
        string customPath = RequireArg(args, "custom");
        string refDir = RequireArg(args, "ref-dir");

        using var resolver = new IsolatedAssemblyResolver(Path.GetDirectoryName(modifiedPath)!, refDir);
        var rp = new ReaderParameters { AssemblyResolver = resolver };

        using var modAsm = AssemblyDefinition.ReadAssembly(modifiedPath, rp);
        AssertClr20References(modAsm, "ModifiedScriptCore.dll");
        AssertNativeStubPresent(modAsm, "ModifiedScriptCore.dll");
        if (modAsm.MainModule.GetType("ScriptCore.Route").Methods.Any(m => m.Name.StartsWith("CoreBridge_")))
            throw new InvalidOperationException("Partial planner injection after fallback.");

        // Ensure intact ScriptCore.Queries.GetObjects(Type) still got instrumented despite altered Route.Plan
        var queries = FindType(modAsm.MainModule, "ScriptCore.Queries")
            ?? throw new InvalidOperationException("ModifiedScriptCore.dll missing ScriptCore.Queries");
        var getObjs = queries.Methods.FirstOrDefault(m => m.Name == "GetObjects" && m.Parameters.Count == 1)
            ?? throw new InvalidOperationException("ModifiedScriptCore.dll missing Queries.GetObjects(Type)");
        ValidateMethodBodyIL(getObjs, "ModifiedScriptCore.Queries.GetObjects");
        bool hasSampleCall = getObjs.Body.Instructions.Any(i =>
            i.OpCode == OpCodes.Call && i.Operand is MethodReference mr &&
            mr.DeclaringType.FullName == "CoreBridge.Injected.NativeStub");
        if (!hasSampleCall)
        {
            throw new InvalidOperationException("ModifiedScriptCore.dll: Intact Queries.GetObjects(Type) was not instrumented after missing Route.Plan()");
        }

        using (var ms = new MemoryStream()) { modAsm.Write(ms); }

        using var customAsm = AssemblyDefinition.ReadAssembly(customPath, rp);
        AssertClr20References(customAsm, "NRaasErrorTrapLike.dll");
        using (var ms = new MemoryStream()) { customAsm.Write(ms); }

        Console.WriteLine("[PASS] Defensive mod compatibility verified: altered ScriptCore patched intact targets; custom mod DLL uncorrupted.");
        return 0;
    }

    private static int BenchmarkCache(string[] rawArgs)
    {
        var args = ParseArgs(rawArgs);
        string origPath = RequireArg(args, "orig");
        string manifestPath = RequireArg(args, "manifest");
        string cacheDir = RequireArg(args, "cache-dir");
        string outPath = RequireArg(args, "out");
        args.TryGetValue("patcher-dll", out var patcherDllPath);
        int iterations = args.TryGetValue("iterations", out var itStr) ? int.Parse(itStr) : 5;
        double maxMs = args.TryGetValue("max-ms", out var maxStr) ? double.Parse(maxStr, System.Globalization.CultureInfo.InvariantCulture) : 10.0;

        byte[] manifestBytes = File.ReadAllBytes(manifestPath);

        Func<byte[], byte[], string> computeKeyFn;
        Func<string, string, string> getCacheFileFn;
        Func<string, string, bool> tryCopyFn;
        string modeLabel;

        if (!string.IsNullOrWhiteSpace(patcherDllPath))
        {
            var patcherAsm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(patcherDllPath));
            var diskCacheType = patcherAsm.GetType("CoreBridge.Patcher.DiskCache", throwOnError: true)!;
            var computeMethod = diskCacheType.GetMethod("ComputeCacheKey", new[] { typeof(byte[]), typeof(byte[]) })
                ?? throw new MissingMethodException("CoreBridge.Patcher.DiskCache.ComputeCacheKey");
            var getPathMethod = diskCacheType.GetMethod("GetCacheFilePath", new[] { typeof(string), typeof(string) })
                ?? throw new MissingMethodException("CoreBridge.Patcher.DiskCache.GetCacheFilePath");
            var tryCopyMethod = diskCacheType.GetMethod("TryCopyFromCache", new[] { typeof(string), typeof(string) })
                ?? throw new MissingMethodException("CoreBridge.Patcher.DiskCache.TryCopyFromCache");

            computeKeyFn = (orig, man) => (string)computeMethod.Invoke(null, new object[] { orig, man })!;
            getCacheFileFn = (dir, key) => (string)getPathMethod.Invoke(null, new object[] { dir, key })!;
            tryCopyFn = (cf, dst) => (bool)tryCopyMethod.Invoke(null, new object[] { cf, dst })!;
            modeLabel = "CoreBridge.Patcher.DiskCache";
        }
        else
        {
            computeKeyFn = (orig, man) =>
                Convert.ToHexString(SHA256.HashData(orig)).ToLowerInvariant() + "_" +
                Convert.ToHexString(SHA256.HashData(man)).ToLowerInvariant();
            getCacheFileFn = (dir, key) => Path.Combine(dir, key + ".dll");
            tryCopyFn = (cf, dst) =>
            {
                if (!File.Exists(cf)) return false;
                File.Copy(cf, dst, overwrite: true);
                return true;
            };
            modeLabel = "SHA256+Copy";
        }

        // Preload original assembly bytes once (matching mono_image_open_from_data where the buffer is already in RAM)
        byte[] origBytes = File.ReadAllBytes(origPath);

        // Warmup run (warms OS file cache + JIT)
        double RunOnce()
        {
            var sw = Stopwatch.StartNew();
            string cacheKey = computeKeyFn(origBytes, manifestBytes);
            string cachedFile = getCacheFileFn(cacheDir, cacheKey);
            if (!tryCopyFn(cachedFile, outPath))
            {
                throw new FileNotFoundException($"Expected cached assembly not found: {cachedFile}");
            }
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }

        _ = RunOnce();
        var samples = new List<double>(iterations);
        for (int i = 0; i < iterations; i++)
        {
            samples.Add(RunOnce());
        }
        samples.Sort();
        double median = samples[samples.Count / 2];
        double min = samples[0];

        Console.WriteLine($"[BENCH] {modeLabel} cache hit ({Path.GetFileName(origPath)}): min={min:F3} ms, median={median:F3} ms, limit={maxMs:F1} ms");
        if (median > maxMs)
        {
            throw new InvalidOperationException($"Cache hit median {median:F3} ms exceeded {maxMs:F1} ms limit");
        }
        return 0;
    }

    private static int VerifyManaged(string[] rawArgs)
    {
        var args = ParseArgs(rawArgs);
        string dllPath = RequireArg(args, "dll");
        string refDir = args.TryGetValue("ref-dir", out var rd) ? rd : Path.GetDirectoryName(dllPath)!;

        using var resolver = new IsolatedAssemblyResolver(Path.GetDirectoryName(dllPath)!, refDir);
        using var asm = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters { AssemblyResolver = resolver });

        AssertClr20References(asm, Path.GetFileName(dllPath), allowOnlyCoreBridgeManagedRefs: true);

        var types = asm.MainModule.Types.ToList();
        var requiredSimpleNames = new[]
        {
            "ICoreBridgeModule",
            "CoreBridgeConfig",
            "ConfigRegistry",
            "NativeBridge",
            "ProfilerCollector",
            "CoreBridgeBootstrap"
        };

        foreach (var name in requiredSimpleNames)
        {
            if (!types.Any(t => t.Name == name))
            {
                throw new InvalidOperationException($"CoreBridge.Managed.dll missing required type '{name}'");
            }
        }

        var nativeBridge = types.FirstOrDefault(t => t.FullName == "CoreBridge.Managed.NativeBridge")
            ?? throw new InvalidOperationException("CoreBridge.Managed.dll missing exact type 'CoreBridge.Managed.NativeBridge'");

        var requiredICalls = new[]
        {
            "QpcNowTicks",
            "QpcFrequency",
            "IsProfilerEnabled",
            "EmitProfileSample",
            "EmitRouteEvent",
            "EmitFrameTick",
            "GetProcessMemoryStats32"
        };
        foreach (var ic in requiredICalls)
        {
            var m = nativeBridge.Methods.FirstOrDefault(x => x.Name == ic);
            if (m == null || !m.IsStatic || !m.IsInternalCall)
            {
                throw new InvalidOperationException($"CoreBridge.Managed.NativeBridge.{ic} must be static InternalCall");
            }
        }

        var bootstrap = types.First(t => t.Name == "CoreBridgeBootstrap");
        var kInst = bootstrap.Fields.FirstOrDefault(f => f.Name == "kInstantiator" && f.IsStatic);
        if (kInst == null)
        {
            throw new InvalidOperationException("CoreBridgeBootstrap missing static field kInstantiator");
        }

        Console.WriteLine($"[PASS] Verified {Path.GetFileName(dllPath)}: CLR v2.0.50727, NoStdLib refs clean, public API & NativeBridge InternalCalls valid.");
        return 0;
    }
}
