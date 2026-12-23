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

    /// <summary>
    /// Returns the exit code of the updated copy if it updated and ran it, otherwise null
    /// (up to date, declined, offline, or anything failed: carry on with this version).
    /// </summary>
    public static async Task<int?> CheckAsync(HttpClient http, string[] args, bool interactive)
    {
        var exe = Environment.ProcessPath;
        var current = CurrentBuild;
        if (current == 0 || exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return null; // local/dev build: nothing to compare against

        string newPath = exe + ".new", oldPath = exe + ".old";
        try
        {
            var info = Parse(await http.GetStringAsync(VersionUrl));
            if (info == null) throw new InvalidOperationException("the update information on GitHub is unreadable");
            if (info.Build <= current)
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
            var bytes = await http.GetByteArrayAsync(info.Url);
            var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (!hash.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("the download didn't match its checksum");
            if (bytes.Length < 2 || bytes[0] != 'M' || bytes[1] != 'Z')
                throw new InvalidOperationException("the download isn't a Windows program");

            await File.WriteAllBytesAsync(newPath, bytes);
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

            Program.Info($"Updated to version {info.Build}. Starting it...");
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--no-update");
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        catch (UnauthorizedAccessException)
        {
            Program.Warn("Can't update: no permission to replace the program in its folder. Move it somewhere like your Documents, or download the new version from GitHub.");
        }
        catch (Exception e)
        {
            Program.Warn($"Couldn't check for updates ({e.Message}). Carrying on with version {current}.");
        }
        try { if (File.Exists(newPath)) File.Delete(newPath); } catch (Exception) { }
        return null;
    }
}
