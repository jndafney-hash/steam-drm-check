using System.Text;

namespace SteamDrmCheck.Tests;

/// <summary>Temporary folder tree + minimal PE files for tests.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "drmtest_" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string relative, string content = "")
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    public string Pe(string relative, params string[] sections)
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, PeBytes(sections));
        return p;
    }

    public static byte[] PeBytes(params string[] sections)
    {
        var b = new byte[0x400];
        b[0] = (byte)'M'; b[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(b, 0x80);
        BitConverter.GetBytes((ushort)0x8664).CopyTo(b, 0x84);
        BitConverter.GetBytes((ushort)sections.Length).CopyTo(b, 0x86);
        BitConverter.GetBytes((ushort)0xF0).CopyTo(b, 0x94);
        var off = 0x80 + 24 + 0xF0;
        for (int i = 0; i < sections.Length; i++)
            Encoding.ASCII.GetBytes(sections[i]).CopyTo(b, off + 40 * i);
        return b;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (Exception) { }
    }
}
