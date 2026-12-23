namespace SteamDrmCheck;

public enum Store { Steam, Epic, Gog, Amazon }

/// <summary>Ordered from "keep it" to "can't tell" (results are sorted by this).</summary>
public enum Verdict
{
    DrmFree,               // PCGamingWiki: runs without the launcher
    ProbablyDrmFree,       // files: no sign of the store's DRM
    MaybeNeedsLauncher,    // files: an SDK that some games use to check ownership
    ProbablyNeedsLauncher, // files: the store's game library (steam_api, FuelSDK)
    NeedsLauncher,         // PCGamingWiki: the store's (or other) DRM
    Locked,                // files: exe wrapped in Steam DRM (SteamStub)
    Unknown,
}

public sealed class GameEntry
{
    public required Store Store { get; init; }
    public required string Id { get; init; }
    public required string Name { get; set; }
    public string? Folder { get; set; }
    public bool Installed { get; set; }
    public Verdict Verdict { get; set; } = Verdict.Unknown;
    public string Evidence { get; set; } = "";
    public string WikiDrm { get; set; } = "";
    public string StoreDrm { get; set; } = "";
}

public static class Labels
{
    public static string StoreName(Store s) => s switch
    {
        Store.Steam => "Steam",
        Store.Epic => "Epic",
        Store.Gog => "GOG",
        Store.Amazon => "Amazon",
        _ => s.ToString(),
    };

    public static string Verdict(Verdict v, Store s) => v switch
    {
        SteamDrmCheck.Verdict.DrmFree => "DRM-free",
        SteamDrmCheck.Verdict.ProbablyDrmFree => "Probably DRM-free",
        SteamDrmCheck.Verdict.MaybeNeedsLauncher => "Maybe needs platform",
        SteamDrmCheck.Verdict.ProbablyNeedsLauncher => "Probably needs platform",
        SteamDrmCheck.Verdict.NeedsLauncher => "Needs platform",
        SteamDrmCheck.Verdict.Locked => "Locked",
        _ => "Unknown",
    };
}
