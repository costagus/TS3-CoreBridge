using CoreBridge.Patcher.Patches;
using Mono.Cecil;

namespace CoreBridge.Patcher;

public sealed class PatchResult
{
    public int MatchedProbes { get; init; }
    public int PatchedProbes { get; init; }
    public int SkippedProbes { get; internal set; }
    public bool RevertedOptimizations { get; internal set; }
    public List<string> AppliedOptimizations { get; } = new();
    public List<string> Warnings { get; } = new();
    public required byte[] OutputBytes { get; init; }
}

public static class AssemblyPatcher
{
    public static PatchResult Patch(
        byte[] inputBytes,
        string inputPath,
        string? assemblyNameOverride,
        string? refDir,
        PatchManifest manifest)
    {
        var warnings = new List<string>();
        int skippedByGuard = 0;
        if (manifest.Enabled && GameplayGuard.IsForeign(inputBytes, out string hash))
        {
            if (GameplayGuard.PreserveUpdate242(inputBytes, hash, manifest) is { } preserved) return preserved;
            using var image = ModuleDefinition.ReadModule(new MemoryStream(inputBytes));
            int requested = manifest.Probes.Count(p => p.Enabled && PatchManifest.AssemblyNameMatches(p.Assembly, GameplayGuard.Name));
            manifest = GameplayGuard.Filter(image, hash, refDir, manifest, warnings);
            skippedByGuard = requested - manifest.Probes.Count(p => p.Enabled && PatchManifest.AssemblyNameMatches(p.Assembly, GameplayGuard.Name));
            if (!manifest.Enabled)
            {
                var original = new PatchResult { OutputBytes = inputBytes, RevertedOptimizations = true, SkippedProbes = skippedByGuard };
                original.Warnings.AddRange(warnings);
                return original;
            }
        }
        bool optimize = manifest.Enabled &&
            (manifest.LowLodSleepTicks != 0 || manifest.MotiveLerp || manifest.RainHail ||
             manifest.HasWave2 || manifest.HasWave3 || manifest.HasWave4 || manifest.HasWave5 || manifest.HasWave6);
        bool allowCas = true;
        // Each failed group gets one retry on pristine bytes. Never cache a partial plan.
        while (true)
        {
            try
            {
                var result = PatchCore(inputBytes, inputPath, assemblyNameOverride, refDir, manifest, optimize, allowCas);
                result.SkippedProbes += skippedByGuard;
                result.RevertedOptimizations |= warnings.Count != 0;
                result.Warnings.AddRange(warnings);
                return result;
            }
            catch (CasLayoutException ex) when (allowCas)
            {
                allowCas = false;
                warnings.Add($"CAS Index skipped: {ex.Message}");
            }
            catch (Exception ex) when (optimize && ex is InvalidDataException or InvalidOperationException)
            {
                optimize = false;
                warnings.Add($"[SimFluidity] Reverted to profiler only: {ex.Message}");
            }
        }
    }

    private sealed class CasLayoutException(string reason) : Exception(reason);

