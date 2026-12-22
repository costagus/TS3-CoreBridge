namespace CoreBridge.Configurator.Core;

public record Scan(string Host, string[] Markers, string[] Mods, string[] Notes)
{
    public override string ToString() => string.Join("\n\n", Host,
        "Loader and ASI markers  ·  " + List(Markers), "Package names  ·  " + List(Mods), string.Join("\n\n", Notes));
    static string List(string[] items) => items.Length > 0 ? string.Join(", ", items) : "None found";
}

public static class EnvironmentScanner
{
    static readonly string[] Names = ["version.dll", "dinput8.dll", "wininet.dll", "TS3Patch.asi",
        "ApexRadiance.asi", "Sims3SettingsSetter.asi"];

    public static string[] Markers(Game game) => Names.Where(n => File.Exists(Path.Combine(game.Bin, n))).ToArray();

    public static Scan Inspect(Game game, string player, bool skipMovies)
    {
        var markers = Markers(game);
        var notes = new List<string>();
        int loaders = markers.Count(n => n.EndsWith(".dll"));
        if (loaders > 1) notes.Add("Multiple possible ASI loaders. Check that only one loads plug-ins. All will be preserved.");
        if (loaders == 0) notes.Add("No recognized loader DLL. " + (markers.Length == 0
            ? "Install will add a CoreBridge-only proxy." : "Provide one shared 32-bit ASI loader before playing."));
        if (markers.Contains("Sims3SettingsSetter.asi"))
            notes.Add("S3SS · Expected compatible — not yet live-tested. Keep a single 32-bit ASI loader. The CoreBridge proxy loads only CoreBridge.");
        if (markers.Contains("TS3Patch.asi")) notes.Add("Smooth Patch · Verify the shared loader starts both plug-ins.");
        if (markers.Contains("ApexRadiance.asi")) notes.Add("Apex Radiance · Check for overlapping frame limiters.");
        string packages = Path.Combine(player, "Mods", "Packages");
        string[] known = ["ErrorTrap", "Overwatch", "MasterController", "NoIntro", "Simler90", "Ts3Fixes"];
        var mods = new HashSet<string>();
        if (!Directory.Exists(packages)) notes.Add("Mods/Packages missing. Install will create it.");
        else
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var path in Directory.EnumerateFiles(packages, "*.package", options))
            {
                string stem = new(Path.GetFileNameWithoutExtension(path).Where(char.IsLetterOrDigit).ToArray());
                foreach (var name in known)
                    if (stem.Contains(name, StringComparison.OrdinalIgnoreCase)) mods.Add(name);
            }
        }
        if (mods.Contains("ErrorTrap")) notes.Add($"NRaas ErrorTrap · Match its build to patch {game.Patch} and your distribution.");
        if (mods.Contains("NoIntro") && skipMovies) notes.Add("NoIntro · Turn off Skip intro movies to avoid stacking overrides.");
        if (mods.Contains("Simler90") || mods.Contains("Ts3Fixes"))
            notes.Add("Simler90 / Ts3Fixes · Keep foreignGameplayPolicy set to skip. Avoid the legacy v1.2.0 ZIP. UPDATE242 Retail leaves gameplay DLLs untouched even under verifyMethods. SimFluidity gameplay patches, CAS indexes and deferred loading data are unavailable. UI and ScriptCore run separately. Coexistence has not been live-tested.");
        if (!game.IsSteamOrRetail && skipMovies) notes.Add("Movie skipping is unavailable on 1.69.");
        if (File.Exists(Path.Combine(game.Bin,"corebridge_patches.json"))) notes.Add("Legacy config present. Its master switch can disable all modules. The file will be kept.");
        return new($"{game.Host}  ·  {game.Patch}  ·  " + (game.IsSteamOrRetail ? "Live-tested host" : "Offline validation only"),
            markers, mods.Order().ToArray(), notes.ToArray());
    }
}
