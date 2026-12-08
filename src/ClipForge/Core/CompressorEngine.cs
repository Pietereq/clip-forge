using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class TrackMixItem
{
    public int index { get; set; }
    public string title { get; set; } = "";
    public double volume { get; set; } = 1.0;
    public bool muted { get; set; }
    public bool denoise { get; set; }
}

public sealed class MuteSegmentItem
{
    public double start { get; set; }
    public double end { get; set; }
    public int? track { get; set; }
    /// <summary>0.0 = full mute (0%), 0.25 = duck to 25%, etc.</summary>
    public double volume { get; set; } = 0.0;
}

public sealed class KeepSegmentItem
{
    public double start { get; set; }
    public double end { get; set; }
}

public sealed class BlurRegionItem
{
    public double x { get; set; }
    public double y { get; set; }
    public double w { get; set; }
    public double h { get; set; }
    public string mode { get; set; } = "blur"; // "blur" | "pixelate"
    public double? start { get; set; }
    public double? end { get; set; }
}

public sealed class TextOverlayItem
{
    public string text { get; set; } = "";
    public string position { get; set; } = "bottom"; // "top" | "center" | "bottom"
    public string size { get; set; } = "md"; // "sm" | "md" | "lg"
    public double? start { get; set; }
    public double? end { get; set; }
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
    public string video_codec { get; set; } = "h264";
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
        "9:16-blur" => 9.0 / 16.0,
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

    public static string ResolveEncoder(string outputFormat, string videoCodec, bool preferNvenc)
    {
        if (outputFormat == "gif") return "gif_palette";
        if (outputFormat == "webm") return "libvpx-vp9";

        string vc = (videoCodec ?? "h264").ToLowerInvariant();
        if (preferNvenc)
        {
            if (vc == "av1" && MediaEngine.IsEncoderAvailable("av1_nvenc")) return "av1_nvenc";
            if (vc == "hevc" && MediaEngine.IsEncoderAvailable("hevc_nvenc")) return "hevc_nvenc";
            if (MediaEngine.IsNvencAvailable()) return "h264_nvenc";
        }
        return vc == "hevc" ? "libx265" : "libx264";
    }

