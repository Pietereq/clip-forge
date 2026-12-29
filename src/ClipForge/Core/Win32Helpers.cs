using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClipForge.Core;

public sealed class ForegroundAppInfo
{
    public IntPtr Hwnd { get; init; }
    public uint Pid { get; init; }
    public string ProcessName { get; init; } = "";
    public string WindowTitle { get; init; } = "";
    public string WindowClass { get; init; } = "";
    public string ExePath { get; init; } = "";
    /// <summary>Covers the whole monitor without a frame and is not just a maximized window.</summary>
    public bool IsFullscreen { get; init; }
}

public static class Win32Helpers
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ClipForge";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint flags, StringBuilder name, ref uint size);

    private const int GWL_STYLE = -16;
    private const int WS_CAPTION = 0x00C00000;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>Path of a running program. Works for games started as administrator too.</summary>
    public static string GetProcessPath(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    // Windows Job Object (guarantees child ffmpeg.exe can NEVER survive if ClipForge exits/crashes!)
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    private static IntPtr _childJobHandle = IntPtr.Zero;
    private static readonly object _jobLock = new();

    public static void AttachChildToKillOnExit(Process child)
    {
        try
        {
            lock (_jobLock)
            {
                if (_childJobHandle == IntPtr.Zero)
                {
                    IntPtr hJob = CreateJobObjectW(IntPtr.Zero, null);
                    if (hJob != IntPtr.Zero)
                    {
                        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                        {
                            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                            {
                                LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                            }
                        };
                        int sz = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                        IntPtr ptr = Marshal.AllocHGlobal(sz);
                        try
                        {
                            Marshal.StructureToPtr(info, ptr, false);
                            SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ptr, (uint)sz);
                        }
                        finally { Marshal.FreeHGlobal(ptr); }
                        _childJobHandle = hJob;
                    }
                }
            }
            if (_childJobHandle != IntPtr.Zero && !child.HasExited)
                AssignProcessToJobObject(_childJobHandle, child.Handle);
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        try
        {
            int val = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(int));
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
    }

    public static bool MoveToRecycleBin(string filePath)
    {
        try
        {
            string full = Path.GetFullPath(filePath);
            if (!File.Exists(full)) return false;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = full + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING
            };
            int res = SHFileOperation(ref op);
            return res == 0 && !op.fAnyOperationsAborted && !File.Exists(full);
        }
        catch { return false; }
    }

    public static void SetAutostart(bool enabled, bool startMinimized)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true);
            if (key == null) return;
            if (!enabled)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
                return;
            }
            string exePath = Environment.ProcessPath ?? Path.Combine(AppPaths.RootDir, "ClipForge.exe");
            string cmd = startMinimized ? $"\"{exePath}\" --minimized" : $"\"{exePath}\"";
            key.SetValue(RunValueName, cmd, RegistryValueKind.String);
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: false);
            return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch { return false; }
    }

    private static byte[]? _chimeWavBytes;

    /// <summary>Play a subtle, clean two-tone glass chime (C6 -> G6) in headphones when a clip is captured.</summary>
    public static void PlayClipSavedChime()
    {
        Task.Run(() =>
        {
            try
            {
                _chimeWavBytes ??= BuildChimeWav();
                using var ms = new MemoryStream(_chimeWavBytes);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        });
    }

    private static byte[] BuildChimeWav()
    {
        const int sr = 44100;
        const double durationSec = 0.34;
        int totalSamples = (int)(sr * durationSec);
        short[] pcm = new short[totalSamples];

        // Subtle two-note studio chime: 880 Hz (A5) -> 1318.5 Hz (E6) with smooth attack & exponential decay
        for (int i = 0; i < totalSamples; i++)
        {
            double t = i / (double)sr;
            double sig = 0.0;

            // Note 1: starts at 0.00s
            if (t < 0.22)
            {
                double env1 = Math.Min(1.0, t / 0.008) * Math.Exp(-t * 16.0);
                sig += Math.Sin(2.0 * Math.PI * 880.0 * t) * env1 * 0.24;
                sig += Math.Sin(2.0 * Math.PI * 1760.0 * t) * env1 * 0.05;
            }
            // Note 2: starts at 0.075s
            if (t >= 0.075)
            {
                double t2 = t - 0.075;
                double env2 = Math.Min(1.0, t2 / 0.008) * Math.Exp(-t2 * 13.0);
                sig += Math.Sin(2.0 * Math.PI * 1318.5 * t2) * env2 * 0.26;
                sig += Math.Sin(2.0 * Math.PI * 2637.0 * t2) * env2 * 0.04;
            }

            pcm[i] = (short)Math.Clamp(sig * 32767.0, -32767, 32767);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        int byteLen = totalSamples * 2;
        bw.Write("RIFF"u8);
        bw.Write(36 + byteLen);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);  // PCM
        bw.Write((short)1);  // Mono
        bw.Write(sr);
        bw.Write(sr * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(byteLen);
        foreach (short s in pcm) bw.Write(s);
        return ms.ToArray();
    }

    private static byte[]? _markerWavBytes;
    private static byte[]? _errorWavBytes;

    public static void PlayMarkerPingSound()
    {
        Task.Run(() =>
        {
            try
            {
                _markerWavBytes ??= BuildSimpleToneWav(1046.5, 0.14, 0.22);
                using var ms = new MemoryStream(_markerWavBytes);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        });
    }

    public static void PlayErrorAlertSound()
    {
        Task.Run(() =>
        {
            try
            {
                _errorWavBytes ??= BuildSimpleToneWav(240.0, 0.28, 0.26);
                using var ms = new MemoryStream(_errorWavBytes);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        });
    }

    private static byte[] BuildSimpleToneWav(double freqHz, double durationSec, double gain)
    {
        const int sr = 44100;
        int totalSamples = (int)(sr * durationSec);
        short[] pcm = new short[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            double t = i / (double)sr;
            double env = Math.Min(1.0, t / 0.006) * Math.Exp(-t * 14.0);
            double sig = Math.Sin(2.0 * Math.PI * freqHz * t) * env * gain;
            pcm[i] = (short)Math.Clamp(sig * 32767.0, -32767, 32767);
        }
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        int byteLen = totalSamples * 2;
        bw.Write("RIFF"u8); bw.Write(36 + byteLen); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
        bw.Write(sr); bw.Write(sr * 2); bw.Write((short)2); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(byteLen);
        foreach (short s in pcm) bw.Write(s);
        return ms.ToArray();
    }

    public static bool CopyImageToClipboard(string imagePath)
    {
        string full = Path.GetFullPath(imagePath);
        if (!File.Exists(full)) return false;

        bool ok = false;
        var t = new Thread(() =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using var tmp = Image.FromFile(full);
                    using var bmp = new Bitmap(tmp);
                    System.Windows.Forms.Clipboard.SetImage(bmp);
                    ok = true;
                    return;
                }
                catch { Thread.Sleep(45); }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(2000);
        return ok;
    }

    public static ForegroundAppInfo? GetForegroundAppInfo()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;

            var sb = new StringBuilder(512);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();

            string exePath = GetProcessPath(pid);
            string procName = Path.GetFileNameWithoutExtension(exePath);
            if (procName.Length == 0)
            {
                try { using var pr = Process.GetProcessById((int)pid); procName = pr.ProcessName; }
                catch (ArgumentException) { return null; } // the program closed a moment ago
            }
            var cls = new StringBuilder(256);
            GetClassNameW(hwnd, cls, cls.Capacity);

            bool isFullscreen = false;
            if (GetWindowRect(hwnd, out var rect))
            {
                var scr = System.Windows.Forms.Screen.FromHandle(hwnd);
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                bool covers = rect.Left <= scr.Bounds.Left && rect.Top <= scr.Bounds.Top &&
                              w >= scr.Bounds.Width && h >= scr.Bounds.Height;
                bool framed = (GetWindowLongW(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION;
                isFullscreen = covers && !framed && !IsZoomed(hwnd);
            }

            return new ForegroundAppInfo
            {
                Hwnd = hwnd,
                Pid = pid,
                ProcessName = procName,
                WindowTitle = title,
                WindowClass = cls.ToString(),
                ExePath = exePath,
                IsFullscreen = isFullscreen
            };
        }
        catch { return null; }
    }

    private static readonly string[] DrmTitleKeywords =
    {
        "netflix", "disney+", "prime video", "amazon prime", "hbo max", "max —",
        "apple tv", "crunchyroll", "skyshowtime", "canal+", "player.pl", "viaplay",
        "inprivate", "incognito", "tryb incognito", "okno prywatne", "private browsing",
        "1password", "bitwarden", "keepass", "dashlane", "lastpass",
        "mbank", "ipko", "ing bank", "santander", "pekao24", "millennium", "revolut"
    };

    private static readonly HashSet<string> DrmProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Netflix", "PrimeVideo", "1Password", "Bitwarden", "KeePass", "KeePassXC", "AppleTV"
    };

    public static bool IsDrmOrPrivateWindow(ForegroundAppInfo? info, out string reason, string customKeywords = "", string excludedKeywords = "")
    {
        reason = "";
        if (info == null) return false;

        var excluded = string.IsNullOrWhiteSpace(excludedKeywords)
            ? Array.Empty<string>()
            : excludedKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToLowerInvariant()).ToArray();

        string lowProc = info.ProcessName.ToLowerInvariant();
        string lowTitle = info.WindowTitle.ToLowerInvariant();

        foreach (var ex in excluded)
        {
            if (!string.IsNullOrEmpty(ex) && (lowProc.Contains(ex) || lowTitle.Contains(ex)))
                return false;
        }

        if (DrmProcessNames.Contains(info.ProcessName))
        {
            reason = info.ProcessName;
            return true;
        }

        foreach (var kw in DrmTitleKeywords)
        {
            if (lowTitle.Contains(kw))
            {
                reason = kw.ToUpperInvariant();
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(customKeywords))
        {
            foreach (var raw in customKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string kw = raw.ToLowerInvariant();
                if (kw.Length >= 2 && (lowTitle.Contains(kw) || lowProc.Contains(kw)))
                {
                    reason = raw.ToUpperInvariant();
                    return true;
                }
            }
        }

        return false;
    }

    public static bool CopyTextToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        bool ok = false;
        var t = new Thread(() =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    System.Windows.Forms.Clipboard.SetText(text);
                    ok = true;
                    return;
                }
                catch { Thread.Sleep(40); }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(2000);
        return ok;
    }

    public static (int MonitorIdx, int OffsetX, int OffsetY, int Width, int Height)? GetWindowMonitorCrop(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w < 160 || h < 120) return null;

            var screens = System.Windows.Forms.Screen.AllScreens;
            int cx = r.Left + w / 2;
            int cy = r.Top + h / 2;
            for (int i = 0; i < screens.Length; i++)
            {
                var b = screens[i].Bounds;
                if (b.Contains(cx, cy))
                {
                    int ox = Math.Max(0, r.Left - b.Left);
                    int oy = Math.Max(0, r.Top - b.Top);
                    int cw = Math.Min(w, b.Width - ox);
                    int ch = Math.Min(h, b.Height - oy);
                    cw = Math.Max(2, cw - (cw % 2));
                    ch = Math.Max(2, ch - (ch % 2));
                    if (cw >= 160 && ch >= 120) return (i, ox, oy, cw, ch);
                }
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
        return null;
    }

    public static bool CopyFileToClipboard(string filePath)
    {
        string full = Path.GetFullPath(filePath);
        if (!File.Exists(full)) return false;

        bool ok = false;
        var t = new Thread(() =>
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var list = new StringCollection { full };
                    System.Windows.Forms.Clipboard.SetFileDropList(list);
                    ok = true;
                    return;
                }
                catch { Thread.Sleep(45); }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(2000);
        return ok;
    }

    public static bool RevealInExplorer(string filePath)
    {
        try
        {
            string full = Path.GetFullPath(filePath);
            if (!File.Exists(full) && !Directory.Exists(full)) return false;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    public static string? PickFolderDialog(string? initialDir = null)
    {
        string? chosen = null;
        var t = new Thread(() =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Wybierz folder z nagraniami",
                UseDescriptionForTitle = true,
                InitialDirectory = initialDir ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                chosen = dlg.SelectedPath;
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        return chosen;
    }
}
