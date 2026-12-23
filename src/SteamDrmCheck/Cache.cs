using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>Online answers saved for 30 days, so later runs are fast. Never holds the API key.</summary>
public sealed class Cache
{
    static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    readonly string _path;
    readonly Dictionary<string, (string value, DateTime time)> _entries = new();

    public Cache(string path)
    {
        _path = path;
        try
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.TryGetProperty("v", out var v) && p.Value.TryGetProperty("t", out var t)
                    && t.TryGetDateTime(out var time))
                    _entries[p.Name] = (v.GetString() ?? "", time);
            }
        }
        catch (Exception)
        {
            // Unreadable cache: start fresh.
        }
    }

    public bool TryGet(string key, out string value)
    {
        lock (_entries)
        if (_entries.TryGetValue(key, out var e) && DateTime.UtcNow - e.time < MaxAge)
        {
            value = e.value;
            return true;
        }
        value = "";
        return false;
    }

    public void Set(string key, string value)
    {
        lock (_entries) _entries[key] = (value, DateTime.UtcNow);
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            List<KeyValuePair<string, (string value, DateTime time)>> entries;
            lock (_entries) entries = _entries.ToList();
            using var fs = File.Create(_path);
            using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            foreach (var (k, e) in entries)
            {
                w.WriteStartObject(k);
                w.WriteString("v", e.value);
                w.WriteString("t", e.time);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        catch (Exception)
        {
            // Not being able to cache is not worth stopping for.
        }
    }
}
