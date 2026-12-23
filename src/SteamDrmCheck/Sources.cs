using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SteamDrmCheck;

/// <summary>Steam: registry → libraryfolders.vdf → appmanifest_*.acf. Read-only.</summary>
public static class SteamSource
{
    // Steam tools that are listed as apps but aren't games.
    static readonly Regex SkipApp = new(@"^(Steamworks Common Redistributables|Proton|Steam Linux Runtime|Steam Audio|SteamVR|Steam Controller Configs)", RegexOptions.IgnoreCase);

    public static bool IsTool(string appId, string? name) =>
        appId == "228980" || (name != null && SkipApp.IsMatch(name));

    public static string? Find()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var p in FromRegistry())
                if (Directory.Exists(p)) return p.Replace('/', '\\');
        }
        foreach (var p in new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam" })
            if (Directory.Exists(p)) return p;
        return null;
    }

    [SupportedOSPlatform("windows")]
    static IEnumerable<string> FromRegistry()
    {
        var keys = new (RegistryKey root, string path)[]
        {
            (Registry.CurrentUser, @"Software\Valve\Steam"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam"),
            (Registry.LocalMachine, @"SOFTWARE\Valve\Steam"),
        };
        foreach (var (root, path) in keys)
        {
            string? found = null;
            try
            {
                using var k = root.OpenSubKey(path);
                found = (k?.GetValue("SteamPath") ?? k?.GetValue("InstallPath")) as string;
            }
            catch (Exception) { }
            if (!string.IsNullOrEmpty(found)) yield return found;
        }
    }

    public static List<string> Libraries(string steamPath)
    {
        var libs = new List<string> { steamPath };
        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (var p in Vdf.LibraryPaths(SafeRead(vdf)))
                if (Directory.Exists(p) && !libs.Contains(p, StringComparer.OrdinalIgnoreCase)) libs.Add(p);
        }
        return libs;
    }

    public static List<GameEntry> Installed(IEnumerable<string> libraries)
    {
        var games = new Dictionary<string, GameEntry>();
        foreach (var lib in libraries)
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acfPath in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var acf = SafeRead(acfPath);
                var id = Vdf.Value(acf, "appid");
                if (id == null || games.ContainsKey(id)) continue;
                var name = Vdf.Value(acf, "name");
                if (IsTool(id, name)) continue;
                var dir = Vdf.Value(acf, "installdir");
                var folder = string.IsNullOrEmpty(dir) ? null : Path.Combine(apps, "common", dir);
                games[id] = new GameEntry
                {
                    Store = Store.Steam,
                    Id = id,
                    Name = string.IsNullOrWhiteSpace(name) ? $"App {id}" : name,
                    Folder = folder,
                    Installed = folder != null && Directory.Exists(folder),
                };
            }
        }
        return games.Values.ToList();
    }

    public static string? SteamId(string steamPath)
    {
        var f = Path.Combine(steamPath, "config", "loginusers.vdf");
        return File.Exists(f) ? Vdf.MostRecentSteamId(SafeRead(f)) : null;
    }

    internal static string SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch (Exception) { return ""; }
    }
}

/// <summary>Epic: the launcher's install manifests (*.item JSON). Installed games only.</summary>
public static class EpicSource
{
    public static string? DefaultManifestDir()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        return Directory.Exists(dir) ? dir : null;
    }

    public static List<GameEntry> Installed(string manifestDir)
    {
        var games = new Dictionary<string, GameEntry>();
        if (!Directory.Exists(manifestDir)) return games.Values.ToList();
        foreach (var file in Directory.EnumerateFiles(manifestDir, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                var id = Str(r, "AppName") ?? Path.GetFileNameWithoutExtension(file);
                if (games.ContainsKey(id)) continue;
                if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) continue;
                // Unreal Engine installs, plugins and DLC have manifests too: keep "games" only.
                if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                {
                    var list = cats.EnumerateArray().Select(c => c.GetString() ?? "").ToList();
                    if (list.Count > 0 && !list.Contains("games", StringComparer.OrdinalIgnoreCase)) continue;
                    if (list.Contains("addons", StringComparer.OrdinalIgnoreCase)) continue;
                }
                var folder = Str(r, "InstallLocation");
                games[id] = new GameEntry
                {
                    Store = Store.Epic,
                    Id = id,
                    Name = Str(r, "DisplayName") ?? id,
                    Folder = folder,
                    Installed = !string.IsNullOrEmpty(folder) && Directory.Exists(folder),
                };
            }
            catch (Exception) { /* unreadable manifest: skip */ }
        }
        return games.Values.ToList();
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString() : null;
}

/// <summary>
/// Amazon Games: the app registers each game in Windows' uninstall list
/// (uninstaller "Amazon Game Remover.exe ... -p &lt;product id&gt;"); game folders
/// also hold a fuel.json launch file. Installed games only.
/// </summary>
public static class AmazonSource
{
    public static string? DefaultLibrary()
    {
        var p = @"C:\Amazon Games\Library";
        return OperatingSystem.IsWindows() && Directory.Exists(p) ? p : null;
    }

