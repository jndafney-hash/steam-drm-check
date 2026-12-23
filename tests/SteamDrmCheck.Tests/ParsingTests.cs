namespace SteamDrmCheck.Tests;

public class VdfTests
{
    [Fact]
    public void LibraryPaths_ReadsNewAndOldFormat()
    {
        var text = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\t\t\"D:\\\\Games\\\\SteamLibrary\"\n\t\"contentstatsid\"\t\t\"123\"\n}";
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\Games\SteamLibrary" }, Vdf.LibraryPaths(text));
    }

    [Fact]
    public void Value_UnescapesQuotes()
    {
        var acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"300\"\n\t\"name\"\t\t\"Free \\\"Quoted\\\" Game\"\n}";
        Assert.Equal("300", Vdf.Value(acf, "appid"));
        Assert.Equal("Free \"Quoted\" Game", Vdf.Value(acf, "name"));
        Assert.Null(Vdf.Value(acf, "installdir"));
    }

    [Fact]
    public void MostRecentSteamId_PrefersMostRecent()
    {
        var text = "\"users\"\n{\n\t\"76561190000000001\"\n\t{\n\t\t\"MostRecent\"\t\t\"0\"\n\t}\n\t\"76561190000000002\"\n\t{\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}";
        Assert.Equal("76561190000000002", Vdf.MostRecentSteamId(text));
        Assert.Equal("76561190000000001", Vdf.MostRecentSteamId(text.Replace("\"1\"", "\"0\"")));
    }
}

public class PeFileTests
{
    [Fact]
    public void Sections_ReadsNames()
    {
        using var s = new MemoryStream(TempDir.PeBytes(".text", ".data", ".bind"));
        Assert.Equal(new[] { ".text", ".data", ".bind" }, PeFile.Sections(s));
    }

    [Fact]
    public void Sections_NullForNonPe()
    {
        using var s = new MemoryStream(new byte[200]);
        Assert.Null(PeFile.Sections(s));
    }
}

public class WikiTests
{
    const string Page = """
        {{Availability|
        {{Availability/row| Amazon.com | B00X | Steam | | | Windows }}
        {{Availability/row| Amazon Games | amzn1 | DRM-free | DRM-free when launched directly. | | Windows }}
        {{Availability/row| Epic Games Store | fortnite | Epic Games Store | Requires the {{store|Epic}} launcher. | | Windows }}
        {{Availability/row| GOG.com | game | DRM-free | | | Windows }}
        {{Availability/row| Steam | 105600 | Steam, Denuvo | | | Windows, OS X, Linux }}
        }}
        """;

    [Fact]
    public void ParseAvailability_PicksTheStoreRow()
    {
        Assert.Equal("Steam, Denuvo", Wiki.ParseAvailability(Page, Store.Steam, "P").Drm);
        var epic = Wiki.ParseAvailability(Page, Store.Epic, "P");
        Assert.Equal("Epic Games Store", epic.Drm);
        Assert.Equal("Requires the launcher.", epic.Note);
    }

    [Fact]
    public void ParseAvailability_AmazonSkipsSteamKeyRows()
    {
        var a = Wiki.ParseAvailability(Page, Store.Amazon, "P");
        Assert.Equal("DRM-free", a.Drm);
        Assert.Equal("DRM-free when launched directly.", a.Note);
    }

    [Fact]
    public void ParseAvailability_NoRowKeepsPage()
    {
        var info = Wiki.ParseAvailability("no rows", Store.Steam, "Page");
        Assert.Equal("", info.Drm);
        Assert.Equal("(on wiki, no DRM info for this store)", info.ToString());
    }

    [Theory]
    [InlineData(Verdict.ProbablyNeedsLauncher, "DRM-free", Verdict.DrmFree)]
    [InlineData(Verdict.ProbablyDrmFree, "Steam", Verdict.NeedsLauncher)]
    [InlineData(Verdict.Unknown, "Steam, Denuvo", Verdict.NeedsLauncher)]
    [InlineData(Verdict.ProbablyDrmFree, "unknown", Verdict.ProbablyDrmFree)]
    [InlineData(Verdict.ProbablyDrmFree, "", Verdict.ProbablyDrmFree)]
    [InlineData(Verdict.Locked, "DRM-free", Verdict.Locked)]
    public void Combine_WikiOverridesFileGuessExceptLocked(Verdict files, string wiki, Verdict expected) =>
        Assert.Equal(expected, Wiki.Combine(files, wiki));

