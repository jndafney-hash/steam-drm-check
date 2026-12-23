using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;

namespace SteamDrmCheck.Gui;

/// <summary>Results of the last check.</summary>
public sealed record Results(List<GameEntry> Games, List<Note> Notes, string? CsvPath, DateTime When);

/// <summary>What the screens share: settings, the Steam connection, updates, results.</summary>
public sealed class AppState : IDisposable
{
    public Settings Settings { get; }
    public HttpClient Http { get; } = Program.NewHttpClient();
    public Cache Cache { get; } = new(Checker.CachePath);
    public Online Online { get; }
    public SteamLogin Login { get; }
    public bool NoUpdate { get; init; }

    /// <summary>Current Steam connection (with ToSave already done), or null.</summary>
    public Connection? Steam { get; set; }
    public int? OwnedCount { get; set; }
    public string? SteamProblem { get; set; }
    public bool StartupDone { get; internal set; }

    public Updater.Info? Update { get; set; }
    public ScanManager Scans { get; }

    /// <summary>The backup copying now (or finished and not looked at yet).</summary>
    public BackupJob? Backup { get; set; }

    Results? _sample;

    /// <summary>The latest results of every store (tests can set sample results).</summary>
    public Results? Last
    {
        get => _sample ?? Scans.Combined();
        set => _sample = value;
    }

    /// <summary>Raised (on the UI thread) when background startup work changes something.</summary>
    public event Action? Changed;

    public AppState(Settings settings, string? checksDir = null)
    {
        Settings = settings;
        Scans = new ScanManager(this, checksDir ?? ScanManager.DefaultDir);
        Online = new Online(Http, Cache);
        Login = new SteamLogin(Http);
    }

    string? _steamPath;
    bool _steamPathKnown;

    public string? SteamPath
    {
        get
        {
            if (!_steamPathKnown) { _steamPath = SteamSource.Find(); _steamPathKnown = true; }
            return _steamPath;
        }
    }

    public string? LocalSteamId => SteamPath != null ? SteamSource.SteamId(SteamPath) : null;

    /// <summary>Reconnects a saved Steam login and checks for updates, in the background.</summary>
    public async Task StartAsync()
    {
        Updater.CleanUp();
        var tasks = new List<Task>();
        if (Settings.Steam && !Settings.Offline) tasks.Add(ConnectSavedAsync());
        if (!NoUpdate && !Settings.Offline) tasks.Add(CheckUpdateAsync());
        await Task.WhenAll(tasks);
        StartupDone = true;
        Notify();
    }

    public async Task ConnectSavedAsync()
    {
        try
        {
            var (conn, problem) = await SteamConnector.AutomaticAsync(new Options(), Login, LocalSteamId);
            Steam = conn;
            SteamProblem = problem;
        }
        catch (Exception e)
        {
            SteamProblem = e.Message;
        }
        Notify();
    }

    public async Task CheckUpdateAsync()
    {
        try { Update = await Updater.NewerAsync(Http); }
        catch (Exception) { /* offline or GitHub down: try next time */ }
        Notify();
    }

    public void Notify() => Dispatcher.UIThread.Post(() => Changed?.Invoke());

    public string SteamStatus =>
        Steam == null
            ? "Not connected: only installed Steam games are checked."
            : $"Connected{(Steam.Account != "" ? " as " + Steam.Account : "")} with {(Steam.IsQr ? "QR sign-in" : "an API key")}" +
              (OwnedCount is { } n ? $" ({n} games)" : "") + ".";

    public void Dispose()
    {
        Scans.SaveAll();
        Cache.Save();
        Http.Dispose();
    }
}

public sealed class GuiApp : Application
{
    internal static bool NoUpdate;

    public override void Initialize()
    {
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var state = new AppState(Settings.Load()) { NoUpdate = NoUpdate };
            state.Scans.LoadSaved();
            var shell = new Shell(state) { WindowState = WindowState.FullScreen };
            shell.Push(new HomeScreen());
            shell.StartGamepad();
            desktop.MainWindow = shell;
            desktop.Exit += (_, _) => state.Dispose();
            _ = state.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<GuiApp>().UsePlatformDetect().WithInterFont().LogToTrace();

    public static int Run(bool noUpdate)
    {
        NoUpdate = noUpdate;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnMainWindowClose);
    }

    public static void Quit()
    {
        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
    }
}
