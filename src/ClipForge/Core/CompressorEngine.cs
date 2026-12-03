using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class TrackMixItem
{
    public int index { get; set; }
    public double volume { get; set; } = 1.0;
    public bool muted { get; set; }
    public bool denoise { get; set; }
}

public sealed class MuteSegmentItem
{
    public double start { get; set; }
    public double end { get; set; }
    public int? track { get; set; }
}

public sealed class CompressionPlan
{
    public double duration { get; set; }
    public double target_mb { get; set; }
    public long target_bytes { get; set; }
    public long max_allowed_bytes { get; set; }
    public int video_kbps { get; set; }
    public int audio_kbps { get; set; }
    public int out_width { get; set; }
    public int out_height { get; set; }
    public int out_fps { get; set; }
    public string output_format { get; set; } = "mp4";
    public string aspect_ratio { get; set; } = "original";
    public string encoder { get; set; } = "h264_nvenc";
    public string quality_label { get; set; } = "Ultra ostra";
}

public sealed class CompressResult
{
    public string output_path { get; set; } = "";
    public string filename { get; set; } = "";
    public long size_bytes { get; set; }
    public double size_mb { get; set; }
    public double size_decimal_mb { get; set; }
    public double elapsed_sec { get; set; }
    public int passes { get; set; }
    public CompressionPlan plan { get; set; } = new();
}

public static class CompressorEngine
{
    private static int Even(int n) => Math.Max(2, n - (n % 2));

    private static double? AspectValue(string ar) => ar switch
    {
        "9:16" => 9.0 / 16.0,
        "1:1" => 1.0,
        "4:5" => 4.0 / 5.0,
        _ => null
    };

    public static (int cw, int ch, int cx, int cy) ComputeCropDims(int srcW, int srcH, string aspectRatio, double cropX)
    {
        var ratio = AspectValue(aspectRatio);
        if (!ratio.HasValue) return (Even(srcW), Even(srcH), 0, 0);

        double srcRatio = srcW / (double)Math.Max(srcH, 1);
        if (srcRatio > ratio.Value)
        {
            int ch = Even(srcH);
            int cw = Even(Math.Min(srcW, (int)Math.Round(ch * ratio.Value)));
            int maxX = Math.Max(srcW - cw, 0);
            int cx = (int)Math.Round(maxX * Math.Clamp(cropX, 0.0, 1.0));
            return (cw, ch, cx, 0);
        }
        else
        {
            int cw = Even(srcW);
            int ch = Even(Math.Min(srcH, (int)Math.Round(cw / ratio.Value)));
            int cy = Math.Max((srcH - ch) / 2, 0);
            return (cw, ch, 0, cy);
        }
    }

