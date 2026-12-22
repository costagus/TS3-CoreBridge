using CoreBridge.Configurator.Core;
using System.Text.Json.Nodes;
using static System.IO.Path;

int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("[PASS] " + name);
    passed++;
}
void Refuses(Action action, string name)
{
    try { action(); }
    catch (Exception error) when (error is IOException or InvalidDataException) { Check(true,name); return; }
    throw new Exception("Expected rejection: " + name);
}
string root = Directory.CreateTempSubdirectory("cb-config-tests-").FullName;
string FileAt(string rel, string text = "fixture")
{
    string path = Combine(root,rel);
    Directory.CreateDirectory(GetDirectoryName(path)!);
    File.WriteAllText(path,text);
    return path;
}
try
{
    var repo = GetFullPath(Combine(AppContext.BaseDirectory,"../../../../../"));
    var built = Combine(repo,"src/CoreBridge.Patcher/bin/Release/net8.0");
    string payload = Combine(root,"Manual_Install");
    var tools = Directory.CreateDirectory(Combine(payload,"Game/Bin/CoreBridge.Patcher")).FullName;
    foreach (var file in Directory.GetFiles(built))
        if (!file.EndsWith(".pdb")) File.Copy(file,Combine(tools,GetFileName(file)));
    string patcher = Combine(tools,"CoreBridge.Patcher.exe");
    FileAt("Manual_Install/Game/Bin/CoreBridge.Patcher/refs/UI.dll");
    FileAt("Manual_Install/Game/Bin/CoreBridge.Patcher/refs/SimIFace.dll");
    FileAt("Manual_Install/Game/Bin/CoreBridge.Native.asi");
    FileAt("Manual_Install/Mods/Packages/CoreBridge.Managed.package");
    FileAt("Manual_Install/Resource.cfg");
    FileAt("Manual_Install/Optional_ASI_Loader/version.dll","proxy");

    FileAt("Game/Bin/TS3.exe");
    Check(GameLocator.Find(root)?.Patch == "1.69","EA App host");
    FileAt("Game/Bin/TS3W.exe");
    var game = GameLocator.Find(root)!;
    Check(game.Patch == "1.67" && GameLocator.Find(game.Bin) == game,"Steam bootstrapper and manual Bin");
    var sku = FileAt("Game/Bin/skuversion.txt","GameVersion = 1.69.43");
    Check(GameLocator.Find(root)?.Patch == "1.69","SKU takes precedence");
    File.Delete(sku);

    // The player tree and game root must be disjoint.
    string gameRoot = Combine(root,"Steam");
    Directory.CreateDirectory(gameRoot);
    Directory.Move(Combine(root,"Game"),Combine(gameRoot,"Game"));
    game = GameLocator.Find(gameRoot)!;
    var player = Combine(root,"Player");
    string pkg = FileAt("Player/Mods/Packages/CC/keep.package");
    string save = FileAt("Player/Saves/test.sims3/file");
    var engine = new InstallEngine(game,player);
    var store = new ModularConfigStore(game.Bin);
    string legacy = Combine(game.Bin,"corebridge_patches.json");
    File.Copy(Combine(built,"corebridge_patches.json"),legacy);
    var original = File.ReadAllBytes(legacy);
    Check(store.Load().Legacy != null,"Read legacy configuration");
    foreach (var preset in Enum.GetValues<Preset>())
    {
        var config = Configuration.Create(preset);
        store.Save(config,patcher);
        var loaded = store.Load();
        Check(loaded.Active("simfluidity") == (preset != Preset.Minimal) &&
              loaded.Active("casindex") == (preset == Preset.CasTesting) &&
              loaded.Active("fastload") == (preset == Preset.FastLoad) && !loaded.Movies &&
              loaded.Base["foreignGameplayPolicy"]!.GetValue<string>() == "skip" &&
              loaded.Options("simfluidity")["lowLodSleepTicks"]!.GetValue<int>() == (preset == Preset.Minimal ? 0 : 15) &&
              (preset != Preset.FastLoad || loaded.Options("fastload")["forceStaticLoading"]!.GetValue<bool>()) &&
              (preset != Preset.CasTesting || loaded.Options("casindex")["clothingRowReuse"]!.GetValue<bool>()),
              $"{preset} round trip and real resolve");
    }
    var configs = Directory.GetFiles(Combine(game.Bin,"CoreBridge"),"*.json",SearchOption.AllDirectories);
    Check(configs.Length == 4 && configs.All(f => File.ReadAllBytes(f)[0] == '{' && JsonNode.Parse(File.ReadAllBytes(f)) != null),
        "All four descriptors UTF-8 without BOM");
    var bad = Configuration.Create();
    bad.Modules["simfluidity"]["revision"] = 99;
    Refuses(() => store.Save(bad,patcher),"Reject stale revision");
    Check(!store.Load().Active("simfluidity"),"No publish on failed validation");
    var stable = Configuration.Create();
    string proxy = Combine(game.Bin,"version.dll");
    string asi = Combine(game.Bin,"CoreBridge.Native.asi");
    var managed = Combine(player,"Mods/Packages/CoreBridge.Managed.package");
    Check(EnvironmentScanner.Inspect(game,player,false).Notes.Any(n => n.Contains("No recognized")), "Missing loader warning");
    string obstruction = Combine(game.Bin,"CoreBridge/modules/fastload.json");
    File.Delete(obstruction);
    Directory.CreateDirectory(obstruction);
    Refuses(() => engine.Install(payload,stable),"Abort when a config target is a folder");
    Check(!File.Exists(asi) && !File.Exists(proxy) && !File.Exists(managed) &&
        JsonNode.Parse(File.ReadAllBytes(Combine(game.Bin,"CoreBridge/modules/simfluidity.json")))!["options"]!["lowLodSleepTicks"]!.GetValue<int>() == 0,
        "Rollback both payload and already-written settings");
    Directory.Delete(obstruction);
    engine.Install(payload,stable);
    Check(File.ReadAllText(proxy) == "proxy" && File.Exists(asi) && File.Exists(managed),"Clean installation");
    FileAt("Manual_Install/Game/Bin/CoreBridge.Native.asi","new build");
    engine.Install(payload,stable);
    Check(File.ReadAllText(asi) == "new build","Update owned file");
    string cache = FileAt("Steam/Game/Bin/CoreBridgeCache/" + new string('a',64) + "_" + new string('b',64) + ".dll");
    string log = FileAt("Steam/Game/Bin/CoreBridgeCache/corebridge_native.log","log " + Environment.UserName);
    string other = FileAt("Steam/Game/Bin/CoreBridgeCache/keep.txt");
    string script = FileAt("Player/scriptCache.package");
    var report = SupportReportBuilder.Build(game,player,false);
    var safe = SupportReportBuilder.Build(game,player);
    Check(report.Contains("log " + Environment.UserName) && report.Contains("casindex@4") && report.Contains("fastload@2")
        && safe.Contains("log <user>") && !safe.Contains(Environment.UserName,StringComparison.OrdinalIgnoreCase),"Report and redaction");
    engine.ClearCache();
    Check(!File.Exists(cache) && !File.Exists(script) && !File.Exists(log) && File.Exists(other) && File.Exists(pkg) && File.Exists(save),"Scoped cache cleanup");
    engine.Uninstall();
    Check(!File.Exists(proxy) && !File.Exists(asi) && !File.Exists(managed) && File.Exists(Combine(player,"Mods/Resource.cfg")),"Remove owned proxy and keep shared framework");
    engine.Install(payload,stable);
    var receipt = Combine(game.Bin,"CoreBridge.Configurator.install.json");
    var receiptBytes = File.ReadAllBytes(receipt);
    var tampered = JsonNode.Parse(receiptBytes)!;
    tampered["Hashes"]!["../save"] = "fake";
    File.WriteAllText(receipt,tampered.ToJsonString());
    Refuses(() => engine.Uninstall(),"Reject unknown receipt keys before deleting any files");
    Check(File.Exists(asi) && File.Exists(proxy) && File.Exists(managed),"Tampered receipt left payload intact");
    File.WriteAllBytes(receipt,receiptBytes);
    File.WriteAllText(proxy,"replacement");
    Check(engine.Uninstall().Contains("version.dll") && File.ReadAllText(proxy) == "replacement","Preserve replaced proxy");
    foreach (var name in new[] { "version.dll","wininet.dll","dinput8.dll","Sims3SettingsSetter.asi" })
    {
        File.Delete(proxy);
        string loader = FileAt("Steam/Game/Bin/" + name,"external");
        engine.Install(payload,stable);
        Check(File.Exists(proxy) == (name == "version.dll"),"No extra proxy with " + name);
        engine.Uninstall();
        Check(File.ReadAllText(loader) == "external","Preserve " + name);
        File.Delete(loader);
    }
    foreach (var marker in new[] { "version.dll","wininet.dll","dinput8.dll","TS3Patch.asi","ApexRadiance.asi","Sims3SettingsSetter.asi" })
        FileAt("Steam/Game/Bin/" + marker);
    foreach (var mod in new[] { "No_Intro","Simler90","TS3Fixes","NRaas_ErrorTrap","Overwatch","MasterController" })
        FileAt("Player/Mods/Packages/sub/" + mod + ".package");
    var result = EnvironmentScanner.Inspect(game,player,true);
    Check(result.Markers.Length == 6 && result.Mods.Length == 6 &&
        new[] { "Multiple","S3SS","NoIntro","Simler90","ErrorTrap" }.All(t => result.Notes.Any(n => n.Contains(t))),"Loader and package compatibility matrix");
    Check(!EnvironmentScanner.Inspect(game,player,false).Notes.Any(n => n.Contains("NoIntro")),"NoIntro warning requires active skip");
    File.WriteAllText(asi,"unknown");
    Refuses(() => engine.Install(payload,stable),"Protect unowned files");
    Check(original.SequenceEqual(File.ReadAllBytes(legacy)) && File.Exists(save) && File.Exists(pkg),"Legacy JSON, save and CC intact");
    Console.WriteLine($"{passed}/{passed} PASS");
}
finally { Directory.Delete(root,true); }
