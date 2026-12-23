using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>
/// The remembered Steam connection: an API key, or a QR sign-in's refresh token.
/// Kept in %LOCALAPPDATA%\SteamDrmCheck\login.bin, encrypted with Windows DPAPI
/// (CurrentUser), so only the same Windows account on the same PC can read it.
/// Never saved anywhere else, never printed.
/// </summary>
public sealed record SavedLogin(string Kind, string Secret, string SteamId, string Account)
{
    public const string ApiKey = "apikey";
    public const string QrSignIn = "qr";

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SteamDrmCheck/login/v1");

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDrmCheck", "login.bin");

    /// <summary>Encryption only exists on Windows; elsewhere nothing is remembered.</summary>
    public static bool CanRemember => OperatingSystem.IsWindows();

    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("kind", Kind);
            w.WriteString("secret", Secret);
            w.WriteString("steamId", SteamId);
            w.WriteString("account", Account);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static SavedLogin? FromJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string S(string n) => r.TryGetProperty(n, out var v) ? v.GetString() ?? "" : "";
            var kind = S("kind");
            var secret = S("secret");
            if ((kind != ApiKey && kind != QrSignIn) || secret == "") return null;
            return new SavedLogin(kind, secret, S("steamId"), S("account"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static SavedLogin? Load(string? path = null)
    {
        path ??= DefaultPath;
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return FromJson(Encoding.UTF8.GetString(plain));
        }
        catch (Exception)
        {
            return null; // other Windows user, other PC, or damaged: ask again
        }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(ToJson()), Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, cipher);
    }

    /// <summary>Deletes the remembered login. True if there was one.</summary>
    public static bool Forget(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }
}
