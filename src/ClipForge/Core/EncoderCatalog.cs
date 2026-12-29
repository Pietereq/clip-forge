using System.Globalization;

namespace ClipForge.Core;

public sealed record EncoderChoice(string Name, string Family, string Codec)
{
    public bool IsHardware => Family != "cpu";
    public string Label => EncoderCatalog.LabelFor(Name);
}

/// <summary>Picks a video encoder: NVIDIA NVENC, AMD AMF, Intel QSV, or the processor when no graphics card can do it.</summary>
public static class EncoderCatalog
{
    private static readonly string[] HardwareOrder = { "nvenc", "amf", "qsv" };

    /// <summary>Test hook: replaces the real "does this encoder start" check.</summary>
    internal static Func<string, bool>? AvailabilityOverride { get; set; }

    public static bool IsAvailable(string encoder) =>
        AvailabilityOverride?.Invoke(encoder) ?? MediaEngine.IsEncoderAvailable(encoder);

    /// <param name="preference">auto | nvenc | amf | qsv | cpu</param>
    /// <param name="codec">auto (newest supported) | av1 | hevc | h264</param>
    public static EncoderChoice Resolve(string? preference, string? codec)
    {
        string pref = (preference ?? "auto").ToLowerInvariant();
        string want = (codec ?? "auto").ToLowerInvariant();
        string[] codecs = want switch
        {
            "auto" => new[] { "av1", "hevc", "h264" },
            "av1" => new[] { "av1", "hevc", "h264" },
            "hevc" => new[] { "hevc", "h264" },
            _ => new[] { "h264" }
        };

        if (pref != "cpu")
        {
            // A chosen brand goes first, the others stay as a fallback before the processor
            var families = HardwareOrder.OrderBy(f => f == pref ? 0 : 1);
            foreach (var family in families)
            {
                if (!IsAvailable($"h264_{family}")) continue;
                foreach (var c in codecs)
                {
                    string name = $"{c}_{family}";
                    if (c == "h264" || IsAvailable(name)) return new EncoderChoice(name, family, c);
                }
            }
        }
        return want == "hevc" ? new EncoderChoice("libx265", "cpu", "hevc") : new EncoderChoice("libx264", "cpu", "h264");
    }

    public static EncoderChoice FromName(string name)
    {
        int us = name.LastIndexOf('_');
        if (us > 0 && HardwareOrder.Contains(name[(us + 1)..]))
            return new EncoderChoice(name, name[(us + 1)..], name[..us]);
        return new EncoderChoice(name, "cpu", name == "libx265" ? "hevc" : name == "libvpx-vp9" ? "vp9" : "h264");
    }

    public static string LabelFor(string encoder)
    {
        if (encoder is "gif_palette") return "GIF";
        if (encoder is "libvpx-vp9") return "VP9 WebM";
        if (encoder is "libx264") return "CPU x264";
        if (encoder is "libx265") return "CPU x265";
        int us = encoder.LastIndexOf('_');
        if (us <= 0) return encoder;
        string codec = encoder[..us] switch { "av1" => "AV1", "hevc" => "HEVC", _ => "H.264" };
        string brand = encoder[(us + 1)..] switch { "nvenc" => "NVIDIA NVENC", "amf" => "AMD AMF", "qsv" => "Intel QSV", _ => encoder };
        return $"{codec} ({brand})";
    }

    /// <summary>Which encoders really work on this computer, for the settings and diagnostics screens.</summary>
    public static List<object> ListHardware() => HardwareOrder.Select(f =>
    {
        bool h264 = IsAvailable($"h264_{f}");
        return (object)new
        {
            family = f,
            label = f switch { "nvenc" => "NVIDIA NVENC", "amf" => "AMD AMF", _ => "Intel QSV" },
            available = h264,
            codecs = h264 ? new[] { "h264", "hevc", "av1" }.Where(c => c == "h264" || IsAvailable($"{c}_{f}")).ToArray() : Array.Empty<string>()
        };
    }).ToList();