    public static CompressionPlan ComputePlan(
        double duration, int srcWidth, int srcHeight, double srcFps, bool hasAudio,
        double targetMb = 10.0, string outputFormat = "mp4", string aspectRatio = "original",
        bool muteAudio = false, int? maxHeight = null, int? maxFps = null, bool preferNvenc = true,
        string videoCodec = "h264", double speed = 1.0)
    {
        double spd = Math.Clamp(speed, 0.25, 2.0);
        double dur = Math.Max(duration / spd, 0.5);
        string fmt = outputFormat.ToLowerInvariant() is "mp4" or "webm" or "mkv" or "gif" ? outputFormat.ToLowerInvariant() : "mp4";
        double tMb = Math.Max(targetMb, 0.0);

        int sW = Math.Max(srcWidth > 0 ? srcWidth : 1920, 320);
        int sH = Math.Max(srcHeight > 0 ? srcHeight : 1080, 240);
        var (cw, ch, _, _) = ComputeCropDims(sW, sH, aspectRatio, 0.5);
        int sFps = Math.Clamp((int)Math.Round(srcFps > 0 ? srcFps : 60), 15, 60);

        if (fmt == "gif")
        {
            int gifFps = Math.Min(maxFps ?? 15, 24);
            int gifH, gifW;
            if (aspectRatio == "9:16-blur")
            {
                gifH = Even(maxHeight ?? (tMb == 0 || tMb >= 10 ? 640 : 480));
                gifW = Even((int)Math.Round(gifH * 9.0 / 16.0));
            }
            else
            {
                gifH = Math.Min(ch, maxHeight ?? (tMb == 0 || tMb >= 10 ? 480 : 360));
                double sc = gifH / (double)ch;
                gifW = Even((int)Math.Round(cw * sc));
                gifH = Even(gifH);
            }
            return new CompressionPlan
            {
                duration = Math.Round(dur, 2),
                target_mb = Math.Round(tMb, 2),
                target_bytes = tMb > 0 ? (long)(tMb * 1_000_000 * 0.93) : 0,
                max_allowed_bytes = tMb > 0 ? (long)(tMb * 1_000_000 * 0.992) : 0,
                video_kbps = 0,
                audio_kbps = 0,
                out_width = gifW,
                out_height = gifH,
                out_fps = gifFps,
                output_format = "gif",
                video_codec = "gif",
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

        string encoder = ResolveEncoder(fmt, videoCodec, preferNvenc);
        // HEVC & AV1 achieve higher perceptual detail at lower bitrates
        double codecFactor = encoder is "av1_nvenc" ? 1.45 : encoder is "hevc_nvenc" or "libx265" ? 1.25 : 1.0;
        double effKbps = videoKbps * codecFactor;

        int chosenFps = maxFps.HasValue
            ? Math.Min(sFps, maxFps.Value)
            : (unlimited || effKbps >= 2200 ? Math.Min(sFps, 60) : Math.Min(sFps, 30));

        int outW, outH;
        if (aspectRatio == "9:16-blur")
        {
            // Portrait 9:16 canvas with full 16:9 gameplay centered over blurred background
            outH = maxHeight.HasValue
                ? Even(Math.Clamp(maxHeight.Value, 480, 1920))
                : (unlimited || effKbps >= 3200 ? 1920
                  : effKbps >= 1350 ? 1280 : 960);
            outW = Even((int)Math.Round(outH * 9.0 / 16.0));
        }
        else
        {
            int chosenH = maxHeight.HasValue
                ? Math.Min(ch, maxHeight.Value)
                : (unlimited || effKbps >= 3200 ? Math.Min(ch, 1080)
                  : effKbps >= 1350 ? Math.Min(ch, 720)
                  : effKbps >= 750 ? Math.Min(ch, 540) : Math.Min(ch, 480));
            double scale = chosenH / (double)ch;
            outW = Even((int)Math.Round(cw * scale));
            outH = Even(chosenH);
        }

        double bpp = (effKbps * 1000.0) / Math.Max(outW * outH * chosenFps, 1);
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
            video_codec = videoCodec,
            aspect_ratio = aspectRatio,
            encoder = encoder,
            quality_label = qLabel
        };
    }

    private static string BuildAtempoChain(double speed)
    {
        // FFmpeg atempo supports 0.5..2.0 per stage -> chain if 0.25..0.5
        if (Math.Abs(speed - 1.0) < 0.01) return "";
        if (speed >= 0.5 && speed <= 2.0)
            return $"atempo={speed.ToString("0.000", CultureInfo.InvariantCulture)}";
        if (speed < 0.5)
        {
            double second = Math.Clamp(speed / 0.5, 0.5, 2.0);
            return $"atempo=0.5,atempo={second.ToString("0.000", CultureInfo.InvariantCulture)}";
        }
        return "atempo=2.0";
    }

    private static (string? Filter, List<string> Maps, List<string> Titles) BuildAudioFilter(
        int trackCount, List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        double trimStart, double outDur, bool muteAll, double speed, double audioFadeSec, bool keepSeparateTracks)
    {
        if (muteAll || trackCount <= 0) return (null, new(), new());

        var byIdx = trackMix.ToDictionary(t => t.index, t => t);
        var normMutes = new List<(double s, double e, int? tr, double v)>();
        foreach (var seg in muteSegments)
        {
            double s = Math.Max(0.0, seg.start - trimStart);
            double e = Math.Min(outDur * speed, seg.end - trimStart);
            double sv = Math.Clamp(seg.volume, 0.0, 1.0);
            if (e - s >= 0.05 && sv < 0.99) normMutes.Add((Math.Round(s, 3), Math.Round(e, 3), seg.track, sv));
        }

        string atempo = BuildAtempoChain(speed);
        double fade = audioFadeSec > 0.01 ? Math.Min(audioFadeSec, outDur / 3.0) : 0;

        var chains = new List<string>();
        var labels = new List<string>();
        var titles = new List<string>();

        for (int i = 0; i < trackCount; i++)
        {
            double vol = 1.0;
            bool muted = false;
            bool denoise = false;
            string title = $"Track {i + 1}";
            if (byIdx.TryGetValue(i, out var cfg))
            {
                vol = Math.Clamp(cfg.volume, 0.0, 2.0);
                muted = cfg.muted;
                denoise = cfg.denoise;
                if (!string.IsNullOrWhiteSpace(cfg.title)) title = cfg.title;
            }
            if (muted || vol <= 0.001) continue;

            var ops = new List<string>();
            if (denoise)
            {
                ops.Add("highpass=f=85");
                ops.Add("afftdn=nf=-25:tn=1");
                ops.Add("acompressor=threshold=-20dB:ratio=3.5:attack=10:release=120:makeup=4dB");
                ops.Add("dynaudnorm=f=150:g=11:p=0.9");
            }
            if (Math.Abs(vol - 1.0) > 0.005)
                ops.Add($"volume={vol.ToString("0.000", CultureInfo.InvariantCulture)}");

            foreach (var (ms, me, mtr, mv) in normMutes)
            {
                if (!mtr.HasValue || mtr.Value == i)
                    ops.Add($"volume=enable='between(t,{ms.ToString("0.000", CultureInfo.InvariantCulture)},{me.ToString("0.000", CultureInfo.InvariantCulture)})':volume={mv.ToString("0.000", CultureInfo.InvariantCulture)}");
            }

            if (!string.IsNullOrEmpty(atempo)) ops.Add(atempo);
            if (fade > 0)
            {
                string fStr = fade.ToString("0.000", CultureInfo.InvariantCulture);
                string outSt = Math.Max(0, outDur - fade).ToString("0.000", CultureInfo.InvariantCulture);
                ops.Add($"afade=t=in:st=0:d={fStr}");
                ops.Add($"afade=t=out:st={outSt}:d={fStr}");
            }

            string lbl = $"aud{i}";
            chains.Add($"[0:a:{i}]{(ops.Count > 0 ? string.Join(",", ops) : "anull")}[{lbl}]");
            labels.Add($"[{lbl}]");
            titles.Add(title);
        }

        if (labels.Count == 0) return (null, new(), new());

        if (keepSeparateTracks)
        {
            var outMaps = new List<string>();
            for (int k = 0; k < labels.Count; k++)
            {
                string ol = $"[asep{k}]";
                chains.Add($"{labels[k]}alimiter=limit=0.95{ol}");
                outMaps.Add(ol);
            }
            return (string.Join(";", chains), outMaps, titles);
        }

        if (labels.Count == 1) chains.Add($"{labels[0]}alimiter=limit=0.95[aout]");
        else chains.Add($"{string.Join("", labels)}amix=inputs={labels.Count}:duration=longest:dropout_transition=0:normalize=0,alimiter=limit=0.95[aout]");

        return (string.Join(";", chains), new List<string> { "[aout]" }, new List<string> { "Mix" });
    }

    public static CompressResult Compress(
        string inputPath, string exportDir, string gameName,
        double start, double end, int srcW, int srcH, double srcFps, bool hasAudio, int trackCount,
        double targetMb, string outputFormat, string aspectRatio, double cropX,
        bool muteAudio, List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        int? maxHeight, int? maxFps, bool preferNvenc,
        Action<double, string>? onProgress,
        string videoCodec = "h264", double speed = 1.0, double audioFadeSec = 0.0,
        bool keepSeparateTracks = false, List<KeepSegmentItem>? keepSegments = null,
        List<BlurRegionItem>? blurRegions = null, TextOverlayItem? textOverlay = null)
    {
        var sw = Stopwatch.StartNew();
        double spd = Math.Clamp(speed, 0.25, 2.0);
        var segments = NormalizeKeepSegments(keepSegments, start, end);
        double srcDur = segments.Sum(s => Math.Max(0.2, s.end - s.start));
        double outDur = Math.Max(srcDur / spd, 0.5);

        var plan = ComputePlan(srcDur, srcW, srcH, srcFps, hasAudio, targetMb, outputFormat, aspectRatio, muteAudio, maxHeight, maxFps, preferNvenc, videoCodec, spd);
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
            "h264_nvenc" => "GPU H.264 NVENC",
            "hevc_nvenc" => "GPU HEVC NVENC",
            "av1_nvenc" => "GPU AV1 NVENC",
            "libx264" => "CPU x264",
            "libx265" => "CPU x265",
            "libvpx-vp9" => "VP9 WebM",
            "gif_palette" => "GIF",
            _ => plan.encoder
        };
        onProgress?.Invoke(3, $"Kodowanie ({encLabel}) • {plan.out_width}×{plan.out_height}@{plan.out_fps}");

        bool isMultiSeg = segments.Count > 1;
        var (ok, err) = isMultiSeg
            ? RunMultiSegmentPass(inputPath, outPath, segments, outDur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, blurRegions, textOverlay, onProgress, $"Kodowanie ({encLabel})...")
            : RunPass(inputPath, outPath, segments[0].start, segments[0].end - segments[0].start, outDur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, keepSeparateTracks, blurRegions, textOverlay, onProgress, $"Kodowanie ({encLabel})...");

        if (!ok && plan.encoder.EndsWith("_nvenc"))
        {
            plan.encoder = "libx264";
            onProgress?.Invoke(5, "Przełączam na CPU x264...");
            (ok, err) = isMultiSeg
                ? RunMultiSegmentPass(inputPath, outPath, segments, outDur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, blurRegions, textOverlay, onProgress, "Kodowanie (CPU x264)...")
                : RunPass(inputPath, outPath, segments[0].start, segments[0].end - segments[0].start, outDur, plan, plan.video_kbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, keepSeparateTracks, blurRegions, textOverlay, onProgress, "Kodowanie (CPU x264)...");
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
            var (ok2, err2) = isMultiSeg
                ? RunMultiSegmentPass(inputPath, outPath, segments, outDur, plan, adjKbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, blurRegions, textOverlay, onProgress, "Korekta pod limit Discorda...")
                : RunPass(inputPath, outPath, segments[0].start, segments[0].end - segments[0].start, outDur, plan, adjKbps, crop, trackCount, trackMix, muteSegments, muteAudio, spd, audioFadeSec, keepSeparateTracks, blurRegions, textOverlay, onProgress, "Korekta pod limit Discorda...");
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

    private static List<KeepSegmentItem> NormalizeKeepSegments(List<KeepSegmentItem>? segs, double start, double end)
    {
        if (segs != null && segs.Count > 0)
        {
            var valid = segs.Where(s => s.end - s.start >= 0.2).OrderBy(s => s.start).ToList();
            if (valid.Count > 0) return valid;
        }
        return new List<KeepSegmentItem> { new() { start = Math.Max(0, start), end = Math.Max(start + 0.5, end) } };
    }

    private static string EscapeDrawText(string raw)
    {
        // Replace straight single quotes with typographic right quote to guarantee safe filtergraph quoting
        string s = raw.Replace("\r", " ").Replace("\n", " ").Replace("'", "\u2019").Trim();
        if (s.Length > 140) s = s[..140];
        s = s.Replace("\\", "\\\\")
             .Replace(":", "\\:")
             .Replace("%", "\\%");
        return s;
    }

    /// <summary>Builds full video filtergraph supporting 9:16-blur background, region blur/pixelate censor boxes, and punchline text overlay.</summary>
    private static List<string> BuildVideoFilterGraph(
        string inLabel, string outLabel, CompressionPlan plan, (int cw, int ch, int cx, int cy) crop,
        double speed, double trimStart, List<BlurRegionItem>? blurRegions, TextOverlayItem? textOverlay)
    {
        var chains = new List<string>();
        string cur = "[vbase]";

        if (plan.aspect_ratio == "9:16-blur")
        {
            var pre = new List<string>();
            if (Math.Abs(speed - 1.0) > 0.01)
                pre.Add($"setpts={(1.0 / speed).ToString("0.0000", CultureInfo.InvariantCulture)}*PTS");
            pre.Add($"fps={plan.out_fps}");
            pre.Add("format=yuv420p");

            chains.Add($"{inLabel}{string.Join(",", pre)},split[vbg0][vfg0]");
            // Downscale -> boxblur -> upscale background for silky bokeh at 10x speed and zero boxblur radius errors
            chains.Add($"[vbg0]scale=270:480:force_original_aspect_ratio=increase,crop=270:480,boxblur=12:2,scale={plan.out_width}:{plan.out_height}:flags=bilinear,eq=brightness=-0.08[vbg]");
            chains.Add($"[vfg0]scale={plan.out_width}:-2:force_original_aspect_ratio=decrease:flags=lanczos[vfg]");
            chains.Add($"[vbg][vfg]overlay=(W-w)/2:(H-h)/2:shortest=1{cur}");
        }
        else
        {
            var vf = new List<string>();
            if (plan.aspect_ratio != "original") vf.Add($"crop={crop.cw}:{crop.ch}:{crop.cx}:{crop.cy}");
            if (Math.Abs(speed - 1.0) > 0.01)
                vf.Add($"setpts={(1.0 / speed).ToString("0.0000", CultureInfo.InvariantCulture)}*PTS");
            vf.Add($"scale={plan.out_width}:{plan.out_height}:flags=lanczos");
            vf.Add($"fps={plan.out_fps}");
            chains.Add($"{inLabel}{string.Join(",", vf)}{cur}");
        }

        // Region Blur / Pixelate Censor boxes
        if (blurRegions != null && blurRegions.Count > 0)
        {
            int idx = 0;
            foreach (var reg in blurRegions)
            {
                if (reg.w < 0.01 || reg.h < 0.01) continue;
                int rx = Math.Clamp((int)Math.Round(reg.x * plan.out_width), 0, Math.Max(0, plan.out_width - 8));
                int ry = Math.Clamp((int)Math.Round(reg.y * plan.out_height), 0, Math.Max(0, plan.out_height - 8));
                int rw = Even(Math.Clamp((int)Math.Round(reg.w * plan.out_width), 8, plan.out_width - rx));
                int rh = Even(Math.Clamp((int)Math.Round(reg.h * plan.out_height), 8, plan.out_height - ry));
                if (rw < 8 || rh < 8) continue;

                string enableStr = "";
                if (reg.start.HasValue && reg.end.HasValue && reg.end.Value > reg.start.Value)
                {
                    double s = Math.Max(0, (reg.start.Value - trimStart) / speed);
                    double e = Math.Max(s + 0.05, (reg.end.Value - trimStart) / speed);
                    enableStr = $":enable='between(t,{s.ToString("0.000", CultureInfo.InvariantCulture)},{e.ToString("0.000", CultureInfo.InvariantCulture)})'";
                }

                string mLbl = $"[vbm{idx}]";
                string rLbl = $"[vbr{idx}]";
                string fLbl = $"[vbf{idx}]";
                string nextLbl = $"[vbo{idx}]";

                chains.Add($"{cur}split{mLbl}{rLbl}");
                if (string.Equals(reg.mode, "pixelate", StringComparison.OrdinalIgnoreCase))
                {
                    int pxW = Math.Max(4, rw / 14);
                    int pxH = Math.Max(4, rh / 14);
                    chains.Add($"{rLbl}crop={rw}:{rh}:{rx}:{ry},scale={pxW}:{pxH}:flags=neighbor,scale={rw}:{rh}:flags=neighbor{fLbl}");
                }
                else
                {
                    int minSide = Math.Min(rw, rh);
                    if (minSide >= 24)
                    {
                        int lr = Math.Clamp(minSide / 5, 3, 18);
                        int cr = Math.Clamp(lr / 2, 1, Math.Max(1, minSide / 5));
                        chains.Add($"{rLbl}crop={rw}:{rh}:{rx}:{ry},boxblur=luma_radius={lr}:luma_power=2:chroma_radius={cr}:chroma_power=1{fLbl}");
                    }
                    else
                    {
                        chains.Add($"{rLbl}crop={rw}:{rh}:{rx}:{ry},gblur=sigma=10{fLbl}");
                    }
                }
                chains.Add($"{mLbl}{fLbl}overlay={rx}:{ry}{enableStr}{nextLbl}");
                cur = nextLbl;
                idx++;
            }
        }

        // Punchline Text Overlay (drawtext)
        if (textOverlay != null && !string.IsNullOrWhiteSpace(textOverlay.text))
        {
            string escaped = EscapeDrawText(textOverlay.text);
            if (!string.IsNullOrEmpty(escaped))
            {
                double sizeRatio = (textOverlay.size ?? "md").ToLowerInvariant() switch
                {
                    "sm" => 0.036,
                    "lg" => 0.068,
                    _ => 0.050
                };
                int fontSize = Math.Clamp((int)Math.Round(plan.out_height * sizeRatio), 18, 136);
                string yExpr = (textOverlay.position ?? "bottom").ToLowerInvariant() switch
                {
                    "top" => "h*0.08",
                    "center" => "(h-text_h)/2",
                    _ => "h*0.86-text_h"
                };

                string enableStr = "";
                if (textOverlay.start.HasValue && textOverlay.end.HasValue && textOverlay.end.Value > textOverlay.start.Value)
                {
                    double s = Math.Max(0, (textOverlay.start.Value - trimStart) / speed);
                    double e = Math.Max(s + 0.05, (textOverlay.end.Value - trimStart) / speed);
                    enableStr = $":enable='between(t,{s.ToString("0.000", CultureInfo.InvariantCulture)},{e.ToString("0.000", CultureInfo.InvariantCulture)})'";
                }

                string fontPath = File.Exists(@"C:\Windows\Fonts\segoeuib.ttf")
                    ? "C\\:/Windows/Fonts/segoeuib.ttf"
                    : "C\\:/Windows/Fonts/arialbd.ttf";

                chains.Add($"{cur}drawtext=fontfile='{fontPath}':text='{escaped}':fontcolor=white:fontsize={fontSize}:borderw=3:bordercolor=black@0.85:shadowcolor=black@0.65:shadowx=2:shadowy=2:x=(w-text_w)/2:y={yExpr}{enableStr}[vtxt]");
                cur = "[vtxt]";
            }
        }

        // Rename final pad to requested outLabel
        if (chains.Count > 0 && chains[^1].EndsWith(cur))
            chains[^1] = chains[^1][..^cur.Length] + outLabel;
        else
            chains.Add($"{cur}null{outLabel}");

        return chains;
    }

    private static (bool Ok, string Err) RunPass(
        string inputPath, string outputPath, double start, double srcDur, double outDur, CompressionPlan plan, int videoKbps,
        (int cw, int ch, int cx, int cy) crop, int trackCount, List<TrackMixItem> trackMix,
        List<MuteSegmentItem> muteSegments, bool muteAudio, double speed, double audioFadeSec, bool keepSeparateTracks,
        List<BlurRegionItem>? blurRegions, TextOverlayItem? textOverlay,
        Action<double, string>? onProgress, string stage)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", Math.Max(start, 0).ToString("0.000", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-t", srcDur.ToString("0.000", CultureInfo.InvariantCulture)
        };

        if (plan.output_format == "gif")
        {
            var vChains = BuildVideoFilterGraph("[0:v]", "[vpregif]", plan, crop, speed, start, blurRegions, textOverlay);
            vChains.Add("[vpregif]split[s0][s1];[s0]palettegen=max_colors=256:stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=3[vout]");
            args.AddRange(new[] { "-filter_complex", string.Join(";", vChains), "-map", "[vout]", "-an", "-progress", "pipe:1", "-nostats", outputPath });
            return ExecProgress(args, outDur, outputPath, onProgress, stage);
        }

        var (audioFc, audioMaps, audioTitles) = BuildAudioFilter(trackCount, trackMix, muteSegments, start, outDur, muteAudio || plan.audio_kbps <= 0, speed, audioFadeSec, keepSeparateTracks);
        var fcParts = BuildVideoFilterGraph("[0:v]", "[vout]", plan, crop, speed, start, blurRegions, textOverlay);
        if (audioFc != null) fcParts.Add(audioFc);

        args.AddRange(new[] { "-filter_complex", string.Join(";", fcParts), "-map", "[vout]" });
        if (audioMaps.Count > 0)
        {
            foreach (var m in audioMaps) args.AddRange(new[] { "-map", m });
        }
        else args.Add("-an");

        AppendCodecArgs(args, plan, videoKbps, audioMaps.Count > 0, audioTitles);
        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", outputPath });
        return ExecProgress(args, outDur, outputPath, onProgress, stage);
    }

