using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClipForge.Core;

public sealed class MonitorPreviewItem
{
    public int index { get; set; }
    public string name { get; set; } = "";
    public string device { get; set; } = "";
    public int width { get; set; }
    public int height { get; set; }
    public int x { get; set; }
    public int y { get; set; }
    public bool is_primary { get; set; }
    public string preview { get; set; } = ""; // data:image/jpeg;base64,...
}

public sealed class WindowPreviewItem
{
    public long hwnd { get; set; }
    public int pid { get; set; }
    public string title { get; set; } = "";
    public string process { get; set; } = "";
    public int width { get; set; }
    public int height { get; set; }
    public string preview { get; set; } = "";
    public string icon { get; set; } = "";
}

public static class WindowPreviewer
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    private static readonly ImageCodecInfo? JpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private static string BitmapToJpegDataUrl(Bitmap src, int maxW, int maxH, long quality = 72L)
    {
        try
        {
            double ratio = Math.Min((double)maxW / Math.Max(src.Width, 1), (double)maxH / Math.Max(src.Height, 1));
            int tw = Math.Max(2, (int)Math.Round(src.Width * Math.Min(ratio, 1.0)));
            int th = Math.Max(2, (int)Math.Round(src.Height * Math.Min(ratio, 1.0)));

            using var resized = new Bitmap(tw, th, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(resized))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(src, 0, 0, tw, th);
            }

            using var ms = new MemoryStream();
            if (JpegCodec != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                resized.Save(ms, JpegCodec, ep);
            }
            else
            {
                resized.Save(ms, ImageFormat.Jpeg);
            }
            return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch
        {
            return "";
        }
    }

    private static string ExtractAppIconDataUrl(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return "";
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(exePath);
            if (icon == null) return "";
            using var bmp = icon.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        catch { return ""; }
    }

    public static List<MonitorPreviewItem> CaptureMonitors(bool withThumbnails = true)
    {
        var list = new List<MonitorPreviewItem>();
        var screens = System.Windows.Forms.Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var b = s.Bounds;
            string preview = "";
            if (withThumbnails)
            {
                try
                {
                    using var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
                    preview = BitmapToJpegDataUrl(bmp, 480, 270, 74L);
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }

            list.Add(new MonitorPreviewItem
            {
                index = i,
                device = s.DeviceName,
                name = $"{Loc.T("Ekran", "Screen")} {i + 1}{(s.Primary ? Loc.T(" (Główny)", " (Main)") : "")}",
                width = b.Width,
                height = b.Height,
                x = b.X,
                y = b.Y,
                is_primary = s.Primary,
                preview = preview
            });
        }
        return list;
    }

    public static List<WindowPreviewItem> CaptureWindows(bool withThumbnails = true, int maxCount = 16)
    {
        var list = new List<WindowPreviewItem>();
        int myPid = Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (list.Count >= maxCount) return false;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;

            int exStyle = GetWindowLongW(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0) return true;

            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title) ||
                title is "Program Manager" or "Windows Input Experience" or "NVIDIA GeForce Overlay" or "Okno przepełnienia zasobnika systemowego." or "System tray overflow window.")
                return true;

            if (!GetWindowRect(hwnd, out RECT r)) return true;
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w < 220 || h < 140) return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if ((int)pid == myPid) return true;

            string procName = "";
            string? exePath = null;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName + ".exe";
                try { exePath = proc.MainModule?.FileName; } catch (Exception ignored) { Log.Ignored(ignored); }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }

            string preview = "";
            if (withThumbnails)
            {
                try
                {
                    using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }
                    preview = BitmapToJpegDataUrl(bmp, 480, 270, 72L);
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
            }

            list.Add(new WindowPreviewItem
            {
                hwnd = hwnd.ToInt64(),
                pid = (int)pid,
                title = title,
                process = procName,
                width = w,
                height = h,
                preview = preview,
                icon = ExtractAppIconDataUrl(exePath)
            });
            return true;
        }, IntPtr.Zero);

        return list;
    }
}
