using System.Text;

namespace SteamDrmCheck;

/// <summary>Reads the section names of a Windows .exe/.dll (PE file) header.</summary>
public static class PeFile
{
    public static List<string>? Sections(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Sections(fs);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static List<string>? Sections(Stream s)
    {
        try
        {
            using var br = new BinaryReader(s, Encoding.ASCII, leaveOpen: true);
            if (s.Length < 64 || br.ReadUInt16() != 0x5A4D) return null;          // "MZ"
            s.Position = 0x3C;
            long pe = br.ReadInt32();
            if (pe <= 0 || pe > s.Length - 24) return null;
            s.Position = pe;
            if (br.ReadUInt32() != 0x00004550) return null;                        // "PE\0\0"
            br.ReadUInt16();                                                        // machine
            int count = br.ReadUInt16();
            s.Position = pe + 20;
            int optSize = br.ReadUInt16();
            s.Position = pe + 24 + optSize;
            var names = new List<string>();
            for (int i = 0; i < count && i < 96; i++)
            {
                var raw = br.ReadBytes(40);
                if (raw.Length < 40) break;
                names.Add(Encoding.ASCII.GetString(raw, 0, 8).TrimEnd('\0'));
            }
            return names;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