    private static (bool Ok, string Err) RunMultiSegmentPass(
        string inputPath, string outputPath, List<KeepSegmentItem> segments, double outDur, CompressionPlan plan, int videoKbps,
        (int cw, int ch, int cx, int cy) crop, int trackCount, List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        bool muteAudio, double speed, double audioFadeSec,
        List<BlurRegionItem>? blurRegions, TextOverlayItem? textOverlay,
        Action<double, string>? onProgress, string stage)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", inputPath };
        var fc = new List<string>();
        bool hasA = !muteAudio && trackCount > 0 && plan.audio_kbps > 0 && plan.output_format != "gif";

        // Mix audio tracks + segment ducking/mutes first across whole input, then trim each kept segment
        if (hasA)
        {
            double maxEnd = segments.Max(s => s.end) + 2.0;
            var (audioFc, audioMaps, _) = BuildAudioFilter(trackCount, trackMix, muteSegments, 0, maxEnd, false, 1.0, 0, false);
            if (audioFc != null && audioMaps.Count > 0)
            {
                fc.Add(audioFc.Replace("[aout]", "[amix_all]"));
            }
            else hasA = false;
        }

        var concatIns = new List<string>();
        string atempo = BuildAtempoChain(speed);

        for (int i = 0; i < segments.Count; i++)
        {
            string ss = segments[i].start.ToString("0.000", CultureInfo.InvariantCulture);
            string ee = segments[i].end.ToString("0.000", CultureInfo.InvariantCulture);
            fc.Add($"[0:v]trim=start={ss}:end={ee},setpts=PTS-STARTPTS[v{i}]");
            concatIns.Add($"[v{i}]");
            if (hasA)
            {
                fc.Add($"[amix_all]atrim=start={ss}:end={ee},asetpts=PTS-STARTPTS[a{i}]");
                concatIns.Add($"[a{i}]");
            }
        }

