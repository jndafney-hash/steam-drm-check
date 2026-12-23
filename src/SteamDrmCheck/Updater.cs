using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SteamDrmCheck;

/// <summary>
/// In-app updates. CI publishes SteamDrmCheck.exe and version.json
/// ({"build": N, "url": ..., "sha256": ...}) to the GitHub release tagged "latest".
/// A newer build is downloaded next to the exe, checked against its SHA-256,
/// swapped in (a running exe can be renamed on Windows, not overwritten) and started.
/// </summary>
public static class Updater
{
    public const string Repo = "jndafney-hash/steam-drm-check";
    public static readonly string VersionUrl = $"https://github.com/{Repo}/releases/download/latest/version.json";

    public sealed record Info(int Build, string Url, string Sha256);

    /// <summary>Build number baked in by CI (-p:BuildNumber). 0 = local build.</summary>
    public static int CurrentBuild
    {
        get
        {
            var v = typeof(Updater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "Build")?.Value;
            return int.TryParse(v, out var b) ? b : 0;
        }
    }

    /// <summary>Only a released build running as an .exe can update itself.</summary>
    public static bool CanUpdate =>
        CurrentBuild > 0 && Environment.ProcessPath is { } p && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static Info? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var build = r.GetProperty("build").GetInt32();
            var url = r.GetProperty("url").GetString();
            var sha = r.GetProperty("sha256").GetString();
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(sha)) return null;
            if (!url.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) return null;
            return new Info(build, url, sha);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Removes the previous version left behind by an update (it was still running then).</summary>
    public static void CleanUp()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        foreach (var f in new[] { exe + ".old", exe + ".new" })
            try { if (File.Exists(f)) File.Delete(f); } catch (Exception) { }
    }

    /// <summary>The newer release, or null if up to date / can't update. Throws if GitHub can't be read.</summary>
    public static async Task<Info?> NewerAsync(HttpClient http)
    {
        if (!CanUpdate) return null;
        var info = Parse(await http.GetStringAsync(VersionUrl))
                   ?? throw new InvalidOperationException("the update information on GitHub is unreadable");
        return info.Build > CurrentBuild ? info : null;
    }

    /// <summary>
    /// Downloads, verifies and swaps in the new exe. Afterwards the exe path holds the new
    /// version (the running one is renamed to .old). Throws on any problem, leaving this version in place.
    /// </summary>
    public static async Task InstallAsync(HttpClient http, Info info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("can't find this program's file");
        string newPath = exe + ".new", oldPath = exe + ".old";
        try
        {
            using var resp = await http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? 0;
            using var ms = new MemoryStream();
            await using (var s = await resp.Content.ReadAsStreamAsync(ct))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (total > 0) progress?.Report((double)ms.Length / total);
                }
            }
            var bytes = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("the download didn't match its checksum");
            if (bytes.Length < 2 || bytes[0] != 'M' || bytes[1] != 'Z')
                throw new InvalidOperationException("the download isn't a Windows program");

            await File.WriteAllBytesAsync(newPath, bytes, ct);
            if (File.Exists(oldPath)) File.Delete(oldPath);
            File.Move(exe, oldPath);
            try
            {
                File.Move(newPath, exe);
            }
            catch (Exception)
            {
                File.Move(oldPath, exe); // put this version back
                throw;
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("no permission to replace the program in its folder. Move it somewhere like your Documents, or download the new version from GitHub.");
        }
        finally
        {
            try { if (File.Exists(newPath)) File.Delete(newPath); } catch (Exception) { }
        }
    }

    /// <summary>Starts the (updated) exe with these arguments.</summary>
    public static Process? Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi);
    }

    /// <summary>
    /// Console mode: returns the exit code of the updated copy if it updated and ran it, otherwise null
    /// (up to date, declined, offline, or anything failed: carry on with this version).
    /// </summary>
    public static async Task<int?> ConsoleCheckAsync(HttpClient http, string[] args, bool interactive)
    {
        if (!CanUpdate) return null;
        var current = CurrentBuild;
        try
        {
            var info = await NewerAsync(http);
            if (info == null)
            {
                Console.WriteLine($"Version {current} (up to date)");
                return null;
            }
            if (interactive)
            {
                Console.Write($"Version {info.Build} is available (you have {current}). Update now? [Y/n] ");
                var answer = Console.ReadLine()?.Trim();
                if (!string.IsNullOrEmpty(answer) && !answer.StartsWith("y", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("Skipping the update.");
                    return null;
                }
            }
            Console.WriteLine($"Downloading version {info.Build}...");
            await InstallAsync(http, info);
            Program.Info($"Updated to version {info.Build}. Starting it...");
            using var p = Start(args.Append("--no-update"))!;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (Exception e)
        {
            Program.Warn($"Couldn't update ({e.Message}). Carrying on with version {current}.");
            return null;
        }
    }
}
