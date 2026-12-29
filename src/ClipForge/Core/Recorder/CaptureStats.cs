using System.Globalization;

namespace ClipForge.Core;

/// <summary>Live numbers from ffmpeg's progress report: how many frames were made, lost or repeated.</summary>
public sealed class CaptureStats
{
    private readonly object _lock = new();
    private long _frames, _dropped, _duplicated;
    private double _fps, _speed;

    /// <returns>True when the line was a progress value and not a message worth logging.</returns>
    public bool TryParse(string line)
    {
        int eq = line.IndexOf('=');
        if (eq <= 0) return false;
        string key = line[..eq].Trim();
        string val = line[(eq + 1)..].Trim().TrimEnd('x');
        lock (_lock)
        {
            switch (key)
            {
                case "frame": long.TryParse(val, out _frames); return true;
                case "drop_frames": long.TryParse(val, out _dropped); return true;
                case "dup_frames": long.TryParse(val, out _duplicated); return true;
                case "fps": double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out _fps); return true;
                case "speed": double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out _speed); return true;
                case "bitrate" or "total_size" or "out_time_us" or "out_time_ms" or "out_time" or "progress": return true;
                default: return key.StartsWith("stream_", StringComparison.Ordinal);
            }
        }
    }

    public object Snapshot()
    {
        lock (_lock)
        {
            return new
            {
                frames = _frames,
                dropped = _dropped,
                duplicated = _duplicated,
                dropped_percent = _frames + _dropped > 0 ? Math.Round(_dropped * 100.0 / (_frames + _dropped), 2) : 0,
                fps = _fps,
                speed = _speed
            };
        }
    }
}
