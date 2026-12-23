using System.Net;
using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>Steam Web API (owned games), Steam store (DRM notices) and PCGamingWiki. Never throws except OwnedSteamGamesAsync.</summary>
public sealed class Online
{
    const string WikiApi = "https://www.pcgamingwiki.com/w/api.php";
    readonly HttpClient _http;
    readonly Cache _cache;
    int _wikiFailures, _storeFailures;
    // Several checks can run at once: they share these, so the sites see one polite client.
    readonly SemaphoreSlim _wikiGate = new(1, 1), _storeGate = new(1, 1);

    public Online(HttpClient http, Cache cache)
    {
        _http = http;
        _cache = cache;
    }

    public bool WikiGaveUp => _wikiFailures >= 3;

    /// <summary>
    /// appid → name, using an API key (param "key") or a sign-in token (param "access_token").
    /// Throws on failure; the message never contains the key or token.
    /// </summary>
    public async Task<Dictionary<string, string>> OwnedSteamGamesAsync(string param, string secret, string steamId)
    {
        var apiKey = secret;
        var url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/" +
                  $"?{param}={Uri.EscapeDataString(secret)}&steamid={steamId}&include_appinfo=1&include_played_free_games=1&format=json";
        string json;
        try
        {
            using var resp = await _http.GetAsync(url);
            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new SteamRefusedException(param == "key" ? "Steam refused the API key" : "Steam refused the sign-in");
            resp.EnsureSuccessStatusCode();
            json = await resp.Content.ReadAsStringAsync();
        }
        catch (Exception e) when (e is not SteamRefusedException)
        {
            throw new InvalidOperationException(e.Message.Replace(apiKey, "<key>"));
        }
        var result = new Dictionary<string, string>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("response", out var r) && r.TryGetProperty("games", out var games))
        {
            foreach (var g in games.EnumerateArray())
            {
                var id = g.GetProperty("appid").GetRawText();
                result[id] = g.TryGetProperty("name", out var n) ? n.GetString() ?? $"App {id}" : $"App {id}";
            }
        }
        return result;
    }

    /// <summary>Third-party DRM and required accounts the Steam store lists for an app.</summary>
    public async Task<string> SteamStoreDrmAsync(string appId)
    {
        var key = "store:" + appId;
        if (_cache.TryGet(key, out var cached)) return cached;
        if (_storeFailures >= 5) return "";
        await _storeGate.WaitAsync();
        try
        {
            if (_cache.TryGet(key, out cached)) return cached;
            return await StoreFetchAsync(appId, key);
        }
        finally { _storeGate.Release(); }
    }

    async Task<string> StoreFetchAsync(string appId, string key)
    {
        try
        {
            var json = await _http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}");
            using var doc = JsonDocument.Parse(json);
            var notes = new List<string>();
            if (doc.RootElement.TryGetProperty(appId, out var app) && app.TryGetProperty("data", out var data))
            {
                if (data.TryGetProperty("drm_notice", out var drm) && drm.ValueKind == JsonValueKind.String)
                    notes.Add(Wiki.RemoveHtml(drm.GetString()));
                if (data.TryGetProperty("ext_user_account_notice", out var acc) && acc.ValueKind == JsonValueKind.String)
                    notes.Add("Account: " + Wiki.RemoveHtml(acc.GetString()));
            }
            var value = string.Join(" | ", notes.Where(n => n != "" && n != "Account: "));
            _cache.Set(key, value);
            _storeFailures = 0;
            await Task.Delay(1600); // Steam store allows ~200 requests / 5 min
            return value;
        }
        catch (Exception)
        {
            if (++_storeFailures == 5) Program.Warn("The Steam store keeps failing; skipping the rest of the store lookups.");
            await Task.Delay(3000);
            return "";
        }
    }

    /// <summary>PCGamingWiki for a Steam game: page found by Steam app ID.</summary>
    public Task<WikiInfo> WikiForSteamAsync(string appId) =>
        WikiCachedAsync("wiki:steam:" + appId, async () =>
        {
            var where = Uri.EscapeDataString($"Infobox_game.Steam_AppID HOLDS \"{appId}\"");
            var json = await WikiGetAsync($"{WikiApi}?action=cargoquery&tables=Infobox_game&fields=Infobox_game._pageName=Page&where={where}&format=json");
            using var doc = JsonDocument.Parse(json);
            string? page = null;
            if (doc.RootElement.TryGetProperty("cargoquery", out var rows))
                foreach (var row in rows.EnumerateArray())
                {
                    page = row.GetProperty("title").GetProperty("Page").GetString();
                    break;
                }
            if (string.IsNullOrEmpty(page)) return WikiInfo.None;
            var text = await WikitextAsync(page);
            return text == null ? WikiInfo.None : Wiki.ParseAvailability(text, Store.Steam, page);
        });

    /// <summary>PCGamingWiki for an Epic/Amazon game: page found by its title (redirects followed).</summary>
    public Task<WikiInfo> WikiForTitleAsync(Store store, string title)
    {
        var clean = Wiki.CleanTitle(title);
        return WikiCachedAsync($"wiki:{store}:{clean.ToLowerInvariant()}", async () =>
        {
            var text = await WikitextAsync(clean);
            return text == null ? WikiInfo.None : Wiki.ParseAvailability(text, store, clean);
        });
    }

    async Task<WikiInfo> WikiCachedAsync(string key, Func<Task<WikiInfo>> fetch)
    {
        if (_cache.TryGet(key, out var cached)) return WikiInfo.Deserialize(cached);
        if (WikiGaveUp) return WikiInfo.None;
        try
        {
            var info = await fetch();
            _cache.Set(key, info.Serialize());
            _wikiFailures = 0;
            return info;
        }
        catch (Exception)
        {
            if (++_wikiFailures == 3) Program.Warn("PCGamingWiki keeps failing (blocked or down); skipping the rest of the wiki lookups.");
            return WikiInfo.None;
        }
    }

    /// <summary>The page's wikitext, or null if there's no such page.</summary>
    async Task<string?> WikitextAsync(string page)
    {
        var json = await WikiGetAsync($"{WikiApi}?action=parse&prop=wikitext&redirects=1&format=json&page={Uri.EscapeDataString(page)}");
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("error", out _)) return null; // missing page
        return doc.RootElement.GetProperty("parse").GetProperty("wikitext").GetProperty("*").GetString();
    }

    async Task<string> WikiGetAsync(string url)
    {
        await _wikiGate.WaitAsync();
        try
        {
            var s = await _http.GetStringAsync(url);
            await Task.Delay(700); // be gentle with a community wiki
            return s;
        }
        finally { _wikiGate.Release(); }
    }
}

/// <summary>Steam said no to the key or sign-in itself (as opposed to a network problem).</summary>
public sealed class SteamRefusedException(string message) : Exception(message);
