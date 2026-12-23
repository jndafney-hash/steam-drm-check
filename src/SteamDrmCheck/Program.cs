using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace SteamDrmCheck;

public static class Program
{
    /// <summary>True in the full-screen app: console messages go nowhere.</summary>
    public static bool Quiet;

    [STAThread]
    public static int Main(string[] args)
    {
        // Full-screen app unless a real option is given. "--no-update" alone (how an
        // older version restarts itself after updating) still means the full-screen app.
        if (UseGui(args))
        {
            Quiet = true;
            return Gui.GuiApp.Run(noUpdate: args.Any(a => Options.Normalize(a) == "noupdate"));
        }
        WinConsole.Ensure();
        return ConsoleMainAsync(args).GetAwaiter().GetResult();
    }

    public static bool UseGui(string[] args) =>
        args.Any(a => Options.Normalize(a) == "gui") ||
        args.All(a => Options.Normalize(a) is "noupdate");

    public static HttpClient NewHttpClient()
    {
        var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SteamDrmCheck/{Updater.CurrentBuild} (personal library check)");
        return http;
    }

    static async Task<int> ConsoleMainAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Options o;
        try
        {
            o = Options.Parse(args);
        }
        catch (ArgumentException e)
        {
            Error(e.Message);
            Console.WriteLine(Options.Usage);
            return 2;
        }
        if (o.Help)
        {
            Console.WriteLine(Options.Usage);
            return 0;
        }
        o.SteamPath = Full(o.SteamPath);
        o.EpicManifests = Full(o.EpicManifests);
        o.AmazonLibraries = o.AmazonLibraries.Select(a => Full(a)!).ToList();
        o.GogLibraries = o.GogLibraries.Select(a => Full(a)!).ToList();
        o.OutFile = Full(o.OutFile);

        var interactive = !Console.IsInputRedirected;
        if (o.Forget)
        {
            Console.WriteLine(SavedLogin.Forget()
                ? "Removed the saved Steam login from this PC. (A QR sign-in also shows in your Steam account's authorized devices; you can remove it there too.)"
                : "There was no saved Steam login.");
            return 0;
        }
        var build = Updater.CurrentBuild;
        Console.WriteLine($"Steam DRM Check {(build > 0 ? "version " + build : "(local build)")}");
        Updater.CleanUp();

        using var http = NewHttpClient();
        if (!o.NoUpdate && !o.Offline)
        {
            var code = await Updater.ConsoleCheckAsync(http, args, interactive);
            if (code != null) return code.Value; // the updated copy ran (and paused) itself
        }

