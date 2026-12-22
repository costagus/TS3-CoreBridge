using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mono.Cecil;
using System.Reflection.PortableExecutable;

namespace CoreBridge.Patcher;

internal static class GameplayGuard
{
    internal const string Name = "Sims3GameplaySystems";
    internal const string Vanilla = "1E323C53399B18CC1FADB1B4A737534904F5EEFD97C4B75CDFF31DBFE8BB9AC5";

    internal const string Update242 = "77E0CDAB38DD74A81FF5BCFB48BB59E2C93B8A22670D0D5644CCEC082AD32882";
    private const string Objects242 = "E65F65C8773F936B3307410633706C3D28ADEC74DA2EAFFF1EB2A27AED60B4E1";
    private const string Extras242 = "EA2788B0E4FAD1376F2292247B9CAB1A77661A01816D39E0529721A3526D50BE";

    internal static bool IsForeign(byte[] input, out string hash)
    {
        using var pe = new PEReader(new MemoryStream(input));
        var metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        hash = "";
        if (!metadata.IsAssembly) return false;
        string name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        bool systems = name.Equals(Name, StringComparison.OrdinalIgnoreCase);
        if (!systems && name is not ("Sims3GameplayObjects" or "simler90Extras")) return false;
        hash = Convert.ToHexString(SHA256.HashData(input));
        return systems ? hash != Vanilla : hash is Objects242 or Extras242;
    }

    // A single option can write several methods. Disable it as a unit if any one differs.
    private static readonly (string Type, string Methods, string Options)[] Targets =
    [
        ("UI.InteractiveLoadingScreenModel", "ParseInteractiveLoadingData", "skipUnusedInteractiveData"),
        ("Actors.SimUpdate", "Simulate", "lowLodSleepTicks lowLodSleepJitter"),
        ("Actors.SimUpdate", "CalculateSimEnvironmentScore", "nonResidentialLotScanSkip boundedEnvironmentScores"),
        ("Utilities.AlarmManager", "Simulate", "alarmFrameBudget alarmCatchUp"),
        ("Autonomy.Motives", "UpdateMotiveLerp", "motiveLerp"),
        ("Autonomy.Autonomy", "CalculateScoreForObjectInteraction", "rainHail"),
        ("Actors.SimRoutingComponent", "DoRouteFailureBehavior", "offCameraRouteFailSkip routeStormBackoff"),
        ("Actors.SimRoutingComponent", "DoRoute", "routeStormBackoff"),
        ("Actors.SimRoutingComponent", "AboutToPlanRouteCallback PostPlanRouteCallback", "routeCallbackFollowerReuse"),
        ("Actors.SimRoutingComponent", "SimStartup SimShutdown", "routePlanStormBreaker"),
        ("Core.GoHome", "Run", "routePlanStormBreaker"),
        ("Core.Terrain", "ShouldSkipTurnJigChecks", "boatTurnJigSkip"),
        ("Objects.Island.Helm/MoveToPort", "Run", "houseboatHelmLeavePortFix"),
        ("Core.Lot", "Simulate UpdateReactions", "lotReactionsIdleSkip"),
        ("Autonomy.ReactionBroadcaster", "PulseSims", "lotReactionsIdleSkip"),
        ("Autonomy.ReactionBroadcaster", "GetInRadiusSims", "reactionRoomShortCircuit"),
        ("ActorSystems.BuffManager", "UpdateBuffs", "emptyDelayedBuffsSkip"),
        ("Opportunities.OpportunityManager", "UpdateOpportunities", "emptyOpportunitiesSkip"),
        ("Opportunities.OpportunityHistory", "UpdateRejectedOpportunities", "emptyOpportunitiesSkip"),
        ("CAS.CASLogic", "GetVisibleCASParts LoadDB CleanBuilder set_CASMode", "bodyTypeIndex ageGenderIndex"),
        ("CAS.OutfitUtils", "PartMatchesSim", "ageGenderIndex")
    ];

    // Even profiler-only output reserializes every method in the image.
    internal static PatchResult? PreserveUpdate242(byte[] input, string hash, PatchManifest manifest)
    {
        string? name = hash switch
        {
            Update242 => Name, Objects242 => "Sims3GameplayObjects", Extras242 => "simler90Extras", _ => null
        };
        if (name == null) return null;
        var probes = manifest.Probes.Where(p => p.Enabled && PatchManifest.AssemblyNameMatches(p.Assembly,name)).ToArray();
        var options = JsonSerializer.SerializeToNode(manifest)!.AsObject();
        var flags = Targets.SelectMany(t => t.Options.Split(' ')).Distinct()
            .Where(k => name == Name && (k == "lowLodSleepTicks" ? manifest.LowLodSleepTicks != 0 : options[k]!.GetValue<bool>())).ToArray();
        var result = new PatchResult { OutputBytes = input, SkippedProbes = probes.Length, RevertedOptimizations = flags.Length != 0 };
        result.Warnings.Add($"Simler90 UPDATE242 Retail {name} SHA-256={hash}. Original bytes retained. No verified image rewrite.");
        foreach (string flag in flags)
        {
            string reason = flag == "houseboatHelmLeavePortFix" ? "modified Helm/MoveToPort.Run LeavePort flow"
                : "foreign gameplay image; dependency and serialization safety unverified";
            result.Warnings.Add($"SKIPPED {name} {flag}: {reason}.");
        }
        if (probes.Length != 0)
            result.Warnings.Add($"SKIPPED {name} probes [{string.Join(", ", probes.Select(p => p.ProbeId))}]: profiling would rewrite UPDATE242.");
        return result;
    }