    public static CompressionPlan ComputePlan(
        double duration, int srcWidth, int srcHeight, double srcFps, bool hasAudio,
        double targetMb = 10.0, string outputFormat = "mp4", string aspectRatio = "original",
        bool muteAudio = false, int? maxHeight = null, int? maxFps = null, bool preferNvenc = true)
    {
        double dur = Math.Max(duration, 0.5);
        string fmt = outputFormat.ToLowerInvariant() is "mp4" or "webm" or "mkv" or "gif" ? outputFormat.ToLowerInvariant() : "mp4";
        double tMb = Math.Max(targetMb, 0.0);

        int sW = Math.Max(srcWidth > 0 ? srcWidth : 1920, 320);
        int sH = Math.Max(srcHeight > 0 ? srcHeight : 1080, 240);
        var (cw, ch, _, _) = ComputeCropDims(sW, sH, aspectRatio, 0.5);
        int sFps = Math.Clamp((int)Math.Round(srcFps > 0 ? srcFps : 60), 15, 60);

        if (fmt == "gif")
        {
            int gifFps = Math.Min(maxFps ?? 15, 24);
            int gifH = Math.Min(ch, maxHeight ?? (tMb == 0 || tMb >= 10 ? 480 : 360));
            double sc = gifH / (double)ch;
            return new CompressionPlan
            {
                duration = Math.Round(dur, 2),
                target_mb = Math.Round(tMb, 2),
                target_bytes = tMb > 0 ? (long)(tMb * 1_000_000 * 0.93) : 0,
                max_allowed_bytes = tMb > 0 ? (long)(tMb * 1_000_000 * 0.992) : 0,
                video_kbps = 0,
                audio_kbps = 0,
                out_width = Even((int)Math.Round(cw * sc)),
                out_height = Even(gifH),
                out_fps = gifFps,
                output_format = "gif",
                aspect_ratio = aspectRatio,
                encoder = "gif_palette",
                quality_label = "GIF 256-kolorów"
            };
        }

        bool unlimited = tMb <= 0;
        long targetBytes = 0, maxAllowed = 0;
        int audioKbps, videoKbps;

        if (unlimited)
        {
            audioKbps = muteAudio || !hasAudio ? 0 : 192;
            videoKbps = 14000;
        }
        else
        {
            maxAllowed = (long)(tMb * 1_000_000 * 0.992);
            targetBytes = (long)(tMb * 1_000_000 * 0.935);
            double totalKbps = (targetBytes * 8.0) / (dur * 1000.0);

            if (muteAudio || !hasAudio) audioKbps = 0;
            else if (totalKbps < 550) audioKbps = 64;
            else if (totalKbps < 1300) audioKbps = 96;
            else audioKbps = 128;

            videoKbps = Math.Clamp((int)(totalKbps - audioKbps - 28.0), 180, 24000);
        }

        int chosenH = maxHeight.HasValue
            ? Math.Min(ch, maxHeight.Value)
            : (unlimited || videoKbps >= 3200 ? Math.Min(ch, 1080)
              : videoKbps >= 1350 ? Math.Min(ch, 720)
              : videoKbps >= 750 ? Math.Min(ch, 540) : Math.Min(ch, 480));

        int chosenFps = maxFps.HasValue
            ? Math.Min(sFps, maxFps.Value)
            : (unlimited || videoKbps >= 2200 ? Math.Min(sFps, 60) : Math.Min(sFps, 30));

        double scale = chosenH / (double)ch;
        int outW = Even((int)Math.Round(cw * scale));
        int outH = Even(chosenH);

        string encoder = fmt == "webm" ? "libvpx-vp9"
            : (preferNvenc && MediaEngine.IsNvencAvailable() ? "h264_nvenc" : "libx264");

        double bpp = (videoKbps * 1000.0) / Math.Max(outW * outH * chosenFps, 1);
        string qLabel = unlimited || bpp >= 0.085 ? "Ultra ostra"
            : bpp >= 0.055 ? "Bardzo dobra"
            : bpp >= 0.035 ? "Dobra" : "Kompaktowa";

        return new CompressionPlan
        {
            duration = Math.Round(dur, 2),
            target_mb = Math.Round(tMb, 2),
            target_bytes = targetBytes,
            max_allowed_bytes = maxAllowed,
            video_kbps = videoKbps,
            audio_kbps = audioKbps,
            out_width = outW,
            out_height = outH,
            out_fps = chosenFps,
            output_format = fmt,
            aspect_ratio = aspectRatio,
            encoder = encoder,
            quality_label = qLabel
        };
    }

    private static (string? Filter, string? Map) BuildAudioFilter(
        int trackCount, List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        double trimStart, double trimDur, bool muteAll)
    {
        if (muteAll || trackCount <= 0) return (null, null);

        var byIdx = trackMix.ToDictionary(t => t.index, t => t);
        var normMutes = new List<(double s, double e, int? tr)>();
        foreach (var seg in muteSegments)
        {
            double s = Math.Max(0.0, seg.start - trimStart);
            double e = Math.Min(trimDur, seg.end - trimStart);
            if (e - s >= 0.05) normMutes.Add((Math.Round(s, 3), Math.Round(e, 3), seg.track));
        }

        var chains = new List<string>();
        var labels = new List<string>();

        for (int i = 0; i < trackCount; i++)
        {
            double vol = 1.0;
            bool muted = false;
            bool denoise = false;
            if (byIdx.TryGetValue(i, out var cfg))
            {
                vol = Math.Clamp(cfg.volume, 0.0, 2.0);
                muted = cfg.muted;
                denoise = cfg.denoise;
            }
            if (muted || vol <= 0.001) continue;

            var ops = new List<string>();
            if (denoise)
            {
                // Studio voice chain: remove rumble + FFT denoise + voice compressor + gentle dynamic leveling
                ops.Add("highpass=f=85");
                ops.Add("afftdn=nf=-25:tn=1");
                ops.Add("acompressor=threshold=-20dB:ratio=3.5:attack=10:release=120:makeup=4dB");
                ops.Add("dynaudnorm=f=150:g=11:p=0.9");
            }
            if (Math.Abs(vol - 1.0) > 0.005)
                ops.Add($"volume={vol.ToString("0.000", CultureInfo.InvariantCulture)}");

            foreach (var (ms, me, mtr) in normMutes)
            {
                if (!mtr.HasValue || mtr.Value == i)
                    ops.Add($"volume=enable='between(t,{ms.ToString("0.000", CultureInfo.InvariantCulture)},{me.ToString("0.000", CultureInfo.InvariantCulture)})':volume=0");
            }

            string lbl = $"aud{i}";
            chains.Add($"[0:a:{i}]{(ops.Count > 0 ? string.Join(",", ops) : "anull")}[{lbl}]");
            labels.Add($"[{lbl}]");
        }

        if (labels.Count == 0) return (null, null);
        if (labels.Count == 1) chains.Add($"{labels[0]}alimiter=limit=0.95[aout]");
        else chains.Add($"{string.Join("", labels)}amix=inputs={labels.Count}:duration=longest:dropout_transition=0:normalize=0,alimiter=limit=0.95[aout]");

        return (string.Join(";", chains), "[aout]");
    }

