using System.Net;
using System.Text;

namespace SteamDrmCheck;

public static class Program
{
    public static async Task<int> Main(string[] args)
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

        using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"SteamDrmCheck/{build} (personal library check)");

        if (!o.NoUpdate && !o.Offline)
        {
            var code = await Updater.CheckAsync(http, args, interactive);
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
        var cache = new Cache(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "cache.json"));
        Console.CancelKeyPress += (_, _) => cache.Save();
        var online = new Online(http, cache);
        var games = new List<GameEntry>();

        // ---- Steam ----
        if (o.Stores.Contains(Store.Steam))
        {
            var steam = o.SteamPath ?? SteamSource.Find();
            if (steam == null || !Directory.Exists(steam))
            {
                Warn(o.SteamPath != null ? $"Steam folder not found: {o.SteamPath}" : "Steam not found (use --steam-path if it's installed).");
                steam = null;
            }
            var steamGames = new List<GameEntry>();
            if (steam != null)
            {
                var libs = SteamSource.Libraries(steam);
                Console.WriteLine($"Steam: {steam}  (libraries: {string.Join(", ", libs)})");
                steamGames = SteamSource.Installed(libs);
            }
            if (!o.InstalledOnly && !o.Offline)
                steamGames = await AddOwnedSteamGamesAsync(o, online, http, steam, steamGames, interactive);
            games.AddRange(steamGames);
        }

        // ---- Epic ----
        if (o.Stores.Contains(Store.Epic))
        {
            var dir = o.EpicManifests ?? EpicSource.DefaultManifestDir();
            if (dir == null || !Directory.Exists(dir))
            {
                if (o.EpicManifests != null) Warn($"Epic manifests folder not found: {o.EpicManifests}");
                else Console.WriteLine("Epic: launcher not found, skipping.");
            }
            else
            {
                var epic = EpicSource.Installed(dir);
                Console.WriteLine($"Epic: {epic.Count} installed games");
                games.AddRange(epic);
            }
        }

        // ---- Amazon ----
        if (o.Stores.Contains(Store.Amazon))
        {
            var libs = new List<string>(o.AmazonLibraries);
            var def = AmazonSource.DefaultLibrary();
            if (def != null) libs.Add(def);
            var amazon = AmazonSource.Installed(libs);
            Console.WriteLine(amazon.Count > 0 ? $"Amazon: {amazon.Count} installed games" : "Amazon: no installed games found.");
            games.AddRange(amazon);
        }

        if (games.Count == 0)
        {
            Warn("No games found.");
            return 1;
        }

        // ---- check each game ----
        Console.WriteLine($"Checking {games.Count} games...");
        if (!o.Offline) Console.WriteLine("The first run looks each game up online (a few seconds per game); later runs use the saved answers.");
        var showProgress = !Console.IsOutputRedirected;
        for (int i = 0; i < games.Count; i++)
        {
            var g = games[i];
            if (showProgress) Console.Write("\r" + Fit($"[{i + 1}/{games.Count}] {Labels.StoreName(g.Store)}: {g.Name}", 78).PadRight(78));

            if (g.Installed && g.Folder != null)
            {
                var (v, ev) = FileChecker.Check(g.Store, g.Folder);
                g.Verdict = v;
                g.Evidence = ev;
            }
            else
            {
                g.Evidence = g.Folder != null ? "game folder not found (not fully installed?)" : "not installed";
            }

            if (!o.Offline)
            {
                var wiki = g.Store == Store.Steam
                    ? await online.WikiForSteamAsync(g.Id)
                    : await online.WikiForTitleAsync(g.Store, g.Name);
                g.WikiDrm = wiki.ToString();
                g.Verdict = Wiki.Combine(g.Verdict, wiki.Drm);
                if (g.Store == Store.Steam)
                {
                    g.StoreDrm = await online.SteamStoreDrmAsync(g.Id);
                    g.Verdict = Wiki.WithStoreNotice(g.Verdict, g.StoreDrm);
                }
                if (i % 20 == 19) cache.Save();
            }
        }
        if (showProgress) Console.Write("\r" + new string(' ', 78) + "\r");
        cache.Save();

        // ---- results ----
        var sorted = games.OrderBy(g => g.Verdict).ThenBy(g => g.Store).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Output.PrintTable(sorted, showOnline: !o.Offline);
        Console.WriteLine();
        foreach (var grp in sorted.GroupBy(g => Labels.Verdict(g.Verdict, g.Store)))
            Console.WriteLine($"  {grp.Key,-24} {grp.Count()}");

        var outFile = o.OutFile ?? DefaultOutFile();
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

    /// <summary>How we ask Steam for the owned-games list: ?key= (API key) or ?access_token= (QR sign-in).</summary>
    sealed record Connection(string Param, string Value, string SteamId, SavedLogin? ToSave, bool FromSaved);

    static async Task<List<GameEntry>> AddOwnedSteamGamesAsync(Options o, Online online, HttpClient http, string? steam, List<GameEntry> installed, bool interactive)
    {
        var login = new SteamLogin(http);
        var localId = o.SteamId ?? (steam != null ? SteamSource.SteamId(steam) : null);
        while (true)
        {
            var conn = await ConnectAsync(o, login, localId, interactive);
            if (conn == null)
            {
                Console.WriteLine("Checking installed Steam games only.");
                return installed;
            }
            try
            {
                var owned = await online.OwnedSteamGamesAsync(conn.Param, conn.Value, conn.SteamId);
                if (owned.Count == 0)
                {
                    Warn("Steam returned no games. Is 'Game details' set to Public in your Steam profile's privacy settings?");
                    return installed;
                }
                if (conn.ToSave != null)
                {
                    try
                    {
                        conn.ToSave.Save();
                        Console.WriteLine("Saved (encrypted). Run with --forget to remove it.");
                    }
                    catch (Exception e)
                    {
                        Warn($"Couldn't save it ({e.Message}); you'll be asked again next time.");
                    }
                }
                Console.WriteLine($"Steam account {conn.SteamId} owns {owned.Count} games.");
                return Merge(installed, owned);
            }
            catch (Exception e)
            {
                Warn($"Couldn't get your owned Steam games: {e.Message}");
                if (conn.Param == "access_token")
                    Warn("Steam may not share the games list with this kind of sign-in. Try the API key option instead.");
                if (e is not SteamRefusedException) return installed; // network trouble: keep everything, try next run
                if (conn.FromSaved)
                {
                    SavedLogin.Forget();
                    Warn("Removed the saved Steam login that didn't work.");
                }
                if (!interactive || o.ApiKey != null) return installed;
                o.Login = null; // back to the menu
            }
        }
    }

    static List<GameEntry> Merge(List<GameEntry> installed, Dictionary<string, string> owned)
    {
        var byId = installed.ToDictionary(g => g.Id);
        foreach (var (id, name) in owned)
        {
            if (byId.TryGetValue(id, out var g))
            {
                if (g.Name.StartsWith("App ")) g.Name = name;
                continue;
            }
            if (SteamSource.IsTool(id, name)) continue;
            byId[id] = new GameEntry { Store = Store.Steam, Id = id, Name = name };
        }
        return byId.Values.ToList();
    }

    static async Task<Connection?> ConnectAsync(Options o, SteamLogin login, string? localId, bool interactive)
    {
        // 1. A key given on the command line / environment always wins (and isn't saved).
        var key = o.ApiKey ?? Environment.GetEnvironmentVariable("STEAM_API_KEY");
        if (!string.IsNullOrWhiteSpace(key))
        {
            var id = localId ?? AskSteamId(interactive);
            return id == null ? null : new Connection("key", key.Trim(), id, null, false);
        }

        // 2. Remembered from an earlier run.
        var saved = SavedLogin.Load();
        if (saved != null && o.Login == null)
        {
            if (saved.Kind == SavedLogin.ApiKey)
            {
                var id = localId ?? AskSteamId(interactive);
                if (id != null)
                {
                    Console.WriteLine("Using your saved Steam API key.");
                    return new Connection("key", saved.Secret, id, null, true);
                }
            }
            else
            {
                try
                {
                    var access = await login.AccessTokenAsync(saved.Secret, saved.SteamId);
                    Console.WriteLine($"Signed in to Steam{(saved.Account != "" ? " as " + saved.Account : "")} (saved QR sign-in).");
                    return new Connection("access_token", access, o.SteamId ?? saved.SteamId, null, true);
                }
                catch (SteamRefusedException e)
                {
                    Warn($"Your saved Steam sign-in no longer works ({e.Message}). Please connect again.");
                    SavedLogin.Forget();
                }
                catch (Exception e)
                {
                    Warn($"Couldn't reach Steam to use your saved sign-in ({e.Message}).");
                    return null;
                }
            }
        }

        if (!interactive) return null;

        // 3. Ask.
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
                var answer = Console.ReadLine()?.Trim();
                choice = answer switch { "1" => "qr", "2" => "key", _ => null };
                if (choice == null) return null;
            }

            var conn = choice == "qr" ? await QrSignInAsync(login) : KeyFromUser(localId, interactive);
            if (conn != null) return conn;
        }
    }

    static async Task<Connection?> QrSignInAsync(SteamLogin login)
    {
        Console.WriteLine();
        Note("Security: this signs this program in to your Steam account. It only reads your games list, " +
             "but a copy of the sign-in could be used to get into your account, so it's only kept encrypted " +
             "for your Windows user, and only if you say so. End it any time with --forget, or by removing " +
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
            Info($"Signed in{(ok.Account != "" ? " as " + ok.Account : "")}.");
            var save = AskRemember("this sign-in")
                ? new SavedLogin(SavedLogin.QrSignIn, ok.RefreshToken, id, ok.Account)
                : null;
            return new Connection("access_token", ok.AccessToken, id, save, false);
        }
        Warn("The QR code wasn't scanned in time.");
        return null;
    }

    static Connection? KeyFromUser(string? localId, bool interactive)
    {
        Console.WriteLine();
        Note("An API key can only read Steam data; it can't sign in to your account or buy anything. " +
             "Get one at https://steamcommunity.com/dev/apikey (any domain name works, e.g. localhost).");
        Console.Write("Paste your key (Enter to go back): ");
        var key = ReadSecret().Trim();
        if (key == "") return null;
        var id = localId ?? AskSteamId(interactive);
        if (id == null) return null;
        var save = AskRemember("your key") ? new SavedLogin(SavedLogin.ApiKey, key, id, "") : null;
        return new Connection("key", key, id, save, false);
    }

    static bool AskRemember(string what)
    {
        if (!SavedLogin.CanRemember) return false;
        Console.Write($"Remember {what} on this PC? It's saved encrypted so only your Windows account can read it. [Y/n] ");
        var a = Console.ReadLine()?.Trim();
        return string.IsNullOrEmpty(a) || a.StartsWith("y", StringComparison.OrdinalIgnoreCase);
    }

    static string? AskSteamId(bool interactive)
    {
        if (!interactive)
        {
            Warn("Couldn't find your SteamID (use --steam-id).");
            return null;
        }
        Console.Write("Your SteamID64 (17 digits, see your Steam profile's URL; Enter to skip): ");
        var id = Console.ReadLine()?.Trim();
        return !string.IsNullOrEmpty(id) && id.Length == 17 && id.All(char.IsDigit) ? id : null;
    }

    static string? Full(string? path) => string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path);

    static string DefaultOutFile()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) desktop = Directory.GetCurrentDirectory();
        return Path.Combine(desktop, "drm_check.csv");
    }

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
        if (!Console.IsOutputRedirected) Console.Write("\r" + new string(' ', 78) + "\r");
        var old = Console.ForegroundColor;
        Console.ForegroundColor = c;
        Console.WriteLine(msg);
        Console.ForegroundColor = old;
    }
}
