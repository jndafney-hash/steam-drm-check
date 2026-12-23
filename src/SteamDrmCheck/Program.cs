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
                steamGames = await AddOwnedSteamGamesAsync(o, online, steam, steamGames, interactive);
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

    static async Task<List<GameEntry>> AddOwnedSteamGamesAsync(Options o, Online online, string? steam, List<GameEntry> installed, bool interactive)
    {
        var steamId = o.SteamId ?? (steam != null ? SteamSource.SteamId(steam) : null);
        if (steamId == null)
        {
            if (steam != null) Warn("Couldn't find your SteamID (use --steam-id). Checking installed Steam games only.");
            return installed;
        }
        var key = o.ApiKey ?? Environment.GetEnvironmentVariable("STEAM_API_KEY");
        if (string.IsNullOrWhiteSpace(key) && interactive)
        {
            Console.WriteLine("To include Steam games you haven't installed, paste your Steam Web API key");
            Console.Write("(from https://steamcommunity.com/dev/apikey), or press Enter to skip: ");
            key = ReadSecret();
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.WriteLine("No API key: checking installed Steam games only.");
            return installed;
        }
        try
        {
            var owned = await online.OwnedSteamGamesAsync(key.Trim(), steamId);
            if (owned.Count == 0)
            {
                Warn("Steam returned no games. Is 'Game details' set to Public in your Steam profile's privacy settings?");
                return installed;
            }
            Console.WriteLine($"Steam account {steamId} owns {owned.Count} games.");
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
        catch (Exception e)
        {
            Warn($"Couldn't get your owned Steam games ({e.Message}). Checking installed Steam games only.");
            return installed;
        }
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
