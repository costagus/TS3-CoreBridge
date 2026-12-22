using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CoreBridge.Configurator.Core;

public record Game(string Bin, string Host)
{
    public bool IsSteamOrRetail => Host == "TS3W.exe";
    public string Patch => IsSteamOrRetail ? "1.67" : "1.69";
    public string Root => Path.GetFullPath(Path.Combine(Bin, "../.."));
}

public static class GameLocator
{
    public static string Player => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "Electronic Arts", "The Sims 3");

    public static Game? Find(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string bin = root.EndsWith(Path.DirectorySeparatorChar + Path.Combine("Game","Bin"), StringComparison.OrdinalIgnoreCase)
            ? root : Path.Combine(root, "Game", "Bin");
        string sku = Path.Combine(bin, "skuversion.txt");
        bool ea = File.Exists(sku) && File.ReadLines(sku).Any(l => Regex.IsMatch(l, @"^\s*GameVersion\s*=\s*1\.69\."));
        if (!ea && File.Exists(Path.Combine(bin, "TS3W.exe"))) return new(bin, "TS3W.exe");
        return File.Exists(Path.Combine(bin, "TS3.exe")) ? new(bin, "TS3.exe") : null;
    }

    public static Game? Detect()
    {
        if (!OperatingSystem.IsWindows()) return null;
        List<string> roots = [@"C:\Games\The Sims 3"];
        List<string> steam = [];
        foreach (var dir in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            var path = Environment.GetFolderPath(dir);
            foreach (var publisher in new[] { "Electronic Arts", "Origin Games", "EA Games" })
                roots.Add(Path.Combine(path, publisher, "The Sims 3"));
            steam.Add(Path.Combine(path, "Steam"));
        }
        foreach (var hive in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\", @"HKEY_CURRENT_USER\SOFTWARE\" })
        foreach (var key in new[] { @"Sims\The Sims 3", @"Electronic Arts\Sims\The Sims 3", @"EA Games\The Sims 3",
                     @"Microsoft\Windows\CurrentVersion\Uninstall\Steam App 47890", @"Valve\Steam" })
        foreach (var name in new[] { "Install Dir", "InstallDir", "InstallLocation", "SteamPath", "InstallPath" })
        {
            try
            {
                if (Registry.GetValue(hive + key, name, null) is string path && Path.IsPathFullyQualified(path))
                    (key == @"Valve\Steam" ? steam : roots).Add(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        foreach (string dir in steam.Distinct())
        {
            const string common = @"steamapps\common\The Sims 3";
            roots.Add(Path.Combine(dir, common));
            string file = Path.Combine(dir, "steamapps", "libraryfolders.vdf");
            try
            {
                if (File.Exists(file))
                    foreach (Match m in Regex.Matches(File.ReadAllText(file), """(?m)^\s*"(?:path|\d+)"\s+"([A-Za-z]:[^"]+)"""))
                        roots.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), common));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var candidate in roots.Distinct())
        {
            try { if (Find(candidate) is Game game) return game; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    public static bool Running()
    {
        foreach (var name in new[] { "TS3", "TS3W", "Sims3Launcher", "Sims3LauncherW" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var p in processes) p.Dispose();
            if (processes.Length != 0) return true;
        }
        return false;
    }

    public static void RequireClosed()
    {
        if (Running()) throw new IOException("Close The Sims 3 and the launcher first.");
    }
}
