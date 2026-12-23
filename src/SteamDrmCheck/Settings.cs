using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>Full-screen app settings, kept in %LOCALAPPDATA%\SteamDrmCheck\settings.json.</summary>
public sealed class Settings
{
    public bool Steam { get; set; } = true;
    public bool Epic { get; set; } = true;
    public bool Amazon { get; set; } = true;
    public bool InstalledOnly { get; set; }
    public bool Offline { get; set; }

    /// <summary>Play TrailerSaver's saved trailers behind the progress bar.</summary>
    public bool Trailers { get; set; } = true;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "settings.json");

    public Options ToOptions()
    {
        var o = new Options { InstalledOnly = InstalledOnly, Offline = Offline };
        o.Stores.Clear();
        if (Steam) o.Stores.Add(Store.Steam);
        if (Epic) o.Stores.Add(Store.Epic);
        if (Amazon) o.Stores.Add(Store.Amazon);
        return o;
    }

    public static Settings Load(string? path = null)
    {
        path ??= DefaultPath;
        var s = new Settings();
        try
        {
            if (!File.Exists(path)) return s;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            bool B(string n, bool d) => r.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : d;
            s.Steam = B("steam", true);
            s.Epic = B("epic", true);
            s.Amazon = B("amazon", true);
            s.InstalledOnly = B("installedOnly", false);
            s.Offline = B("offline", false);
            s.Trailers = B("trailers", true);
        }
        catch (Exception) { }
        return s;
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            w.WriteBoolean("steam", Steam);
            w.WriteBoolean("epic", Epic);
            w.WriteBoolean("amazon", Amazon);
            w.WriteBoolean("installedOnly", InstalledOnly);
            w.WriteBoolean("offline", Offline);
            w.WriteBoolean("trailers", Trailers);
            w.WriteEndObject();
        }
        catch (Exception) { }
    }
}
