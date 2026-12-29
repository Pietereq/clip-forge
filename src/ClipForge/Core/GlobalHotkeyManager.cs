using System.Runtime.InteropServices;

namespace ClipForge.Core;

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
        if (_tid != 0) { try { PostThreadMessageW(_tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch (Exception ignored) { Log.Ignored(ignored); } }
        try { _thread?.Join(1200); } catch (Exception ignored) { Log.Ignored(ignored); }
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
                if (kbHook == IntPtr.Zero) Log.Error("skróty", $"Windows odmówił podpięcia skrótów (kod {Marshal.GetLastWin32Error()})");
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
        return ModifiersAllow(b.ReqCtrl, b.ReqAlt, b.ReqShift, ctrl, alt, shift);
    }

    /// <summary>
    /// Required modifiers must be held. Extra Ctrl or Shift is fine, because games use them for crouching and sprinting.
    /// An extra Alt still blocks, so Alt+F4 or Alt+Tab cannot trigger a plain F4 or Tab hotkey.
    /// </summary>
    public static bool ModifiersAllow(bool needCtrl, bool needAlt, bool needShift, bool ctrl, bool alt, bool shift)
        => (!needCtrl || ctrl) && (!needShift || shift) && needAlt == alt;

    /// <summary>When two hotkeys share a key, only the one with the most matching modifiers fires (Shift+F9 beats F9).</summary>
    private void FireBest(Func<HotkeyBinding, bool> sameKey)
    {
        HotkeyBinding? best = null;
        int bestCount = -1;
        foreach (var b in _bindings)
        {
            if (!sameKey(b) || !ModifiersMatch(b)) continue;
            int n = (b.ReqCtrl ? 1 : 0) + (b.ReqAlt ? 1 : 0) + (b.ReqShift ? 1 : 0);
            if (n > bestCount) { best = b; bestCount = n; }
        }
        if (best != null) FireDebounced(best);
    }

    private static void FireDebounced(HotkeyBinding b)
    {
        long now = Environment.TickCount64;
        if (now - b.LastTicks < 800) return;
        b.LastTicks = now;
        Task.Run(() =>
        {
            try { b.Handler(); }
            catch (Exception ex) { Log.Error("skróty", "Skrót klawiszowy nie wykonał działania", ex); }
        });
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            FireBest(b => b.TargetVk != 0 && info.vkCode == b.TargetVk);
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
                FireBest(b => b.TargetMouse == mbtn);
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
