namespace SteamDrmCheck.Tests;

public class FileCheckerTests
{
    [Fact]
    public void Steam_LockedWhenExeHasBindSection()
    {
        using var t = new TempDir();
        t.Pe("bin/game.exe", ".text", ".bind");
        t.Pe("bin/steam_api64.dll", ".text");
        var (v, ev) = FileChecker.Check(Store.Steam, t.Path);
        Assert.Equal(Verdict.Locked, v);
        Assert.Contains("game.exe", ev);
    }

    [Fact]
    public void Steam_ProbablyNeedsSteamWithSteamApi_IgnoresRedistExes()
    {
        using var t = new TempDir();
        t.Pe("game.exe", ".text");
        t.Pe("STEAM_API.dll", ".text");
        t.Pe("_CommonRedist/vcredist.exe", ".bind"); // not the game
        Assert.Equal(Verdict.ProbablyNeedsLauncher, FileChecker.Check(Store.Steam, t.Path).verdict);
    }

    [Fact]
    public void ProbablyDrmFreeWithoutStoreLibraries()
    {
        using var t = new TempDir();
        t.Pe("game.exe", ".text");
        t.Pe("unins000.exe", ".bind");
        t.Pe("steam_api.dll", ".text"); // irrelevant for an Epic copy
        Assert.Equal(Verdict.ProbablyDrmFree, FileChecker.Check(Store.Epic, t.Path).verdict);
        Assert.Equal(Verdict.ProbablyDrmFree, FileChecker.Check(Store.Amazon, t.Path).verdict);
    }

    [Fact]
    public void Epic_MaybeWithEos_AmazonProbablyWithFuel()
    {
        using var t = new TempDir();
        t.Pe("Binaries/Win64/Game-Win64-Shipping.exe", ".text");
        t.Pe("Binaries/Win64/EOSSDK-Win64-Shipping.dll", ".text");
        t.Pe("Binaries/Win64/FuelSDK_x64.dll", ".text");
        Assert.Equal(Verdict.MaybeNeedsLauncher, FileChecker.Check(Store.Epic, t.Path).verdict);
        Assert.Equal(Verdict.ProbablyNeedsLauncher, FileChecker.Check(Store.Amazon, t.Path).verdict);
    }

    [Fact]
    public void UnknownWithoutExe()
    {
        using var t = new TempDir();
        t.File("readme.txt", "hi");
        Assert.Equal(Verdict.Unknown, FileChecker.Check(Store.Steam, t.Path).verdict);
    }
}

public class SourceTests
{
    static string Acf(string id, string name, string dir) =>
        $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{dir}\"\n}}";

    [Fact]
    public void Steam_ReadsLibrariesAndManifests_SkipsTools()
    {
        using var t = new TempDir();
        var steam = System.IO.Path.Combine(t.Path, "Steam");
        var lib2 = System.IO.Path.Combine(t.Path, "Lib2");
        t.File("Steam/steamapps/libraryfolders.vdf",
            $"\"libraryfolders\"\n{{\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{lib2.Replace("\\", "\\\\")}\"\n\t}}\n}}");
        t.File("Steam/steamapps/appmanifest_100.acf", Acf("100", "Game One", "One"));
        t.Pe("Steam/steamapps/common/One/one.exe", ".text");
        t.File("Steam/steamapps/appmanifest_228980.acf", Acf("228980", "Steamworks Common Redistributables", "Steamworks Shared"));
        t.File("Lib2/steamapps/appmanifest_200.acf", Acf("200", "Game Two", "Two"));

        var libs = SteamSource.Libraries(steam);
        Assert.Equal(2, libs.Count);
        var games = SteamSource.Installed(libs).OrderBy(g => g.Id).ToList();
        Assert.Equal(new[] { "100", "200" }, games.Select(g => g.Id));
        Assert.True(games[0].Installed);
        Assert.False(games[1].Installed); // folder missing
    }

    [Fact]
    public void Epic_ReadsGameManifests_SkipsEnginesAddonsAndIncomplete()
    {
        using var t = new TempDir();
        var game = System.IO.Path.Combine(t.Path, "Games", "Cool").Replace("\\", "\\\\");
        Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "Games", "Cool"));
        t.File("M/a.item", $$"""{"AppName":"Cool","DisplayName":"Cool Game™","InstallLocation":"{{game}}","AppCategories":["public","games","applications"]}""");
        t.File("M/b.item", """{"AppName":"UE_5.3","DisplayName":"Unreal Engine","InstallLocation":"x","AppCategories":["engines"]}""");
        t.File("M/c.item", """{"AppName":"Dlc","DisplayName":"DLC","InstallLocation":"x","AppCategories":["games","addons"]}""");
        t.File("M/d.item", """{"AppName":"Half","DisplayName":"Half","InstallLocation":"x","bIsIncompleteInstall":true}""");
        t.File("M/e.item", "{broken");
        var games = EpicSource.Installed(System.IO.Path.Combine(t.Path, "M"));
        var g = Assert.Single(games);
        Assert.Equal("Cool Game™", g.Name);
        Assert.Equal(Store.Epic, g.Store);
        Assert.True(g.Installed);
    }

    [Fact]
    public void Amazon_FindsGameFoldersWithFuelJson()
    {
        using var t = new TempDir();
        t.File("Library/Some Game/fuel.json", "{}");
        t.File("Library/Not A Game/readme.txt", "");
        var games = AmazonSource.Installed(new[] { System.IO.Path.Combine(t.Path, "Library") });
        var g = Assert.Single(games);
        Assert.Equal("Some Game", g.Name);
        Assert.True(g.Installed);
    }
}
