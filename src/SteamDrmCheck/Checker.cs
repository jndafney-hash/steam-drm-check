namespace SteamDrmCheck;

/// <summary>A line to show the user while gathering games.</summary>
public sealed record Note(string Text, bool IsWarning = false);

/// <summary>Finds games and checks them. Shared by the full-screen app and the console mode.</summary>
public static class Checker
{
    public sealed record Found(List<GameEntry> Games, List<Note> Notes, string? SteamPath);

    /// <summary>Installed games from the selected stores (Steam owned games are added separately).</summary>
    public static Found FindInstalled(Options o)
    {
        var games = new List<GameEntry>();
        var notes = new List<Note>();
        string? steam = null;

        if (o.Stores.Contains(Store.Steam))
        {
            steam = o.SteamPath ?? SteamSource.Find();
            if (steam == null || !Directory.Exists(steam))
            {
                notes.Add(new Note(o.SteamPath != null ? $"Steam folder not found: {o.SteamPath}" : "Steam: not found on this PC.", o.SteamPath != null));
                steam = null;
            }
            else
            {
                var libs = SteamSource.Libraries(steam);
                var found = SteamSource.Installed(libs);
                notes.Add(new Note($"Steam: {found.Count(g => g.Installed)} installed games ({string.Join(", ", libs)})"));
                games.AddRange(found);
            }
        }

        if (o.Stores.Contains(Store.Epic))
        {
            var dir = o.EpicManifests ?? EpicSource.DefaultManifestDir();
            if (dir == null || !Directory.Exists(dir))
                notes.Add(new Note(o.EpicManifests != null ? $"Epic manifests folder not found: {o.EpicManifests}" : "Epic: launcher not found on this PC.", o.EpicManifests != null));
            else
            {
                var epic = EpicSource.Installed(dir);
                notes.Add(new Note($"Epic: {epic.Count} installed games"));
                games.AddRange(epic);
            }
        }

        if (o.Stores.Contains(Store.Gog))
        {
            var libs = new List<string>(o.GogLibraries);
            libs.AddRange(GogSource.DefaultLibraries());
            var gog = GogSource.Installed(libs);
            notes.Add(new Note(gog.Count > 0 ? $"GOG: {gog.Count} installed games" : "GOG: no installed games found."));
            games.AddRange(gog);
        }

        if (o.Stores.Contains(Store.Amazon))
        {
            var libs = new List<string>(o.AmazonLibraries);
            var def = AmazonSource.DefaultLibrary();
            if (def != null) libs.Add(def);
            var amazon = AmazonSource.Installed(libs);
            notes.Add(new Note(amazon.Count > 0 ? $"Amazon: {amazon.Count} installed games" : "Amazon: no installed games found."));
            games.AddRange(amazon);
        }

        return new Found(games, notes, steam);
    }

    /// <summary>Adds owned-but-not-installed Steam games; fills in names Steam knows better.</summary>
    public static List<GameEntry> MergeOwned(List<GameEntry> games, Dictionary<string, string> owned)
    {
        var steam = games.Where(g => g.Store == Store.Steam).ToDictionary(g => g.Id);
        var result = new List<GameEntry>(games);
        foreach (var (id, name) in owned)
        {
            if (steam.TryGetValue(id, out var g))
            {
                if (g.Name.StartsWith("App ")) g.Name = name;
                continue;
            }
            if (SteamSource.IsTool(id, name)) continue;
            var added = new GameEntry { Store = Store.Steam, Id = id, Name = name };
            steam[id] = added;
            result.Add(added);
        }
        return result;
    }

    /// <summary>Checks every game: files on disk, then (online) PCGamingWiki and the Steam store.</summary>
    public static async Task CheckAsync(IReadOnlyList<GameEntry> games, bool offline, Online online, Cache cache,
        Action<int, GameEntry>? progress = null, CancellationToken ct = default)
    {
        for (int i = 0; i < games.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(i, games[i]);
            await CheckOneAsync(games[i], offline, online, ct);
            if (!offline && i % 20 == 19) cache.Save();
        }
        progress?.Invoke(games.Count, games.Count > 0 ? games[^1] : null!);
        cache.Save();
    }

    /// <summary>Checks one game and fills in its verdict and evidence.</summary>
    public static async Task CheckOneAsync(GameEntry g, bool offline, Online online, CancellationToken ct = default)
    {
        if (g.Installed && g.Folder != null)
        {
            var (v, ev) = await Task.Run(() => FileChecker.Check(g.Store, g.Folder), ct);
            g.Verdict = v;
            g.Evidence = ev;
        }
        else
        {
            g.Verdict = Verdict.Unknown;
            g.Evidence = g.Folder != null ? "game folder not found (not fully installed?)" : "not installed";
        }

        if (offline) return;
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
    }

    public static List<GameEntry> Sorted(IEnumerable<GameEntry> games) =>
        games.OrderBy(g => g.Verdict).ThenBy(g => g.Store).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static string DefaultCsvPath()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrEmpty(desktop) || !Directory.Exists(desktop)) desktop = Directory.GetCurrentDirectory();
        return Path.Combine(desktop, "drm_check.csv");
    }

    public static string CachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "cache.json");
}
