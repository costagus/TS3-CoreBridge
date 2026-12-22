using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoreBridge.Patcher;

public enum ProbeKind
{
    MethodTiming,
    LoopIteration,
    QueryHistogram,
    RoutePlan,
    RouteEvent,
    SpinWait
}

public sealed class ProbeDefinition
{
    [JsonPropertyName("probeId")]
    public uint ProbeId { get; set; }

    [JsonPropertyName("group")]
    public string Group { get; set; } = string.Empty;

    [JsonPropertyName("assembly")]
    public string Assembly { get; set; } = string.Empty;

    [JsonPropertyName("typeName")]
    public string TypeName { get; set; } = string.Empty;

    [JsonPropertyName("methodName")]
    public string MethodName { get; set; } = string.Empty;

    [JsonPropertyName("parameterTypes")]
    public List<string> ParameterTypes { get; set; } = new();

    [JsonPropertyName("probeKind")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ProbeKind ProbeKind { get; set; }

    [JsonPropertyName("routeEventKind")]
    public uint RouteEventKind { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class PatchManifest
{
    [JsonPropertyName("skipIntroMovies")]
    public bool SkipIntroMovies { get; set; }

    [JsonPropertyName("forceStaticLoading")]
    public bool ForceStaticLoading { get; set; }
    [JsonPropertyName("skipUnusedInteractiveData")]
    public bool SkipUnusedInteractiveData { get; set; }
    [JsonPropertyName("shortenLoadDismissal")]
    public bool ShortenLoadDismissal { get; set; }
    [JsonPropertyName("shortenCasExitMinimum")]
    public bool ShortenCasExitMinimum { get; set; }

    [JsonPropertyName("foreignGameplayPolicy")]
    public string ForeignGameplayPolicy { get; set; } = "skip";

    [JsonPropertyName("presetIndexReuse")]
    public bool PresetIndexReuse { get; set; }

    [JsonPropertyName("clothingRowReuse")]
    public bool ClothingRowReuse { get; set; }

    [JsonPropertyName("presetFilterReuse")]
    public bool PresetFilterReuse { get; set; }

    [JsonPropertyName("ageGenderIndex")]
    public bool AgeGenderIndex { get; set; }

    [JsonPropertyName("inactiveCategorySkip")]
    public bool InactiveCategorySkip { get; set; }

    [JsonPropertyName("hairIconEarlyExit")]
    public bool HairIconEarlyExit { get; set; }

    [JsonPropertyName("bodyTypeIndex")]
    public bool BodyTypeIndex { get; set; }

    [JsonPropertyName("cacheEnabled")]
    public bool CacheEnabled { get; set; } = true;

    [JsonPropertyName("planVersion")]
    public string? PlanVersion { get; set; }

    // Bump the JSON too. Both caches hash the original manifest bytes.
    private const int CurrentRevision = 7;

    [JsonPropertyName("simFluidityRevision")]
    public int SimFluidityRevision { get; set; } = CurrentRevision;

    [JsonPropertyName("lowLodSleepTicks")]
    public uint LowLodSleepTicks { get; set; }

    [JsonPropertyName("motiveLerp")]
    public bool MotiveLerp { get; set; }

    [JsonPropertyName("rainHail")]
    public bool RainHail { get; set; }

    [JsonPropertyName("offCameraRouteFailSkip")]
    public bool OffCameraRouteFailSkip { get; set; }

    [JsonPropertyName("houseboatHelmLeavePortFix")]
    public bool HouseboatHelmLeavePortFix { get; set; }

    [JsonPropertyName("boatTurnJigSkip")]
    public bool BoatTurnJigSkip { get; set; }

    [JsonPropertyName("lotReactionsIdleSkip")]
    public bool LotReactionsIdleSkip { get; set; }

    [JsonPropertyName("routeStormBackoff")]
    public bool RouteStormBackoff { get; set; }

    [JsonPropertyName("alarmFrameBudget")]
    public bool AlarmFrameBudget { get; set; }

    [JsonPropertyName("lowLodSleepJitter")]
    public bool LowLodSleepJitter { get; set; }

    [JsonPropertyName("routePlanStormBreaker")]
    public bool RoutePlanStormBreaker { get; set; }

    [JsonPropertyName("routeCallbackFollowerReuse")]
    public bool RouteCallbackFollowerReuse { get; set; }

    [JsonPropertyName("emptyDelayedBuffsSkip")]
    public bool EmptyDelayedBuffsSkip { get; set; }

    [JsonPropertyName("emptyOpportunitiesSkip")]
    public bool EmptyOpportunitiesSkip { get; set; }

    [JsonPropertyName("nonResidentialLotScanSkip")]
    public bool NonResidentialLotScanSkip { get; set; }

    [JsonPropertyName("boundedEnvironmentScores")]
    public bool BoundedEnvironmentScores { get; set; }

    [JsonPropertyName("alarmCatchUp")]
    public bool AlarmCatchUp { get; set; }

    [JsonPropertyName("reactionRoomShortCircuit")]
    public bool ReactionRoomShortCircuit { get; set; }

    internal bool HasWave6 => NonResidentialLotScanSkip || BoundedEnvironmentScores ||
        AlarmCatchUp || ReactionRoomShortCircuit;

    internal bool HasWave5 => RouteCallbackFollowerReuse || EmptyDelayedBuffsSkip || EmptyOpportunitiesSkip;

    internal bool HasWave4 => LowLodSleepJitter || RoutePlanStormBreaker;

    internal bool HasWave3 => RouteStormBackoff || AlarmFrameBudget;

    internal bool HasWave2 => OffCameraRouteFailSkip || HouseboatHelmLeavePortFix ||
        BoatTurnJigSkip || LotReactionsIdleSkip;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("targetAssemblies")]
    public List<string> TargetAssemblies { get; set; } = new();

    [JsonPropertyName("probes")]
    public List<ProbeDefinition> Probes { get; set; } = new();

    public static PatchManifest LoadFromBytes(byte[] jsonBytes)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        PatchManifest? manifest = JsonSerializer.Deserialize<PatchManifest>(jsonBytes, options);
        if (manifest is null)
        {
            throw new InvalidDataException("Patch manifest deserialized to null.");
        }

        if (manifest.SchemaVersion != 1)
        {
            throw new InvalidDataException($"Unsupported manifest schemaVersion: {manifest.SchemaVersion}.");
        }

        if (manifest.ForeignGameplayPolicy is not ("skip" or "verifyMethods"))
            throw new InvalidDataException("Unknown foreignGameplayPolicy.");

        // Revision 2 with offCameraRouteFailSkip could reuse the instant-return cache.
        int minimumRevision = manifest.HasWave6 ? 7 : manifest.HasWave5 ? 5 : manifest.HasWave4 ? 4 : manifest.HasWave3 || manifest.OffCameraRouteFailSkip ? 3 :
            manifest.HasWave2 ? 2 : 1;
        if (manifest.SimFluidityRevision < minimumRevision || manifest.SimFluidityRevision > CurrentRevision)
        {
            throw new InvalidDataException($"Unsupported simFluidityRevision: {manifest.SimFluidityRevision}.");
        }

        return manifest;
    }

    public static bool AssemblyNameMatches(string configuredName, string targetAssemblyName)
    {
        if (string.IsNullOrWhiteSpace(configuredName) || string.IsNullOrWhiteSpace(targetAssemblyName))
        {
            return false;
        }

        string a = NormalizeAssemblyName(configuredName);
        string b = NormalizeAssemblyName(targetAssemblyName);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeAssemblyName(string name)
    {
        string fileName = Path.GetFileName(name.Trim());
        if (fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileNameWithoutExtension(fileName);
        }
        return fileName;
    }
}
