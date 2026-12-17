using Mono.Cecil;

namespace CoreBridge.Patcher;

/// <summary>
/// Strict CLR 2.0 assembly resolver restricted exclusively to explicitly configured
/// reference directories and the input assembly's directory. Never falls back to
/// host .NET 8 System.Private.CoreLib or the Windows GAC.
/// </summary>
public sealed class Clr2AssemblyResolver : BaseAssemblyResolver
{
    private readonly List<string> _searchDirs = new();
    private readonly Dictionary<string, AssemblyDefinition> _cache = new(StringComparer.OrdinalIgnoreCase);

    public Clr2AssemblyResolver(string inputAssemblyPath, string? refDir)
    {
        // Clear any default directories added by BaseAssemblyResolver (e.g. ".", "bin")
        foreach (string dir in GetSearchDirectories())
        {
            RemoveSearchDirectory(dir);
        }

        if (!string.IsNullOrWhiteSpace(refDir) && Directory.Exists(refDir))
        {
            AddUniqueDirectory(refDir);
        }

        string? inputDir = Path.GetDirectoryName(Path.GetFullPath(inputAssemblyPath));
        if (!string.IsNullOrWhiteSpace(inputDir) && Directory.Exists(inputDir))
        {
            AddUniqueDirectory(inputDir);
        }

        string? envRefDir = Environment.GetEnvironmentVariable("TS3_COREBRIDGE_REF_DIR");
        if (!string.IsNullOrWhiteSpace(envRefDir) && Directory.Exists(envRefDir))
        {
            AddUniqueDirectory(envRefDir);
        }

        // Default fallback search locations when --ref-dir is unspecified
        if (string.IsNullOrWhiteSpace(refDir))
        {
            string baseRefs = Path.Combine(AppContext.BaseDirectory, "refs");
            if (Directory.Exists(baseRefs))
            {
                AddUniqueDirectory(baseRefs);
            }

            string cwdExtracted = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "extracted", "dlls"));
            if (Directory.Exists(cwdExtracted))
            {
                AddUniqueDirectory(cwdExtracted);
            }

            string? probeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            for (int depth = 0; depth < 8 && !string.IsNullOrWhiteSpace(probeDir); depth++)
            {
                string candidateExtracted = Path.Combine(probeDir, "extracted", "dlls");
                if (Directory.Exists(candidateExtracted))
                {
                    AddUniqueDirectory(candidateExtracted);
                    break;
                }
                probeDir = Directory.GetParent(probeDir)?.FullName;
            }
        }
    }

    public IReadOnlyList<string> SearchDirectories => _searchDirs;

    private void AddUniqueDirectory(string dir)
    {
        string full = Path.GetFullPath(dir);
        if (!_searchDirs.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            _searchDirs.Add(full);
            AddSearchDirectory(full);
        }
    }

    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        if (string.Equals(name.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
        {
            throw new AssemblyResolutionException(name);
        }

        if (_cache.TryGetValue(name.Name, out AssemblyDefinition? cached))
        {
            return cached;
        }

        parameters ??= new ReaderParameters();
        parameters.AssemblyResolver ??= this;

        foreach (string dir in _searchDirs)
        {
            foreach (string ext in new[] { ".dll", ".exe" })
            {
                string candidate = Path.Combine(dir, name.Name + ext);
                if (!File.Exists(candidate))
                {
                    continue;
                }

                // Read from memory so we never lock reference DLLs on disk
                byte[] bytes = File.ReadAllBytes(candidate);
                var ms = new MemoryStream(bytes, writable: false);
                var readerParams = new ReaderParameters
                {
                    AssemblyResolver = this,
                    ReadSymbols = false,
                    InMemory = true
                };
                AssemblyDefinition asm = AssemblyDefinition.ReadAssembly(ms, readerParams);

                if (string.Equals(asm.Name.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
                {
                    asm.Dispose();
                    throw new InvalidOperationException($"Refused to resolve host .NET 8 System.Private.CoreLib from '{candidate}'.");
                }

                if (string.Equals(name.Name, "mscorlib", StringComparison.OrdinalIgnoreCase) &&
                    asm.Name.Version.Major != 2)
                {
                    asm.Dispose();
                    throw new InvalidOperationException($"Refused non-CLR-2.0 mscorlib ({asm.Name.Version}) from '{candidate}'.");
                }

                _cache[name.Name] = asm;
                return asm;
            }
        }

        throw new AssemblyResolutionException(name);
    }

    public AssemblyDefinition? TryResolve(string assemblyName)
    {
        try
        {
            return Resolve(new AssemblyNameReference(assemblyName, new Version(0, 0, 0, 0)), new ReaderParameters { AssemblyResolver = this });
        }
        catch
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (AssemblyDefinition asm in _cache.Values)
            {
                asm.Dispose();
            }
            _cache.Clear();
        }
        base.Dispose(disposing);
    }
}