    /// <summary>Live capture: constant quality with a bitrate ceiling, tuned for the lowest load during a game.</summary>
    public static List<string> CaptureArgs(EncoderChoice enc, bool background, int kbps, int cq, int crf, int fps)
    {
        string maxrate = $"{(int)(kbps * 1.25)}k", buf = $"{kbps * 2}k", gop = (fps * 2).ToString(CultureInfo.InvariantCulture);
        switch (enc.Family)
        {
            case "nvenc":
                int q = enc.Codec == "av1" ? cq + 4 : enc.Codec == "hevc" ? cq + 2 : cq;
                return new() { "-c:v", enc.Name, "-preset", background ? "p1" : "p2", "-tune", "ll", "-bf", "0", "-surfaces", "4", "-rc-lookahead", "0",
                    "-rc", "vbr", "-cq", q.ToString(CultureInfo.InvariantCulture), "-b:v", "0", "-maxrate", maxrate, "-bufsize", buf, "-g", gop };
            case "amf":
                return new() { "-c:v", enc.Name, "-usage", "lowlatency_high_quality", "-quality", background ? "speed" : "balanced",
                    "-rc", "vbr_peak", "-b:v", $"{kbps}k", "-maxrate", maxrate, "-bufsize", buf, "-g", gop };
            case "qsv":
                return new() { "-c:v", enc.Name, "-preset", background ? "veryfast" : "faster", "-async_depth", "1", "-bf", "0",
                    "-b:v", $"{kbps}k", "-maxrate", maxrate, "-bufsize", buf, "-g", gop };
            default:
                return new() { "-c:v", enc.Name, "-preset", "veryfast", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-g", gop };
        }
    }

    /// <summary>Export to a given average bitrate, so the file fits under a size limit.</summary>
    public static List<string> BitrateArgs(EncoderChoice enc, int kbps, string container)
    {
        string b = $"{kbps}k", maxrate = $"{(int)(kbps * 1.12)}k", buf = $"{(int)(kbps * 1.35)}k";
        var a = enc.Family switch
        {
            "nvenc" => new List<string> { "-c:v", enc.Name, "-preset", "p4", "-rc", "vbr", "-b:v", b, "-maxrate", maxrate, "-bufsize", buf, "-spatial-aq", "1", "-pix_fmt", "yuv420p" },
            "amf" => new List<string> { "-c:v", enc.Name, "-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak", "-b:v", b, "-maxrate", maxrate, "-bufsize", buf, "-pix_fmt", "yuv420p" },
            "qsv" => new List<string> { "-c:v", enc.Name, "-preset", "medium", "-b:v", b, "-maxrate", maxrate, "-bufsize", buf, "-pix_fmt", "nv12" },
            _ => new List<string> { "-c:v", enc.Name, "-preset", "veryfast", "-b:v", b, "-maxrate", maxrate, "-bufsize", buf, "-pix_fmt", "yuv420p" }
        };
        if (enc.Codec == "hevc" && container == "mp4") a.AddRange(new[] { "-tag:v", "hvc1" });
        return a;
    }

    /// <summary>Constant quality without a size target; capKbps limits busy scenes.</summary>
    public static List<string> QualityArgs(EncoderChoice enc, int cq, int? capKbps = null)
    {
        int q = enc.Codec == "av1" ? cq + 6 : enc.Codec == "hevc" ? cq + 3 : cq;
        string qs = q.ToString(CultureInfo.InvariantCulture);
        var cap = capKbps.HasValue ? new[] { "-maxrate", $"{capKbps}k", "-bufsize", $"{capKbps * 2}k" } : Array.Empty<string>();
        var a = enc.Family switch
        {
            "nvenc" => new List<string> { "-c:v", enc.Name, "-preset", "p4", "-rc", "vbr", "-cq", qs, "-b:v", "0", "-pix_fmt", "yuv420p" },
            "amf" => capKbps.HasValue
                ? new List<string> { "-c:v", enc.Name, "-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak", "-b:v", $"{(int)(capKbps.Value * 0.75)}k", "-pix_fmt", "yuv420p" }
                : new List<string> { "-c:v", enc.Name, "-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak", "-b:v", "14000k", "-maxrate", "20000k", "-bufsize", "28000k", "-pix_fmt", "yuv420p" },
            "qsv" => new List<string> { "-c:v", enc.Name, "-preset", "medium", "-global_quality", qs, "-pix_fmt", "nv12" },
            _ => new List<string> { "-c:v", enc.Name, "-preset", "veryfast", "-crf", cq.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p" }
        };
        if (enc.Family != "qsv") a.AddRange(cap); // QSV rejects a bitrate ceiling in constant-quality mode
        return a;
    }
}
