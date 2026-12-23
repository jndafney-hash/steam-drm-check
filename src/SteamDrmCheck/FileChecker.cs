using System.Text.RegularExpressions;

namespace SteamDrmCheck;

/// <summary>Guesses from an installed game's files whether it needs its launcher.</summary>
public static class FileChecker
{
    // Installers, redistributables, crash reporters, anti-cheat: not the game.
    static readonly Regex SkipExe = new(@"(_CommonRedist|[\\/]redist|redistributable|directx|vcredist|vc_redist|dxsetup|dotnet|physx|unins\d*\.exe|crash|EasyAntiCheat|BEService|BattlEye|setup|installer|prereq)", RegexOptions.IgnoreCase);
    static readonly Regex SteamApi = new(@"^steam_api(64)?\.dll$", RegexOptions.IgnoreCase);
    static readonly Regex EpicSdk = new(@"^EOSSDK-Win(32|64)-Shipping\.dll$", RegexOptions.IgnoreCase);
    static readonly Regex GogSdk = new(@"^Galaxy(64)?\.dll$", RegexOptions.IgnoreCase);
    static readonly Regex AmazonSdk = new(@"^FuelSDK.*\.dll$", RegexOptions.IgnoreCase);

    public static (Verdict verdict, string evidence) Check(Store store, string folder)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 4,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var exes = new List<string>();
        var dlls = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", opts))
            {
                var ext = Path.GetExtension(f);
                if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SkipExe.IsMatch(f.Substring(folder.Length))) exes.Add(f);
                }
                else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    dlls.Add(Path.GetFileName(f));
                }
            }
        }
        catch (Exception e)
        {
            return (Verdict.Unknown, "couldn't read the game folder: " + e.Message);
        }

        // Steam's DRM wrapper can be in any store's copy of a game (Steam keys sold elsewhere).
        var bound = exes.Where(e => PeFile.Sections(e)?.Contains(".bind") == true)
                        .Select(e => Path.GetRelativePath(folder, e)).ToList();
        if (bound.Count > 0) return (Verdict.Locked, "Steam DRM wrapper in: " + string.Join("; ", bound));

        string Found(Regex r) => string.Join(", ", dlls.Where(d => r.IsMatch(d)).Distinct(StringComparer.OrdinalIgnoreCase));

        switch (store)
        {
            case Store.Steam:
                var api = Found(SteamApi);
                if (api != "") return (Verdict.ProbablyNeedsLauncher, "uses " + api);
                break;
            case Store.Epic:
                var eos = Found(EpicSdk);
                if (eos != "") return (Verdict.MaybeNeedsLauncher, $"uses {eos} (Epic Online Services; some games use it to check ownership, many only for online features)");
                break;
            case Store.Gog:
                var galaxy = Found(GogSdk);
                if (galaxy != "") return (Verdict.MaybeNeedsLauncher, $"uses {galaxy} (GOG Galaxy SDK; almost always only achievements or online play)");
                break;
            case Store.Amazon:
                var fuel = Found(AmazonSdk);
                if (fuel != "") return (Verdict.ProbablyNeedsLauncher, $"uses {fuel} (Amazon's ownership check)");
                break;
        }

        if (exes.Count == 0) return (Verdict.Unknown, "no game .exe found");
        return (Verdict.ProbablyDrmFree, $"no {Labels.StoreName(store)} DRM found in the files");
    }
}
