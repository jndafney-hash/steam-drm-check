using System.Diagnostics;
using SteamDrmCheck.Gui;

namespace SteamDrmCheck.Tests;

public class TrailerTests
{
    static string Index(params (string key, string title, string folder, string entry)[] items) =>
        "[" + string.Join(",", items.Select(i =>
            $"{{\"key\":\"{i.key}\",\"title\":\"{i.title}\",\"system\":\"Steam\",\"folder\":\"{i.folder}\",\"entry\":\"{i.entry}\",\"url\":\"https://x\",\"bytes\":1,\"savedAt\":\"2026-12-01T00:00:00.000\"}}")) + "]";

    static SavedTrailers Fixture(TempDir t)
    {
        t.File("offline_trailers/index.json", Index(
            ("steam:105600", "Terraria", "a1", "video.mp4"),
            ("steam:440", "Team Fortress 2", "a2", "trailer.webm"),
            ("steam:570", "Old Save", "a3", "master.m3u8"),
            ("steam:999", "Missing File", "a4", "video.mp4"),
            ("steam:730", "Hidden Game", "a5", "video.mp4"),
            ("epic:abc", "Cool Epic Game", "b1", "video.mp4"),
            ("gog:1", "GOG Game", "c1", "video.mp4"),
            ("amazon:xyz", "Prime Title", "d1", "video.ts")));
        foreach (var f in new[] { "a1/video.mp4", "a2/trailer.webm", "a3/master.m3u8", "a5/video.mp4", "b1/video.mp4", "c1/video.mp4", "d1/video.ts" })
            t.File("offline_trailers/" + f, "x");
        t.File("shared_preferences.json", "{\"flutter.hidden.v1\":\"[{\\\"key\\\":\\\"steam:730\\\",\\\"title\\\":\\\"Hidden Game\\\"}]\",\"flutter.other\":1}");
        return SavedTrailers.Load(t.Path);
    }

    [Fact]
    public void Load_ReadsTrailerSaverIndex()
    {
        using var t = new TempDir();
        var s = Fixture(t);
        Assert.Equal(new[] { "steam:105600", "steam:440", "epic:abc", "gog:1", "amazon:xyz" }, s.Clips.Select(c => c.Key));
        Assert.Equal(2, s.CountFor(Store.Steam));
        Assert.EndsWith(Path.Combine("a1", "video.mp4"), s.Clips[0].Video);
        Assert.Equal("105600", s.Clips[0].GameId);
    }

    [Fact]
    public void Load_MissingOrBrokenIndex_NoTrailers()
    {
        using var t = new TempDir();
        Assert.Empty(SavedTrailers.Load(t.Path).Clips);
        t.File("offline_trailers/index.json", "{not json");
        Assert.Empty(SavedTrailers.Load(t.Path).Clips);
    }

    [Fact]
    public void Pick_OwnTrailerFirstThenSameStore()
    {
        using var t = new TempDir();
        var s = Fixture(t);
        GameEntry Game(Store st, string id, string name) => new() { Store = st, Id = id, Name = name };

        Assert.Equal("steam:440", s.Pick(Game(Store.Steam, "440", "TF2"))!.Key);
        // Its own trailer is already playing: another Steam one.
        var current = s.Clips.First(c => c.Key == "steam:440");
        Assert.Equal("steam:105600", s.Pick(Game(Store.Steam, "440", "TF2"), current)!.Key);
        // Unknown Steam game: some Steam trailer.
        Assert.Equal(Store.Steam, s.Pick(Game(Store.Steam, "1", "Other"))!.Store);
        // Epic matched by title (ids differ between Winhanced and the Epic launcher).
        Assert.Equal("epic:abc", s.Pick(Game(Store.Epic, "Fn1", "Cool Epic Game"))!.Key);
        Assert.Equal("amazon:xyz", s.Pick(Game(Store.Amazon, "q", "Whatever"))!.Key);
        Assert.Null(SavedTrailers.Load(Path.Combine(t.Path, "nothing")).Pick(Game(Store.Steam, "1", "x")));
    }

    static bool Require => Environment.GetEnvironmentVariable("REQUIRE_MPV") == "1";

    /// <summary>Plays a real clip through libmpv when it and ffmpeg are installed (skipped otherwise).</summary>
    [Fact]
    public async Task Player_RendersFramesAndReportsTheEnd()
    {
        using var t = new TempDir();
        var clip = Path.Combine(t.Path, "clip.mp4");
        try
        {
            using var ff = Process.Start(new ProcessStartInfo("ffmpeg", $"-loglevel error -f lavfi -i testsrc=size=320x180:rate=25 -t 1 -pix_fmt yuv420p \"{clip}\"") { RedirectStandardError = true });
            ff!.WaitForExit();
        }
        catch (Exception) when (!Require) { return; }
        if (!File.Exists(clip) && !Require) return;
        using var p = MpvPlayer.TryCreate(320, 180);
        if (p == null && !Require) return;
        Assert.NotNull(p);

        int frames = 0;
        var ended = new TaskCompletionSource<bool>();
        p.FrameReady += () => Interlocked.Increment(ref frames);
        p.Ended += ok => ended.TrySetResult(ok);
        p.Play(clip);
        var done = await Task.WhenAny(ended.Task, Task.Delay(10000));
        Assert.Same(ended.Task, done);
        Assert.True(ended.Task.Result);
        Assert.True(frames > 5, $"only {frames} frames");

        var buf = new byte[320 * 180 * 4];
        unsafe { fixed (byte* b = buf) p.CopyFrame((IntPtr)b, 320 * 4); }
        Assert.Contains(buf, x => x > 30); // not a black picture
    }
}
