using System.Windows.Forms;

namespace ClipForge.Core;

/// <summary>How the picture gets from the screen to the encoder.</summary>
public sealed partial class ClipRecorder
{
    private sealed record VideoInput(List<string> Args, string Filter, string Method, bool ZeroCopy = false);

    private VideoInput BuildVideoInput(RecorderConfig s, EncoderChoice enc, bool allowZeroCopy, bool forceGdiFallback)
    {
        int fps = s.Fps is 30 or 60 or 120 ? s.Fps : 60;
        int? targetH = ResolutionHeights.TryGetValue(s.Resolution ?? "1080p", out var rh) ? rh : 1080;
        string pixFmt = enc.Family == "qsv" ? "nv12" : "yuv420p";

        if (s.CaptureMode == "all_screens") return Gdi(fps, targetH, pixFmt, null);

        var screens = Screen.AllScreens;
        if (s.CaptureMode == "window" && !string.IsNullOrWhiteSpace(s.WindowTitle))
        {
            if (!forceGdiFallback && s.WindowHwnd != 0 && Win32Helpers.GetWindowMonitorCrop((IntPtr)s.WindowHwnd) is { } crop
                && DisplayOutputs.FindOutputIndex(screens[crop.MonitorIdx].DeviceName) is int winOut)
            {
                int cw = crop.Width & ~1, ch = crop.Height & ~1;
                string src = $"ddagrab=output_idx={winOut}:offset_x={crop.OffsetX}:offset_y={crop.OffsetY}:video_size={cw}x{ch}:framerate={fps}:draw_mouse=1:output_fmt=8bit:allow_fallback=1";
                return Dda(src, cw, ch, targetH, enc, allowZeroCopy, pixFmt);
            }
            return new VideoInput(
                new() { "-f", "gdigrab", "-framerate", fps.ToString(), "-draw_mouse", "1", "-i", $"title={s.WindowTitle}" },
                GdiFilter(targetH, pixFmt), "GDI (okno, wolniejsze)");
        }

        int idx = s.MonitorIndex >= 0 && s.MonitorIndex < screens.Length ? s.MonitorIndex : 0;
        var mon = screens[idx].Bounds;
        int? output = DisplayOutputs.FindOutputIndex(screens[idx].DeviceName);
        if (forceGdiFallback || output == null) return Gdi(fps, targetH, pixFmt, mon);

        if (s.HdrTonemap)
        {
            var vf = new List<string>
            {
                "hwdownload,format=x2bgr10le",
                "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv"
            };
            if (targetH.HasValue && mon.Height > targetH.Value) vf.Add($"scale=-2:{targetH.Value}:flags=fast_bilinear");
            else if (((mon.Width | mon.Height) & 1) != 0) vf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
            vf.Add($"format={pixFmt}");
            return new VideoInput(
                new() { "-f", "lavfi", "-i", $"ddagrab=output_idx={output}:framerate={fps}:draw_mouse=1:output_fmt=10bit:allow_fallback=1" },
                string.Join(",", vf), "Karta graficzna → pamięć (HDR)");
        }

        return Dda($"ddagrab=output_idx={output}:framerate={fps}:draw_mouse=1:output_fmt=8bit:allow_fallback=1",
            mon.Width, mon.Height, targetH, enc, allowZeroCopy, pixFmt);
    }

    private static VideoInput Dda(string source, int w, int h, int? targetH, EncoderChoice enc, bool allowZeroCopy, string pixFmt)
    {
        var args = new List<string> { "-f", "lavfi", "-i", source };
        bool downscale = targetH.HasValue && h > targetH.Value;
        bool odd = ((w | h) & 1) != 0;
        // NVENC and AMF take the captured texture as it is; Intel needs it in memory first
        if (allowZeroCopy && enc.Family is "nvenc" or "amf" && !downscale && !odd)
            return new VideoInput(args, "", "Karta graficzna (bez kopiowania)", ZeroCopy: true);

        var vf = new List<string> { "hwdownload,format=bgra" };
        if (downscale) vf.Add($"scale=-2:{targetH!.Value}:flags=fast_bilinear");
        else if (odd) vf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
        vf.Add($"format={pixFmt}");
        return new VideoInput(args, string.Join(",", vf), "Karta graficzna → pamięć");
    }

    private static VideoInput Gdi(int fps, int? targetH, string pixFmt, System.Drawing.Rectangle? area)
    {
        var args = new List<string> { "-f", "gdigrab", "-framerate", fps.ToString(), "-draw_mouse", "1" };
        // Without the area the slow path would record all monitors instead of the chosen one
        if (area is { } r)
            args.AddRange(new[] { "-offset_x", r.X.ToString(), "-offset_y", r.Y.ToString(), "-video_size", $"{r.Width}x{r.Height}" });
        args.AddRange(new[] { "-i", "desktop" });
        return new VideoInput(args, GdiFilter(targetH, pixFmt), "GDI (wolniejsze)");
    }

    private static string GdiFilter(int? targetH, string pixFmt)
    {
        string scale = targetH.HasValue ? $"scale=-2:'min(ih,{targetH.Value})':flags=fast_bilinear," : "";
        return $"{scale}scale=trunc(iw/2)*2:trunc(ih/2)*2,format={pixFmt}";
    }
}
