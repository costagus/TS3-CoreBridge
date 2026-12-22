using System.Diagnostics;

namespace CoreBridge.Patcher;

internal static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitInvalidArgsOrCorruptInput = 1;
    private const int ExitFatalWriteFailure = 2;

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return args.Length == 0 ? ExitInvalidArgsOrCorruptInput : ExitSuccess;
        }

        if (args is ["resolve", var config, var destination])
        {
            try
            {
                DiskCache.WriteAtomically(destination, ModulePlan.Resolve(config));
                return ExitSuccess;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return ExitInvalidArgsOrCorruptInput;
            }
        }

        if (!string.Equals(args[0], "patch", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Unknown command '{args[0]}'. Expected 'patch'.");
            PrintUsage();
            return ExitInvalidArgsOrCorruptInput;
        }

        string? inputPath = null;
        string? outputPath = null;
        string? manifestPath = null;
        string? cacheDir = null;
        string? assemblyName = null;
        string? refDir = null;
        string? digest = null;
        string? diagnostics = null;
        bool strict = false;

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--input":
                    if (!TryReadValue(args, ref i, arg, out inputPath)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--output":
                    if (!TryReadValue(args, ref i, arg, out outputPath)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--manifest":
                    if (!TryReadValue(args, ref i, arg, out manifestPath)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--cache-dir":
                    if (!TryReadValue(args, ref i, arg, out cacheDir)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--assembly-name":
                    if (!TryReadValue(args, ref i, arg, out assemblyName)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--ref-dir":
                    if (!TryReadValue(args, ref i, arg, out refDir)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--plan-sha":
                    if (!TryReadValue(args, ref i, arg, out digest)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--diagnostics":
                    if (!TryReadValue(args, ref i, arg, out diagnostics)) return ExitInvalidArgsOrCorruptInput;
                    break;
                case "--strict":
                    strict = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown argument: '{arg}'.");
                    return ExitInvalidArgsOrCorruptInput;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) ||
            string.IsNullOrWhiteSpace(outputPath) ||
            string.IsNullOrWhiteSpace(manifestPath))
        {
            Console.Error.WriteLine("Missing required arguments: --input, --output, and --manifest are mandatory.");
            PrintUsage();
            return ExitInvalidArgsOrCorruptInput;
        }

        if (diagnostics != null)
        {
            try
            {
                var stream = new FileStream(diagnostics, FileMode.CreateNew, FileAccess.Write);
                Console.SetError(new StreamWriter(stream) { AutoFlush = true });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot create diagnostics file: {ex.Message}");
                return ExitFatalWriteFailure;
            }
        }
        if (!File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Input DLL not found: '{inputPath}'.");
            return ExitInvalidArgsOrCorruptInput;
        }

        if (!File.Exists(manifestPath))
        {
            Console.Error.WriteLine($"Manifest JSON not found: '{manifestPath}'.");
            return ExitInvalidArgsOrCorruptInput;
        }

        PatchManifest manifest;
        byte[] manifestBytes;
        long inputLength;
        try
        {
            inputLength = new FileInfo(inputPath).Length;
            manifestBytes = ModulePlan.Resolve(manifestPath);
            if (digest != null && !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(manifestBytes))
                .Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plan changed during startup.");
            manifest = PatchManifest.LoadFromBytes(manifestBytes);
            if (!manifest.CacheEnabled) cacheDir = null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read input or manifest file: {ex.Message}");
            return ExitInvalidArgsOrCorruptInput;
        }

        if (inputLength == 0)
        {
            Console.Error.WriteLine($"Input DLL is empty: '{inputPath}'.");
            return ExitInvalidArgsOrCorruptInput;
        }

        byte[] inputBytes;
        try
        {
            inputBytes = File.ReadAllBytes(inputPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read input DLL '{inputPath}': {ex.Message}");
            return ExitInvalidArgsOrCorruptInput;
        }

        string? cacheFilePath = null;
        if (!string.IsNullOrWhiteSpace(cacheDir))
        {
            string cacheKey;
            try
            {
                cacheKey = DiskCache.ComputeCacheKey(inputBytes, manifestBytes);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to hash input file '{inputPath}': {ex.Message}");
                return ExitInvalidArgsOrCorruptInput;
            }

            cacheFilePath = DiskCache.GetCacheFilePath(cacheDir, cacheKey);

            try
            {
                var sw = Stopwatch.StartNew();
                // A non-strict run may have cached a profiler-only fallback.
                if (!strict && !GameplayGuard.IsForeign(inputBytes, out _) && DiskCache.TryCopyFromCache(cacheFilePath, outputPath))
                {
                    sw.Stop();
                    Console.Out.WriteLine($"[CoreBridge.Patcher] CACHE HIT ({sw.Elapsed.TotalMilliseconds:F2} ms): {cacheKey}");
                    return ExitSuccess;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Fatal error copying cached DLL to output '{outputPath}': {ex.Message}");
                return ExitFatalWriteFailure;
            }
        }

        PatchResult result;
        try
        {
            result = AssemblyPatcher.Patch(inputBytes, inputPath, assemblyName, refDir, manifest);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to parse/patch input PE '{inputPath}': {ex.Message}");
            return ExitInvalidArgsOrCorruptInput;
        }

        foreach (string warning in result.Warnings)
        {
            Console.Error.WriteLine($"[CoreBridge.Patcher] WARN: {warning}");
        }

        foreach (string optimization in result.AppliedOptimizations)
        {
            Console.Out.WriteLine($"[CoreBridge.Patcher] {(optimization is "forceStaticLoading" or "skipUnusedInteractiveData" or "shortenLoadDismissal" or "shortenCasExitMinimum" ? "FastLoad" : optimization is "bodyTypeIndex" or "ageGenderIndex" or "inactiveCategorySkip" or "hairIconEarlyExit" or "presetIndexReuse" or "presetFilterReuse" or "clothingRowReuse" ? "CAS Index" : "SimFluidity")}: {optimization} applied before profiling.");
        }

        if (diagnostics != null && result.AppliedOptimizations.Count != 0)
            Console.Error.WriteLine($"APPLIED {assemblyName ?? Path.GetFileName(inputPath)}: {string.Join(", ", result.AppliedOptimizations)} (IL checks passed).");

        if (strict && (result.SkippedProbes > 0 || result.RevertedOptimizations))
        {
            Console.Error.WriteLine($"[CoreBridge.Patcher] STRICT MODE FAILURE: {result.SkippedProbes} probe(s) skipped, optimizations reverted={result.RevertedOptimizations}.");
            return ExitInvalidArgsOrCorruptInput;
        }

        try
        {
            if (cacheFilePath is not null && !result.RevertedOptimizations && result.SkippedProbes == 0)
            {
                DiskCache.WriteAtomically(cacheFilePath, result.OutputBytes);
                DiskCache.EnsureParentDirectory(outputPath);
                File.Copy(cacheFilePath, outputPath, overwrite: true);
            }
            else
            {
                DiskCache.WriteAtomically(outputPath, result.OutputBytes);
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Fatal write failure: {ex.Message}");
            return ExitFatalWriteFailure;
        }

        Console.Out.WriteLine(
            $"[CoreBridge.Patcher] PATCHED: matched={result.MatchedProbes}, patched={result.PatchedProbes}, skipped={result.SkippedProbes}");
        return ExitSuccess;
    }

    private static bool TryReadValue(string[] args, ref int index, string flag, out string? value)
    {
        if (index + 1 >= args.Length)
        {
            Console.Error.WriteLine($"Missing value for '{flag}'.");
            value = null;
            return false;
        }
        value = args[++index];
        return true;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine(
            "Usage: CoreBridge.Patcher resolve <base.json> <plan.json>\n" +
            "       CoreBridge.Patcher patch --input <dll> --output <dll> --manifest <json> " +
            "[--cache-dir <dir>] [--assembly-name <name>] [--ref-dir <dir>] [--strict]");
    }
}
