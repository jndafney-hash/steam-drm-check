using System.Text;

namespace SteamDrmCheck;

public static class Output
{
    public static void PrintTable(IReadOnlyList<GameEntry> games, bool showOnline)
    {
        var rows = games.Select(g => new[]
        {
            Labels.Verdict(g.Verdict, g.Store),
            Labels.StoreName(g.Store),
            g.Installed ? "Yes" : "No",
            Program.Fit(g.Name, 45),
            showOnline ? Program.Fit(string.Join(" | ", new[] { g.WikiDrm, g.StoreDrm }.Where(s => s != "")), 60) : "",
        }).ToList();
        var header = new[] { "Verdict", "Store", "Installed", "Game", showOnline ? "Wiki / store DRM notes" : "" };
        var widths = Enumerable.Range(0, header.Length)
            .Select(c => Math.Max(header[c].Length, rows.Count == 0 ? 0 : rows.Max(r => r[c].Length))).ToArray();
        string Line(string[] cells) => string.Join("  ", cells.Select((s, c) => s.PadRight(widths[c]))).TrimEnd();
        Console.WriteLine();
        Console.WriteLine(Line(header));
        Console.WriteLine(Line(widths.Select(w => new string('-', w)).ToArray()));
        foreach (var r in rows) Console.WriteLine(Line(r));
    }

    public static void WriteCsv(string path, IEnumerable<GameEntry> games)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Row("Verdict", "Store", "Game", "Id", "Installed", "WikiDRM", "StoreDRM", "Evidence", "Folder"));
        foreach (var g in games)
            sb.AppendLine(Row(Labels.Verdict(g.Verdict, g.Store), Labels.StoreName(g.Store), g.Name, g.Id,
                g.Installed ? "Yes" : "No", g.WikiDrm, g.StoreDrm, g.Evidence, g.Folder ?? ""));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // BOM: Excel reads UTF-8
    }

    internal static string Row(params string[] cells) =>
        string.Join(",", cells.Select(c => "\"" + c.Replace("\"", "\"\"") + "\""));
}
