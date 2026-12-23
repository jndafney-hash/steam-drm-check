using SteamDrmCheck.Gui;
using Avalonia.Headless.XUnit;

namespace SteamDrmCheck.Tests;

public class BackupTests
{
    static GameEntry Game(TempDir t, Store store, string id, string name, Verdict v, string folder)
    {
        t.Pe(folder + "/game.exe", ".text");
        t.File(folder + "/data/level1.dat", "level one");
        return new GameEntry { Store = store, Id = id, Name = name, Verdict = v, Installed = true, Folder = Path.Combine(t.Path, folder) };
    }

    [Fact]
    public void CanBackUp_OnlyGamesThatRunWithoutTheirPlatform()
    {
        GameEntry G(Verdict v, bool inst = true) => new() { Store = Store.Steam, Id = "1", Name = "x", Verdict = v, Installed = inst, Folder = inst ? "/x" : null };
        Assert.True(Backup.CanBackUp(G(Verdict.DrmFree)));
        Assert.True(Backup.CanBackUp(G(Verdict.ProbablyDrmFree)));
        Assert.True(Backup.CanBackUp(G(Verdict.MaybeNeedsLauncher)));
        Assert.False(Backup.CanBackUp(G(Verdict.ProbablyNeedsLauncher)));
        Assert.False(Backup.CanBackUp(G(Verdict.NeedsLauncher)));
        Assert.False(Backup.CanBackUp(G(Verdict.Locked)));
        Assert.False(Backup.CanBackUp(G(Verdict.DrmFree, inst: false)));
    }

    [Fact]
    public void FolderFor_PlatformFolderThenSafeGameName()
    {
        var g = new GameEntry { Store = Store.Gog, Id = "12", Name = "Witcher: Enhanced? <Edition>." };
        Assert.Equal(Path.Combine("T", "GOG Game Backups", "Witcher Enhanced Edition"), Backup.FolderFor("T", g));
        Assert.Equal("Game 5", Backup.SafeName("CON", "5"));
        Assert.Equal("Epic Game Backups", Backup.PlatformFolder(Store.Epic));
    }

    [Fact]
    public async Task Job_CopiesEachPlatformIntoItsFolder_AndSkipsUnchangedFiles()
    {
        using var t = new TempDir();
        t.File("lib/steamapps/appmanifest_105600.acf", "\"AppState\" {}");
        var steam = Game(t, Store.Steam, "105600", "Terraria", Verdict.DrmFree, "lib/steamapps/common/Terraria");
        var gog = Game(t, Store.Gog, "7", "Gog Game", Verdict.ProbablyDrmFree, "gog/Gog Game");
        var target = Path.Combine(t.Path, "Drive");

        var job = new BackupJob(new[] { steam, gog }, target);
        await job.RunAsync();
        Assert.True(job.Finished);
        Assert.Empty(job.Failed);
        Assert.Equal(2, job.Done.Count);
        var st = Path.Combine(target, "Steam Game Backups", "Terraria");
        Assert.Equal("level one", File.ReadAllText(Path.Combine(st, "data", "level1.dat")));
        Assert.True(File.Exists(Path.Combine(st, "game.exe")));
        Assert.True(File.Exists(Path.Combine(st, "_Steam restore", "appmanifest_105600.acf")));
        var about = File.ReadAllText(Path.Combine(st, Backup.InfoFile));
        Assert.Contains("start game.exe", about);
        Assert.Contains("DRM-free", about);
        Assert.True(File.Exists(Path.Combine(target, "GOG Game Backups", "Gog Game", "game.exe")));
        Assert.Equal(job.BytesTotal, job.BytesDone);

        // Again: nothing changed, nothing rewritten; a changed file is copied.
        var copied = Path.Combine(st, "data", "level1.dat");
        File.SetLastWriteTimeUtc(copied, File.GetLastWriteTimeUtc(Path.Combine(steam.Folder!, "data", "level1.dat")));
        var stamp = new FileInfo(copied).CreationTimeUtc;
        File.WriteAllText(Path.Combine(steam.Folder!, "data", "level2.dat"), "two");
        await new BackupJob(new[] { steam }, target).RunAsync();
        Assert.Equal("two", File.ReadAllText(Path.Combine(st, "data", "level2.dat")));
        Assert.Equal(stamp, new FileInfo(copied).CreationTimeUtc);
        Assert.Empty(Directory.GetFiles(target, "*.part", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Job_MissingFolderIsReportedAndTheRestCarriesOn()
    {
        using var t = new TempDir();
        var gone = new GameEntry { Store = Store.Epic, Id = "x", Name = "Gone", Verdict = Verdict.DrmFree, Installed = true, Folder = Path.Combine(t.Path, "nope") };
        var ok = Game(t, Store.Epic, "y", "Here", Verdict.DrmFree, "epic/Here");
        var job = new BackupJob(new[] { gone, ok }, Path.Combine(t.Path, "Drive"));
        await job.RunAsync();
        Assert.Single(job.Failed);
        Assert.Single(job.Done);
    }

    [Fact]
    public void Gog_ReadsInfoFiles_SkipsDlc()
    {
        using var t = new TempDir();
        t.File("GOG Games/Witcher/goggame-1207664643.info", """{"gameId":"1207664643","rootGameId":"1207664643","name":"The Witcher"}""");
        t.Pe("GOG Games/Witcher/witcher.exe", ".text");
        t.File("GOG Games/Witcher DLC/goggame-2.info", """{"gameId":"2","rootGameId":"1207664643","name":"Some DLC"}""");
        t.File("GOG Games/Not GOG/readme.txt", "x");
        var games = GogSource.Installed(new[] { Path.Combine(t.Path, "GOG Games") });
        var g = Assert.Single(games);
        Assert.Equal("The Witcher", g.Name);
        Assert.Equal(Store.Gog, g.Store);
        Assert.Equal("1207664643", g.Id);
        Assert.True(g.Installed);
    }

    [Fact]
    public void Gog_GalaxySdkIsMaybe_WikiReadsGogRow()
    {
        using var t = new TempDir();
        t.Pe("game.exe", ".text");
        t.Pe("Galaxy64.dll", ".text");
        Assert.Equal(Verdict.MaybeNeedsLauncher, FileChecker.Check(Store.Gog, t.Path).verdict);
        var wiki = Wiki.ParseAvailability("{{Availability/row| GOG.com | the_witcher | DRM-free | | Windows }}", Store.Gog, "The Witcher");
        Assert.Equal(Verdict.DrmFree, Wiki.Combine(Verdict.MaybeNeedsLauncher, wiki.Drm));
        Assert.Equal("Needs platform", Labels.Verdict(Verdict.NeedsLauncher, Store.Epic));
        Assert.Equal("Maybe needs platform", Labels.Verdict(Verdict.MaybeNeedsLauncher, Store.Gog));
    }
}
