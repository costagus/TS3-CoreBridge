using System.Text.Json;
using System.Text.Json.Nodes;
using CoreBridge.Patcher.Patches;

namespace CoreBridge.Patcher;

internal static class ModulePlan
{
    private static JsonElement Read(string path)
    {
        var file = new FileInfo(path);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 262144)
            throw new InvalidDataException($"Invalid descriptor {path}");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        return doc.RootElement.Clone();
    }

    private static void Check(JsonElement obj, params string[] keys)
    {
        var seen = new HashSet<string>();
        foreach (var item in obj.EnumerateObject())
            if (!seen.Add(item.Name) || !keys.Contains(item.Name))
                throw new InvalidDataException($"Duplicate or unknown key {item.Name}");
    }

    public static byte[] Resolve(string path)
    {
        if (!Path.GetFileName(path).Equals("base.json", StringComparison.OrdinalIgnoreCase))
            return File.ReadAllBytes(path);

        string root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string modules = Path.Combine(root, "modules");
        foreach (string dir in new[] { root, modules })
            if (Directory.Exists(dir) && File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Linked module directories are unsupported.");
        var policy = Read(path);
        Check(policy, "schemaVersion", "enabled", "enabledModules", "telemetry", "cache", "foreignGameplayPolicy");
        if (policy.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("Unknown base schema.");
        bool Switch(string name)
        {
            if (!policy.TryGetProperty(name, out var value)) return true;
            Check(value, "enabled");
            return value.GetProperty("enabled").GetBoolean();
        }

        var ids = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in policy.GetProperty("enabledModules").EnumerateArray())
        {
            string id = entry.GetString()!;
            if (id is not ("casindex" or "simfluidity" or "fastload") || !ids.Add(id))
                throw new InvalidDataException($"Unknown or duplicate module {id}");
        }

        using var defaults = typeof(ModulePlan).Assembly.GetManifestResourceStream("defaults.json")!;
        var baseline = PatchManifest.LoadFromBytes(JsonSerializer.SerializeToUtf8Bytes(JsonNode.Parse(defaults)));
        string legacyPath = Path.Combine(root, "..", "corebridge_patches.json");
        var legacy = File.Exists(legacyPath) ? PatchManifest.LoadFromBytes(File.ReadAllBytes(legacyPath)) : baseline;
        var plan = ids.Contains("simfluidity") ? legacy : new PatchManifest();
        plan.Enabled = legacy.Enabled && policy.GetProperty("enabled").GetBoolean();
        plan.CacheEnabled = Switch("cache");
        plan.ForeignGameplayPolicy = policy.TryGetProperty("foreignGameplayPolicy", out var guard)
            ? guard.GetString() ?? throw new InvalidDataException("Missing gameplay policy.") : "skip";
        plan.ClothingRowReuse = plan.PresetIndexReuse = plan.PresetFilterReuse = false;
        plan.BodyTypeIndex = plan.AgeGenderIndex = plan.InactiveCategorySkip = plan.HairIconEarlyExit = false;
        plan.SimFluidityRevision = 7;
        plan.TargetAssemblies = [..legacy.TargetAssemblies];
        bool telemetry = Switch("telemetry");
        plan.Probes = telemetry ? legacy.Probes : [];
        plan.PlanVersion = "base2/" + typeof(ModulePlan).Module.ModuleVersionId;
        var options = JsonSerializer.SerializeToNode(plan)!.AsObject();
        var reserved = new[] { "foreignGameplayPolicy", "enabled", "cacheEnabled", "clothingRowReuse", "presetIndexReuse", "presetFilterReuse", "bodyTypeIndex", "ageGenderIndex", "inactiveCategorySkip", "hairIconEarlyExit", "planVersion", "schemaVersion",
            "simFluidityRevision", "targetAssemblies", "probes" };
        string[] fast = ["skipIntroMovies", "forceStaticLoading", "skipUnusedInteractiveData", "shortenLoadDismissal", "shortenCasExitMinimum"];
        foreach (var key in fast) options[key] = false;
        var switches = options.Select(p => p.Key).Except(reserved).Except(fast).ToArray();
        bool loadTiming = false;
        bool timing = false;
        foreach (string id in ids)
        {
            int revision = id switch { "casindex" => 4, "fastload" => 2, _ => 1 };
            var descriptor = Read(Path.Combine(modules, id + ".json"));
            Check(descriptor, "schemaVersion", "id", "revision", "options");
            if (descriptor.GetProperty("id").GetString() != id || descriptor.GetProperty("schemaVersion").GetInt32() != 1 ||
                descriptor.GetProperty("revision").GetInt32() != revision)
                throw new InvalidDataException($"Invalid descriptor for {id}");
            options["planVersion"] = options["planVersion"]!.GetValue<string>() + "/" + id + "@" + revision;
            var values = descriptor.GetProperty("options");
            Check(values, id == "fastload" ? [..fast, "timing"] : id == "casindex" ? ["clothingRowReuse", "presetIndexReuse", "presetFilterReuse", "bodyTypeIndex", "ageGenderIndex", "inactiveCategorySkip", "hairIconEarlyExit", "timing"] : switches);
            foreach (var item in values.EnumerateObject())
            {
                if (item.Name == "timing" && id == "fastload") loadTiming = item.Value.GetBoolean();
                else if (item.Name == "timing") timing = item.Value.GetBoolean();
                else if (item.Name == "lowLodSleepTicks") options[item.Name] = item.Value.GetUInt32();
                else options[item.Name] = item.Value.GetBoolean();
            }
        }

        plan = PatchManifest.LoadFromBytes(JsonSerializer.SerializeToUtf8Bytes(options));
        if (timing && telemetry)
        {
            if (plan.Probes.Any(p => p.ProbeId is >= 25 and <= 54))
                throw new InvalidDataException("CAS probe IDs already assigned.");
            plan.Probes.AddRange(CasIndexPatches.Probes());
            plan.Probes.AddRange(CasGridTiming.Probes());
            Target("UI.dll");
        }
        if (plan.ClothingRowReuse || plan.PresetIndexReuse || plan.PresetFilterReuse || plan.InactiveCategorySkip || plan.HairIconEarlyExit) Target("UI.dll");
        if (plan.BodyTypeIndex || plan.AgeGenderIndex || timing && telemetry) Target("Sims3GameplaySystems.dll");
        if (loadTiming && telemetry)
        {
            if (plan.Probes.Any(p => p.ProbeId is >= 55 and <= 58))
                throw new InvalidDataException("FastLoad probe IDs already assigned.");
            plan.Probes.AddRange(FastLoadPatches.Probes());
        }
        if (plan.SkipUnusedInteractiveData || loadTiming && telemetry) Target("Sims3GameplaySystems.dll");
        if (plan.ForceStaticLoading || plan.SkipUnusedInteractiveData || plan.ShortenLoadDismissal ||
            plan.ShortenCasExitMinimum || loadTiming && telemetry) Target("UI.dll");

        void Target(string name)
        {
            if (!plan.TargetAssemblies.Any(t => PatchManifest.AssemblyNameMatches(t, name))) plan.TargetAssemblies.Add(name);
        }
        return JsonSerializer.SerializeToUtf8Bytes(plan);
    }
}