    [Fact]
    public void CleanTitle_DropsTrademarkSigns() =>
        Assert.Equal("Control Ultimate Edition", Wiki.CleanTitle("Control\u2122  Ultimate Edition\u00AE"));

    [Fact]
    public void WikiInfo_RoundTrips()
    {
        var w = new WikiInfo("DRM-free", "note | x", "Page");
        Assert.Equal(w, WikiInfo.Deserialize(w.Serialize()));
    }
}

public class OptionsTests
{
    [Fact]
    public void Parse_AcceptsSeveralSpellings()
    {
        var o = Options.Parse(new[] { "-SteamPath", "D:\\Steam", "--steam-id=7656", "--amazon-library", "A", "--amazon-library", "B", "--stores", "epic, amazon", "--offline" });
        Assert.Equal("D:\\Steam", o.SteamPath);
        Assert.Equal("7656", o.SteamId);
        Assert.Equal(new[] { "A", "B" }, o.AmazonLibraries);
        Assert.Equal(new HashSet<Store> { Store.Epic, Store.Amazon }, o.Stores);
        Assert.True(o.Offline);
    }

    [Fact]
    public void Parse_RejectsUnknown()
    {
        Assert.Throws<ArgumentException>(() => Options.Parse(new[] { "--bogus" }));
        Assert.Throws<ArgumentException>(() => Options.Parse(new[] { "--stores", "origin" }));
        Assert.Throws<ArgumentException>(() => Options.Parse(new[] { "--api-key" }));
    }
}

public class UpdaterTests
{
    [Fact]
    public void Parse_ReadsVersionJson()
    {
        var info = Updater.Parse("""{"build": 12, "url": "https://github.com/jndafney-hash/steam-drm-check/releases/download/latest/SteamDrmCheck.exe", "sha256": "ABC"}""");
        Assert.Equal(12, info!.Build);
    }

    [Fact]
    public void Parse_RejectsOtherHostsAndJunk()
    {
        Assert.Null(Updater.Parse("""{"build": 12, "url": "https://evil.example/x.exe", "sha256": "ABC"}"""));
        Assert.Null(Updater.Parse("not json"));
        Assert.Null(Updater.Parse("""{"build": 12}"""));
    }
}

public class OutputTests
{
    [Fact]
    public void Row_QuotesAndEscapes() =>
        Assert.Equal("\"a\",\"b \"\"c\"\"\",\"\"", Output.Row("a", "b \"c\"", ""));
}

public class CacheTests
{
    [Fact]
    public void SavesAndLoads()
    {
        using var t = new TempDir();
        var path = System.IO.Path.Combine(t.Path, "sub", "cache.json");
        var c = new Cache(path);
        c.Set("store:1", "Denuvo");
        c.Save();
        Assert.True(new Cache(path).TryGet("store:1", out var v));
        Assert.Equal("Denuvo", v);
        Assert.False(new Cache(path).TryGet("store:2", out _));
    }

    [Fact]
    public void IgnoresCorruptFile()
    {
        using var t = new TempDir();
        var c = new Cache(t.File("cache.json", "{not json"));
        Assert.False(c.TryGet("x", out _));
    }
}

public class StoreNoticeTests
{
    [Theory]
    [InlineData(Verdict.Unknown, "Denuvo Anti-Tampering", Verdict.NeedsLauncher)]
    [InlineData(Verdict.DrmFree, "Denuvo Anti-Tampering", Verdict.NeedsLauncher)]
    [InlineData(Verdict.ProbablyDrmFree, "Account: Rockstar Games", Verdict.ProbablyDrmFree)]
    [InlineData(Verdict.Unknown, "", Verdict.Unknown)]
    [InlineData(Verdict.Locked, "Denuvo", Verdict.Locked)]
    public void WithStoreNotice(Verdict v, string notice, Verdict expected) =>
        Assert.Equal(expected, Wiki.WithStoreNotice(v, notice));
}

