using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using CoreBridge.Configurator.Core;
using Microsoft.Win32;

namespace CoreBridge.Configurator;

public partial class MainWindow : Window
{
    readonly string payload = Path.Combine(AppContext.BaseDirectory,"Manual_Install");
    string Patcher => Path.Combine(payload,"Game","Bin","CoreBridge.Patcher","CoreBridge.Patcher.exe");
    Configuration config = Configuration.Create();
    Game? game;
    bool updating, valid;
    string player => PlayerPath.Text;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += Detect;
        Activated += (_,_) => { if (IsLoaded) RefreshStatus(); };
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            Message.Text = "Please review the selected folders and try again.";
            MessageBox.Show(this,error.Message,"CoreBridge",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    void RefreshStatus()
    {
        bool running = GameLocator.Running();
        bool ready = game != null && !running;
        Status.Text = (game?.Patch ?? "No game") + "   ·   " + (running ? "Game Running" : ready ? "Ready" : "Browse");
        InstallButton.IsEnabled = ready && valid && Directory.Exists(player) && File.Exists(Patcher);
        SaveButton.IsEnabled = ready && valid;
        RemoveButton.IsEnabled = ClearButton.IsEnabled = ready && Directory.Exists(player);
    }

    void Detect(object sender, RoutedEventArgs e) => Run(() =>
    {
        PlayerPath.Text = GameLocator.Player;
        LoadGame(GameLocator.Detect());
    });

    string? Browse(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    void GameBrowse(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Browse("Select The Sims 3 or Game\\Bin") is string path) LoadGame(GameLocator.Find(path));
    });

