using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CoreBridge.Configurator.Core;

public sealed class InstallEngine
{
    const string Proxy = "version.dll", Resource = "Resource.cfg", Package = "CoreBridge.Managed.package";
    readonly Game game;
    readonly string player, receipt;
    readonly Dictionary<string,string> targets = new();
    record Receipt(string Bin, string Player, Dictionary<string,string> Hashes);

    public InstallEngine(Game game, string player)
    {
        this.game = game;
        this.player = Path.TrimEndingDirectorySeparator(Path.GetFullPath(player));
        if (!Directory.Exists(player) || this.player == Path.GetPathRoot(this.player) ||
            this.player.Equals(game.Root,StringComparison.OrdinalIgnoreCase) ||
            this.player.StartsWith(game.Root + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            (!Path.GetFileName(this.player).Equals("The Sims 3",StringComparison.OrdinalIgnoreCase) &&
             !Directory.Exists(Path.Combine(player,"Mods")) && !Directory.Exists(Path.Combine(player,"Saves"))))
            throw new IOException("Choose your Sims 3 player folder, separate from the installation.");
        receipt = Path.Combine(game.Bin,"CoreBridge.Configurator.install.json");
        foreach (string file in new[] { "CoreBridge.Native.asi", Proxy })
            targets[file] = Path.Combine(game.Bin,file);
        foreach (string file in new[] { "CoreBridge.Patcher.exe", "CoreBridge.Patcher.dll", "CoreBridge.Patcher.deps.json",
                 "CoreBridge.Patcher.runtimeconfig.json", "Mono.Cecil.dll", "Mono.Cecil.Rocks.dll", "refs/SimIFace.dll", "refs/UI.dll" })
            targets[file] = Path.Combine(game.Bin,"CoreBridge.Patcher",file);
        targets[Resource] = Path.Combine(this.player,"Mods",Resource);
        targets[Package] = Path.Combine(this.player,"Mods","Packages",Package);
    }

    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    void Check()
    {
        GameLocator.RequireClosed();
        FileBatch.Plain(game.Bin);
        FileBatch.Plain(player);
        if (GameLocator.Find(game.Bin) != game) throw new IOException("Game folder changed. Scan again.");
    }

    Receipt? ReadReceipt()
    {
        Check();
        FileBatch.Plain(receipt);
        if (!File.Exists(receipt)) return null;
        var saved = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(receipt));
        if (saved?.Hashes == null || !game.Bin.Equals(saved.Bin,StringComparison.OrdinalIgnoreCase) ||
            !player.Equals(saved.Player,StringComparison.OrdinalIgnoreCase) || saved.Hashes.Keys.Any(k => !targets.ContainsKey(k)))
            throw new InvalidDataException("Installation record does not match these folders.");
        return saved;
    }

    public void Install(string payload, Configuration config)
    {
        var saved = ReadReceipt();
        if (File.Exists(Path.Combine(game.Bin,"CoreBridge.SimFluidity.install.json")))
            throw new IOException("Remove the legacy release with its original uninstaller first.");
        var hashes = new Dictionary<string,string>();
        var writes = new List<(string Path,byte[] Data,bool Replace)>();
        var markers = EnvironmentScanner.Markers(game);
        foreach (var (key,path) in targets)
        {
            FileBatch.Plain(path);
            bool exists = File.Exists(path);
            bool owned = exists && saved != null && saved.Hashes.TryGetValue(key,out var digest) && Hash(path) == digest;
            if (key is Proxy or Resource && exists)
            {
                if (owned) hashes[key] = saved!.Hashes[key];
                continue;
            }
            if (key == Proxy && markers.Length > 0) continue;
            if (exists && !owned) throw new IOException($"Review the existing or changed file before installing: {path}");
            string source = key switch
            {
                Proxy => Path.Combine(payload,"Optional_ASI_Loader",Proxy),
                Resource => Path.Combine(payload,Resource),
                Package => Path.Combine(payload,"Mods","Packages",Package),
                _ => Path.Combine(payload,Path.GetRelativePath(game.Root,path))
            };
            FileBatch.Plain(source);
            var data = File.ReadAllBytes(source);
            if (data.Length == 0) throw new InvalidDataException($"Empty payload file: {source}");
            hashes[key] = Convert.ToHexString(SHA256.HashData(data));
            if (!owned || hashes[key] != saved!.Hashes[key]) writes.Add((path,data,owned));
        }

        var store = new ModularConfigStore(game.Bin);
        store.Validate(config,Path.Combine(payload,"Game","Bin","CoreBridge.Patcher","CoreBridge.Patcher.exe"));
        Check();
        using var batch = new FileBatch();
        foreach (var file in writes) batch.Put(file.Path,file.Data,file.Replace);
        foreach (var (key,digest) in hashes)
            if (Hash(targets[key]) != digest) throw new IOException($"Verification failed for {key}.");
        store.Write(config,batch);
        batch.Put(receipt,JsonSerializer.SerializeToUtf8Bytes(new Receipt(game.Bin,player,hashes)),saved != null);
        batch.Commit();
    }

    public string[] Uninstall()
    {
        var saved = ReadReceipt() ?? throw new IOException("No Configurator installation record. No files removed.");
        foreach (var key in saved.Hashes.Keys) FileBatch.Plain(targets[key]);
        var preserved = new List<string>();
        foreach (var (key,hash) in saved.Hashes)
        {
            var path = targets[key];
            FileBatch.Plain(path);
            if (!File.Exists(path)) continue;
            if (Hash(path) != hash) { preserved.Add(key); continue; }
            if (key == Resource && Directory.EnumerateFiles(Path.Combine(player,"Mods"),"*.package",
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
                .Any(f => !f.Equals(targets[Package],StringComparison.OrdinalIgnoreCase) ||
                    !saved.Hashes.TryGetValue(Package,out var expected) || Hash(f) != expected))
            {
                preserved.Add(key);
                continue;
            }
            File.Delete(path);
        }
        ClearCache();
        File.Delete(receipt);
        return preserved.ToArray();
    }

    public void ClearCache()
    {
        Check();
        string cache = Path.Combine(game.Bin,"CoreBridgeCache");
        FileBatch.Plain(cache);
        string script = Path.Combine(player,"scriptCache.package");
        FileBatch.Plain(script);
        if (Directory.Exists(cache))
        {
            foreach (string file in Directory.EnumerateFiles(cache))
            {
                if (!Regex.IsMatch(Path.GetFileName(file),
                    @"\A(?:[0-9a-f]{64}_[0-9a-f]{64}\.dll|corebridge_native\.log|plan_\d+\.json|tmp_\d+_\d+\.(in|out)\.dll|\.tmp_\d+_[0-9a-f]{32}\.dll)\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                FileBatch.Plain(file);
                File.Delete(file);
            }
            if (!Directory.EnumerateFileSystemEntries(cache).Any()) Directory.Delete(cache);
        }
        File.Delete(script);
    }
}