public class LoginTests
{
    [Fact]
    public void SavedLogin_JsonRoundTrip_RejectsJunk()
    {
        var l = new SavedLogin(SavedLogin.QrSignIn, "tok\"en", "76561190000000002", "me");
        Assert.Equal(l, SavedLogin.FromJson(l.ToJson()));
        Assert.Null(SavedLogin.FromJson("""{"kind":"other","secret":"x"}"""));
        Assert.Null(SavedLogin.FromJson("""{"kind":"apikey","secret":""}"""));
        Assert.Null(SavedLogin.FromJson("junk"));
    }

    [Fact]
    public void SavedLogin_NothingSavedOffWindows()
    {
        if (OperatingSystem.IsWindows()) return;
        using var t = new TempDir();
        var path = System.IO.Path.Combine(t.Path, "login.bin");
        new SavedLogin(SavedLogin.ApiKey, "k", "1", "").Save(path);
        Assert.False(File.Exists(path));
        Assert.Null(SavedLogin.Load(path));
        Assert.False(SavedLogin.Forget(path));
    }

    [Fact]
    public void ParseBegin_ReadsSession()
    {
        var s = SteamLogin.ParseBegin("""{"response":{"client_id":"123","challenge_url":"https://s.team/q/1/123","request_id":"AAE=","interval":5,"version":1}}""");
        Assert.NotNull(s);
        Assert.Equal("123", s!.ClientId);
        Assert.Equal(TimeSpan.FromSeconds(5), s.Interval);
        Assert.Null(SteamLogin.ParseBegin("""{"response":{}}"""));
    }

    [Fact]
    public void ParsePoll_WaitingNewCodeAndApproved()
    {
        var s = SteamLogin.ParseBegin("""{"response":{"client_id":"1","challenge_url":"u1","request_id":"r"}}""")!;
        Assert.Null(SteamLogin.ParsePoll("""{"response":{}}""", s));
        Assert.Null(SteamLogin.ParsePoll("""{"response":{"new_challenge_url":"u2","new_client_id":"2"}}""", s));
        Assert.Equal("u2", s.ChallengeUrl);
        Assert.Equal("2", s.ClientId);
        var ok = SteamLogin.ParsePoll("""{"response":{"refresh_token":"R","access_token":"A","account_name":"me"}}""", s);
        Assert.Equal(new SteamLogin.Approved("R", "A", "me"), ok);
    }

    [Fact]
    public void SteamIdFromToken_ReadsJwtSub()
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var jwt = B64("""{"alg":"EdDSA"}""") + "." + B64("""{"iss":"steam","sub":"76561190000000002","aud":["web"]}""") + ".sig";
        Assert.Equal("76561190000000002", SteamLogin.SteamIdFromToken(jwt));
        Assert.Null(SteamLogin.SteamIdFromToken("not-a-jwt"));
    }

    [Fact]
    public void QrConsole_DrawsSquareCode()
    {
        var lines = QrConsole.Lines("https://s.team/q/1/1234567890123456789");
        Assert.True(lines.Count > 10);
        Assert.All(lines, l => Assert.Equal(lines[0].Length, l.Length));
        Assert.Equal((lines[0].Length + 1) / 2, lines.Count);
    }

    [Fact]
    public void Options_LoginAndForget()
    {
        Assert.Equal("qr", Options.Parse(new[] { "--login", "QR" }).Login);
        Assert.Equal("key", Options.Parse(new[] { "--login=apikey" }).Login);
        Assert.True(Options.Parse(new[] { "--forget" }).Forget);
        Assert.Throws<ArgumentException>(() => Options.Parse(new[] { "--login", "password" }));
    }
}

public class ModeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(true, "--no-update")]
    [InlineData(true, "--gui", "--no-update")]
    [InlineData(true, "--gui", "--offline")]
    [InlineData(false, "--offline")]
    [InlineData(false, "--offline", "--no-update")]
    [InlineData(false, "--forget")]
    public void UseGui(bool expected, params string[] args) => Assert.Equal(expected, Program.UseGui(args));
}
