using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class LogEntry
{
    public double ts { get; set; }
    public string level { get; set; } = "info";
    public string area { get; set; } = "";
    public string message { get; set; } = "";
}

/// <summary>
/// Rotating file log (data/logs/clipforge.log) plus a short in-memory list of recent problems
/// for the diagnostics screen. Logging never throws.
/// </summary>
public static partial class Log
{
    private const long MaxFileBytes = 1_000_000;
    private const int MaxFiles = 3;
    private const int MaxRecent = 60;

    private static readonly object FileLock = new();
    private static readonly ConcurrentQueue<LogEntry> RecentProblems = new();
    private static readonly ConcurrentDictionary<string, long> LastWritten = new();

    public static string FilePath => Path.Combine(AppPaths.LogsDir, "clipforge.log");

    public static void Info(string area, string message) => Write("info", area, message, null);
    public static void Warn(string area, string message, Exception? ex = null) => Write("warn", area, message, ex);
    public static void Error(string area, string message, Exception? ex = null) => Write("error", area, message, ex);

    /// <summary>For expected, repeating failures: at most one line per minute for the same text.</summary>
    public static void WarnThrottled(string area, string message, Exception? ex = null)
    {
        long now = Environment.TickCount64;
        string key = area + "|" + message;
        if (LastWritten.TryGetValue(key, out long last) && now - last < 60_000) return;
        LastWritten[key] = now;
        Write("warn", area, message, ex);
    }

    /// <summary>For failures that are normal, e.g. a program that ended while being inspected. File only, once a minute per place.</summary>
    public static void Ignored(Exception ex, [System.Runtime.CompilerServices.CallerMemberName] string member = "", [System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        long now = Environment.TickCount64;
        string key = $"{Path.GetFileNameWithoutExtension(file)}.{member}";
        if (LastWritten.TryGetValue(key, out long last) && now - last < 60_000) return;
        LastWritten[key] = now;
        Write("info", "pominięto", key, ex);
    }

    public static List<LogEntry> Recent() => RecentProblems.Reverse().ToList();

    public static void ClearRecent() => RecentProblems.Clear();

    /// <summary>Removes webhook tokens and account hashes so a log can be shared safely.</summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = WebhookRegex().Replace(text, "$1/***");
        return UserHashRegex().Replace(text, "$1***");
    }

    private static void Write(string level, string area, string message, Exception? ex)
    {
        try
        {
            string text = Redact(ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");
            if (level != "info")
            {
                RecentProblems.Enqueue(new LogEntry
                {
                    ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
                    level = level,
                    area = area,
                    message = text.Length > 600 ? text[..600] + "…" : text
                });
                while (RecentProblems.Count > MaxRecent) RecentProblems.TryDequeue(out _);
            }

            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
              .Append(level.ToUpperInvariant().PadRight(5)).Append(" [").Append(area).Append("] ").AppendLine(text);
            if (level == "error" && ex?.StackTrace != null) sb.AppendLine(Redact(ex.StackTrace));

            lock (FileLock)
            {
                Rotate();
                File.AppendAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch { /* logging must never break the app */ }
    }

    private static void Rotate()
    {
        var fi = new FileInfo(FilePath);
        if (!fi.Exists || fi.Length < MaxFileBytes) return;
        for (int i = MaxFiles - 1; i >= 1; i--)
        {
            string from = i == 1 ? FilePath : $"{FilePath}.{i - 1}";
            if (File.Exists(from)) File.Move(from, $"{FilePath}.{i}", overwrite: true);
        }
    }

    [GeneratedRegex(@"(https://[\w.]*discord(?:app)?\.com/api/webhooks/\d+)/[\w-]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebhookRegex();

    [GeneratedRegex(@"(userhash["":=\s]+)[A-Za-z0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserHashRegex();
}