    void PlayerBrowse(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Browse("Select the player folder containing Mods or Saves") is not string path) return;
        if (game != null) _ = new InstallEngine(game,path);
        PlayerPath.Text = path;
        RefreshStatus();
        Diagnostics();
    });

    void Rescan(object sender, RoutedEventArgs e) => Run(() => LoadGame(GameLocator.Find(GamePath.Text)));

    void LoadGame(Game? found)
    {
        game = found;
        valid = false;
        GamePath.Text = Location.Text = game?.Root ?? "Choose your base game folder with Browse.";
        RefreshStatus();
        var store = game == null ? null : new ModularConfigStore(game.Bin);
        config = store?.Load() ?? Configuration.Create();
        valid = true;
        ShowOptions(store != null && File.Exists(store.BasePath) ? 4 : 0);
        Message.Text = game == null ? "Welcome! Browse for The Sims 3 to get started."
            : !Directory.Exists(player) ? "Choose an existing player folder with Browse."
            : !File.Exists(Patcher) ? "Installer payload missing. Place the current Manual_Install folder beside the app."
            : "Review the selected folders and modules. Nothing changes until you confirm.";
    }

    void ShowOptions(int index)
    {
        updating = true;
        Profiles.SelectedIndex = index;
        Sim.IsChecked = config.Active("simfluidity");
        Cas.IsChecked = config.Active("casindex");
        Fast.IsChecked = config.Active("fastload");
        Movies.IsChecked = config.Movies;
        Movies.IsEnabled = Fast.IsChecked == true && game?.IsSteamOrRetail == true;
        updating = false;
        RefreshStatus();
        Diagnostics();
        ShowConfig(this,new RoutedEventArgs());
    }

    void Diagnostics()
    {
        if (game == null) { Summary.Text = Checks.Text = "No game detected. Select a folder to scan for mods."; return; }
        var scan = EnvironmentScanner.Inspect(game,player,config.Movies);
        string native = File.Exists(Path.Combine(game.Bin,"CoreBridge.Native.asi")) ? "Native ASI present" : "Native ASI absent";
        var current = config.Base["enabledModules"]!.AsArray();
        var warning = config.Base["enabled"]?.GetValue<bool>() == false ? "Base is disabled. Choose a preset to re-enable it.\n" : "";
        if (config.Base["foreignGameplayPolicy"]?.GetValue<string>() != "skip")
            warning += "Custom foreign gameplay policy. Recommended resets it to skip.\n";
        Summary.Text = warning + $"{scan.Host}\n{native}   ·   Selected modules: {(current.Count == 0 ? "None" : string.Join(", ",current))}\n" +
            "Markers: " + (scan.Markers.Length == 0 ? "None" : string.Join(", ",scan.Markers)) + "\n" +
            string.Join("\n",scan.Notes);
        Checks.Text = scan + "\n\nPackage detection uses filenames. Renamed or merged mods may not appear here.";
    }

    void ApplyPreset(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Profiles.SelectedIndex is < 0 or > 3) return;
        Run(() => { config = Configuration.Create((Preset)Profiles.SelectedIndex); ShowOptions(Profiles.SelectedIndex); });
    }

    void Toggle(object sender, RoutedEventArgs e) => Run(() =>
    {
        config.Toggle("simfluidity",Sim.IsChecked == true);
        config.Toggle("casindex",Cas.IsChecked == true);
        config.Toggle("fastload",Fast.IsChecked == true);
        config.Options("fastload")["skipIntroMovies"] = Fast.IsChecked == true && Movies.IsChecked == true && game?.IsSteamOrRetail == true;
        ShowOptions(4);
    });

    void ShowConfig(object sender, RoutedEventArgs e) =>
        Details.Text = config.Base + "\n" + string.Join("\n",config.Modules.Values);

    bool Confirm(string action) => MessageBox.Show(this,$"{action}\n\n{game!.Bin}\n{player}",
        "TS3 CoreBridge",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes;

    void Write(bool install) => Run(() =>
    {
        if (game == null || !valid) return;
        GameLocator.RequireClosed();
        Diagnostics();
        if (config.Active("casindex") || config.Active("fastload"))
            Summary.Text += "\nExperimental modules selected. Test with a copy of your save.";
        string action = install ? "Install or update CoreBridge and write these settings?" : "Replace the modular settings?";
        if (!Confirm(action + "\n\n" + Summary.Text)) return;
        var store = new ModularConfigStore(game.Bin);
        if (install) new InstallEngine(game,player).Install(payload,config);
        else store.Save(config,File.Exists(Patcher) ? Patcher : null);
        LoadGame(game);
        Message.Text = install ? "Installation complete. Check the native log after your next start."
            : File.Exists(Patcher) ? "Configuration validated and saved." : "Configuration saved without Patcher validation.";
    });

    void Save(object sender, RoutedEventArgs e) => Write(false);
    void Install(object sender, RoutedEventArgs e) => Write(true);

    void Remove(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Confirm("Remove owned binaries and caches? Settings and modified files will stay.")) return;
        var kept = new InstallEngine(game!,player).Uninstall();
        LoadGame(game);
        Message.Text = "Uninstalled. Settings retained." + (kept.Length > 0 ? " Also kept: " + string.Join(", ",kept) : "");
    });

    void Clear(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (!Confirm("Clear CoreBridge cache files, the native log and scriptCache.package?")) return;
        new InstallEngine(game!,player).ClearCache();
        Message.Text = "Caches cleared.";
    });

    void Export(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (game == null) { Message.Text = "Select a game first."; return; }
        var dialog = new SaveFileDialog { FileName = "CoreBridge-support.txt", Filter = "Text report|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName,SupportReportBuilder.Build(game,player,HideUser.IsChecked == true),new UTF8Encoding(false));
        Message.Text = "Report saved locally. Check the log for private details before sharing.";
    });
    void Copy(object sender, RoutedEventArgs e) => Run(() =>
    {
        Clipboard.SetText(Checks.Text);
        Message.Text = "Compatibility summary copied.";
    });

    void Link(object sender, RoutedEventArgs e) => Run(() =>
        Process.Start(new ProcessStartInfo((string)((Button)sender).Tag) { UseShellExecute = true }));
}
