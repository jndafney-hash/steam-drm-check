using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SteamDrmCheck.Gui;

[assembly: AvaloniaTestApplication(typeof(SteamDrmCheck.Tests.TestApp))]

namespace SteamDrmCheck.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<GuiApp>().UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public class GuiTests
{
    static (Shell shell, AppState state) Start(Screen first, Action<AppState>? setup = null)
    {
        var state = new AppState(new Settings()) { NoUpdate = true };
        state.StartupDone = true;
        setup?.Invoke(state);
        var shell = new Shell(state);
        shell.Show();
        shell.Push(first);
        Settle();
        return (shell, state);
    }

    static void Settle()
    {
        for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
    }

    static string? Focused(Shell s) => s.FocusedTile?.Key;

    static void Press(Shell s, params Cmd[] cmds)
    {
        foreach (var c in cmds)
        {
            s.Command(c);
            Settle();
        }
    }

    public static Results SampleResults()
    {
        GameEntry G(Store st, string id, string name, Verdict v, bool inst, string ev = "", string wiki = "", string store = "") =>
            new() { Store = st, Id = id, Name = name, Verdict = v, Installed = inst, Evidence = ev, WikiDrm = wiki, StoreDrm = store,
                    Folder = inst ? $@"D:\SteamLibrary\steamapps\common\{name}" : null };
        var games = new List<GameEntry>
        {
            G(Store.Steam, "105600", "Terraria", Verdict.DrmFree, true, "uses steam_api.dll", "DRM-free (DRM-free when launched from its installation folder.)"),
            G(Store.Epic, "Cool", "Cool Epic Game", Verdict.ProbablyDrmFree, true, "no Epic DRM found in the files"),
            G(Store.Amazon, "Free", "Free Amazon Game", Verdict.ProbablyDrmFree, true, "no Amazon DRM found in the files"),
            G(Store.Epic, "Eos", "Online Shooter", Verdict.MaybeNeedsLauncher, true, "uses EOSSDK-Win64-Shipping.dll"),
            G(Store.Steam, "200", "Indie Platformer", Verdict.ProbablyNeedsLauncher, true, "uses steam_api64.dll"),
            G(Store.Amazon, "Prime", "Prime Gaming Title", Verdict.ProbablyNeedsLauncher, true, "uses FuelSDK_x64.dll (Amazon's ownership check)"),
            G(Store.Steam, "990080", "Hogwarts Legacy", Verdict.NeedsLauncher, false, "not installed", "", "Denuvo Anti-Tampering"),
            G(Store.Steam, "100", "Old Shooter", Verdict.Locked, true, @"Steam DRM wrapper in: bin\game.exe"),
            G(Store.Steam, "400", "Portal", Verdict.Unknown, false, "not installed"),
        };
        return new Results(games, new List<Note> { new("Not connected to Steam: only installed Steam games were checked. Connect on the home screen to include the rest.") },
            @"C:\Users\you\Desktop\drm_check.csv", new DateTime(2026, 12, 23, 18, 5, 0));
    }

    [AvaloniaFact]
    public void Home_ControllerMovesFocusAndBackRestoresIt()
    {
        var (shell, _) = Start(new HomeScreen());
        Assert.Equal("Check my games", Focused(shell));
        Press(shell, Cmd.Down);
        Assert.Equal("Connect to Steam", Focused(shell));
        Press(shell, Cmd.Up, Cmd.Up); // stays on the first tile
        Assert.Equal("Check my games", Focused(shell));
        Press(shell, Cmd.Down, Cmd.Accept);
        Assert.IsType<ConnectScreen>(shell.Current);
        Press(shell, Cmd.Back);
        Assert.IsType<HomeScreen>(shell.Current);
        Assert.Equal("Connect to Steam", Focused(shell));
    }

    [AvaloniaFact]
    public void Results_TabsRowsAndDetails()
    {
        var (shell, _) = Start(new HomeScreen(), st => st.Last = SampleResults());
        shell.Push(new ResultsScreen());
        Settle();
        Assert.Equal("game:Steam:105600", Focused(shell));
        Press(shell, Cmd.Down);
        Assert.Equal("game:Epic:Cool", Focused(shell));
        Press(shell, Cmd.NextTab, Cmd.NextTab); // "Needs launcher"
        Assert.Equal("game:Epic:Eos", Focused(shell));
        Press(shell, Cmd.Accept);
        Assert.IsType<DetailsScreen>(shell.Current);
        Press(shell, Cmd.Back);
        Assert.IsType<ResultsScreen>(shell.Current);
        Press(shell, Cmd.PrevTab, Cmd.PrevTab, Cmd.PrevTab); // wraps round to "Unknown"
        Assert.Equal("game:Steam:400", Focused(shell));
        Press(shell, Cmd.Back);
        Assert.IsType<HomeScreen>(shell.Current);
    }

    [AvaloniaFact]
    public void Keypad_TypeDeleteValidateDone()
    {
        string? result = null;
        var (shell, _) = Start(new KeypadScreen("Key", "note", "0123456789ABCDEF", 4, mask: true,
            k => k.Length == 4 ? null : "need 4", k => result = k));
        Assert.Equal("key:0", Focused(shell));
        Press(shell, Cmd.Accept, Cmd.Right, Cmd.Accept); // 0, 1
        shell.Current.OnText("fz9"); // F and 9 (z ignored)
        Settle();
        Press(shell, Cmd.X); // delete the 9
        var done = Shell.Tiles(shell.Current).First(t => t.Key == "Done");
        done.Activate();
        Settle();
        Assert.Null(result); // only 3 characters: validation error
        shell.Current.OnText("a");
        Settle();
        Shell.Tiles(shell.Current).First(t => t.Key == "Done").Activate();
        Assert.Equal("01FA", result);
    }

