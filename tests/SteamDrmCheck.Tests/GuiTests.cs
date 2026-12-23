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
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "drmtest_" + Guid.NewGuid().ToString("N"));
        var state = new AppState(new Settings { Trailers = false }, dir) { NoUpdate = true };
        state.Scans.CsvPath = System.IO.Path.Combine(dir, "out.csv");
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
            G(Store.Gog, "1207664643", "The Witcher", Verdict.DrmFree, true, "uses Galaxy64.dll", "DRM-free"),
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
        Assert.Equal("check", Focused(shell));
        Press(shell, Cmd.Down);
        Assert.Equal("Connect to Steam", Focused(shell));
        Press(shell, Cmd.Up, Cmd.Up); // stays on the first tile
        Assert.Equal("check", Focused(shell));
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

    static Options AmazonLibrary(TempDir t, int games = 2)
    {
        for (int i = 0; i < games; i++)
        {
            var name = i == 1 ? "Locked Game" : $"Free Game {i}";
            if (i == 1) t.Pe($"Library/{name}/game.exe", ".text", ".bind");
            else t.Pe($"Library/{name}/game.exe", ".text");
            t.File($"Library/{name}/fuel.json", "{}");
        }
        var o = new Options { Offline = true };
        o.AmazonLibraries.Add(System.IO.Path.Combine(t.Path, "Library"));
        return o;
    }

    static async Task Until(Func<bool> done, int ms = 5000)
    {
        for (int i = 0; i < ms / 25 && !done(); i++)
        {
            await Task.Delay(25);
            Settle();
        }
        Assert.True(done());
    }

    [AvaloniaFact]
    public async Task Scan_ChecksAFakeLibraryAndShowsResults()
    {
        using var t = new TempDir();
        var (shell, state) = Start(new HomeScreen());
        state.Scans.Start(Store.Amazon, AmazonLibrary(t));
        shell.Push(new ScanScreen(Store.Amazon));
        await Until(() => shell.Current is ResultsScreen);
        Assert.Equal(2, state.Last!.Games.Count);
        Assert.Equal(Verdict.ProbablyDrmFree, state.Last.Games[0].Verdict);
        Assert.Equal(Verdict.Locked, state.Last.Games[1].Verdict);
        Assert.True(File.Exists(state.Scans.CsvPath));
        Assert.Null(state.Scans.Get(Store.Amazon));
    }

    [AvaloniaFact]
    public async Task Scan_BGoesHomeAndTheCheckKeepsRunning()
    {
        using var t = new TempDir();
        var (shell, state) = Start(new HomeScreen());
        var scan = state.Scans.Start(Store.Amazon, AmazonLibrary(t, 4));
        scan.Pause(); // hold it so it can't finish before we look
        shell.Push(new ScanScreen(Store.Amazon));
        await Until(() => scan.Status == ScanStatus.Paused && scan.Total == 4);
        Press(shell, Cmd.Back);
        Assert.IsType<HomeScreen>(shell.Current);
        Assert.Same(scan, state.Scans.Get(Store.Amazon));
        await Until(() => Shell.Tiles(shell.Current).Any(x => x.Key == "scan:Amazon"));

        scan.Resume();
        await Until(() => state.Scans.Get(Store.Amazon) == null && state.Last != null);
        Assert.Equal(4, state.Last!.Games.Count);
    }

    [AvaloniaFact]
    public void Scan_PauseResumeWithY_AndCancelOnlyAfterConfirming()
    {
        var (shell, state) = Start(new HomeScreen());
        var scan = new Scan(Store.Amazon); // not running: only its status changes
        scan.SetGames(new List<GameEntry> { new() { Store = Store.Amazon, Id = "1", Name = "One" } }, Array.Empty<Note>());
        scan.Pause();
        state.Scans.AddActive(scan);
        shell.Push(new ScanScreen(Store.Amazon));

        Press(shell, Cmd.Y);
        Assert.NotEqual(ScanStatus.Paused, scan.Status);
        Press(shell, Cmd.Y);
        Assert.Equal(ScanStatus.Paused, scan.Status);

        // Menu → Cancel → the confirmation focuses "No"; A keeps the check.
        Press(shell, Cmd.Menu);
        Assert.IsType<SideMenuScreen>(shell.Current);
        Assert.Equal("pause", Focused(shell));
        Assert.Contains(Shell.Tiles(shell.Current), x => x.Key == "pause" && x.IsFocused);
        shell.FocusTile(shell.Current, "cancel");
        Press(shell, Cmd.Accept);
        Assert.IsType<AskScreen>(shell.Current);
        Assert.Equal("no", Focused(shell));
        Press(shell, Cmd.Accept);
        Assert.Same(scan, state.Scans.Get(Store.Amazon));

        // B closes the menu, back to the check.
        Press(shell, Cmd.Back);
        Assert.IsType<ScanScreen>(shell.Current);

        // Now really cancel.
        Press(shell, Cmd.Menu);
        shell.FocusTile(shell.Current, "cancel");
        Press(shell, Cmd.Accept);
        shell.FocusTile(shell.Current, "yes");
        Press(shell, Cmd.Accept);
        Assert.Null(state.Scans.Get(Store.Amazon));
        Assert.IsType<HomeScreen>(shell.Current);
    }

    [AvaloniaFact]
    public async Task Scan_SavedAndCarriesOnAfterRestart()
    {
        using var t = new TempDir();
        var dir = System.IO.Path.Combine(t.Path, "checks");
        var o = AmazonLibrary(t, 3);

        var first = new AppState(new Settings(), dir);
        var scan = first.Scans.Start(Store.Amazon, o);
        scan.Pause();
        await Until(() => scan.Total == 3);
        // As if one game (put first) was checked before quitting.
        var firstGame = scan.Games.Single(g => g.Name == "Free Game 0");
        scan.Games.Remove(firstGame);
        scan.Games.Insert(0, firstGame);
        scan.Next = 1;
        firstGame.Verdict = Verdict.DrmFree;
        scan.Save(force: true);
        first.Scans.Cancel(Store.Steam);

        var again = new AppState(new Settings(), dir);
        again.Scans.CsvPath = System.IO.Path.Combine(t.Path, "out.csv");
        again.Scans.LoadSaved();
        var loaded = again.Scans.Get(Store.Amazon)!;
        Assert.Equal(ScanStatus.Paused, loaded.Status);
        Assert.Equal(1, loaded.Next);
        loaded.Resume();
        await Until(() => again.Scans.Get(Store.Amazon) == null);
        var done = again.Scans.LastDone(Store.Amazon)!;
        Assert.Equal(Verdict.DrmFree, done.Games.Single(g => g.Name == "Free Game 0").Verdict); // kept, not checked again
        Assert.Equal(Verdict.Locked, done.Games.Single(g => g.Name == "Locked Game").Verdict);
        Assert.Equal(Verdict.ProbablyDrmFree, done.Games.Single(g => g.Name == "Free Game 2").Verdict);

        // Results survive a restart too.
        var third = new AppState(new Settings(), dir);
        third.Scans.LoadSaved();
        Assert.Equal(3, third.Last!.Games.Count);
    }

    [AvaloniaFact]
    public async Task Scan_TwoStoresAtOnce()
    {
        using var t = new TempDir();
        t.File("Epic/Manifests/a.item", """{"AppName":"Fn","DisplayName":"Epic One","InstallLocation":"EPICDIR","CatalogNamespace":"ns","CatalogItemId":"c","bIsIncompleteInstall":false,"AppCategories":["public","games"]}""".Replace("EPICDIR", System.IO.Path.Combine(t.Path, "EpicGame").Replace("\\", "\\\\")));
        t.Pe("EpicGame/game.exe", ".text");
        var (shell, state) = Start(new HomeScreen());
        var epic = new Options { Offline = true, EpicManifests = System.IO.Path.Combine(t.Path, "Epic", "Manifests") };
        state.Scans.Start(Store.Amazon, AmazonLibrary(t, 2));
        state.Scans.Start(Store.Epic, epic);
        await Until(() => state.Scans.LastDone(Store.Amazon) != null && state.Scans.LastDone(Store.Epic) != null);
        Assert.Equal(3, state.Last!.Games.Count);
    }

    [AvaloniaFact]
    public async Task Backup_PickByPlatformAndCopy()
    {
        using var t = new TempDir();
        GameEntry G(Store st, string name, Verdict v)
        {
            t.Pe($"games/{name}/game.exe", ".text");
            return new() { Store = st, Id = name, Name = name, Verdict = v, Installed = true, Folder = System.IO.Path.Combine(t.Path, "games", name) };
        }
        var games = new List<GameEntry>
        {
            G(Store.Steam, "Free Steam", Verdict.DrmFree), G(Store.Steam, "Locked Steam", Verdict.Locked),
            G(Store.Gog, "Free Gog", Verdict.ProbablyDrmFree), G(Store.Epic, "Maybe Epic", Verdict.MaybeNeedsLauncher),
        };
        var target = System.IO.Path.Combine(t.Path, "Drive");
        var (shell, state) = Start(new HomeScreen(), st =>
        {
            st.Last = new Results(games, new(), null, DateTime.Now);
            st.Settings.BackupTarget = target;
        });
        shell.Push(new BackupScreen());
        Settle();
        var rows = Shell.Tiles(shell.Current).Where(x => x.Key.StartsWith("game:")).Select(x => x.Key).ToList();
        Assert.Equal(3, rows.Count); // the Locked game can't be a playable backup
        Assert.DoesNotContain("game:Steam:Locked Steam", rows);

        Press(shell, Cmd.NextTab); // Steam only
        Assert.Equal(new[] { "game:Steam:Free Steam" }, Shell.Tiles(shell.Current).Where(x => x.Key.StartsWith("game:")).Select(x => x.Key));
        Press(shell, Cmd.NextTab, Cmd.NextTab); // Epic → GOG
        Press(shell, Cmd.Y); // pick all shown (the GOG game)
        Press(shell, Cmd.PrevTab, Cmd.PrevTab, Cmd.PrevTab); // back to All
        shell.FocusTile(shell.Current, "game:Steam:Free Steam");
        Press(shell, Cmd.Accept); // pick one by hand
        Press(shell, Cmd.Menu); // back up
        Assert.IsType<BackupProgressScreen>(shell.Current);
        await Until(() => state.Backup is { Finished: true });
        Settle();
        Assert.Equal(2, state.Backup!.Done.Count);
        Assert.True(File.Exists(System.IO.Path.Combine(target, "Steam Game Backups", "Free Steam", "game.exe")));
        Assert.True(File.Exists(System.IO.Path.Combine(target, "GOG Game Backups", "Free Gog", "game.exe")));
        Assert.False(Directory.Exists(System.IO.Path.Combine(target, "Epic Game Backups")));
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
        shell.Push(new BackupScreen());
        shell.Current.Handle(Cmd.Y);
        Shot("15-backup");
        shell.Pop();
        shell.Push(new DetailsScreen(state.Last!.Games[3])); Shot("7-details");
        shell.Home();
        shell.Push(new SettingsScreen()); Shot("8-settings");
        shell.Replace(new UpdateScreen(state.Update!)); Shot("9-update");

        // A check with a TrailerSaver trailer behind it (needs ffmpeg + libmpv here).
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
        state.Settings.Trailers = true;
        var scan = new Scan(Store.Steam);
        scan.SetGames(Enumerable.Range(0, 310).Select(i => new GameEntry { Store = Store.Steam, Id = i == 41 ? "105600" : i.ToString(), Name = i == 41 ? "Terraria" : $"Game {i}" }).ToList(), Array.Empty<Note>());
        scan.Next = 41;
        state.Scans.AddActive(scan);
        var epicScan = new Scan(Store.Epic);
        epicScan.SetGames(new List<GameEntry> { new() { Store = Store.Epic, Id = "e", Name = "Epic One" }, new() { Store = Store.Epic, Id = "f", Name = "Epic Two" } }, Array.Empty<Note>());
        epicScan.Next = 1;
        epicScan.Pause();
        state.Scans.AddActive(epicScan);
        shell.Push(new ScanScreen(Store.Steam, SavedTrailers.Load(ts)));
        for (int i = 0; i < 40; i++) { Thread.Sleep(50); Settle(); }
        Shot("10-check-trailer");
        shell.Command(Cmd.Menu);
        for (int i = 0; i < 5; i++) { Thread.Sleep(30); Settle(); }
        Shot("11-side-menu");
        shell.FocusTile(shell.Current, "cancel");
        shell.Command(Cmd.Accept);
        Shot("12-cancel-confirm");
        shell.Home();
        Shot("13-home-checks");
        shell.Push(new StoresScreen());
        Shot("14-stores");
        shell.Home();
    }
}