        int rc;
        try
        {
            rc = await RunAsync(o, http, interactive);
        }
        catch (Exception e)
        {
            Error("Something went wrong: " + e.Message);
            rc = 1;
        }
        if (interactive && !o.NoPause)
        {
            Console.WriteLine();
            Console.Write("Press Enter to close.");
            Console.ReadLine();
        }
        return rc;
    }

    static async Task<int> RunAsync(Options o, HttpClient http, bool interactive)
    {
        var cache = new Cache(Checker.CachePath);
        Console.CancelKeyPress += (_, _) => cache.Save();
        var online = new Online(http, cache);

        var found = Checker.FindInstalled(o);
        foreach (var n in found.Notes)
            if (n.IsWarning) Warn(n.Text); else Console.WriteLine(n.Text);
        var games = found.Games;

        if (o.Stores.Contains(Store.Steam) && !o.InstalledOnly && !o.Offline)
            games = await AddOwnedSteamGamesAsync(o, online, http, found.SteamPath, games, interactive);

        if (games.Count == 0)
        {
            Warn("No games found.");
            return 1;
        }

        Console.WriteLine($"Checking {games.Count} games...");
        if (!o.Offline) Console.WriteLine("The first run looks each game up online (a few seconds per game); later runs use the saved answers.");
        var showProgress = !Console.IsOutputRedirected;
        await Checker.CheckAsync(games, o.Offline, online, cache, (i, g) =>
        {
            if (showProgress && i < games.Count)
                Console.Write("\r" + Fit($"[{i + 1}/{games.Count}] {Labels.StoreName(g.Store)}: {g.Name}", 78).PadRight(78));
        });
        if (showProgress) Console.Write("\r" + new string(' ', 78) + "\r");

        var sorted = Checker.Sorted(games);
        Output.PrintTable(sorted, showOnline: !o.Offline);
        Console.WriteLine();
        foreach (var grp in sorted.GroupBy(g => Labels.Verdict(g.Verdict, g.Store)))
            Console.WriteLine($"  {grp.Key,-24} {grp.Count()}");

        var outFile = o.OutFile ?? Checker.DefaultCsvPath();
        try
        {
            Output.WriteCsv(outFile, sorted);
            Console.WriteLine($"\nSaved the full list (with evidence and folders) to: {outFile}");
        }
        catch (Exception e)
        {
            Warn($"Couldn't save {outFile}: {e.Message}");
        }
        Console.WriteLine("\"Probably\" and \"Maybe\" are guesses from the files. To be sure, close the launcher and start the game's .exe yourself.");
        return 0;
    }

    static async Task<List<GameEntry>> AddOwnedSteamGamesAsync(Options o, Online online, HttpClient http, string? steam, List<GameEntry> games, bool interactive)
    {
        var login = new SteamLogin(http);
        var localId = SteamConnector.LocalSteamId(o, steam);
        var useSaved = o.Login == null;
        while (true)
        {
            Connection? conn = null;
            if (useSaved)
            {
                var (auto, problem) = await SteamConnector.AutomaticAsync(o, login, localId);
                if (problem != null) Warn(problem);
                conn = auto;
                if (conn?.FromSaved == true)
                    Console.WriteLine(conn.IsQr ? $"Signed in to Steam{As(conn.Account)} (saved QR sign-in)." : "Using your saved Steam API key.");
            }
            useSaved = false;
            if (conn == null && interactive) conn = await AskConnectionAsync(o, login, localId);
            if (conn == null)
            {
                Console.WriteLine("Checking installed Steam games only.");
                return games;
            }
            try
            {
                var owned = await SteamConnector.OwnedGamesAsync(online, conn);
                if (owned.Count == 0)
                {
                    Warn(SteamConnector.EmptyLibraryHint);
                    return games;
                }
                if (conn.ToSave != null) Console.WriteLine("Saved (encrypted). Run with --forget to remove it.");
                Console.WriteLine($"Steam account {conn.SteamId} owns {owned.Count} games.");
                return Checker.MergeOwned(games, owned);
            }
            catch (Exception e)
            {
                Warn($"Couldn't get your owned Steam games: {e.Message}");
                if (conn.IsQr) Warn("Steam may not share the games list with this kind of sign-in. Try the API key option instead.");
                if (e is not SteamRefusedException || !interactive || o.ApiKey != null) return games;
                if (conn.FromSaved) Warn("Removed the saved Steam login that didn't work.");
                o.Login = null; // back to the menu
            }
        }
    }

    static string As(string account) => account != "" ? " as " + account : "";

    static async Task<Connection?> AskConnectionAsync(Options o, SteamLogin login, string? localId)
    {
        while (true)
        {
            var choice = o.Login;
            o.Login = null;
            if (choice == null)
            {
                Console.WriteLine();
                Console.WriteLine("To include Steam games you haven't installed, connect to Steam:");
                Console.WriteLine("  1) Scan a QR code with the Steam app (easiest)");
                Console.WriteLine("  2) Paste a Steam Web API key");
                Console.WriteLine("  Enter) Skip: check installed games only");
                Console.Write("Choose 1, 2 or Enter: ");
                choice = Console.ReadLine()?.Trim() switch { "1" => "qr", "2" => "key", _ => null };
                if (choice == null) return null;
            }
            var conn = choice == "qr" ? await QrSignInAsync(login) : KeyFromUser(localId);
            if (conn != null) return conn;
        }
    }

    static async Task<Connection?> QrSignInAsync(SteamLogin login)
    {
        Console.WriteLine();
        Note("Security: " + SteamConnector.QrSecurityNote + " End it any time with --forget, or by removing " +
             "\"Steam DRM Check\" from the authorized devices in your Steam account settings.");
        SteamLogin.QrSession session;
        try
        {
            session = await login.BeginQrAsync();
        }
        catch (Exception e)
        {
            Warn($"Couldn't start the QR sign-in ({e.Message}). Try the API key option instead.");
            return null;
        }

        var shown = "";
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            if (session.ChallengeUrl != shown)
            {
                shown = session.ChallengeUrl;
                Console.WriteLine();
                QrConsole.Print(shown);
                Console.WriteLine();
                Console.WriteLine("In the Steam app on your phone: tap the Steam Guard shield, then \"Scan a QR code\".");
                Console.WriteLine("Waiting for you to approve it... (Ctrl+C to cancel)");
            }
            await Task.Delay(session.Interval);
            SteamLogin.Approved? ok;
            try
            {
                ok = await login.PollAsync(session);
            }
            catch (Exception e)
            {
                Warn($"QR sign-in stopped: {e.Message}.");
                return null;
            }
            if (ok == null) continue;

            var id = SteamLogin.SteamIdFromToken(ok.AccessToken) ?? SteamLogin.SteamIdFromToken(ok.RefreshToken);
            if (id == null)
            {
                Warn("Signed in, but couldn't read your SteamID from Steam's answer.");
                return null;
            }
            Info($"Signed in{As(ok.Account)}.");
            var save = AskRemember("this sign-in") ? new SavedLogin(SavedLogin.QrSignIn, ok.RefreshToken, id, ok.Account) : null;
            return new Connection("access_token", ok.AccessToken, id, ok.Account, save, false);
        }
        Warn("The QR code wasn't scanned in time.");
        return null;
    }

    static Connection? KeyFromUser(string? localId)
    {
        Console.WriteLine();
        Note(SteamConnector.KeySecurityNote + " Get one at https://steamcommunity.com/dev/apikey (any domain name works, e.g. localhost).");
        Console.Write("Paste your key (Enter to go back): ");
        var key = ReadSecret().Trim();
        if (key == "") return null;
        var id = localId ?? AskSteamId();
        if (id == null) return null;
        var save = AskRemember("your key") ? new SavedLogin(SavedLogin.ApiKey, key, id, "") : null;
        return new Connection("key", key, id, "", save, false);
    }

    static bool AskRemember(string what)
    {
        if (!SavedLogin.CanRemember) return false;
        Console.Write($"Remember {what} on this PC? It's saved encrypted so only your Windows account can read it. [Y/n] ");
        var a = Console.ReadLine()?.Trim();
        return string.IsNullOrEmpty(a) || a.StartsWith("y", StringComparison.OrdinalIgnoreCase);
    }

    static string? AskSteamId()
    {
        Console.Write("Your SteamID64 (17 digits, see your Steam profile's URL; Enter to skip): ");
        var id = Console.ReadLine()?.Trim();
        return IsSteamId(id) ? id : null;
    }

    public static bool IsSteamId(string? id) => id is { Length: 17 } && id.All(char.IsDigit) && id.StartsWith("7656");

    static string? Full(string? path) => string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path);

    static string ReadSecret()
    {
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0) { sb.Length--; Console.Write("\b \b"); }
                continue;
            }
            if (!char.IsControl(k.KeyChar)) { sb.Append(k.KeyChar); Console.Write('*'); }
        }
        Console.WriteLine();
        return sb.ToString();
    }

    internal static string Fit(string s, int width) => s.Length <= width ? s : s[..(width - 3)] + "...";

    /// <summary>Short explanatory text (security notes), in grey.</summary>
    public static void Note(string msg) => Colored(msg, ConsoleColor.DarkGray);
    public static void Info(string msg) => Colored(msg, ConsoleColor.Green);
    public static void Warn(string msg) => Colored(msg, ConsoleColor.Yellow);
    public static void Error(string msg) => Colored(msg, ConsoleColor.Red);

    static void Colored(string msg, ConsoleColor c)
    {
        if (Quiet) return;
        if (!Console.IsOutputRedirected) Console.Write("\r" + new string(' ', 78) + "\r");
        var old = Console.ForegroundColor;
        Console.ForegroundColor = c;
        Console.WriteLine(msg);
        Console.ForegroundColor = old;
    }
}

/// <summary>
/// The exe is a Windows GUI program (no console window when double-clicked in Xbox mode).
/// Console mode opens its own console window unless output is redirected to a file or pipe.
/// </summary>
static class WinConsole
{
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern bool AllocConsole();
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);

    public static void Ensure()
    {
        if (!OperatingSystem.IsWindows() || GetConsoleWindow() != IntPtr.Zero) return;
        var output = GetStdHandle(-11);
        if (output != IntPtr.Zero && output != new IntPtr(-1)) return; // redirected
        AllocConsole();
    }
}
