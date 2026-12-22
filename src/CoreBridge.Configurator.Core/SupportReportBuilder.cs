using System.Text;
using System.Text.RegularExpressions;

namespace CoreBridge.Configurator.Core;

public static class SupportReportBuilder
{
    public static string Build(Game game, string player, bool hideUser = true)
    {
        var store = new ModularConfigStore(game.Bin);
        var result = new StringBuilder("TS3 CoreBridge Configurator 2\n");
        result.AppendLine(game.Bin).AppendLine(player);
        bool movies = false;
        try
        {
            var config = store.Load();
            movies = config.Movies;
            result.AppendLine(File.Exists(store.BasePath) ? "Installed base" : "No base.json. Suggested defaults below");
            result.AppendLine(config.Base.ToJsonString());
            foreach (var (id,module) in config.Modules)
                result.AppendLine($"{id}@{module["revision"]}   enabled={config.Active(id)}   {config.Options(id)}");
            if (config.Legacy != null) result.AppendLine($"Legacy master switch = {config.Legacy["enabled"]}");
        }
        catch (Exception ex) { result.AppendLine("Configuration error: " + ex.Message); }
        result.AppendLine(EnvironmentScanner.Inspect(game,player,movies).ToString());
        string log = Path.Combine(game.Bin,"CoreBridgeCache","corebridge_native.log");
        FileBatch.Plain(log);
        result.AppendLine("\nNative log · last 30 lines");
        if (File.Exists(log))
        {
            using var file = File.Open(log,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > 65536) file.Seek(-65536,SeekOrigin.End);
            using var reader = new StreamReader(file);
            if (file.Position > 0) reader.ReadLine();
            result.AppendLine(string.Join("\n",reader.ReadToEnd().TrimEnd().Split('\n').TakeLast(30)));
        }
        else result.AppendLine("No log found.");
        var text = result.ToString();
        if (!hideUser) return text;
        return Regex.Replace(text, @"(?i)([\\/]Users[\\/])[^\\/\r\n]+", "$1<user>")
            .Replace(Environment.UserName,"<user>",StringComparison.OrdinalIgnoreCase);
    }
}
