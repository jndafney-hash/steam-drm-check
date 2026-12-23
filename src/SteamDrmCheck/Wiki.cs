using System.Text;
using System.Text.RegularExpressions;

namespace SteamDrmCheck;

/// <summary>What PCGamingWiki says about one store's copy of a game.</summary>
public sealed record WikiInfo(string Drm, string Note, string Page)
{
    public static readonly WikiInfo None = new("", "", "");

    public string Serialize() => string.Join('\u001F', Drm, Note, Page);

    public static WikiInfo Deserialize(string s)
    {
        var p = s.Split('\u001F');
        return p.Length == 3 ? new WikiInfo(p[0], p[1], p[2]) : None;
    }

    public override string ToString()
    {
        if (Drm != "") return Note != "" ? $"{Drm} ({Note})" : Drm;
        return Page != "" ? "(on wiki, no DRM info for this store)" : "";
    }
}

public static class Wiki
{
    // Store names as PCGamingWiki writes them in {{Availability/row| <store> | <id> | <DRM> | <notes> | ...}}.
    static string StorePattern(Store s) => s switch
    {
        Store.Steam => "Steam",
        Store.Epic => "Epic Games Store",
        Store.Gog => "GOG(?:\\.com)?|GOG Galaxy",
        Store.Amazon => "Amazon(?: Games)?|Amazon\\.com|Prime Gaming",
        _ => "$^",
    };

    public static WikiInfo ParseAvailability(string wikitext, Store store, string page)
    {
        var storeRx = new Regex(@"^\s*(?:" + StorePattern(store) + @")\s*$", RegexOptions.IgnoreCase);
        foreach (var cells in AvailabilityRows(wikitext))
        {
            if (cells.Count < 3 || !storeRx.IsMatch(cells[0])) continue;
            var drm = CleanText(cells[2]);
            // Shops like Amazon.com also sell Steam keys: that row isn't the Amazon Games copy.
            if (store != Store.Steam && Regex.IsMatch(drm, @"^\s*Steam\s*$", RegexOptions.IgnoreCase)) continue;
            return new WikiInfo(drm, cells.Count > 3 ? CleanText(cells[3]) : "", page);
        }
        return new WikiInfo("", "", page);
    }

    /// <summary>
    /// The cells of every {{Availability/row| store | id | DRM | notes | ...}}, split on the
    /// row's own pipes only (not those inside nested {{templates}} or [[links]]).
    /// </summary>
    internal static IEnumerable<List<string>> AvailabilityRows(string text)
    {
        foreach (Match m in Regex.Matches(text, @"\{\{\s*Availability/row\s*\|", RegexOptions.IgnoreCase))
        {
            var cells = new List<string>();
            var cell = new StringBuilder();
            int braces = 0, brackets = 0;
            for (int i = m.Index + m.Length; i < text.Length; i++)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (c == '{' && next == '{') { braces++; cell.Append("{{"); i++; continue; }
                if (c == '}' && next == '}')
                {
                    if (braces == 0) break; // end of this row
                    braces--; cell.Append("}}"); i++; continue;
                }
                if (c == '[' && next == '[') { brackets++; cell.Append("[["); i++; continue; }
                if (c == ']' && next == ']' && brackets > 0) { brackets--; cell.Append("]]"); i++; continue; }
                if (c == '|' && braces == 0 && brackets == 0) { cells.Add(cell.ToString().Trim()); cell.Clear(); continue; }
                cell.Append(c);
            }
            cells.Add(cell.ToString().Trim());
            yield return cells;
        }
    }

    /// <summary>Applies the wiki's (tested) answer over the guess from the files, except for Locked.</summary>
    public static Verdict Combine(Verdict fromFiles, string wikiDrm)
    {
        if (fromFiles == Verdict.Locked || string.IsNullOrWhiteSpace(wikiDrm)) return fromFiles;
        if (Regex.IsMatch(wikiDrm, @"drm[- ]?free", RegexOptions.IgnoreCase)) return Verdict.DrmFree;
        if (Regex.IsMatch(wikiDrm, @"^\s*(unknown|\?)\s*$", RegexOptions.IgnoreCase)) return fromFiles;
        return Verdict.NeedsLauncher;
    }

    /// <summary>
    /// Third-party DRM the Steam store lists (e.g. Denuvo) ties the game to an online check
    /// through Steam, so the game can't be kept DRM-free. Account notices alone don't count.
    /// </summary>
    public static Verdict WithStoreNotice(Verdict v, string storeDrm)
    {
        if (v is Verdict.Locked or Verdict.NeedsLauncher) return v;
        var drm = storeDrm.Split(" | ").FirstOrDefault(n => !n.StartsWith("Account:"));
        return string.IsNullOrWhiteSpace(drm) || Regex.IsMatch(drm, @"drm[- ]?free", RegexOptions.IgnoreCase) ? v : Verdict.NeedsLauncher;
    }

    public static string CleanTitle(string title) =>
        Regex.Replace(Regex.Replace(title, "[\u2122\u00AE\u00A9]", ""), @"\s+", " ").Trim();

    public static string RemoveHtml(string? s) =>
        s == null ? "" : Regex.Replace(Regex.Replace(s, "<[^>]+>", " "), @"\s+", " ").Trim();

    /// <summary>Wiki markup to plain text: drops {{templates}}, keeps link text, removes bold/italics.</summary>
    static string CleanText(string s)
    {
        string prev;
        do { prev = s; s = Regex.Replace(s, @"\{\{[^{}]*\}\}", ""); } while (s != prev); // nested templates
        s = Regex.Replace(s, @"\[\[(?:[^|\]]*\|)?([^\]]*)\]\]", "$1");
        s = s.Replace("'''", "").Replace("''", "");
        return RemoveHtml(s);
    }
}
