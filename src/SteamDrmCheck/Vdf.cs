using System.Text.RegularExpressions;

namespace SteamDrmCheck;

/// <summary>Just enough of Valve's text KeyValues format (.vdf / .acf).</summary>
public static class Vdf
{
    public static string? Value(string text, string key)
    {
        var m = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
        return m.Success ? Unescape(m.Groups[1].Value) : null;
    }

    /// <summary>Library folders from libraryfolders.vdf, old ("1" "D:\\Lib") and new ("path" "D:\\Lib") format.</summary>
    public static List<string> LibraryPaths(string text)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(text, "(?m)^\\s*\"(?:path|\\d+)\"\\s+\"((?:[^\"\\\\]|\\\\.)*[\\\\/](?:[^\"\\\\]|\\\\.)*)\""))
            list.Add(Unescape(m.Groups[1].Value));
        return list;
    }

    /// <summary>SteamID64 of the account marked MostRecent in loginusers.vdf, else the first one.</summary>
    public static string? MostRecentSteamId(string text)
    {
        string? first = null;
        foreach (Match m in Regex.Matches(text, "\"(7656\\d{13})\"\\s*\\{([^}]*)\\}"))
        {
            first ??= m.Groups[1].Value;
            if (Regex.IsMatch(m.Groups[2].Value, "\"MostRecent\"\\s+\"1\"")) return m.Groups[1].Value;
        }
        return first;
    }

    static string Unescape(string s) => Regex.Replace(s, @"\\(.)", "$1");
}
