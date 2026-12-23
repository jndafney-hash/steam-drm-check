using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>One trailer TrailerSaver saved on this PC.</summary>
public sealed record SavedClip(string Key, Store Store, string GameId, string Title, string Video);

/// <summary>
/// Reads the trailers TrailerSaver has already saved (offline mode), read-only:
/// <c>%APPDATA%\com.trailersaver\TrailerSaver\offline_trailers\index.json</c>, entries
/// <c>{key: "steam:&lt;id&gt;", title, folder, entry, ...}</c>. Nothing is downloaded or changed.
/// Games on TrailerSaver's "Don't play" list are skipped.
/// </summary>
public sealed class SavedTrailers
{
    public IReadOnlyList<SavedClip> Clips { get; }
    readonly Random _random;
    readonly Dictionary<Store, List<SavedClip>> _bags = new();

    public SavedTrailers(IReadOnlyList<SavedClip> clips, Random? random = null)
    {
        Clips = clips;
        _random = random ?? new Random();
    }

    /// <summary>TrailerSaver's data folder (Windows: %APPDATA%\com.trailersaver\TrailerSaver).</summary>
    public static string DefaultFolder => Environment.GetEnvironmentVariable("DRMCHECK_TRAILERSAVER_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "com.trailersaver", "TrailerSaver");

    public int CountFor(Store s) => Clips.Count(c => c.Store == s);

    public static SavedTrailers Load(string? folder = null)
    {
        folder ??= DefaultFolder;
        var clips = new List<SavedClip>();
        try
        {
            var root = Path.Combine(folder, "offline_trailers");
            var index = Path.Combine(root, "index.json");
            if (!File.Exists(index)) return new SavedTrailers(clips);
            var hidden = HiddenKeys(folder);
            using var doc = JsonDocument.Parse(File.ReadAllText(index));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new SavedTrailers(clips);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var key = Str(e, "key");
                var sub = Str(e, "folder");
                var entry = Str(e, "entry");
                if (key == null || sub == null || entry == null || hidden.Contains(key)) continue;
                var colon = key.IndexOf(':');
                if (colon <= 0) continue;
                Store? store = key[..colon] switch { "steam" => Store.Steam, "epic" => Store.Epic, "gog" => Store.Gog, "amazon" => Store.Amazon, _ => null };
                if (store == null) continue;
                // Older TrailerSaver saves are HLS playlists that libmpv on Windows won't play; TrailerSaver joins them on first play.
                if (entry.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) continue;
                if (sub.Contains("..") || entry.Contains("..")) continue;
                var video = Path.Combine(root, sub, entry);
                if (!File.Exists(video)) continue;
                clips.Add(new SavedClip(key, store.Value, key[(colon + 1)..], Str(e, "title") ?? "", video));
            }
        }
        catch (Exception)
        {
            // Unreadable index: no trailers, the check still runs.
        }
        return new SavedTrailers(clips);
    }

    /// <summary>TrailerSaver's "Don't play" list (shared_preferences.json, "flutter.hidden.v1").</summary>
    static HashSet<string> HiddenKeys(string folder)
    {
        var keys = new HashSet<string>();
        try
        {
            var path = Path.Combine(folder, "shared_preferences.json");
            if (!File.Exists(path)) return keys;
            using var prefs = JsonDocument.Parse(File.ReadAllText(path));
            if (!prefs.RootElement.TryGetProperty("flutter.hidden.v1", out var raw) || raw.ValueKind != JsonValueKind.String) return keys;
            using var list = JsonDocument.Parse(raw.GetString()!);
            foreach (var f in list.RootElement.EnumerateArray())
                if (Str(f, "key") is { } k) keys.Add(k);
        }
        catch (Exception)
        {
        }
        return keys;
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The trailer to show while <paramref name="game"/> is checked: its own trailer if
    /// TrailerSaver saved one (and it isn't <paramref name="current"/>), otherwise a shuffled
    /// one from the same store. Null if there's none for that store.
    /// </summary>
    public SavedClip? Pick(GameEntry game, SavedClip? current = null) => Pick(game.Store, game, current);

    /// <summary>A trailer from <paramref name="store"/>: <paramref name="game"/>'s own if saved, else shuffled.</summary>
    public SavedClip? Pick(Store store, GameEntry? game, SavedClip? current = null)
    {
        if (game != null && game.Store == store)
        {
            var own = Clips.FirstOrDefault(c => c.Store == store &&
                (c.GameId == game.Id || (store != Store.Steam && SameTitle(c.Title, game.Name))));
            if (own != null && own != current) return own;
        }
        return Shuffled(store, current);
    }

    SavedClip? Shuffled(Store store, SavedClip? current)
    {
        var all = Clips.Where(c => c.Store == store).ToList();
        if (all.Count == 0) return null;
        if (all.Count == 1) return all[0];
        if (!_bags.TryGetValue(store, out var bag) || bag.Count == 0)
        {
            bag = all.OrderBy(_ => _random.Next()).ToList();
            _bags[store] = bag;
        }
        var pick = bag[0] == current && bag.Count > 1 ? bag[1] : bag[0];
        bag.Remove(pick);
        return pick;
    }

    static bool SameTitle(string a, string b) => Simple(a) == Simple(b) && Simple(a).Length > 0;

    static string Simple(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