    internal static PatchManifest Filter(ModuleDefinition image, string hash, string? refDir,
        PatchManifest manifest, List<string> warnings)
    {
        var options = JsonSerializer.SerializeToNode(manifest)!.AsObject();
        var probes = manifest.Probes.Where(p => p.Enabled && PatchManifest.AssemblyNameMatches(p.Assembly, Name)).ToList();
        bool Enabled(string key) => key == "lowLodSleepTicks" ? options[key]!.ToString() != "0" : options[key]!.GetValue<bool>();
        string prefix = $"{Name}.dll SHA-256={hash} differs from vanilla {Vanilla}";
        PatchManifest Skip(string reason)
        {
            var flags = Targets.SelectMany(t => t.Options.Split(' ')).Distinct().Where(Enabled);
            warnings.Add($"{prefix}. {reason}. Original bytes retained. Skipped patches [{string.Join(", ", flags)}], probes [{string.Join(", ", probes.Select(p => p.ProbeId))}].");
            return new PatchManifest { Enabled = false };
        }

        if (hash.StartsWith("77E0CDAB", StringComparison.Ordinal) ||
            image.GetTypes().Any(t => Marker(t.FullName)) || image.AssemblyReferences.Any(r => Marker(r.Name)) ||
            image.GetMemberReferences().Any(r => Marker(r.FullName)))
            return Skip("Possible Simler90 / Ts3Fixes / simler90Extras core mod");

        if (manifest.ForeignGameplayPolicy == "skip") return Skip("Unknown gameplay image, policy=skip");
        refDir ??= Environment.GetEnvironmentVariable("TS3_COREBRIDGE_REF_DIR");
        string? path = refDir == null ? null : Path.Combine(refDir, Name + ".dll");
        if (!File.Exists(path)) return Skip("Missing vanilla reference for verifyMethods");
        byte[] bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != Vanilla) return Skip("Untrusted gameplay reference");
        using var stock = ModuleDefinition.ReadModule(new MemoryStream(bytes));
        warnings.Add($"{prefix}. Checking target methods against the pinned reference. Cache disabled.");
        var changes = new Dictionary<(string, string), bool>();
        bool Changed(string type, string name)
        {
            if (changes.TryGetValue((type, name), out bool changed)) return changed;
            static IEnumerable<MethodDefinition> Select(ModuleDefinition module, string type, string name) =>
                (module.GetType(type)?.Methods.Where(m => m.Name == name) ?? []).OrderBy(m => m.FullName, StringComparer.Ordinal);
            var expected = Select(stock, type, name).ToArray();
            var actual = Select(image, type, name).ToArray();
            return changes[(type, name)] = expected.Length == 0 || expected.Length != actual.Length ||
                expected.Where((m, i) => !Layout(m).SequenceEqual(Layout(actual[i]))).Any();
        }

        foreach (var (type, methods, flags) in Targets)
        foreach (var name in methods.Split(' '))
        {
            var active = flags.Split(' ').Where(Enabled).ToArray();
            if (active.Length == 0 || !Changed("Sims3.Gameplay." + type, name)) continue;
            foreach (var key in active)
                options[key] = key == "lowLodSleepTicks" ? JsonValue.Create(0) : JsonValue.Create(false);
            warnings.Add($"IL mismatch {type}::{name}. Skipped patches [{string.Join(", ", active)}].");
        }
        var filtered = PatchManifest.LoadFromBytes(JsonSerializer.SerializeToUtf8Bytes(options));
        filtered.Probes.RemoveAll(p =>
        {
            if (!p.Enabled || !PatchManifest.AssemblyNameMatches(p.Assembly, Name) || !Changed(p.TypeName, p.MethodName))
                return false;
            warnings.Add($"IL mismatch {p.TypeName}::{p.MethodName}. Skipped probe {p.ProbeId}.");
            return true;
        });
        return filtered;
    }

    private static bool Marker(string name) => name.Contains("Ts3Fixes", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("simler90", StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<string> Layout(MethodDefinition m)
    {
        yield return $"{m.FullName} {m.Attributes} {m.ImplAttributes} {m.HasBody}";
        if (!m.HasBody) yield break;
        yield return m.Body.InitLocals.ToString();
        foreach (var v in m.Body.Variables) yield return v.VariableType.FullName;
        foreach (var i in m.Body.Instructions)
        {
            yield return i.ToString();
            if (i.Operand is MemberReference member) yield return member.DeclaringType?.Scope?.Name ?? "";
            if (i.Operand is ParameterDefinition p) yield return p.Index.ToString();
        }
        foreach (var h in m.Body.ExceptionHandlers)
            yield return $"{h.HandlerType} {h.CatchType} {h.TryStart} {h.TryEnd} {h.HandlerStart} {h.HandlerEnd} {h.FilterStart}";
    }
}
