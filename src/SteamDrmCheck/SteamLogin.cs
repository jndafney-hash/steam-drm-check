using System.Text;
using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>
/// Steam's QR sign-in (the same one the Steam website uses): the Steam mobile app
/// scans a code and approves; we get a refresh token (valid for months) and short-lived
/// access tokens. Unofficial for third-party apps, so failures fall back to the API key.
/// </summary>
public sealed class SteamLogin
{
    const string Auth = "https://api.steampowered.com/IAuthenticationService/";
    readonly HttpClient _http;

    public SteamLogin(HttpClient http) => _http = http;

    public sealed class QrSession
    {
        public required string ClientId { get; set; }
        public required string RequestId { get; init; }
        public required string ChallengeUrl { get; set; }
        public TimeSpan Interval { get; init; }
    }

    public sealed record Approved(string RefreshToken, string AccessToken, string Account);

    public async Task<QrSession> BeginQrAsync()
    {
        var json = await PostAsync("BeginAuthSessionViaQR/v1/", new()
        {
            ["device_friendly_name"] = "Steam DRM Check",
            ["platform_type"] = "2", // web browser: the token type the Steam web API accepts
        });
        return ParseBegin(json) ?? throw new InvalidOperationException("Steam didn't start a QR sign-in");
    }

    /// <summary>Null while waiting for the phone. Updates the session when Steam issues a fresh code.</summary>
    public async Task<Approved?> PollAsync(QrSession s)
    {
        var json = await PostAsync("PollAuthSessionStatus/v1/", new()
        {
            ["client_id"] = s.ClientId,
            ["request_id"] = s.RequestId,
        });
        return ParsePoll(json, s);
    }

    /// <summary>A fresh access token from the saved refresh token. Throws if Steam refuses (expired / signed out).</summary>
    public async Task<string> AccessTokenAsync(string refreshToken, string steamId)
    {
        var json = await PostAsync("GenerateAccessTokenForApp/v1/", new()
        {
            ["refresh_token"] = refreshToken,
            ["steamid"] = steamId,
        });
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("response", out var r) && r.TryGetProperty("access_token", out var t)
            && !string.IsNullOrEmpty(t.GetString()))
            return t.GetString()!;
        throw new SteamRefusedException("Steam didn't renew the sign-in");
    }

    async Task<string> PostAsync(string method, Dictionary<string, string> form)
    {
        using var resp = await _http.PostAsync(Auth + method, new FormUrlEncodedContent(form));
        // Steam reports the result in x-eresult (1 = OK) as well as the HTTP status.
        if (resp.Headers.TryGetValues("x-eresult", out var er) && er.FirstOrDefault() is { } code && code != "1")
            throw new SteamRefusedException(code switch
            {
                "9" => "the code expired",
                "27" => "the code expired",
                "29" => "sign-in was declined",
                "15" => "Steam refused it: signed out or expired",
                "84" => "Steam says to slow down; try again in a few minutes",
                _ => $"Steam answered with error {code}",
            });
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync();
    }

    public static QrSession? ParseBegin(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var r)) return null;
        var client = Str(r, "client_id");
        var request = Str(r, "request_id");
        var url = Str(r, "challenge_url");
        if (client == null || request == null || url == null) return null;
        var interval = r.TryGetProperty("interval", out var i) && i.TryGetDouble(out var sec) ? sec : 5;
        return new QrSession
        {
            ClientId = client,
            RequestId = request,
            ChallengeUrl = url,
            Interval = TimeSpan.FromSeconds(Math.Clamp(interval, 1, 30)),
        };
    }

    public static Approved? ParsePoll(string json, QrSession s)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var r)) return null;
        if (Str(r, "new_challenge_url") is { } newUrl) s.ChallengeUrl = newUrl;
        if (Str(r, "new_client_id") is { } newClient) s.ClientId = newClient;
        var refresh = Str(r, "refresh_token");
        var access = Str(r, "access_token");
        if (refresh == null || access == null) return null;
        return new Approved(refresh, access, Str(r, "account_name") ?? "");
    }

    /// <summary>The SteamID64 inside a Steam access/refresh token (a JWT's "sub" claim).</summary>
    public static string? SteamIdFromToken(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length < 2) return null;
            var b64 = parts[1].Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
            var sub = Str(doc.RootElement, "sub");
            return sub != null && sub.All(char.IsDigit) ? sub : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(v.GetString())
            ? v.GetString() : null;
}
