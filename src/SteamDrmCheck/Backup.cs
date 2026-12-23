using System.Text;
using System.Text.RegularExpressions;

namespace SteamDrmCheck;

/// <summary>A place to put backups: a drive, or a cloud service's synced folder.</summary>
public sealed record BackupTarget(string Name, string Path, string Detail, long FreeBytes, bool IsCloud = false, bool IsSystemDrive = false);

/// <summary>
/// Playable backups: copies of game folders that run without their platform.
/// Layout: &lt;target&gt;\&lt;Platform&gt; Game Backups\&lt;Game&gt;\ (e.g. E:\Steam Game Backups\Terraria).
/// Only ever reads game folders; writes only inside the target.
/// </summary>
public static class Backup
{
    static readonly Regex SkipExe = new(@"(_CommonRedist|[\\/]redist|redistributable|directx|vcredist|vc_redist|dxsetup|dotnet|physx|unins\d*\.exe|crash|EasyAntiCheat|BEService|BattlEye|setup|installer|prereq|launcher)", RegexOptions.IgnoreCase);

    public const string InfoFile = "About this backup.txt";

    /// <summary>Installed, and the check says it can run without its platform (or might: test it).</summary>
    public static bool CanBackUp(GameEntry g) =>
        g.Installed && g.Folder != null && g.Verdict is Verdict.DrmFree or Verdict.ProbablyDrmFree or Verdict.MaybeNeedsLauncher;

    public static string PlatformFolder(Store s) => $"{Labels.StoreName(s)} Game Backups";

    /// <summary>Where <paramref name="g"/> goes under <paramref name="target"/>.</summary>
    public static string FolderFor(string target, GameEntry g) =>
        System.IO.Path.Combine(target, PlatformFolder(g.Store), SafeName(g.Name, g.Id));

    public static string SafeName(string name, string id)
    {
        var bad = new HashSet<char>(System.IO.Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var s = new string(name.Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        s = Regex.Replace(s, @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        if (s.Length == 0 || Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)$", RegexOptions.IgnoreCase)) s = "Game " + id;
        return s;
    }

    public static IEnumerable<string> Files(string folder)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(folder, "*", opts);
    }

    public static long SizeOf(string folder)
    {
        long n = 0;
        try
        {
            foreach (var f in Files(folder))
                try { n += new FileInfo(f).Length; } catch (Exception) { }
        }
        catch (Exception) { }
        return n;
    }

    /// <summary>The game's .exe, best guess (the biggest one near the top that isn't a tool or installer).</summary>
    public static string? MainExe(string folder)
    {
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
            return Directory.EnumerateFiles(folder, "*.exe", opts)
                .Where(f => !SkipExe.IsMatch(f[folder.Length..]))
                .OrderBy(f => f[folder.Length..].Count(c => c is '/' or '\\'))
                .ThenByDescending(f => new FileInfo(f).Length)
                .Select(f => System.IO.Path.GetRelativePath(folder, f))
                .FirstOrDefault();
        }
        catch (Exception) { return null; }
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.0} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        _ => $"{Math.Max(1, bytes / 1024)} KB",
    };

    /// <summary>Drives and cloud folders on this PC that backups can go to.</summary>
    public static List<BackupTarget> Targets()
    {
        var list = new List<BackupTarget>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var winDrive = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";

        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.Unknown or DriveType.NoRootDirectory or DriveType.Ram) continue;
                if (!OperatingSystem.IsWindows() && d.DriveType != DriveType.Removable && d.Name != "/") continue;
                var isSystem = OperatingSystem.IsWindows() && d.Name.Equals(winDrive, StringComparison.OrdinalIgnoreCase);
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : d.VolumeLabel + " ";
                var kind = d.DriveType switch
                {
                    DriveType.Removable => "USB drive",
                    DriveType.Network => "Network drive",
                    _ => isSystem ? "This PC's main drive" : "Drive",
                };
                // Windows won't let normal programs write to the root of the system drive.
                var path = isSystem ? System.IO.Path.Combine(home, "Game Backups") : d.RootDirectory.FullName;
                list.Add(new BackupTarget($"{label}({d.Name.TrimEnd('\\', '/')})".Trim(), path,
                    kind + (isSystem ? ": not a real backup if this PC breaks" : ""), d.AvailableFreeSpace, IsSystemDrive: isSystem));
            }
            catch (Exception) { }
        }

        void Cloud(string name, string? dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || list.Any(t => t.Path.Equals(dir, StringComparison.OrdinalIgnoreCase))) return;
            long free = 0;
            try { free = new DriveInfo(System.IO.Path.GetPathRoot(dir)!).AvailableFreeSpace; } catch (Exception) { }
            list.Add(new BackupTarget(name, dir, "Cloud: uploads in the background. Check your plan has room for big games.", free, IsCloud: true));
        }
        Cloud("OneDrive", Environment.GetEnvironmentVariable("OneDrive"));
        Cloud("OneDrive", Environment.GetEnvironmentVariable("OneDriveConsumer"));
        Cloud("Google Drive", System.IO.Path.Combine(home, "Google Drive"));
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.IsReady) Cloud("Google Drive", System.IO.Path.Combine(d.RootDirectory.FullName, "My Drive")); } catch (Exception) { }
        Cloud("Dropbox", System.IO.Path.Combine(home, "Dropbox"));
        Cloud("iCloud Drive", System.IO.Path.Combine(home, "iCloudDrive"));
        return list;
    }

    public static long FreeSpace(string target)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(target));
            return root == null ? 0 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception) { return 0; }
    }

    internal static string InfoText(GameEntry g, string? exe, DateTime when)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{g.Name}  ({Labels.StoreName(g.Store)}, id {g.Id})");
        sb.AppendLine($"Backed up {when:yyyy-MM-dd HH:mm} by Steam DRM Check from: {g.Folder}");
        sb.AppendLine();
        sb.AppendLine($"Check result: {Labels.Verdict(g.Verdict, g.Store)}");
        if (g.Evidence != "") sb.AppendLine($"  Files: {g.Evidence}");
        if (g.WikiDrm != "") sb.AppendLine($"  PCGamingWiki: {g.WikiDrm}");
        sb.AppendLine();
        sb.AppendLine("To play: open this folder and start " + (exe ?? "the game's .exe") + ".");
        sb.AppendLine($"Test it once with {Labels.StoreName(g.Store)} closed. If it starts, this backup plays on its own.");
        if (g.Store == Store.Steam)
            sb.AppendLine("To give it back to Steam instead: copy the folder into steamapps\\common and the .acf file from \"_Steam restore\" into steamapps, then restart Steam.");
        return sb.ToString();
    }
}