        if (hasA)
        {
            fc.Add($"{string.Join("", concatIns)}concat=n={segments.Count}:v=1:a=1[vcat][acat]");
            fc.AddRange(BuildVideoFilterGraph("[vcat]", "[vout]", plan, crop, speed, 0, blurRegions, textOverlay));

            var aPost = new List<string>();
            if (!string.IsNullOrEmpty(atempo)) aPost.Add(atempo);
            if (audioFadeSec > 0.01)
            {
                double fade = Math.Min(audioFadeSec, outDur / 3.0);
                string fStr = fade.ToString("0.000", CultureInfo.InvariantCulture);
                string outSt = Math.Max(0, outDur - fade).ToString("0.000", CultureInfo.InvariantCulture);
                aPost.Add($"afade=t=in:st=0:d={fStr}");
                aPost.Add($"afade=t=out:st={outSt}:d={fStr}");
            }
            fc.Add($"[acat]{(aPost.Count > 0 ? string.Join(",", aPost) : "anull")}[aout]");
            args.AddRange(new[] { "-filter_complex", string.Join(";", fc), "-map", "[vout]", "-map", "[aout]" });
            AppendCodecArgs(args, plan, videoKbps, true, new List<string> { "Mix" });
        }
        else
        {
            fc.Add($"{string.Join("", concatIns)}concat=n={segments.Count}:v=1:a=0[vcat]");
            if (plan.output_format == "gif")
            {
                fc.AddRange(BuildVideoFilterGraph("[vcat]", "[vpregif]", plan, crop, speed, 0, blurRegions, textOverlay));
                fc.Add("[vpregif]split[s0][s1];[s0]palettegen=max_colors=256:stats_mode=diff[p];[s1][p]paletteuse=dither=bayer:bayer_scale=3[vout]");
                args.AddRange(new[] { "-filter_complex", string.Join(";", fc), "-map", "[vout]", "-an" });
            }
            else
            {
                fc.AddRange(BuildVideoFilterGraph("[vcat]", "[vout]", plan, crop, speed, 0, blurRegions, textOverlay));
                args.AddRange(new[] { "-filter_complex", string.Join(";", fc), "-map", "[vout]", "-an" });
                AppendCodecArgs(args, plan, videoKbps, false, new());
            }
        }

