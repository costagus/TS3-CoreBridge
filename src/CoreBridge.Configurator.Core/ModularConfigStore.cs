using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreBridge.Configurator.Core;

public enum Preset { Recommended, FastLoad, CasTesting, Minimal }

public sealed class Configuration
{
    public JsonObject Base { get; } = JsonNode.Parse("""
        {"schemaVersion":1,"enabled":true,"foreignGameplayPolicy":"skip","enabledModules":[],
         "telemetry":{"enabled":true},"cache":{"enabled":true}}
        """)!.AsObject();
    public Dictionary<string,JsonObject> Modules { get; } = new();
    public JsonObject? Legacy { get; internal set; }
    public JsonObject Options(string id) => Modules[id]["options"]!.AsObject();
    public bool Active(string id) => Base["enabledModules"]!.AsArray().Any(v => v!.GetValue<string>() == id);
    public bool Movies => Active("fastload") && Options("fastload")["skipIntroMovies"]?.GetValue<bool>() == true;

    public void Toggle(string id, bool on)
    {
        if (Active(id) == on) return;
        var ids = Base["enabledModules"]!.AsArray();
        if (!on) { ids.Remove(ids.Single(n => n!.GetValue<string>() == id)); return; }
        var options = Options(id);
        foreach (var key in options.Select(p => p.Key).ToArray())
            options[key] = key == "lowLodSleepTicks" ? JsonValue.Create(15) : JsonValue.Create(key != "skipIntroMovies");
        ids.Add(id);
    }

    public static Configuration Create(Preset preset = Preset.Recommended)
    {
        var config = new Configuration();
        foreach (var id in new[] { "simfluidity", "casindex", "fastload" })
        {
            using var stream = typeof(Configuration).Assembly.GetManifestResourceStream(id + ".json")!;
            config.Modules[id] = JsonNode.Parse(stream)!.AsObject();
        }
        config.Toggle("simfluidity", preset != Preset.Minimal);
        config.Toggle("casindex", preset == Preset.CasTesting);
        config.Toggle("fastload", preset == Preset.FastLoad);
        return config;
    }
}

public sealed class ModularConfigStore(string bin)
{
    public string BasePath => Path.Combine(bin,"CoreBridge","base.json");
    string Legacy => Path.Combine(bin,"corebridge_patches.json");
    static JsonObject Read(string path)
    {
        FileBatch.Plain(path);
        return JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
    }

    public Configuration Load()
    {
        var config = Configuration.Create();
        if (File.Exists(Legacy)) config.Legacy = Read(Legacy);
        if (File.Exists(BasePath))
        {
            var policy = Read(BasePath);
            if (policy["schemaVersion"]?.GetValue<int>() != 1 || policy["enabledModules"] is not JsonArray modules ||
                modules.Any(n => !config.Modules.ContainsKey(n!.GetValue<string>())))
                throw new InvalidDataException("Unsupported base configuration. Check the installed version.");
            foreach (var item in policy) config.Base[item.Key] = item.Value?.DeepClone();
        }
        foreach (var id in config.Modules.Keys.ToArray())
        {
            string path = Path.Combine(bin, "CoreBridge","modules",id+".json");
            if (!File.Exists(path))
            {
                if (File.Exists(BasePath) && config.Active(id)) throw new InvalidDataException($"Missing {id}.json");
                continue;
            }
            var module = Read(path);
            if (module["id"]?.GetValue<string>() != id || module["schemaVersion"]?.GetValue<int>() != 1 ||
                !JsonNode.DeepEquals(module["revision"],config.Modules[id]["revision"]) || module["options"] is not JsonObject)
                throw new InvalidDataException($"Unsupported {id} configuration. Back it up before applying a preset.");
            config.Modules[id] = module;
        }
        return config;
    }

    static Dictionary<string,byte[]> Serialize(Configuration config)
    {
        if (config.Modules.Count != 3 || config.Modules.Keys.Any(id => id is not ("simfluidity" or "casindex" or "fastload")))
            throw new InvalidDataException("Unexpected module set.");
        var settings = new JsonSerializerOptions { WriteIndented = true };
        var files = config.Modules.ToDictionary(m => Path.Combine("modules",m.Key+".json"),
            m => JsonSerializer.SerializeToUtf8Bytes(m.Value,settings));
        files["base.json"] = JsonSerializer.SerializeToUtf8Bytes(config.Base,settings);
        return files;
    }

    public void Validate(Configuration config, string patcher)
    {
        string dir = Directory.CreateTempSubdirectory("cb-resolve-").FullName;
        try
        {
            string root = Path.Combine(dir,"CoreBridge");
            Directory.CreateDirectory(Path.Combine(root,"modules"));
            FileBatch.Plain(Legacy);
            if (File.Exists(Legacy)) File.Copy(Legacy,Path.Combine(dir,Path.GetFileName(Legacy)));
            foreach (var file in Serialize(config)) File.WriteAllBytes(Path.Combine(root,file.Key),file.Value);
            var start = new ProcessStartInfo(Path.GetFullPath(patcher))
            {
                ArgumentList = { "resolve", Path.Combine(root,"base.json"), Path.Combine(dir,"plan.json") },
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            using var proc = Process.Start(start)!;
            var errors = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(30000)) { proc.Kill(true); throw new TimeoutException("Patcher validation timed out."); }
            if (proc.ExitCode != 0 || !File.Exists(Path.Combine(dir,"plan.json")))
                throw new InvalidDataException("Patcher rejected the configuration. " + errors.GetAwaiter().GetResult());
        }
        finally { Directory.Delete(dir,true); }
    }

    internal void Write(Configuration config, FileBatch batch)
    {
        foreach (var file in Serialize(config))
            batch.Put(Path.Combine(bin,"CoreBridge",file.Key),file.Value);
    }

    public void Save(Configuration config, string? patcher = null)
    {
        GameLocator.RequireClosed();
        if (patcher != null) Validate(config,patcher);
        GameLocator.RequireClosed();
        using var batch = new FileBatch();
        Write(config,batch);
        batch.Commit();
    }
}
