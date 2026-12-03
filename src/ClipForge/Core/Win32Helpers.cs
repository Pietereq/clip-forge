using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClipForge.Core;

public static class Win32Helpers
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ClipForge";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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

    private readonly Action _onTrigger;
    private Thread? _thread;
    private uint _tid;
    private volatile bool _stop;
    private long _lastTriggerTicks;

    private bool _reqCtrl, _reqAlt, _reqShift;
    private uint _targetVk;
    private string? _targetMouse; // "MOUSE4" | "MOUSE5" | "MIDDLE" | null

    private HookProc? _kbProcRef;
    private HookProc? _msProcRef;

    public GlobalHotkeyManager(Action onTrigger) => _onTrigger = onTrigger;

    public void Start(string spec)
    {
        Stop();
        ParseSpec(spec);
        if (_targetVk == 0 && _targetMouse == null) return;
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
            if (_targetMouse != null)
            {
                _msProcRef = MouseHookCallback;
                msHook = SetWindowsHookExW(WH_MOUSE_LL, _msProcRef, hMod, 0);
            }
            else if (_targetVk != 0)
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

    private bool ModifiersMatch()
    {
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        return ctrl == _reqCtrl && alt == _reqAlt && shift == _reqShift;
    }

    private void FireDebounced()
    {
        long now = Environment.TickCount64;
        if (now - _lastTriggerTicks < 900) return;
        _lastTriggerTicks = now;
        Task.Run(() => { try { _onTrigger(); } catch { } });
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (info.vkCode == _targetVk && ModifiersMatch())
                FireDebounced();
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            if (wParam == (IntPtr)WM_MBUTTONDOWN && _targetMouse == "MIDDLE" && ModifiersMatch())
            {
                FireDebounced();
            }
            else if (wParam == (IntPtr)WM_XBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                uint xbtn = (info.mouseData >> 16) & 0xFFFF;
                if ((xbtn == 1 && _targetMouse == "MOUSE4") || (xbtn == 2 && _targetMouse == "MOUSE5"))
                {
                    if (ModifiersMatch()) FireDebounced();
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private void ParseSpec(string spec)
    {
        _reqCtrl = false; _reqAlt = false; _reqShift = false;
        _targetVk = 0; _targetMouse = null;

        if (string.IsNullOrWhiteSpace(spec)) { _reqAlt = true; _targetVk = 0x79; return; }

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
            if (p is "CTRL" or "CONTROL") _reqCtrl = true;
            else if (p == "ALT") _reqAlt = true;
            else if (p == "SHIFT") _reqShift = true;
            else if (p is "MOUSE4" or "XBUTTON1") _targetMouse = "MOUSE4";
            else if (p is "MOUSE5" or "XBUTTON2") _targetMouse = "MOUSE5";
            else if (p is "MIDDLE" or "MOUSE3" or "MIDDLECLICK") _targetMouse = "MIDDLE";
            else if (p.StartsWith('F') && int.TryParse(p[1..], out int fn) && fn is >= 1 and <= 24)
                _targetVk = (uint)(0x6F + fn);
            else if (namedVks.TryGetValue(p, out uint nvk))
                _targetVk = nvk;
            else if (p.Length == 1 && char.IsLetterOrDigit(p[0]))
                _targetVk = p[0];
        }
    }

    public void Dispose() => Stop();
}
