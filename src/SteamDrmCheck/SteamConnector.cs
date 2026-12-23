namespace SteamDrmCheck;

/// <summary>How we ask Steam for the owned-games list: ?key= (API key) or ?access_token= (QR sign-in).</summary>
public sealed record Connection(string Param, string Value, string SteamId, string Account, SavedLogin? ToSave, bool FromSaved)
{
    public bool IsQr => Param == "access_token";
}

public static class SteamConnector
{
    public static string? LocalSteamId(Options o, string? steamPath) =>
        o.SteamId ?? (steamPath != null ? SteamSource.SteamId(steamPath) : null);

    /// <summary>
    /// A connection without asking: a key from the command line / STEAM_API_KEY, else the saved login.
    /// Returns a problem to show if a saved login no longer works (it is then forgotten) or Steam can't be reached.
    /// </summary>
    public static async Task<(Connection? conn, string? problem)> AutomaticAsync(Options o, SteamLogin login, string? localId)
    {
        var key = o.ApiKey ?? Environment.GetEnvironmentVariable("STEAM_API_KEY");
        if (!string.IsNullOrWhiteSpace(key))
            return localId == null
                ? (null, "Couldn't find your SteamID for the API key (use --steam-id).")
                : (new Connection("key", key.Trim(), localId, "", null, false), null);

        var saved = SavedLogin.Load();
        if (saved == null) return (null, null);
        if (saved.Kind == SavedLogin.ApiKey)
        {
            var id = localId ?? (saved.SteamId != "" ? saved.SteamId : null);
            return id == null ? (null, null) : (new Connection("key", saved.Secret, id, saved.Account, null, true), null);
        }
        try
        {
            var access = await login.AccessTokenAsync(saved.Secret, saved.SteamId);
            return (new Connection("access_token", access, o.SteamId ?? saved.SteamId, saved.Account, null, true), null);
        }
        catch (SteamRefusedException e)
        {
            SavedLogin.Forget();
            return (null, $"Your saved Steam sign-in no longer works ({e.Message}). Please connect again.");
        }
        catch (Exception e)
        {
            return (null, $"Couldn't reach Steam to use your saved sign-in ({e.Message}).");
        }
    }

    /// <summary>
    /// The owned-games list. On success saves the login if the user asked to remember it.
    /// If Steam refuses a saved login, forgets it. Throws on failure.
    /// </summary>
    public static async Task<Dictionary<string, string>> OwnedGamesAsync(Online online, Connection c)
    {
        try
        {
            var owned = await online.OwnedSteamGamesAsync(c.Param, c.Value, c.SteamId);
            if (owned.Count > 0) c.ToSave?.Save();
            return owned;
        }
        catch (SteamRefusedException)
        {
            if (c.FromSaved) SavedLogin.Forget();
            throw;
        }
    }

    public const string QrSecurityNote =
        "Signs this app in to your Steam account. It only reads your games list, but a stolen copy of the sign-in " +
        "could be used to get into your account, so it's only kept (encrypted, for your Windows user) if you say so.";

    public const string KeySecurityNote =
        "An API key can only read Steam data. It can't sign in to your account or buy anything.";

    public const string RememberNote =
        "Saved encrypted, so only your Windows account on this PC can read it. You can forget it any time in Settings.";

    public const string EmptyLibraryHint =
        "Steam returned no games. Is 'Game details' set to Public in your Steam profile's privacy settings?";
}