    public static CompressResult Compress(
        string inputPath, string exportDir, string gameName,
        double start, double end, int srcW, int srcH, double srcFps, bool hasAudio, int trackCount,
        double targetMb, string outputFormat, string aspectRatio, double cropX,
        bool muteAudio, List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        int? maxHeight, int? maxFps, bool preferNvenc,
        Action<double, string>? onProgress)
    {
        var sw = Stopwatch.StartNew();
        double dur = Math.Max(end - start, 0.5);
        var plan = ComputePlan(dur, srcW, srcH, srcFps, hasAudio, targetMb, outputFormat, aspectRatio, muteAudio, maxHeight, maxFps, preferNvenc);
        var crop = ComputeCropDims(srcW > 0 ? srcW : 1920, srcH > 0 ? srcH : 1080, aspectRatio, cropX);

        Directory.CreateDirectory(exportDir);
        string safeGame = Sanitize(gameName);
        string safeStem = Sanitize(Path.GetFileNameWithoutExtension(inputPath));
        if (safeStem.Length > 28) safeStem = safeStem[..28];
        string tag = targetMb > 0 ? $"discord{(int)Math.Round(targetMb)}mb" : "export";
        string outName = $"{safeGame}_{safeStem}_{tag}_{DateTime.Now:HHmmss}.{plan.output_format}";
        string outPath = Path.Combine(exportDir, outName);

        string encLabel = plan.encoder switch
        {
            "h264_nvenc" => "GPU NVENC",
            "libx264" => "CPU x264",
            "libvpx-vp9" => "VP9 WebM",
            "gif_palette" => "GIF",
            _ => plan.encoder
        };
        onProgress?.Invoke(3, $"Kodowanie ({encLabel}) • {plan.out_width}×{plan.out_height}@{plan.out_fps}");

        var (ok, err) = RunPass(inputPath, outPath, start, dur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, onProgress, $"Kodowanie ({encLabel})...");

        if (!ok && plan.encoder == "h264_nvenc")
        {
            plan.encoder = "libx264";
            onProgress?.Invoke(5, "Przełączam na CPU x264...");
            (ok, err) = RunPass(inputPath, outPath, start, dur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, onProgress, "Kodowanie (CPU x264)...");
        }

        if (!ok) throw new InvalidOperationException("FFmpeg nie mógł wyeksportować klipu: " + err.Trim());

        long actualSize = new FileInfo(outPath).Length;
        int passes = 1;
        if (plan.output_format != "gif" && plan.max_allowed_bytes > 0 && actualSize > plan.max_allowed_bytes)
        {
            passes = 2;
            double ratio = (plan.target_bytes / (double)actualSize) * 0.93;
            int adjKbps = Math.Max((int)(plan.video_kbps * ratio), 140);
            onProgress?.Invoke(50, $"Dopasowywanie rozmiaru ({adjKbps} kbps) pod limit {targetMb:0.#} MB...");
            var (ok2, err2) = RunPass(inputPath, outPath, start, dur, plan, adjKbps, crop, trackCount, trackMix, muteSegments, muteAudio, onProgress, "Korekta pod limit Discorda...");
            if (!ok2) throw new InvalidOperationException("Błąd korekty rozmiaru: " + err2.Trim());
            actualSize = new FileInfo(outPath).Length;
            plan.video_kbps = adjKbps;
        }

        onProgress?.Invoke(100, "Gotowe!");
        return new CompressResult
        {
            output_path = Path.GetFullPath(outPath),
            filename = outName,
            size_bytes = actualSize,
            size_mb = Math.Round(actualSize / (1024.0 * 1024.0), 2),
            size_decimal_mb = Math.Round(actualSize / 1_000_000.0, 2),
            elapsed_sec = Math.Round(sw.Elapsed.TotalSeconds, 2),
            passes = passes,
            plan = plan
        };
    }