/// <summary>
/// Copies games to a target, one after another, on a background thread. Files already in
/// the backup with the same size and date are skipped, so running it again only copies what
/// changed (and an interrupted backup picks up where it stopped).
/// </summary>
public sealed class BackupJob
{
    public IReadOnlyList<GameEntry> Games { get; }
    public string Target { get; }
    public int Index { get; private set; }
    public long BytesDone => Interlocked.Read(ref _bytesDone);
    public long BytesTotal { get; private set; }
    public bool Measuring { get; private set; } = true;
    public bool Finished { get; private set; }
    public bool Cancelled => _cts.IsCancellationRequested;
    public List<GameEntry> Done { get; } = new();
    public List<(GameEntry game, string error)> Failed { get; } = new();
    public GameEntry? Current => Index < Games.Count && !Finished ? Games[Index] : null;
    public DateTime Started { get; } = DateTime.Now;

    /// <summary>Raised on the copying thread, often: throttle before touching the UI.</summary>
    public event Action? Progress;

    readonly CancellationTokenSource _cts = new();
    long _bytesDone;

    public BackupJob(IEnumerable<GameEntry> games, string target)
    {
        Games = games.ToList();
        Target = target;
    }

    public void Cancel() => _cts.Cancel();

    public Task RunAsync() => Task.Run(Run);

    void Run()
    {
        var ct = _cts.Token;
        try
        {
            BytesTotal = Games.Sum(g => Backup.SizeOf(g.Folder!));
            Measuring = false;
            Progress?.Invoke();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (Index = 0; Index < Games.Count; Index++)
            {
                if (ct.IsCancellationRequested) break;
                var g = Games[Index];
                Progress?.Invoke();
                var dest = Backup.FolderFor(Target, g);
                if (!used.Add(dest)) dest += $" ({g.Id})";
                try
                {
                    CopyGame(g, dest, ct);
                    if (!ct.IsCancellationRequested) Done.Add(g);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { Failed.Add((g, e.Message)); }
            }
        }
        finally
        {
            Finished = true;
            Progress?.Invoke();
        }
    }

    void CopyGame(GameEntry g, string dest, CancellationToken ct)
    {
        var src = Path.TrimEndingDirectorySeparator(g.Folder!);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException("the game's folder isn't there any more");
        Directory.CreateDirectory(dest);
        var buffer = new byte[1 << 20];
        foreach (var file in Backup.Files(src))
        {
            ct.ThrowIfCancellationRequested();
            var to = Path.Combine(dest, Path.GetRelativePath(src, file));
            var info = new FileInfo(file);
            var existing = new FileInfo(to);
            if (existing.Exists && existing.Length == info.Length && Math.Abs((existing.LastWriteTimeUtc - info.LastWriteTimeUtc).TotalSeconds) < 2)
            {
                Interlocked.Add(ref _bytesDone, info.Length);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var part = to + ".part";
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    Interlocked.Add(ref _bytesDone, n);
                    Progress?.Invoke();
                }
            }
            File.Move(part, to, true);
            File.SetLastWriteTimeUtc(to, info.LastWriteTimeUtc);
        }

        if (g.Store == Store.Steam)
        {
            // steamapps\common\<game> → steamapps\appmanifest_<id>.acf
            var steamapps = Path.GetDirectoryName(Path.GetDirectoryName(src));
            var acf = steamapps == null ? null : Path.Combine(steamapps, $"appmanifest_{g.Id}.acf");
            if (acf != null && File.Exists(acf))
            {
                Directory.CreateDirectory(Path.Combine(dest, "_Steam restore"));
                File.Copy(acf, Path.Combine(dest, "_Steam restore", Path.GetFileName(acf)), true);
            }
        }
        File.WriteAllText(Path.Combine(dest, Backup.InfoFile), Backup.InfoText(g, Backup.MainExe(src), DateTime.Now));
    }
}
