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
        catch { }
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

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        try
        {
            int val = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref val, sizeof(int));
        }
        catch { }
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
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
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
        catch { }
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
            catch { }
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
            catch { }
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
            catch { }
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

            string procName = "";
            try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }

            bool isFullscreen = false;
            if (GetWindowRect(hwnd, out var rect))
            {
                var scr = System.Windows.Forms.Screen.FromHandle(hwnd);
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                isFullscreen = w >= scr.Bounds.Width - 4 && h >= scr.Bounds.Height - 4;
            }

            return new ForegroundAppInfo
            {
                Hwnd = hwnd,
                Pid = pid,
                ProcessName = procName,
                WindowTitle = title,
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

    private static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost", "ApplicationFrameHost",
        "LockApp", "TextInputHost", "dwm", "taskmgr", "ClipForge", "chrome", "msedge", "firefox", "opera",
        "brave", "vivaldi", "Discord", "DiscordCanary", "DiscordPTB", "Spotify", "Code", "devenv",
        "WindowsTerminal", "cmd", "powershell", "pwsh", "notepad", "obs64", "steam", "steamwebhelper",
        "EpicGamesLauncher", "RiotClientUx", "Battle.net"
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

    public static string? DetectActiveGameName(ForegroundAppInfo? info, GameCatalog? catalog, out bool isDetectedGame)
    {
        isDetectedGame = false;
        if (info == null || string.IsNullOrWhiteSpace(info.ProcessName)) return null;
        if (NonGameProcesses.Contains(info.ProcessName)) return null;

        // 1. Direct match against Steam/Epic/Riot catalog (window title or process name)
        if (catalog != null)
        {
            if (!string.IsNullOrWhiteSpace(info.WindowTitle))
            {
                var cg = catalog.MatchGame(info.WindowTitle);
                if (cg != null) { isDetectedGame = true; return cg.Name; }
            }
            var cgProc = catalog.MatchGame(info.ProcessName);
            if (cgProc != null) { isDetectedGame = true; return cgProc.Name; }
        }

        // 2. Known non-Steam games
        string pLow = info.ProcessName.ToLowerInvariant();
        if (pLow.Contains("valorant")) { isDetectedGame = true; return "VALORANT"; }
        if (pLow.Contains("roblox")) { isDetectedGame = true; return "Roblox"; }
        if (pLow.Contains("league of legends") || pLow == "leagueclientux") { isDetectedGame = true; return "League of Legends"; }
        if (pLow.Contains("fortnite")) { isDetectedGame = true; return "Fortnite"; }
        if (pLow.Contains("javaw") && info.WindowTitle.Contains("Minecraft", StringComparison.OrdinalIgnoreCase))
        { isDetectedGame = true; return "Minecraft"; }

        // 3. Fullscreen non-system / non-browser process is almost certainly a game!
        if (info.IsFullscreen && !string.IsNullOrWhiteSpace(info.WindowTitle) && info.WindowTitle.Length <= 80)
        {
            isDetectedGame = true;
            return info.WindowTitle;
        }

        return null;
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
        catch { }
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

/// <summary>
/// Supports ANY keyboard key/combination (F1-F12, letters, digits, Insert, Pause, Numpad, with or without Ctrl/Alt/Shift)
/// AND mouse buttons (Mouse4, Mouse5, MiddleClick) via lightweight Win32 hooks.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const uint WM_QUIT = 0x0012;

    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12; // Alt
    private const int VK_SHIFT = 0x10;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public UIntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public int ptX, ptY; public uint mouseData, flags, time; public UIntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private sealed class HotkeyBinding
    {
        public bool ReqCtrl, ReqAlt, ReqShift;
        public uint TargetVk;
        public string? TargetMouse;
        public Action Handler = null!;
        public long LastTicks;
    }

    private readonly Action? _defaultTrigger;
    private List<HotkeyBinding> _bindings = new();
    private Thread? _thread;
    private uint _tid;
    private volatile bool _stop;

    private HookProc? _kbProcRef;
    private HookProc? _msProcRef;

    public GlobalHotkeyManager(Action? onTrigger = null) => _defaultTrigger = onTrigger;

    public void Start(string spec)
    {
        if (_defaultTrigger == null) return;
        StartBindings(new[] { (spec, _defaultTrigger) });
    }

    public void StartBindings(IEnumerable<(string Spec, Action Handler)> specs)
    {
        Stop();
        var list = new List<HotkeyBinding>();
        foreach (var (spec, handler) in specs)
        {
            if (string.IsNullOrWhiteSpace(spec)) continue;
            var b = ParseBinding(spec, handler);
            if (b != null) list.Add(b);
        }
        _bindings = list;
        if (_bindings.Count == 0) return;

        _stop = false;
        _thread = new Thread(RunLoop) { IsBackground = true };
        _thread.Start();
    }

    public void Stop()
    {
        _stop = true;
        if (_tid != 0) { try { PostThreadMessageW(_tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { } }
        try { _thread?.Join(1200); } catch { }
        _thread = null;
        _tid = 0;
    }

    private void RunLoop()
    {
        _tid = GetCurrentThreadId();
        IntPtr hMod = GetModuleHandleW(null);
        IntPtr kbHook = IntPtr.Zero;
        IntPtr msHook = IntPtr.Zero;

        try
        {
            if (_bindings.Any(b => b.TargetMouse != null))
            {
                _msProcRef = MouseHookCallback;
                msHook = SetWindowsHookExW(WH_MOUSE_LL, _msProcRef, hMod, 0);
            }
            if (_bindings.Any(b => b.TargetVk != 0))
            {
                _kbProcRef = KeyboardHookCallback;
                kbHook = SetWindowsHookExW(WH_KEYBOARD_LL, _kbProcRef, hMod, 0);
            }

            while (!_stop && GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
        }
        finally
        {
            if (kbHook != IntPtr.Zero) UnhookWindowsHookEx(kbHook);
            if (msHook != IntPtr.Zero) UnhookWindowsHookEx(msHook);
        }
    }

    private static bool ModifiersMatch(HotkeyBinding b)
    {
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        return ctrl == b.ReqCtrl && alt == b.ReqAlt && shift == b.ReqShift;
    }

    private static void FireDebounced(HotkeyBinding b)
    {
        long now = Environment.TickCount64;
        if (now - b.LastTicks < 800) return;
        b.LastTicks = now;
        Task.Run(() => { try { b.Handler(); } catch { } });
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            foreach (var b in _bindings)
            {
                if (b.TargetVk != 0 && info.vkCode == b.TargetVk && ModifiersMatch(b))
                    FireDebounced(b);
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            string? mbtn = null;
            if (wParam == (IntPtr)WM_MBUTTONDOWN) mbtn = "MIDDLE";
            else if (wParam == (IntPtr)WM_XBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                uint xbtn = (info.mouseData >> 16) & 0xFFFF;
                if (xbtn == 1) mbtn = "MOUSE4";
                else if (xbtn == 2) mbtn = "MOUSE5";
            }

            if (mbtn != null)
            {
                foreach (var b in _bindings)
                {
                    if (b.TargetMouse == mbtn && ModifiersMatch(b))
                        FireDebounced(b);
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static HotkeyBinding? ParseBinding(string spec, Action handler)
    {
        var b = new HotkeyBinding { Handler = handler };
        var namedVks = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["INSERT"] = 0x2D, ["INS"] = 0x2D, ["DELETE"] = 0x2E, ["DEL"] = 0x2E,
            ["HOME"] = 0x24, ["END"] = 0x23, ["PAGEUP"] = 0x21, ["PGUP"] = 0x21,
            ["PAGEDOWN"] = 0x22, ["PGDN"] = 0x22, ["PAUSE"] = 0x13, ["PRINTSCREEN"] = 0x2C,
            ["SCROLLLOCK"] = 0x91, ["SPACE"] = 0x20, ["TAB"] = 0x09, ["BACKQUOTE"] = 0xC0,
            ["`"] = 0xC0, ["MINUS"] = 0xBD, ["-"] = 0xBD, ["EQUAL"] = 0xBB, ["="] = 0xBB,
            ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC, [";"] = 0xBA, ["'"] = 0xDE,
            [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
            ["NUMPAD0"] = 0x60, ["NUMPAD1"] = 0x61, ["NUMPAD2"] = 0x62, ["NUMPAD3"] = 0x63,
            ["NUMPAD4"] = 0x64, ["NUMPAD5"] = 0x65, ["NUMPAD6"] = 0x66, ["NUMPAD7"] = 0x67,
            ["NUMPAD8"] = 0x68, ["NUMPAD9"] = 0x69, ["NUMPAD*"] = 0x6A, ["NUMPAD+"] = 0x6B,
            ["NUMPAD-"] = 0x6D, ["NUMPAD."] = 0x6E, ["NUMPAD/"] = 0x6F,
        };

        foreach (var raw in spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string p = raw.ToUpperInvariant();
            if (p is "CTRL" or "CONTROL") b.ReqCtrl = true;
            else if (p == "ALT") b.ReqAlt = true;
            else if (p == "SHIFT") b.ReqShift = true;
            else if (p is "MOUSE4" or "XBUTTON1") b.TargetMouse = "MOUSE4";
            else if (p is "MOUSE5" or "XBUTTON2") b.TargetMouse = "MOUSE5";
            else if (p is "MIDDLE" or "MOUSE3" or "MIDDLECLICK") b.TargetMouse = "MIDDLE";
            else if (p.StartsWith('F') && int.TryParse(p[1..], out int fn) && fn is >= 1 and <= 24)
                b.TargetVk = (uint)(0x6F + fn);
            else if (namedVks.TryGetValue(p, out uint nvk))
                b.TargetVk = nvk;
            else if (p.Length == 1 && char.IsLetterOrDigit(p[0]))
                b.TargetVk = p[0];
        }
        return (b.TargetVk != 0 || b.TargetMouse != null) ? b : null;
    }

    public void Dispose() => Stop();
}
