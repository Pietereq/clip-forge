using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class AudioTrackInfo
{
    public int index { get; set; }
    public string title { get; set; } = "";
    public string codec { get; set; } = "aac";
    public int sample_rate { get; set; } = 48000;
    public int bitrate_kbps { get; set; } = 128;
}

public sealed class VideoMeta
{
    public int ver { get; set; } = 3;
    public double mtime { get; set; }
    public long size { get; set; }
    public double duration { get; set; }
    public int width { get; set; } = 1920;
    public int height { get; set; } = 1080;
    public double fps { get; set; } = 60.0;
    public string vcodec { get; set; } = "h264";
    public bool has_audio { get; set; }
    public List<AudioTrackInfo> audio_tracks { get; set; } = new();
    public int bitrate_kbps { get; set; }
}

public static class MediaEngine
{
    private static readonly object CacheLock = new();
    private static Dictionary<string, VideoMeta> _metaCache = new(StringComparer.OrdinalIgnoreCase);

    static MediaEngine()
    {
        LoadMetaCache();
    }

    public static string ClipIdForPath(string path)
    {
        string norm = Path.GetFullPath(path).ToLowerInvariant();
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(norm));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<bool>> EncoderChecks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Really starts the encoder once, because ffmpeg lists encoders the computer has no hardware for.</summary>
    public static bool IsEncoderAvailable(string encoderName) =>
        EncoderChecks.GetOrAdd(encoderName, name => new Lazy<bool>(() => TryEncoder(name))).Value;

    private static bool TryEncoder(string name)
    {
        try
        {
            // 640x360: AMD and Intel encoders refuse very small pictures
            var r = FfmpegRunner.Run(new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=c=black:s=640x360:d=0.2:r=30", "-pix_fmt", "nv12", "-c:v", name, "-f", "null", "-" },
                TimeSpan.FromSeconds(10));
            Log.Info("kodery", $"{name}: {(r.Ok ? "działa" : "niedostępny")}");
            return r.Ok;
        }
        catch (Exception ex)
        {
            Log.Warn("kodery", $"Nie udało się sprawdzić {name}", ex);
            return false;
        }
    }

