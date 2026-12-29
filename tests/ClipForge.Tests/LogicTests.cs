using System.IO;
using ClipForge.Core;
using Xunit;

namespace ClipForge.Tests;

public class LogicTests
{
    [Theory]
    [InlineData(null, 100, 0, 99)]
    [InlineData("bytes=0-", 100, 0, 99)]
    [InlineData("bytes=10-19", 100, 10, 19)]
    [InlineData("bytes=-30", 100, 70, 99)]
    [InlineData("bytes=90-500", 100, 90, 99)]
    public void Range_header(string? header, long len, long start, long end)
    {
        Assert.True(BridgeResponse.TryParseRange(header, len, out long s, out long e));
        Assert.Equal((start, end), (s, e));
    }

    [Theory]
    [InlineData("bytes=100-", 100)]
    [InlineData("bytes=20-10", 100)]
    [InlineData("bytes=abc", 100)]
    [InlineData("items=0-5", 100)]
    [InlineData("bytes=0-", 0)]
    public void Bad_range_header(string header, long len) => Assert.False(BridgeResponse.TryParseRange(header, len, out _, out _));

    [Fact]
    public void Large_range_is_split_into_parts()
    {
        Assert.True(BridgeResponse.TryParseRange("bytes=0-", 10_000_000_000, out _, out long end));
        Assert.InRange(end, 1, 64 * 1024 * 1024);
    }

    [Theory]
    [InlineData(@"C:\a\web\js\x.js", true)]
    [InlineData(@"C:\a\web\..\secret.txt", false)]
    [InlineData(@"C:\a\web-old\x.js", false)]
    [InlineData(@"C:\a\WEB\x.js", true)]
    public void Path_stays_inside_folder(string path, bool inside) => Assert.Equal(inside, AppBridge.IsInside(path, @"C:\a\web"));

    [Fact]
    public void Markers_follow_the_cut()
    {
        var kept = new List<KeepSegmentItem> { new() { start = 10, end = 20 }, new() { start = 30, end = 40 } };
        Assert.Equal(new[] { 5.0, 12.5 }, LibraryDb.ShiftMarkers(new[] { 2.0, 15, 25, 32.5, 50 }, kept));
    }

    [Fact]
    public void Silent_tracks_are_skipped_but_unknown_ones_are_kept()
    {
        string log = "[Parsed_volumedetect_0 @ 0001] max_volume: -3.1 dB\n[Parsed_volumedetect_1 @ 0002] max_volume: -91.0 dB\n[Parsed_volumedetect_2 @ 0003] max_volume: -inf dB";
        Assert.Equal(new List<int> { 0, 7 }, MediaEngine.PickLoudTracks(log, new List<int> { 0, 1, 2, 7 }));
    }

    [Theory]
    [InlineData("sha256:E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("sha512:e3b0c442", "")]
    [InlineData("sha256:123", "")]
    [InlineData(null, "")]
    public void Update_checksum(string? digest, string expected) => Assert.Equal(expected, UpdateService.ParseDigest(digest));

    [Fact]
    public void Only_games_are_looked_up_online()
    {
        var known = new List<KnownGame> { new() { Process = "cs2", Name = "Counter-Strike 2" }, new() { Process = "x", Name = "Edytor", Ignored = true } };
        Assert.True(ClipScanner.MayLookUpOnline("Counter-Strike 2", new[] { "Clip Forge" }, known));
        Assert.True(ClipScanner.MayLookUpOnline("Hades", new[] { "Medal" }, known));
        Assert.False(ClipScanner.MayLookUpOnline("Edytor", new[] { "Medal" }, known));
        Assert.False(ClipScanner.MayLookUpOnline("Umowa najmu.pdf", new[] { "Medal" }, known));
        Assert.False(ClipScanner.MayLookUpOnline("Prywatny folder", new[] { "Lokalny" }, known));
    }

    [Theory]
    // needed: ctrl, alt, shift; held: ctrl, alt, shift
    [InlineData(false, true, false, false, true, true, true)]   // Alt+F10 while sprinting with Shift
    [InlineData(false, true, false, true, true, false, true)]   // ... or crouching with Ctrl
    [InlineData(false, false, false, false, true, false, false)] // Alt+F4 must not fire a plain F4
    [InlineData(true, false, false, false, false, false, false)]
    public void Hotkey_modifiers(bool nc, bool na, bool ns, bool c, bool a, bool s, bool fires) =>
        Assert.Equal(fires, GlobalHotkeyManager.ModifiersAllow(nc, na, ns, c, a, s));

    [Fact]
    public void Atomic_write_keeps_a_backup_and_no_leftovers()
    {
        string dir = TestSetup.NewDir(), f = Path.Combine(dir, "c.json");
        AtomicFile.WriteAllText(f, "1", keepBackup: true);
        AtomicFile.WriteAllText(f, "2", keepBackup: true);
        Assert.Equal("2", File.ReadAllText(f));
        Assert.Equal("1", File.ReadAllText(f + ".bak"));
        Assert.Equal(2, Directory.GetFiles(dir).Length);
    }

    [Fact]
    public void Damaged_settings_come_back_from_the_backup()
    {
        ConfigStore.Update(c => c.DiscordWebhookUrl = "https://discord.com/api/webhooks/1/a");
        ConfigStore.Update(c => c.UiScale = 110);
        File.WriteAllText(AppPaths.ConfigFile, "{ \"ui_sc");
        File.SetLastWriteTimeUtc(AppPaths.ConfigFile, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("https://discord.com/api/webhooks/1/a", ConfigStore.Load().DiscordWebhookUrl);
    }

    [Fact]
    public void Shrinking_always_ends()
    {
        foreach (string format in new[] { "mp4", "gif" })
        {
            var plan = new CompressionPlan { output_format = format, target_bytes = 1000, video_kbps = 8000, audio_kbps = 128, out_width = 1920, out_height = 1080, out_fps = 60 };
            int n = 0;
            while (CompressorEngine.ShrinkPlan(plan, 50_000_000)) Assert.True(++n < 100);
            Assert.Equal(0, plan.out_width % 2 + plan.out_height % 2);
        }
    }

    [Fact]
    public void Web_page_loads_every_script_once()
    {
        string web = Path.Combine(TestSetup.RepoRoot, "web");
        string html = File.ReadAllText(Path.Combine(web, "index.html"));
        var used = System.Text.RegularExpressions.Regex.Matches(html, "src=\"/static/js/([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(Directory.GetFiles(Path.Combine(web, "js")).Select(f => Path.GetFileName(f)!).Order(), used.Order());
        Assert.Equal("boot.js", used[^1]);
        Assert.DoesNotContain("https://fonts", html);
    }

    [Fact]
    public void Web_page_has_every_element_the_scripts_use()
    {
        string web = Path.Combine(TestSetup.RepoRoot, "web");
        var ids = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(web, "index.html")), "\\bid=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        // $("id") without "?." or a check in front crashes the page when the element is missing
        var wanted = Directory.GetFiles(Path.Combine(web, "js")).SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "(?<!if \\()\\$\\(\"([A-Za-z0-9]+)\"\\)\\.").Select(m => m.Groups[1].Value)).Distinct();
        Assert.Empty(wanted.Except(ids));
    }
}

public class GameDetectorTests
{
    private static DetectedGame? Detect(ForegroundAppInfo i, params KnownGame[] known) => GameDetector.Detect(i, null, known, p => p.Contains("OnList"));

