using Microsoft.Win32;

namespace ClipForge.Core;

public sealed class WindhawkThemeWatcher : IDisposable
{
    private static readonly (RegistryHive Hive, string Path)[] RegistryKeys =
    {
        (RegistryHive.LocalMachine, @"SOFTWARE\Windhawk\Engine\ModsWritable\local@dynamic-island-fork\LocalStorage"),
        (RegistryHive.LocalMachine, @"SOFTWARE\Windhawk\Engine\Mods\local@dynamic-island-fork"),
        (RegistryHive.CurrentUser, @"Software\Island"),
    };

    private readonly Action<string> _onColorChanged;
    private readonly CancellationTokenSource _cts = new();
    public string? CurrentColor { get; private set; }

    public WindhawkThemeWatcher(Action<string> onColorChanged)
    {
        _onColorChanged = onColorChanged;
        CurrentColor = ReadLiveArtColor();
    }

    public static string? ReadLiveArtColor()
    {
        foreach (var (hive, subkey) in RegistryKeys)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(subkey, false);
                if (key == null) continue;
                object? val = key.GetValue("liveArtColor");
                if (val == null) continue;
                if (val is int iv)
                {
                    var hx = DwordToHex(iv);
                    if (hx != null) return hx;
                }
                else if (val is string sv)
                {
                    sv = sv.Trim();
                    if (sv.StartsWith('#') && sv.Length >= 7) return sv[..7].ToLowerInvariant();
                    if (int.TryParse(sv, out int parsed))
                    {
                        var hx = DwordToHex(parsed);
                        if (hx != null) return hx;
                    }
                }
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
        return null;
    }

    private static string? DwordToHex(int val)
    {
        uint u = unchecked((uint)val);
        if (u == 0 || u == 0xFFFFFFFF) return null;
        uint rgb = u & 0x00FFFFFF;
        byte r = (byte)((rgb >> 16) & 0xFF);
        byte g = (byte)((rgb >> 8) & 0xFF);
        byte b = (byte)(rgb & 0xFF);
        if (r + g + b < 45) return null;
        return $"#{r:x2}{g:x2}{b:x2}";
    }

    public void Start()
    {
        Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    string? color = ReadLiveArtColor();
                    if (!string.IsNullOrEmpty(color) && !string.Equals(color, CurrentColor, StringComparison.OrdinalIgnoreCase))
                    {
                        CurrentColor = color;
                        _onColorChanged(color);
                    }
                }
                catch (Exception ignored) { Log.Ignored(ignored); }
                try { await Task.Delay(750, _cts.Token); } catch { break; }
            }
        });
    }

    public void Dispose() => _cts.Cancel();
}