        args.AddRange(new[] { "-progress", "pipe:1", "-nostats", outputPath });
        return ExecProgress(args, outDur, outputPath, onProgress, stage);
    }

    private static void AppendCodecArgs(List<string> args, CompressionPlan plan, int videoKbps, bool hasAudioOut, List<string> audioTitles)
    {
        int maxrate = (int)(videoKbps * 1.12);
        int bufsize = (int)(videoKbps * 1.35);

        if (plan.encoder == "libvpx-vp9")
            args.AddRange(new[] { "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "5", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-pix_fmt", "yuv420p" });
        else if (plan.encoder is "h264_nvenc" or "hevc_nvenc" or "av1_nvenc")
        {
            args.AddRange(new[] { "-c:v", plan.encoder, "-preset", "p4", "-rc", "vbr", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-spatial-aq", "1", "-pix_fmt", "yuv420p" });
            if (plan.encoder == "hevc_nvenc" && plan.output_format == "mp4")
                args.AddRange(new[] { "-tag:v", "hvc1" }); // Better Windows/Discord compatibility
        }
        else if (plan.encoder == "libx265")
            args.AddRange(new[] { "-c:v", "libx265", "-preset", "veryfast", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-pix_fmt", "yuv420p", "-tag:v", "hvc1" });
        else
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxrate}k", "-bufsize", $"{bufsize}k", "-pix_fmt", "yuv420p" });

        if (hasAudioOut)
        {
            if (plan.output_format == "webm") args.AddRange(new[] { "-c:a", "libopus", "-b:a", $"{plan.audio_kbps}k", "-ac", "2" });
            else args.AddRange(new[] { "-c:a", "aac", "-b:a", $"{plan.audio_kbps}k", "-ac", "2" });

            for (int i = 0; i < audioTitles.Count; i++)
                args.AddRange(new[] { $"-metadata:s:a:{i}", $"title={audioTitles[i]}" });
        }

        if (plan.output_format == "mp4") args.AddRange(new[] { "-movflags", "+faststart" });
    }

    /// <summary>Ultra-fast stream-copy lossless trim (~0.2-0.5s, zero quality loss), supporting multi-segment Split cuts + optional move original to Recycle Bin.</summary>
    public static (string OutputPath, string Filename, long SizeBytes, double ElapsedSec) LosslessTrim(
        string inputPath, double start, double end, bool deleteOriginal, List<KeepSegmentItem>? keepSegments = null)
    {
        var sw = Stopwatch.StartNew();
        var segments = NormalizeKeepSegments(keepSegments, start, end);
        string dir = Path.GetDirectoryName(inputPath) ?? AppPaths.RecordingsDir;
        string ext = Path.GetExtension(inputPath);
        if (string.IsNullOrEmpty(ext)) ext = ".mp4";
        string stem = Sanitize(Path.GetFileNameWithoutExtension(inputPath));
        string outName = $"{stem}_trim_{DateTime.Now:HHmmss}{ext}";
        string outPath = Path.Combine(dir, outName);

        if (segments.Count == 1)
        {
            double dur = Math.Max(segments[0].end - segments[0].start, 0.5);
            var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            var args = new List<string>
            {
                "-hide_banner", "-loglevel", "error", "-y",
                "-ss", Math.Max(segments[0].start, 0).ToString("0.000", CultureInfo.InvariantCulture),
                "-i", inputPath,
                "-t", dur.ToString("0.000", CultureInfo.InvariantCulture),
                "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero"
            };
            if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)) args.AddRange(new[] { "-movflags", "+faststart" });
            args.Add(outPath);
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            if (p.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length < 4096)
                throw new InvalidOperationException("Bezstratne przycinanie nie powiodło się: " + err.Trim());
        }
        else
        {
            // Multi-segment lossless cut & concat (-c copy per segment, then concat -c copy)
            string tmpDir = Path.Combine(AppPaths.BufferDir, $"ll_{Guid.NewGuid().ToString("N")[..6]}");
            Directory.CreateDirectory(tmpDir);
            var parts = new List<string>();
            try
            {
                for (int i = 0; i < segments.Count; i++)
                {
                    double dur = Math.Max(segments[i].end - segments[i].start, 0.25);
                    string partPath = Path.Combine(tmpDir, $"part_{i:00}{ext}");
                    var psi = new ProcessStartInfo(AppPaths.FfmpegExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                    foreach (var a in new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-y",
                        "-ss", Math.Max(segments[i].start, 0).ToString("0.000", CultureInfo.InvariantCulture),
                        "-i", inputPath,
                        "-t", dur.ToString("0.000", CultureInfo.InvariantCulture),
                        "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", partPath
                    }) psi.ArgumentList.Add(a);
                    using var p = Process.Start(psi)!;
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit(30_000);
                    if (p.ExitCode != 0 || !File.Exists(partPath))
                        throw new InvalidOperationException("Błąd cięcia segmentu: " + err.Trim());
                    parts.Add(partPath);
                }

                string listFile = Path.Combine(tmpDir, "list.txt");
                File.WriteAllLines(listFile, parts.Select(s => $"file '{s.Replace("'", "'\\''")}'"));
                var cpsi = new ProcessStartInfo(AppPaths.FfmpegExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                var cargs = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "0", "-i", listFile, "-map", "0", "-c", "copy" };
                if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)) cargs.AddRange(new[] { "-movflags", "+faststart" });
                cargs.Add(outPath);
                foreach (var a in cargs) cpsi.ArgumentList.Add(a);
                using var cp = Process.Start(cpsi)!;
                string cerr = cp.StandardError.ReadToEnd();
                cp.WaitForExit(30_000);
                if (cp.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length < 4096)
                    throw new InvalidOperationException("Błąd bezstratnego sklejania segmentów: " + cerr.Trim());
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        if (deleteOriginal) Win32Helpers.MoveToRecycleBin(inputPath);

        long sz = new FileInfo(outPath).Length;
        return (Path.GetFullPath(outPath), outName, sz, Math.Round(sw.Elapsed.TotalSeconds, 2));
    }

    /// <summary>Merge multiple selected clips into one compilation MP4 (normalized to 1080p60 NVENC/x264).</summary>
    public static (string OutputPath, string Filename, long SizeBytes, double ElapsedSec) MergeClips(
        List<string> inputPaths, string outputDir, bool preferNvenc = true)
    {
        if (inputPaths.Count < 2) throw new ArgumentException("Wybierz co najmniej 2 klipy do sklejenia");
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(outputDir);
        string outName = $"Kompilacja_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mp4";
        string outPath = Path.Combine(outputDir, outName);

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
        var fc = new List<string>();
        var ins = new List<string>();

        for (int i = 0; i < inputPaths.Count; i++)
        {
            args.AddRange(new[] { "-i", inputPaths[i] });
            fc.Add($"[{i}:v]scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,fps=60,setsar=1,format=yuv420p[v{i}]");
            fc.Add($"[{i}:a:0]aresample=48000,aformat=channel_layouts=stereo[a{i}]");
            ins.Add($"[v{i}][a{i}]");
        }
        fc.Add($"{string.Join("", ins)}concat=n={inputPaths.Count}:v=1:a=1[vout][aout]");
        args.AddRange(new[] { "-filter_complex", string.Join(";", fc), "-map", "[vout]", "-map", "[aout]" });

        if (preferNvenc && MediaEngine.IsNvencAvailable())
            args.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "20", "-b:v", "14000k" });
        else
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "20" });

        args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", outPath });

        var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(180_000);
        if (p.ExitCode != 0 || !File.Exists(outPath))
            throw new InvalidOperationException("Błąd sklejania kompilacji: " + err.Trim());

        return (Path.GetFullPath(outPath), outName, new FileInfo(outPath).Length, Math.Round(sw.Elapsed.TotalSeconds, 2));
    }

    /// <summary>Re-encodes an existing heavy clip into compact AV1/HEVC + Opus VBR while preserving every active separate audio track & its title!</summary>
    public static (string OutputPath, string Filename, long OldBytes, long NewBytes, string Encoder, int KeptTracks, int StrippedTracks, bool Skipped, double ElapsedSec) OptimizeClipInPlace(
        string inputPath, bool preferNvenc = true, bool deleteOriginal = true, bool stripSilentTracks = true)
    {
        if (!File.Exists(inputPath)) throw new FileNotFoundException("Plik klipu nie istnieje", inputPath);
        var sw = Stopwatch.StartNew();
        long oldBytes = new FileInfo(inputPath).Length;

        var meta = MediaEngine.ProbeVideo(inputPath, saveImmediately: false);
        int trackCount = meta?.audio_tracks.Count ?? 0;
        var activeTracks = stripSilentTracks && trackCount > 1
            ? MediaEngine.DetectActiveAudioTrackIndices(inputPath, trackCount)
            : Enumerable.Range(0, trackCount).ToList();
        int stripped = Math.Max(0, trackCount - activeTracks.Count);

        string encoder = preferNvenc && MediaEngine.IsEncoderAvailable("av1_nvenc") ? "av1_nvenc"
            : preferNvenc && MediaEngine.IsEncoderAvailable("hevc_nvenc") ? "hevc_nvenc"
            : preferNvenc && MediaEngine.IsNvencAvailable() ? "h264_nvenc"
            : "libx264";

        string dir = Path.GetDirectoryName(inputPath) ?? AppPaths.RecordingsDir;
        string stem = Sanitize(Path.GetFileNameWithoutExtension(inputPath));
        string outName = stem.EndsWith("_opt", StringComparison.OrdinalIgnoreCase)
            ? $"{stem}_{DateTime.Now:HHmmss}.mkv"
            : $"{stem}_opt.mkv";
        string outPath = Path.Combine(dir, outName);

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", inputPath, "-map", "0:v:0" };
        foreach (int idx in activeTracks) args.AddRange(new[] { "-map", $"0:a:{idx}" });

        int srcBitrate = meta?.bitrate_kbps > 0 ? meta.bitrate_kbps : 12000;
        int maxCapKbps = Math.Clamp((int)(srcBitrate * 0.65), 2200, 8500);

        if (encoder == "av1_nvenc")
            args.AddRange(new[] { "-c:v", "av1_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "32", "-b:v", "0", "-maxrate", $"{maxCapKbps}k", "-bufsize", $"{maxCapKbps * 2}k", "-pix_fmt", "yuv420p" });
        else if (encoder == "hevc_nvenc")
            args.AddRange(new[] { "-c:v", "hevc_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "29", "-b:v", "0", "-maxrate", $"{maxCapKbps}k", "-bufsize", $"{maxCapKbps * 2}k", "-pix_fmt", "yuv420p" });
        else if (encoder == "h264_nvenc")
            args.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "26", "-b:v", "0", "-maxrate", $"{maxCapKbps}k", "-bufsize", $"{maxCapKbps * 2}k", "-pix_fmt", "yuv420p" });
        else
            args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p" });

        if (activeTracks.Count > 0)
        {
            args.AddRange(new[] { "-c:a", "libopus", "-b:a", "96k", "-vbr", "on" });
            for (int k = 0; k < activeTracks.Count; k++)
            {
                string title = meta?.audio_tracks.FirstOrDefault(t => t.index == activeTracks[k])?.title ?? $"Ścieżka {k + 1}";
                args.AddRange(new[] { $"-metadata:s:a:{k}", $"title={title}" });
            }
        }
        args.Add(outPath);

        var psi = new ProcessStartInfo(AppPaths.FfmpegExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(180_000);
        if (p.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length < 4096)
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            throw new InvalidOperationException("Błąd optymalizacji klipu: " + err.Trim());
        }

        long newBytes = new FileInfo(outPath).Length;
        // Only keep optimized file if it meaningfully reduced size (at least 10% smaller)
        if (newBytes >= (long)(oldBytes * 0.92))
        {
            try { File.Delete(outPath); } catch { }
            return (inputPath, Path.GetFileName(inputPath), oldBytes, oldBytes, encoder, activeTracks.Count, stripped, true, Math.Round(sw.Elapsed.TotalSeconds, 2));
        }

        if (deleteOriginal) Win32Helpers.MoveToRecycleBin(inputPath);
        return (Path.GetFullPath(outPath), outName, oldBytes, newBytes, encoder, activeTracks.Count, stripped, false, Math.Round(sw.Elapsed.TotalSeconds, 2));
    }

    /// <summary>Exports audio-only (MP3 / OGG / WAV) honoring track mix, solo/mute, denoise & ducking — with 1-click Discord Soundboard preset (≤5.0s, loudnorm, ≤512 KB).</summary>
    public static (string OutputPath, string Filename, long SizeBytes, double DurationSec, double ElapsedSec) ExportAudioSoundboard(
        string inputPath, string exportDir, string gameName,
        double start, double end, int trackCount,
        List<TrackMixItem> trackMix, List<MuteSegmentItem> muteSegments,
        string format = "mp3", bool soundboardPreset = true, double speed = 1.0, double audioFadeSec = 0.0)
    {
        if (!File.Exists(inputPath)) throw new FileNotFoundException("Plik klipu nie istnieje", inputPath);
        if (trackCount <= 0) throw new InvalidOperationException("Ten klip nie posiada ścieżek audio.");

        var sw = Stopwatch.StartNew();
        double spd = Math.Clamp(speed, 0.25, 2.0);
        double srcDur = Math.Max(0.25, end - start);
        if (soundboardPreset) srcDur = Math.Min(srcDur, 5.0 * spd);
        double outDur = Math.Max(0.2, srcDur / spd);

        string fmt = (format ?? "mp3").ToLowerInvariant();
        if (fmt is not ("mp3" or "ogg" or "wav")) fmt = "mp3";
        if (soundboardPreset && fmt == "wav") fmt = "mp3"; // WAV would exceed Discord's 512 KB limit

        var (audioFc, audioMaps, _) = BuildAudioFilter(trackCount, trackMix, muteSegments, start, outDur, false, spd, audioFadeSec, keepSeparateTracks: false);
        if (audioFc == null || audioMaps.Count == 0)
            throw new InvalidOperationException("Wszystkie ścieżki audio są wyciszone. Odcisz co najmniej jedną ścieżkę.");

        if (soundboardPreset)
            audioFc = audioFc.Replace("[aout]", "[apre]") + ";[apre]loudnorm=I=-14:TP=-1.5:LRA=11[aout]";

        Directory.CreateDirectory(exportDir);
        string safeGame = Sanitize(gameName);
        string safeStem = Sanitize(Path.GetFileNameWithoutExtension(inputPath));
        if (safeStem.Length > 24) safeStem = safeStem[..24];
        string tag = soundboardPreset ? "soundboard" : "audio";
        string outName = $"{safeGame}_{safeStem}_{tag}_{DateTime.Now:HHmmss}.{fmt}";
        string outPath = Path.Combine(exportDir, outName);

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", Math.Max(start, 0).ToString("0.000", CultureInfo.InvariantCulture),
            "-i", inputPath,
            "-t", srcDur.ToString("0.000", CultureInfo.InvariantCulture),
            "-vn",
            "-filter_complex", audioFc,
            "-map", "[aout]"
        };

        if (fmt == "ogg")
            args.AddRange(new[] { "-c:a", "libopus", "-b:a", soundboardPreset ? "96k" : "160k", "-ac", "2" });
        else if (fmt == "wav")
            args.AddRange(new[] { "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2" });
        else
            args.AddRange(new[] { "-c:a", "libmp3lame", "-b:a", soundboardPreset ? "128k" : "192k", "-ac", "2" });

        args.Add(outPath);

        var psi = new ProcessStartInfo(AppPaths.FfmpegExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        if (p.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length < 512)
        {
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            throw new InvalidOperationException("Błąd eksportu audio: " + err.Trim());
        }

        long sz = new FileInfo(outPath).Length;
        return (Path.GetFullPath(outPath), outName, sz, Math.Round(outDur, 2), Math.Round(sw.Elapsed.TotalSeconds, 2));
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