    [Fact] public void Browser_is_not_a_game() =>
        Assert.Null(Detect(new() { ProcessName = "chrome", WindowTitle = "Counter-Strike 2 - YouTube", WindowClass = "Chrome_WidgetWin_1", IsFullscreen = true }));

    [Fact] public void Large_ordinary_window_is_not_a_game() =>
        Assert.Null(Detect(new() { ProcessName = "faktury", WindowTitle = "Faktury", WindowClass = "SomeClass" }));

    [Fact] public void Unity_window_is_a_game() =>
        Assert.Equal("Hollow", Detect(new() { ProcessName = "hollow", WindowTitle = "Hollow", WindowClass = "UnityWndClass" })?.Name);

    [Fact] public void Windows_game_list_counts() =>
        Assert.Equal("windows", Detect(new() { ProcessName = "g", WindowTitle = "G", WindowClass = "Qt5Window", ExePath = @"C:\OnList\g.exe" })?.Source);

    [Fact] public void User_decision_wins()
    {
        var unity = new ForegroundAppInfo { ProcessName = "tool", WindowTitle = "Tool", WindowClass = "UnityWndClass" };
        Assert.Null(Detect(unity, new KnownGame { Process = "tool", Ignored = true }));
        var browser = new ForegroundAppInfo { ProcessName = "chrome", WindowTitle = "x", WindowClass = "Chrome_WidgetWin_1" };
        Assert.Equal("Gra w chmurze", Detect(browser, new KnownGame { Process = "chrome", Name = "Gra w chmurze", Source = "manual" })?.Name);
    }
}

public class JobQueueTests
{
    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task Runs_in_order_reports_errors_and_cancels()
    {
        using var q = new JobQueue(_ => { }, _ => { });
        var order = new List<string>();
        using var gate = new ManualResetEventSlim();
        var a = q.Enqueue("export", "a", "", (_, ct) => { gate.Wait(ct); order.Add("a"); return 1; });
        var b = q.Enqueue("export", "b", "", (_, _) => { order.Add("b"); return 1; });
        var c = q.Enqueue("export", "c", "", (_, _) => throw new InvalidOperationException("zepsute"));
        var d = q.Enqueue("export", "d", "", (_, ct) => { ct.WaitHandle.WaitOne(); ct.ThrowIfCancellationRequested(); return 1; });
        Assert.True(q.Cancel(b.id));
        gate.Set();
        await Until(() => d.state == "running");
        Assert.True(q.Cancel(d.id));
        await Until(() => d.IsFinished);
        Assert.Equal(("done", "cancelled", "failed", "cancelled"), (a.state, b.state, c.state, d.state));
        Assert.Equal("zepsute", c.error);
        Assert.Equal(new[] { "a" }, order);
        Assert.False(q.HasActive);
    }
}

public class EncoderCatalogTests
{
    [Theory]
    [InlineData("auto", "auto", "h264_nvenc,av1_nvenc,h264_amf", "av1_nvenc")]
    [InlineData("amf", "auto", "h264_nvenc,av1_nvenc,h264_amf,hevc_amf", "hevc_amf")]
    [InlineData("qsv", "h264", "h264_nvenc", "h264_nvenc")]   // the chosen card is missing: use another one
    [InlineData("auto", "av1", "h264_qsv", "h264_qsv")]
    [InlineData("cpu", "auto", "h264_nvenc", "libx264")]
    [InlineData("auto", "auto", "", "libx264")]
    public void Picks_the_encoder(string preference, string codec, string available, string expected)
    {
        var set = available.Split(',');
        EncoderCatalog.AvailabilityOverride = set.Contains;
        try { Assert.Equal(expected, EncoderCatalog.Resolve(preference, codec).Name); }
        finally { EncoderCatalog.AvailabilityOverride = null; }
    }
}