    private static (bool Ok, string Err) RunPass(
        string inputPath, string outputPath, double start, double dur, CompressionPlan plan, int videoKbps,
        (int cw, int ch, int cx, int cy) crop, int trackCount, List<TrackMixItem> trackMix,
        List<MuteSegmentItem> muteSegments, bool muteAudio, Action<double, string>? onProgress, string stage)
    {
        var vf = new List<string>();
        if (plan.aspect_ratio != "original") vf.Add($"crop={crop.cw}:{crop.ch}:{crop.cx}:{crop.cy}");
        vf.Add($"scale={plan.out_width}:{plan.out_height}:flags=lanczos");
        vf.Add($"fps={plan.out_fps}");

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", Math.Max(start, 0).ToString("0.000", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-t", dur.ToString("0.000", CultureInfo.InvariantCulture)
        };

        if (plan.output_format == "gif")
        {
            string fc = $"[0:v]{string.Join(",", vf)},split[s0][s1];[s0]palettegen=max_colors=256:stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=3[vout]";
            args.AddRange(new[] { "-filter_complex", fc, "-map", "[vout]", "-an", "-progress", "pipe:1", "-nostats", outputPath });
            return ExecProgress(args, dur, outputPath, onProgress, stage);
        }

        var (audioFc, audioMap) = BuildAudioFilter(trackCount, trackMix, muteSegments, start, dur, muteAudio || plan.audio_kbps <= 0);
        var fcParts = new List<string> { $"[0:v]{string.Join(",", vf)}[vout]" };
        if (audioFc != null) fcParts.Add(audioFc);

        args.AddRange(new[] { "-filter_complex", string.Join(";", fcParts), "-map", "[vout]" });
        if (audioMap != null) args.AddRange(new[] { "-map", audioMap });
        else args.Add("-an");

        int maxrate = (int)(videoKbps * 1.12);
        int bufsize = (int)(videoKbps * 1.35);

        if (plan.encoder == "libvpx-vp9")
            args.AddRange(new[] { "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "5", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-pix_fmt", "yuv420p" });
        else if (plan.encoder == "h264_nvenc")
            args.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-spatial-aq", "1", "-pix_fmt", "yuv420p" });
        else
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-pix_fmt", "yuv420p" });

        if (audioMap != null)
        {
            if (plan.output_format == "webm") args.AddRange(new[] { "-c:a", "libopus", "-b:a", $"{plan.audio_kbps}k", "-ac", "2" });
            else args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.audio_kbps}k", "-ac", "2" });
        }

        if (plan.output_format == "mp4") args.AddRange(new[] { "-movflags", "+faststart" });
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", outputPath });

        return ExecProgress(args, dur, outputPath, onProgress, stage);
    }

    private static (bool Ok, string Err) ExecProgress(List<string> args, double dur, string outputPath, Action<double, string>? onProgress, string stage)
    {
        var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)!;
        double totalUs = Math.Max(dur * 1_000_000.0, 1.0);
        string? line;
        while ((line = proc.StandardOutput.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.StartsWith("out_time_us=") && long.TryParse(line[12..], out long us))
            {
                double pct = Math.Clamp((us / totalUs) * 100.0, 0, 99);
                onProgress?.Invoke(pct, stage);
            }
            else if (line == "progress=end") onProgress?.Invoke(99.5, stage);
        }
        string err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        bool ok = proc.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
        return (ok, err);
    }

    private static string Sanitize(string text)
    {
        string c = Regex.Replace(text, @"[<>:""/\\|?*\x00-\x1f]+", "_");
        c = Regex.Replace(c, @"\s+", "_").Trim('.', '_');
        return c.Length > 52 ? c[..52] : (string.IsNullOrEmpty(c) ? "clip" : c);
    }
}
