using QRCoder;

namespace SteamDrmCheck;

/// <summary>Draws a QR code in the console with half-block characters (two modules per line).</summary>
public static class QrConsole
{
    public static List<string> Lines(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.L); // includes a 4-module quiet zone
        var m = data.ModuleMatrix;
        int n = m.Count;
        var lines = new List<string>();
        for (int y = 0; y < n; y += 2)
        {
            var row = new char[n];
            for (int x = 0; x < n; x++)
            {
                bool top = m[y][x], bottom = y + 1 < n && m[y + 1][x];
                row[x] = (top, bottom) switch
                {
                    (true, true) => '\u2588',  // █
                    (true, false) => '\u2580', // ▀
                    (false, true) => '\u2584', // ▄
                    _ => ' ',
                };
            }
            lines.Add(new string(row));
        }
        return lines;
    }

    /// <summary>Black modules on white, whatever the console's colours are, so phones can scan it.</summary>
    public static void Print(string text)
    {
        var (fg, bg) = (Console.ForegroundColor, Console.BackgroundColor);
        foreach (var line in Lines(text))
        {
            Console.Write("  ");
            Console.ForegroundColor = ConsoleColor.Black;
            Console.BackgroundColor = ConsoleColor.White;
            Console.Write(line);
            Console.ForegroundColor = fg;
            Console.BackgroundColor = bg;
            Console.WriteLine();
        }
    }
}
