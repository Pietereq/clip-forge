using System.IO;
using ClipForge.Core;
using Xunit;

namespace ClipForge.Tests;

public class ReplayRingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A cluster as ffmpeg writes it to a pipe: unknown size, optionally a checksum, then the timecode.</summary>
    private static byte[] Cluster(byte mark, bool crc, int payload = 100)
    {
        var b = new List<byte> { 0x1F, 0x43, 0xB6, 0x75, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
        if (crc) b.AddRange(new byte[] { 0xBF, 0x84, 1, 2, 3, 4 });
        b.AddRange(new byte[] { 0xE7, 0x81, mark });
        b.AddRange(Enumerable.Repeat(mark, payload));
        return b.ToArray();
    }

    private static byte[] Content(ReplayRing.Snapshot? s)
    {
        Assert.NotNull(s);
        using var ms = new MemoryStream();
        using (s) s!.WriteTo(ms);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Collects_clusters_with_and_without_checksum(bool crc)
    {
        using var ring = new ReplayRing(60);
        byte[] header = { 1, 2, 3 };
        ring.Feed(header, T0);
        for (byte i = 1; i <= 3; i++) ring.Feed(Cluster(i, crc), T0.AddSeconds(i * 2));
        byte[] all = Content(ring.TakeLast(60, T0.AddSeconds(7), T0));
        Assert.Equal(header.Concat(Cluster(1, crc)).Concat(Cluster(2, crc)).Concat(Cluster(3, crc)), all);
    }

    [Fact]
    public void Survives_any_split_of_the_stream()
    {
        byte[] whole = new byte[] { 9, 9 }.Concat(Cluster(1, true)).Concat(Cluster(2, true)).Concat(Cluster(3, false)).ToArray();
        foreach (int step in new[] { 1, 2, 3, 5, 7, 64 })
        {
            using var ring = new ReplayRing(60);
            for (int i = 0; i < whole.Length; i += step) ring.Feed(whole.AsSpan(i, Math.Min(step, whole.Length - i)), T0);
            Assert.Equal(whole, Content(ring.TakeLast(60, T0, T0)));
        }
    }

    [Fact]
    public void Marker_bytes_inside_video_data_do_not_start_a_cluster()
    {
        using var ring = new ReplayRing(60);
        byte[] fake = { 0x1F, 0x43, 0xB6, 0x75, 0x85, 0x00, 0x11, 0x22 };
        ring.Feed(new byte[] { 9 }, T0);
        ring.Feed(Cluster(1, true).Concat(fake).ToArray(), T0);
        ring.Feed(Cluster(2, true), T0.AddSeconds(2));
        ring.Feed(Cluster(3, true), T0.AddSeconds(4));
        // The first cluster is closed at t=2; with the fake start taken seriously it would be split at t=0
        Assert.Equal(T0.AddSeconds(2), ring.Usage().OldestTs);
    }

    [Fact]
    public void Forgets_data_older_than_the_limit()
    {
        using var ring = new ReplayRing(10);
        ring.Feed(new byte[] { 9 }, T0);
        for (int i = 0; i <= 60; i += 2) ring.Feed(Cluster((byte)i, true, 1000), T0.AddSeconds(i));
        var (bytes, oldest) = ring.Usage();
        Assert.True(oldest >= T0.AddSeconds(50));
        Assert.InRange(bytes, 5000, 8000);
    }

    [Fact]
    public void Snapshot_stays_valid_while_the_ring_moves_on()
    {
        using var ring = new ReplayRing(4);
        ring.Feed(new byte[] { 9 }, T0);
        ring.Feed(Cluster(1, true), T0);
        ring.Feed(Cluster(2, true), T0.AddSeconds(2));
        var snap = ring.TakeLast(60, T0.AddSeconds(2), T0);
        for (int i = 3; i < 200; i++) ring.Feed(Cluster((byte)i, true, 5000), T0.AddSeconds(i * 2));
        Assert.Equal(new byte[] { 9 }.Concat(Cluster(1, true)).Concat(Cluster(2, true)), Content(snap));
    }

    [Fact]
    public void Nothing_to_save_before_the_first_cluster()
    {
        using var ring = new ReplayRing(10);
        Assert.Null(ring.TakeLast(10, T0, T0));
        ring.Feed(new byte[] { 1, 2, 3 }, T0);
        Assert.Null(ring.TakeLast(10, T0, T0));
    }

    [FfmpegFact]
    public void Reads_a_real_ffmpeg_stream()
    {
        using var pipe = new MemoryStream();
        var r = FfmpegRunner.Run(new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=s=320x180:r=30:d=8", "-f", "lavfi", "-i", "sine=d=8",
            "-c:v", "libx264", "-preset", "ultrafast", "-g", "60", "-c:a", "libopus", "-f", "matroska", "-cluster_time_limit", "2000", "pipe:1" }, binaryOut: pipe);
        Assert.True(r.Ok, r.StdErr);
        using var ring = new ReplayRing(60);
        pipe.Position = 0;
        ring.ReadFrom(pipe, CancellationToken.None);
        Assert.NotNull(ring.Usage().OldestTs);

        string file = Path.Combine(TestSetup.NewDir(), "ring.mkv");
        using (var snap = ring.TakeLast(60, DateTimeOffset.UtcNow, T0)!)
        using (var fs = File.Create(file)) snap.WriteTo(fs);
        // A live stream has no length in its header; saving a clip repacks it the same way
        string clip = Path.ChangeExtension(file, ".out.mkv");
        Assert.True(FfmpegRunner.Run(new[] { "-loglevel", "error", "-i", file, "-c", "copy", clip }).Ok);
        Assert.InRange(MediaEngine.ProbeVideo(clip)!.duration, 7.5, 8.5);
    }
}