    [AvaloniaFact]
    public void Settings_TogglesWithA()
    {
        var (shell, state) = Start(new HomeScreen());
        shell.Push(new SettingsScreen());
        Settle();
        Assert.Equal("Steam games", Focused(shell));
        Press(shell, Cmd.Down, Cmd.Accept);
        Assert.False(state.Settings.Epic);
        Press(shell, Cmd.Accept);
        Assert.True(state.Settings.Epic);
    }

    [AvaloniaFact]
    public async Task Progress_ChecksAFakeLibraryAndShowsResults()
    {
        using var t = new TempDir();
        t.Pe("Library/Free Game/game.exe", ".text");
        t.File("Library/Free Game/fuel.json", "{}");
        t.Pe("Library/Locked Game/game.exe", ".text", ".bind");
        t.File("Library/Locked Game/fuel.json", "{}");
        var o = new Options { Offline = true, OutFile = System.IO.Path.Combine(t.Path, "out.csv") };
        o.Stores.Clear();
        o.Stores.Add(Store.Amazon);
        o.AmazonLibraries.Add(System.IO.Path.Combine(t.Path, "Library"));

        var (shell, state) = Start(new HomeScreen());
        shell.Push(new ProgressScreen(o));
        for (int i = 0; i < 100 && shell.Current is ProgressScreen; i++)
        {
            await Task.Delay(50);
            Settle();
        }
        Assert.IsType<ResultsScreen>(shell.Current);
        Assert.Equal(2, state.Last!.Games.Count);
        Assert.Equal(Verdict.ProbablyDrmFree, state.Last.Games[0].Verdict);
        Assert.Equal(Verdict.Locked, state.Last.Games[1].Verdict);
        Assert.True(File.Exists(o.OutFile));
    }

    /// <summary>Writes PNGs of every screen when SCREENSHOT_DIR is set (for checking the look).</summary>
    [AvaloniaFact]
    public void Screenshots()
    {
        var dir = Environment.GetEnvironmentVariable("SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var (shell, state) = Start(new HomeScreen(), st =>
        {
            st.Last = SampleResults();
            st.Update = new Updater.Info(7, "https://github.com/x", "00");
        });
        void Shot(string name)
        {
            Settle();
            shell.CaptureRenderedFrame()!.Save(Path.Combine(dir, name + ".png"));
        }
        Shot("1-home");
        shell.Push(new ConnectScreen()); Shot("2-connect");
        shell.Push(new QrScreen(new SteamLogin.QrSession { ClientId = "1", RequestId = "r", ChallengeUrl = "https://s.team/q/1/1234567890123456789", Interval = TimeSpan.FromSeconds(5) }));
        Shot("3-qr");
        shell.Pop();
        shell.Push(new KeypadScreen("Enter your Steam API key", SteamConnector.KeySecurityNote + " Create it at steamcommunity.com/dev/apikey, then type it here or use Paste.",
            "0123456789ABCDEF", 32, true, _ => null, _ => { }));
        shell.Current.OnText("3F2A9C");
        Shot("4-keypad");
        shell.Replace(new AskScreen("Remember your key on this PC?", SteamConnector.RememberNote, "Yes, remember", "No, just this time", _ => { }));
        Shot("5-remember");
        shell.Home();
        shell.Push(new ResultsScreen()); Shot("6-results");
        shell.Push(new DetailsScreen(state.Last!.Games[3])); Shot("7-details");
        shell.Home();
        shell.Push(new SettingsScreen()); Shot("8-settings");
        shell.Replace(new UpdateScreen(state.Update!)); Shot("9-update");

        // Progress with a TrailerSaver trailer behind it (needs ffmpeg + libmpv here).
        var ts = Path.Combine(dir, "trailersaver");
        Directory.CreateDirectory(Path.Combine(ts, "offline_trailers", "t1"));
        var clip = Path.Combine(ts, "offline_trailers", "t1", "video.mp4");
        try
        {
            using var ff = System.Diagnostics.Process.Start("ffmpeg", $"-y -loglevel error -f lavfi -i mandelbrot=size=1280x720:rate=30 -t 3 -pix_fmt yuv420p \"{clip}\"");
            ff.WaitForExit();
        }
        catch (Exception) { return; }
        File.WriteAllText(Path.Combine(ts, "offline_trailers", "index.json"),
            "[{\"key\":\"steam:105600\",\"title\":\"Terraria\",\"folder\":\"t1\",\"entry\":\"video.mp4\"}]");
        shell.Home();
        var progress = new ProgressScreen(new Options(), SavedTrailers.Load(ts), run: false);
        shell.Push(progress);
        Settle();
        progress.ShowGame(41, 310, new GameEntry { Store = Store.Steam, Id = "105600", Name = "Terraria" });
        for (int i = 0; i < 40; i++) { Thread.Sleep(50); Settle(); }
        Shot("10-progress-trailer");
        shell.Home();
    }
}