    public static string? ExtractFramePng(string inputPath, double timeSec, string aspectRatio = "original", double cropX = 0.5, int srcW = 1920, int srcH = 1080)
    {
        try
        {
            string framesDir = Path.Combine(AppPaths.CacheDir, "frames");
            Directory.CreateDirectory(framesDir);
            string outFile = Path.Combine(framesDir, $"frame_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..4]}.png");

            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-ss", Math.Max(0, timeSec).ToString("0.000", CultureInfo.InvariantCulture),
                "-i", inputPath,
                "-frames:v", "1"
            };
            if (aspectRatio != "original")
            {
                var crop = CompressorEngine.ComputeCropDims(srcW > 0 ? srcW : 1920, srcH > 0 ? srcH : 1080, aspectRatio, cropX);
                args.AddRange(new[] { "-vf", $"crop={crop.cw}:{crop.ch}:{crop.cx}:{crop.cy}" });
            }
            args.Add(outFile);
            return FfmpegRunner.Run(args, TimeSpan.FromSeconds(12)).Ok && File.Exists(outFile) && new FileInfo(outFile).Length > 512 ? outFile : null;
        }
        catch { return null; }
    }

    private static void LoadMetaCache()
    {
        try
        {
            if (File.Exists(AppPaths.MetaCacheFile))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, VideoMeta>>(File.ReadAllText(AppPaths.MetaCacheFile));
                if (d != null) _metaCache = new Dictionary<string, VideoMeta>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("biblioteka", "Pamięć podręczna danych o klipach jest nieczytelna, tworzę ją od nowa", ex);
            _metaCache = new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveMetaCache()
    {
        try
        {
            AtomicFile.WriteAllText(AppPaths.MetaCacheFile, JsonSerializer.Serialize(_metaCache));
        }
        catch (Exception ex) { Log.WarnThrottled("biblioteka", "Nie udało się zapisać danych o klipach", ex); }
    }

    private static string DefaultTrackLabel(int idx, int total, string path)
    {
        if (path.Contains("steelseries", StringComparison.OrdinalIgnoreCase) && total >= 2)
        {
            string[] ss = { "Urządzenie audio (Gra)", "Urządzenie czatu", "Mikrofon", "Media" };
            if (idx < ss.Length) return ss[idx];
        }
        if (total == 1) return "Audio główne";
        if (total == 2) return idx == 0 ? "Gra / System" : "Mikrofon";
        return $"Ścieżka {idx + 1}";
    }

    private static List<AudioTrackInfo> ParseAudioTracks(string stderr, string path)
    {
        var tracks = new List<AudioTrackInfo>();
        AudioTrackInfo? cur = null;
        bool inMeta = false;

        foreach (var rawLine in stderr.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (Regex.IsMatch(line, @"^\s*Stream #0:"))
            {
                inMeta = false;
                if (line.Contains("Audio:"))
                {
                    var mc = Regex.Match(line, @"Audio:\s*([a-zA-Z0-9_]+)");
                    var mb = Regex.Match(line, @"(\d+)\s*kb/s");
                    var ms = Regex.Match(line, @"(\d+)\s*Hz");
                    cur = new AudioTrackInfo
                    {
                        index = tracks.Count,
                        title = "",
                        codec = mc.Success ? mc.Groups[1].Value : "aac",
                        bitrate_kbps = mb.Success ? int.Parse(mb.Groups[1].Value) : 128,
                        sample_rate = ms.Success ? int.Parse(ms.Groups[1].Value) : 48000
                    };
                    tracks.Add(cur);
                }
                else cur = null;
            }
            else if (cur != null)
            {
                if (Regex.IsMatch(line, @"^\s+Metadata:")) inMeta = true;
                else if (inMeta)
                {
                    var mt = Regex.Match(line, @"^\s+(?:title|handler_name)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (mt.Success)
                    {
                        string v = mt.Groups[1].Value.Trim();
                        string low = v.ToLowerInvariant();
                        if (!string.IsNullOrEmpty(v) && low is not ("soundhandler" or "iso media file produced by google inc."))
                        {
                            if (string.IsNullOrEmpty(cur.title) || line.TrimStart().StartsWith("title", StringComparison.OrdinalIgnoreCase))
                                cur.title = v;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < tracks.Count; i++)
            if (string.IsNullOrEmpty(tracks[i].title))
                tracks[i].title = DefaultTrackLabel(i, tracks.Count, path);

        return tracks;
    }

    public static void FlushMetaCache()
    {
        lock (CacheLock) SaveMetaCache();
    }

    public static VideoMeta? ProbeVideo(string path, bool saveImmediately = true)
    {
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return null; } catch { return null; }

        double mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0;
        string key = Path.GetFullPath(path).ToLowerInvariant();

        lock (CacheLock)
        {
            if (_metaCache.TryGetValue(key, out var cached) &&
                cached.ver == 3 &&
                Math.Abs(cached.mtime - mtime) < 0.01 &&
                cached.size == fi.Length)
                return cached;
        }

        string stderr = "";
        try
        {
            stderr = FfmpegRunner.Run(new[] { "-hide_banner", "-i", path }, TimeSpan.FromSeconds(15)).StdErr;
        }
        catch (Exception ex) { Log.Warn("biblioteka", $"Nie udało się odczytać {Path.GetFileName(path)}", ex); }

        double duration = 0;
        var md = Regex.Match(stderr, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        if (md.Success)
        {
            duration = Math.Round(
                int.Parse(md.Groups[1].Value) * 3600 +
                int.Parse(md.Groups[2].Value) * 60 +
                double.Parse(md.Groups[3].Value, CultureInfo.InvariantCulture), 3);
        }

        int width = 1920, height = 1080;
        double fps = 60;
        string vcodec = "h264";
        string? vline = stderr.Split('\n').FirstOrDefault(l => l.Contains("Video:"));
        if (vline != null)
        {
            var mvc = Regex.Match(vline, @"Video:\s*([a-zA-Z0-9_]+)");
            if (mvc.Success) vcodec = mvc.Groups[1].Value;
            var mres = Regex.Match(vline, @",\s*(\d{2,5})x(\d{2,5})(?:[\s,\[])");
            if (mres.Success) { width = int.Parse(mres.Groups[1].Value); height = int.Parse(mres.Groups[2].Value); }
            var mfps = Regex.Match(vline, @"(\d+(?:\.\d+)?)\s*(?:fps|tbr)");
            if (mfps.Success) fps = Math.Round(double.Parse(mfps.Groups[1].Value, CultureInfo.InvariantCulture), 2);
        }

        var tracks = ParseAudioTracks(stderr, path);
        int bitrate = 0;
        var mbr = Regex.Match(stderr, @"bitrate:\s*(\d+)\s*kb/s");
        if (mbr.Success) bitrate = int.Parse(mbr.Groups[1].Value);
        else if (duration > 0) bitrate = (int)((fi.Length * 8.0) / (duration * 1000.0));

        var meta = new VideoMeta
        {
            ver = 3,
            mtime = mtime,
            size = fi.Length,
            duration = duration,
            width = width,
            height = height,
            fps = fps,
            vcodec = vcodec,
            has_audio = tracks.Count > 0,
            audio_tracks = tracks,
            bitrate_kbps = bitrate
        };

        lock (CacheLock)
        {
            _metaCache[key] = meta;
            if (saveImmediately) SaveMetaCache();
        }
        return meta;
    }

    public static string? EnsureThumbnail(string path, string clipId, double duration)
    {
        string outFile = Path.Combine(AppPaths.ThumbsDir, $"{clipId}.jpg");
        try
        {
            if (File.Exists(outFile) && new FileInfo(outFile).Length > 1024 &&
                File.GetLastWriteTimeUtc(outFile) >= File.GetLastWriteTimeUtc(path))
                return outFile;
        }
        catch { return null; }

        double seek = duration > 1.0 ? Math.Clamp(duration * 0.2, 0.5, 5.0) : 0.0;
        if (RunThumb(path, outFile, seek)) return outFile;
        if (seek > 0 && RunThumb(path, outFile, 0)) return outFile;
        return null;
    }

    private static bool RunThumb(string input, string output, double seek)
    {
        try
        {
            var args = new[] { "-hide_banner", "-loglevel", "error", "-y", "-ss", seek.ToString("0.00", CultureInfo.InvariantCulture), "-i", input, "-frames:v", "1", "-vf", "scale=480:-2:flags=fast_bilinear", "-q:v", "5", output };
            return FfmpegRunner.Run(args, TimeSpan.FromSeconds(12)).Ok && File.Exists(output) && new FileInfo(output).Length > 512;
        }
        catch { return false; }
    }

    public static string? EnsureAudioTrack(string path, string clipId, int trackIdx)
    {
        // Support both .webm (native fast copy for Opus) and .m4a (native fast copy for AAC)
        string webmFile = Path.Combine(AppPaths.TracksDir, $"{clipId}_a{trackIdx}.webm");
        string m4aFile = Path.Combine(AppPaths.TracksDir, $"{clipId}_a{trackIdx}.m4a");
        try
        {
            var srcTime = File.GetLastWriteTimeUtc(path);
            if (File.Exists(webmFile) && new FileInfo(webmFile).Length > 512 && File.GetLastWriteTimeUtc(webmFile) >= srcTime)
            {
                try { File.SetLastAccessTimeUtc(webmFile, DateTime.UtcNow); } catch (Exception ignored) { Log.Ignored(ignored); }
                return webmFile;
            }
            if (File.Exists(m4aFile) && new FileInfo(m4aFile).Length > 512 && File.GetLastWriteTimeUtc(m4aFile) >= srcTime)
            {
                try { File.SetLastAccessTimeUtc(m4aFile, DateTime.UtcNow); } catch (Exception ignored) { Log.Ignored(ignored); }
                return m4aFile;
            }
        }
        catch { return null; }

        Directory.CreateDirectory(AppPaths.TracksDir);
        var meta = ProbeVideo(path, saveImmediately: false);
        string codec = meta?.audio_tracks.FirstOrDefault(t => t.index == trackIdx)?.codec?.ToLowerInvariant() ?? "";

        string? result = null;
        if (codec.Contains("opus"))
        {
            if (RunExtractAudio(path, webmFile, trackIdx, copy: true, isWebm: true)) result = webmFile;
        }
        if (result == null)
        {
            if (RunExtractAudio(path, m4aFile, trackIdx, copy: true, isWebm: false)) result = m4aFile;
            else if (RunExtractAudio(path, m4aFile, trackIdx, copy: false, isWebm: false)) result = m4aFile;
        }

        if (result != null) _ = Task.Run(() => PruneTempCache());
        return result;
    }

    private static bool RunExtractAudio(string input, string output, int trackIdx, bool copy, bool isWebm)
    {
        try
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", input, "-vn", "-map", $"0:a:{trackIdx}" };
            if (copy) args.AddRange(new[] { "-c:a", "copy" });
            else args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
            if (!isWebm) args.AddRange(new[] { "-movflags", "+faststart" });
            args.Add(output);
            return FfmpegRunner.Run(args, TimeSpan.FromSeconds(60)).Ok && File.Exists(output) && new FileInfo(output).Length > 512;
        }
        catch { return false; }
    }

    /// <summary>Numbers of the audio tracks that contain any sound (peak above -65 dB). When unsure, a track is kept.</summary>
    public static List<int> DetectActiveAudioTrackIndices(string path, int trackCount, bool isConcatList = false, List<int>? only = null)
    {
        var check = only ?? Enumerable.Range(0, trackCount).ToList();
        if (check.Count <= 1) return check;

        // All tracks in one pass; ffmpeg numbers the filters in the order they are listed
        var args = new List<string> { "-hide_banner", "-err_detect", "ignore_err" };
        if (isConcatList) args.AddRange(new[] { "-f", "concat", "-safe", "0" });
        args.AddRange(new[] { "-i", path, "-filter_complex", string.Join(";", check.Select((t, k) => $"[0:a:{t}]volumedetect[o{k}]")) });
        for (int k = 0; k < check.Count; k++) args.AddRange(new[] { "-map", $"[o{k}]" });
        args.AddRange(new[] { "-f", "null", "-" });

        FfmpegResult r;
        try { r = FfmpegRunner.Run(args, TimeSpan.FromSeconds(90)); }
        catch (Exception ex) { Log.Warn("dźwięk", "Nie udało się sprawdzić głośności ścieżek", ex); return check; }
        if (!r.Ok) return check;

        var active = PickLoudTracks(r.StdErr, check);
        return active.Count > 0 ? active : check.Take(1).ToList();
    }

    internal static List<int> PickLoudTracks(string stderr, List<int> tracks)
    {
        var peaks = new Dictionary<int, double>();
        foreach (Match m in Regex.Matches(stderr, @"Parsed_volumedetect_(\d+) @ [^\]]+\]\s*max_volume:\s*(-?[\d.]+|-?inf)\s*dB"))
            peaks[int.Parse(m.Groups[1].Value)] = double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out double v) ? v : -200;
        return tracks.Where((_, k) => !peaks.TryGetValue(k, out double db) || db > -65.0).ToList();
    }

    /// <summary>LRU cache cap for temporary extracted audio tracks & frame PNGs so cache never bloats disk.</summary>
    public static void PruneTempCache(int maxTracksMb = 100, int maxFramesMb = 25)
    {
        PruneDirLru(AppPaths.TracksDir, maxTracksMb * 1024L * 1024L);
        PruneDirLru(Path.Combine(AppPaths.CacheDir, "frames"), maxFramesMb * 1024L * 1024L);
    }

    private static void PruneDirLru(string dir, long maxBytes)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            var files = Directory.EnumerateFiles(dir)
                .Select(f => { try { return new FileInfo(f); } catch { return null; } })
                .Where(fi => fi != null).Cast<FileInfo>()
                .OrderByDescending(fi => fi.LastAccessTimeUtc > fi.LastWriteTimeUtc ? fi.LastAccessTimeUtc : fi.LastWriteTimeUtc)
                .ToList();
            long acc = 0;
            foreach (var fi in files)
            {
                acc += fi.Length;
                if (acc > maxBytes)
                {
                    try { fi.Delete(); } catch (Exception ignored) { Log.Ignored(ignored); }
                }
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
    }

    private static (long Bytes, int Files) DirStats(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        long bytes = 0; int count = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; count++; } catch (Exception ignored) { Log.Ignored(ignored); }
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
        return (bytes, count);
    }

    public static object GetDiskUsageBreakdown(string recordingsDir, string exportsDir)
    {
        var rec = DirStats(recordingsDir);
        var exp = DirStats(exportsDir);
        var tracks = DirStats(AppPaths.TracksDir);
        var thumbs = DirStats(AppPaths.ThumbsDir);
        var buffer = DirStats(AppPaths.BufferDir);
        var frames = DirStats(Path.Combine(AppPaths.CacheDir, "frames"));
        var peaks = DirStats(AppPaths.PeaksDir);
        long clearable = tracks.Bytes + frames.Bytes + peaks.Bytes + buffer.Bytes;

        return new
        {
            recordings_bytes = rec.Bytes,
            recordings_files = rec.Files,
            exports_bytes = exp.Bytes,
            exports_files = exp.Files,
            cache_tracks_bytes = tracks.Bytes,
            cache_tracks_files = tracks.Files,
            cache_thumbs_bytes = thumbs.Bytes,
            cache_buffer_bytes = buffer.Bytes,
            cache_frames_bytes = frames.Bytes,
            cache_clearable_bytes = clearable,
            total_bytes = rec.Bytes + exp.Bytes + tracks.Bytes + thumbs.Bytes + buffer.Bytes + frames.Bytes + peaks.Bytes
        };
    }

    public static long ClearSafeCache(bool recorderIdle)
    {
        long freed = 0;
        string[] clearDirs =
        {
            AppPaths.TracksDir,
            Path.Combine(AppPaths.CacheDir, "frames"),
            AppPaths.PeaksDir,
            AppPaths.StripsDir
        };
        foreach (var d in clearDirs)
        {
            if (!Directory.Exists(d)) continue;
            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            {
                try { freed += new FileInfo(f).Length; File.Delete(f); } catch (Exception ignored) { Log.Ignored(ignored); }
            }
        }
        if (recorderIdle)
        {
            freed += ClipRecorder.CleanupStaleBufferDirs();
        }
        return freed;
    }

    public static double[] EnsureAudioPeaks(string path, string clipId, int trackIdx, int bars = 260)
    {
        string cacheFile = Path.Combine(AppPaths.PeaksDir, $"{clipId}_a{trackIdx}_{bars}.json");
        try
        {
            if (File.Exists(cacheFile) && File.GetLastWriteTimeUtc(cacheFile) >= File.GetLastWriteTimeUtc(path))
            {
                var cached = JsonSerializer.Deserialize<double[]>(File.ReadAllText(cacheFile));
                if (cached != null && cached.Length == bars) return cached;
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }

        double[] peaks = new double[bars];
        try
        {
            using var ms = new MemoryStream();
            FfmpegRunner.Run(new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-vn", "-map", $"0:a:{trackIdx}", "-ac", "1", "-ar", "4000", "-f", "s16le", "pipe:1" },
                TimeSpan.FromMinutes(2), binaryOut: ms);

            byte[] raw = ms.ToArray();
            int sampleCount = raw.Length / 2;
            if (sampleCount > 0)
            {
                double step = Math.Max(1.0, (double)sampleCount / bars);
                double maxPeak = 0.001;
                for (int b = 0; b < bars; b++)
                {
                    int start = (int)(b * step);
                    int end = Math.Min(sampleCount, (int)((b + 1) * step));
                    int localMax = 0;
                    for (int s = start; s < end; s++)
                    {
                        short sample = (short)(raw[s * 2] | (raw[s * 2 + 1] << 8));
                        int abs = sample == short.MinValue ? 32767 : Math.Abs(sample);
                        if (abs > localMax) localMax = abs;
                    }
                    double val = localMax / 32767.0;
                    peaks[b] = val;
                    if (val > maxPeak) maxPeak = val;
                }
                // Gentle normalization so quiet mic/chat tracks still show clear visible waves
                double boost = maxPeak < 0.35 ? (0.85 / Math.Max(maxPeak, 0.05)) : (1.0 / Math.Max(maxPeak, 0.5));
                for (int b = 0; b < bars; b++)
                    peaks[b] = Math.Round(Math.Min(1.0, peaks[b] * boost), 3);
            }

            AtomicFile.WriteAllText(cacheFile, JsonSerializer.Serialize(peaks));
        }
        catch (Exception ex) { Log.Warn("dźwięk", "Nie udało się policzyć fali dźwięku", ex); }
        return peaks;
    }
}