    public static List<GameEntry> Installed(IEnumerable<string> libraryDirs)
    {
        var games = new List<GameEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string id, string name, string folder)
        {
            var key = Path.TrimEndingDirectorySeparator(folder);
            if (!seen.Add(key)) return;
            games.Add(new GameEntry
            {
                Store = Store.Amazon,
                Id = id,
                Name = name,
                Folder = key,
                Installed = Directory.Exists(key),
            });
        }

        if (OperatingSystem.IsWindows())
            foreach (var (id, name, folder) in FromRegistry()) Add(id, name, folder);

        foreach (var lib in libraryDirs)
        {
            if (!Directory.Exists(lib)) continue;
            foreach (var dir in Directory.EnumerateDirectories(lib))
                if (File.Exists(Path.Combine(dir, "fuel.json")))
                    Add(Path.GetFileName(dir), Path.GetFileName(dir), dir);
        }
        return games;
    }

    [SupportedOSPlatform("windows")]
    static IEnumerable<(string id, string name, string folder)> FromRegistry()
    {
        var found = new List<(string, string, string)>();
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var un = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un == null) continue;
                foreach (var sub in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(sub);
                    var uninstall = k?.GetValue("UninstallString") as string;
                    if (uninstall == null || !uninstall.Contains("Amazon Game Remover", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = k!.GetValue("DisplayName") as string;
                    var folder = k.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(folder)) continue;
                    var m = Regex.Match(uninstall, @"-p\s+""?([^\s""]+)");
                    found.Add((m.Success ? m.Groups[1].Value : sub, name, folder));
                }
            }
            catch (Exception) { }
        }
        return found;
    }
}

/// <summary>
/// GOG games (GOG Galaxy or offline installers): Windows registry
/// (SOFTWARE\WOW6432Node\GOG.com\Games\&lt;id&gt;: gameName, path) and
/// goggame-&lt;id&gt;.info files in game folders. DLC (rootGameId differs) is skipped.
/// </summary>
public static class GogSource
{
    public static IEnumerable<string> DefaultLibraries()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var p in new[] { @"C:\Program Files (x86)\GOG Galaxy\Games", @"C:\GOG Games", @"D:\GOG Games" })
            if (Directory.Exists(p)) yield return p;
    }

    public static List<GameEntry> Installed(IEnumerable<string> libraryDirs)
    {
        var games = new List<GameEntry>();
        var ids = new HashSet<string>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string id, string name, string folder)
        {
            var key = Path.TrimEndingDirectorySeparator(folder);
            if (!ids.Add(id) || !folders.Add(key)) return;
            games.Add(new GameEntry { Store = Store.Gog, Id = id, Name = name, Folder = key, Installed = Directory.Exists(key) });
        }

        if (OperatingSystem.IsWindows())
            foreach (var (id, name, folder) in FromRegistry()) Add(id, name, folder);

        foreach (var lib in libraryDirs)
        {
            if (!Directory.Exists(lib)) continue;
            foreach (var dir in Directory.EnumerateDirectories(lib))
                if (FromInfo(dir) is { } g) Add(g.id, g.name, dir);
        }
        return games;
    }

    /// <summary>The game described by a folder's goggame-*.info file, or null (none, DLC, unreadable).</summary>
    internal static (string id, string name)? FromInfo(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "goggame-*.info"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var r = doc.RootElement;
                var id = r.TryGetProperty("gameId", out var g) ? g.ToString() : null;
                var root = r.TryGetProperty("rootGameId", out var rg) ? rg.ToString() : id;
                if (id == null || root != id) continue;
                var name = r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                return (id, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(dir) : name!);
            }
        }
        catch (Exception) { }
        return null;
    }

    [SupportedOSPlatform("windows")]
    static IEnumerable<(string id, string name, string folder)> FromRegistry()
    {
        var found = new List<(string, string, string)>();
        foreach (var path in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games", @"SOFTWARE\GOG.com\Games" })
        {
            try
            {
                using var games = Registry.LocalMachine.OpenSubKey(path);
                if (games == null) continue;
                foreach (var sub in games.GetSubKeyNames())
                {
                    using var k = games.OpenSubKey(sub);
                    if (k == null) continue;
                    var id = (k.GetValue("gameID") ?? k.GetValue("GAMEID"))?.ToString() ?? sub;
                    var name = (k.GetValue("gameName") ?? k.GetValue("GAMENAME")) as string;
                    var folder = (k.GetValue("path") ?? k.GetValue("PATH")) as string;
                    var dependsOn = k.GetValue("dependsOn") as string;
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(folder) || !string.IsNullOrEmpty(dependsOn)) continue;
                    found.Add((id, name, folder));
                }
            }
            catch (Exception) { }
        }
        return found;
    }
}
