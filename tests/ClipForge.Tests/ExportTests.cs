using System.IO;
using ClipForge.Core;
using Xunit;

namespace ClipForge.Tests;

public sealed class SampleClips
{
    public string Dir { get; } = TestSetup.NewDir();
    public string Three => Path.Combine(Dir, "three.mkv");
    public string Silent => Path.Combine(Dir, "silent.mkv");

    public SampleClips()
    {
        if (new FfmpegFactAttribute().Skip != null) return;
        // Three tracks with different tones, so a missing one can be heard in the result
        Make(new[] { "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=6", "-f", "lavfi", "-i", "sine=300:d=6", "-f", "lavfi", "-i", "sine=1500:d=6", "-f", "lavfi", "-i", "sine=6000:d=6",
            "-map", "0", "-map", "1", "-map", "2", "-map", "3", "-g", "30", "-c:a", "aac", "-metadata:s:a:0", "title=Gra", "-metadata:s:a:1", "title=Discord", "-metadata:s:a:2", "title=Mikrofon" }, Three);
        Make(new[] { "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3" }, Silent);
    }

    private static void Make(string[] args, string output)
    {
        var r = FfmpegRunner.Run(new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args).Concat(new[] { "-c:v", "libx264", "-preset", "ultrafast", output }), TimeSpan.FromSeconds(60));
        Assert.True(r.Ok, r.StdErr);
    }
}

/// <summary>Real exports on the processor, so they work on any computer.</summary>
public class ExportTests(SampleClips clips) : IClassFixture<SampleClips>
{
    private static readonly List<TrackMixItem> Mix = Enumerable.Range(0, 3).Select(i => new TrackMixItem { index = i, title = $"T{i}", volume = 1 }).ToList();

    private CompressResult Export(double targetMb = 10, string format = "mp4", double speed = 1, string aspect = "original", TextOverlayItem? text = null, List<KeepSegmentItem>? keep = null) =>
        CompressorEngine.Compress(clips.Three, Path.Combine(clips.Dir, "out"), "Gra", 0, 6, 640, 360, 30, true, 3, targetMb, format, aspect, 0.5,
            false, Mix, new(), null, null, "cpu", null, speed: speed, textOverlay: text, keepSegments: keep);

    private static double Length(string file) => MediaEngine.ProbeVideo(file, saveImmediately: false)!.duration;

    private static double Loudness(string file, int hz)
    {
        var r = FfmpegRunner.Run(new[] { "-hide_banner", "-i", file, "-af", $"bandpass=f={hz}:width_type=h:w=100,volumedetect", "-vn", "-f", "null", "-" });
        var m = System.Text.RegularExpressions.Regex.Match(r.StdErr, @"mean_volume: (-?[\d.]+) dB");
        return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [FfmpegFact]
    public void Speed_changes_the_length()
    {
        Assert.InRange(Length(Export(speed: 2).output_path), 2.8, 3.2);
        Assert.InRange(Length(Export(speed: 0.5).output_path), 11.8, 12.2);
    }

    [FfmpegFact]
    public void Several_fragments_are_joined()
    {
        var keep = new List<KeepSegmentItem> { new() { start = 0, end = 2 }, new() { start = 4, end = 5 } };
        Assert.InRange(Length(Export(keep: keep).output_path), 2.8, 3.2);
    }

    [FfmpegFact]
    public void Size_limit_is_kept()
    {
        Assert.InRange(Export(targetMb: 0.3).size_bytes, 1000, 300_000);
        Assert.InRange(Export(targetMb: 0.5, format: "gif").size_bytes, 1000, 500_000);
    }

    [FfmpegFact]
    public void Caption_may_contain_special_characters()
    {
        var text = new TextOverlayItem { text = @"100% 'ok': C:\gry, [x]; zażółć" };
        Assert.True(File.Exists(Export(aspect: "9:16", text: text).output_path));
    }

    [FfmpegFact]
    public void Merge_keeps_every_track_and_accepts_a_silent_clip()
    {
        var m = CompressorEngine.MergeClips(new() { clips.Silent, clips.Three }, Path.Combine(clips.Dir, "merge"), "cpu");
        Assert.InRange(Length(m.OutputPath), 8.7, 9.3);
        foreach (int hz in new[] { 300, 1500, 6000 }) Assert.InRange(Loudness(m.OutputPath, hz), -45, 0);
    }

    [FfmpegFact]
    public void Lossless_trim_keeps_all_tracks()
    {
        string copy = Path.Combine(clips.Dir, "to_trim.mkv");
        File.Copy(clips.Three, copy, true);
        var t = CompressorEngine.LosslessTrim(copy, 2, 5, deleteOriginal: false);
        var meta = MediaEngine.ProbeVideo(t.OutputPath, saveImmediately: false)!;
        Assert.InRange(meta.duration, 2.8, 3.3);
        Assert.Equal(3, meta.audio_tracks.Count);
        Assert.True(File.Exists(copy));
    }

    [FfmpegFact]
    public void Cancelled_export_leaves_no_file()
    {
        using var cts = new CancellationTokenSource();
        string dir = Path.Combine(clips.Dir, "cancel");
        Assert.ThrowsAny<OperationCanceledException>(() => CompressorEngine.Compress(clips.Three, dir, "Gra", 0, 6, 640, 360, 30, true, 3, 10, "mp4", "original", 0.5,
            false, Mix, new(), null, null, "cpu", (_, _) => cts.Cancel(), ct: cts.Token));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [FfmpegFact]
    public void Reading_works_while_the_thread_pool_is_busy()
    {
        using var stop = new ManualResetEventSlim();
        ThreadPool.GetMinThreads(out int workers, out _);
        var busy = Enumerable.Range(0, workers + 40).Select(_ => Task.Run(() => stop.Wait(10_000))).ToArray();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Contains("Stream #0:3", FfmpegRunner.Run(new[] { "-hide_banner", "-i", clips.Three }).StdErr);
            Assert.InRange(sw.ElapsedMilliseconds, 0, 4000);
        }
        finally { stop.Set(); Task.WaitAll(busy); }
    }
}