    private static PatchResult PatchCore(byte[] inputBytes, string inputPath, string? assemblyNameOverride,
        string? refDir, PatchManifest manifest, bool optimize, bool allowCas)
    {
        using var resolver = new Clr2AssemblyResolver(inputPath, refDir);
        using var inStream = new MemoryStream(inputBytes, writable: false);
        var readerParams = new ReaderParameters
        {
            AssemblyResolver = resolver,
            ReadSymbols = false,
            InMemory = true
        };

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(inStream, readerParams);
        ModuleDefinition module = assembly.MainModule;

        string effectiveAssemblyName = !string.IsNullOrWhiteSpace(assemblyNameOverride)
            ? assemblyNameOverride
            : (!string.IsNullOrWhiteSpace(assembly.Name.Name)
                ? assembly.Name.Name + ".dll"
                : Path.GetFileName(inputPath));

        var warnings = new List<string>();

        if (!PatchManifest.AssemblyNameMatches(module.Assembly.Name.Name, effectiveAssemblyName))
            throw new InvalidDataException($"Expected {effectiveAssemblyName}, found {module.Assembly.Name.Name}.");

        if (!manifest.Enabled || module.GetType(NativeStubEmitter.StubFullName) is not null)
        {
            var unchanged = new PatchResult { OutputBytes = inputBytes };
            if (manifest.Enabled)
                unchanged.Warnings.Add("Already instrumented; use the original image to change the manifest.");
            return unchanged;
        }

        List<ProbeDefinition> targetProbes = manifest.Probes
            .Where(p => p.Enabled && PatchManifest.AssemblyNameMatches(p.Assembly, effectiveAssemblyName))
            .ToList();

        bool casTiming = manifest.PlanVersion != null && targetProbes.Any(p => p.Group == "CAS");
        bool gameplay = allowCas && module.Assembly.Name.Name == "Sims3GameplaySystems";
        bool age = gameplay && manifest.AgeGenderIndex && CasWaveTwo.CanFilter(module);
        var cas = new List<string>();
        bool reverted = false;
        void Reject(string name)
        {
            warnings.Add($"CAS Index skipped: unexpected layout for {name}.");
            reverted = true;
        }
        if (gameplay && manifest.AgeGenderIndex && !age) Reject("ageGenderIndex");
        bool casIndex = gameplay && (manifest.BodyTypeIndex || age);
        Dictionary<uint, MethodDefinition> gridMethods = new();
        FieldDefinition? gridScope = null;
        if (allowCas && module.Assembly.Name.Name == "UI")
        {
            void Icons(bool enabled, string name, uint id, Action<MethodDefinition> apply)
            {
                if (!enabled && !targetProbes.Any(p => p.Group == "CAS" && p.ProbeId == id)) return;
                var method = CasWaveTwo.Icons(module, id == 30);
                if (method == null)
                {
                    targetProbes.RemoveAll(p => p.Group == "CAS" && p.ProbeId == id);
                    Reject(name);
                }
                else if (enabled)
                {
                    apply(method);
                    cas.Add(name);
                }
            }
            Icons(manifest.InactiveCategorySkip, "inactiveCategorySkip", 29, CasWaveTwo.SkipInactive);
            Icons(manifest.HairIconEarlyExit, "hairIconEarlyExit", 30, CasWaveTwo.StopHairCount);
        }
        if (!allowCas && casTiming) targetProbes.RemoveAll(p => p.Group == "CAS");
        if (allowCas && (casIndex || casTiming))
        {
            try
            {
                if (module.Assembly.Name.Name == "UI") CasIndexPatches.GuardUI(module);
                else CasIndexPatches.Apply(module, manifest.BodyTypeIndex, age);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                throw new CasLayoutException(ex.Message);
            }
        }

        if (allowCas && module.Assembly.Name.Name == "UI" &&
            (manifest.ClothingRowReuse || manifest.PresetIndexReuse || manifest.PresetFilterReuse || casTiming))
        {
            var preset = CasPresetPatches.Preset(module);
            var reuse = manifest.ClothingRowReuse && ClothingRowReuse.CanApply(module, preset);
            if (manifest.ClothingRowReuse && !reuse) Reject("clothingRowReuse");
            if (manifest.PresetIndexReuse)
            {
                if (CasPresetPatches.ReuseIndex(module, preset)) cas.Add("presetIndexReuse");
                else Reject("presetIndexReuse");
            }
            if (manifest.PresetFilterReuse)
            {
                if (CasPresetPatches.ReuseFilter(module, preset)) cas.Add("presetFilterReuse");
                else Reject("presetFilterReuse");
            }
            if (casTiming || reuse)
                gridMethods = CasGridTiming.Prepare(module, preset, targetProbes, Reject, out gridScope, reuse);
            if (reuse) cas.Add("clothingRowReuse");
        }

        // Match the original IL before MethodInstrumenter rewrites Sleep and wraps returns.
        List<string> optimizations = optimize
            ? SimFluidityPatches.Apply(module, manifest, resolver)
            : new();

        bool validateSim = optimizations.Count != 0;
        if (casIndex && manifest.BodyTypeIndex) cas.Add("bodyTypeIndex");
        if (age) cas.Add("ageGenderIndex");
        optimizations.AddRange(cas);
        var loadSpans = FastLoadPatches.Apply(module, manifest, targetProbes, optimizations,
            flag => { reverted = true; warnings.Add($"FastLoad skipped: unexpected layout for {flag}."); },
            () => NativeStubEmitter.EnsureNativeStub(module, resolver));
        if (targetProbes.Count == 0 && optimizations.Count == 0)
        {
            bool isListedTarget = manifest.TargetAssemblies.Any(a =>
                PatchManifest.AssemblyNameMatches(a, effectiveAssemblyName));
            var unchanged = new PatchResult { OutputBytes = inputBytes };
            if (!isListedTarget)
                warnings.Add($"Assembly '{effectiveAssemblyName}' has no matching enabled probes in manifest; passing through unchanged.");
            unchanged.RevertedOptimizations = reverted;
            unchanged.Warnings.AddRange(warnings);
            return unchanged;
        }

        MethodInstrumenter? instrumenter = null;

        bool checkGoHome = false;
        int matched = 0;
        int patched = 0;
        int skipped = 0;

        foreach (ProbeDefinition probe in targetProbes)
        {
            if (loadSpans.TryGetValue(probe.ProbeId, out bool accepted))
            {
                if (accepted) { matched++; patched++; }
                else skipped++;
                continue;
            }
            TypeDefinition? targetType = FindType(module, probe.TypeName);
            if (targetType is null)
            {
                warnings.Add($"[Probe {probe.ProbeId}] Type '{probe.TypeName}' not found in '{effectiveAssemblyName}'; skipping.");
                skipped++;
                continue;
            }

            bool gridProbe = gridMethods.TryGetValue(probe.ProbeId, out var scoped);
            MethodDefinition? targetMethod = gridProbe ? scoped : FindMethod(targetType, probe.MethodName, probe.ParameterTypes);
            if (targetMethod is null)
            {
                string sig = string.Join(", ", probe.ParameterTypes);
                warnings.Add($"[Probe {probe.ProbeId}] Method '{probe.TypeName}::{probe.MethodName}({sig})' not found; skipping.");
                skipped++;
                continue;
            }

            matched++;
            instrumenter ??= new MethodInstrumenter(module, resolver,
                NativeStubEmitter.EnsureNativeStub(module, resolver), warnings.Add);
            try
            {
                if (gridProbe ? instrumenter.InstrumentMethodTiming(targetMethod, probe, gridScope)
                              : instrumenter.Instrument(targetMethod, probe))
                {
                    patched++;
                    checkGoHome |= probe.ProbeId == 23 && probe.ProbeKind == ProbeKind.RouteEvent &&
                        probe.TypeName == "Sims3.Gameplay.Core.GoHome" && probe.MethodName == "Run";
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex) when (casTiming && probe.Group == "CAS")
            {
                throw new CasLayoutException(ex.Message);
            }
            catch (Exception ex) when (optimizations.Count == 0)
            {
                warnings.Add($"[Probe {probe.ProbeId}] Exception instrumenting '{targetMethod.FullName}': {ex.Message}; skipping.");
                skipped++;
            }
        }

        if (casTiming && cas.Contains("clothingRowReuse") && instrumenter != null)
            ClothingRowReuse.EnableCounters(module);

        // Guard against accidental host .NET 8 System.Private.CoreLib reference injection
        foreach (AssemblyNameReference asmRef in module.AssemblyReferences)
        {
            if (string.Equals(asmRef.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Patched module unexpectedly references System.Private.CoreLib.");
            }
        }

        using var outStream = new MemoryStream();
        assembly.Write(outStream);
        if (optimizations.Count != 0 || checkGoHome || allowCas && casTiming)
        {
            outStream.Position = 0;
            using var written = ModuleDefinition.ReadModule(outStream, readerParams);
            if (allowCas && (casIndex || casTiming))
            {
                try { CasIndexPatches.Validate(written, casIndex, casTiming); }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
                {
                    throw new CasLayoutException(ex.Message);
                }
            }
            if (optimize && validateSim)
                PatchValidation.Validate(written, manifest);
            if (checkGoHome)
                MethodInstrumenter.ValidateGoHome(written);
        }

        var result = new PatchResult
        {
            RevertedOptimizations = reverted,
            MatchedProbes = matched,
            PatchedProbes = patched,
            SkippedProbes = skipped,
            OutputBytes = outStream.ToArray()
        };
        result.Warnings.AddRange(warnings);
        result.AppliedOptimizations.AddRange(optimizations);
        return result;
    }

    private static TypeDefinition? FindType(ModuleDefinition module, string typeName)
    {
        TypeDefinition? direct = module.GetType(typeName);
        if (direct is not null)
        {
            return direct;
        }

        // Support nested type lookup if '/' syntax is used across deep nesting
        string[] parts = typeName.Split('/');
        if (parts.Length <= 1)
        {
            return null;
        }

        TypeDefinition? current = module.GetType(parts[0]);
        for (int i = 1; i < parts.Length && current is not null; i++)
        {
            string nestedName = parts[i];
            current = current.NestedTypes.FirstOrDefault(nt => string.Equals(nt.Name, nestedName, StringComparison.Ordinal));
        }
        return current;
    }

    private static MethodDefinition? FindMethod(
        TypeDefinition type,
        string methodName,
        IReadOnlyList<string> parameterTypes)
    {
        foreach (MethodDefinition method in type.Methods)
        {
            if (!string.Equals(method.Name, methodName, StringComparison.Ordinal))
            {
                continue;
            }

            if (method.Parameters.Count != parameterTypes.Count)
            {
                continue;
            }

            bool allMatch = true;
            for (int i = 0; i < parameterTypes.Count; i++)
            {
                if (!string.Equals(method.Parameters[i].ParameterType.FullName, parameterTypes[i], StringComparison.Ordinal))
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                return method;
            }
        }

        return null;
    }
}
