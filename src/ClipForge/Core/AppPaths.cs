using System.IO;

namespace ClipForge.Core;

public static class AppPaths
{
    public static string RootDir { get; }
    public static string DataDir { get; }
    public static string CacheDir { get; }
    public static string LogsDir { get; }
    public static string ThumbsDir { get; }
    public static string StripsDir { get; }
    public static string TracksDir { get; }
    public static string PeaksDir { get; }
    public static string CoversDir { get; }
    public static string BufferDir { get; }
    public static string RecordingsDir { get; }
    public static string ExportsDir { get; }
    public static string WebDir { get; }
    public static string ConfigFile { get; }
    public static string MetaCacheFile { get; }
    public static string DbFile { get; }
    public static string FfmpegExe { get; }
    public static bool IsCustomDataDir { get; }

    /// <summary>Name shared by all copies that use the same data folder.</summary>
    public static string InstanceName => IsCustomDataDir
        ? "ClipForge_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(DataDir.ToLowerInvariant())))[..12]
        : "ClipForge_SingleInstance_Mutex_v2";

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".ts"
    };

    static AppPaths()
    {
        // Locate root directory containing `web/` or `bin/ffmpeg.exe`
        string baseDir = AppContext.BaseDirectory;
        string? found = FindRoot(baseDir);
        RootDir = found ?? baseDir;

        // Separate data folder for tests and portable setups; also gives that copy its own single-instance lock.
        string? customData = Environment.GetEnvironmentVariable("CLIPFORGE_DATA_DIR");
        IsCustomDataDir = !string.IsNullOrWhiteSpace(customData);
        DataDir = IsCustomDataDir ? Path.GetFullPath(customData!) : Path.Combine(RootDir, "data");
        LogsDir = Path.Combine(DataDir, "logs");
        CacheDir = Path.Combine(DataDir, "cache");
        ThumbsDir = Path.Combine(CacheDir, "thumbs");
        StripsDir = Path.Combine(CacheDir, "strips");
        TracksDir = Path.Combine(CacheDir, "tracks");
        PeaksDir = Path.Combine(CacheDir, "peaks");
        CoversDir = Path.Combine(CacheDir, "covers");
        BufferDir = Path.Combine(CacheDir, "replay_buffer");
        RecordingsDir = Path.Combine(DataDir, "recordings");
        ExportsDir = Path.Combine(DataDir, "exports");
        WebDir = Path.Combine(RootDir, "web");
        ConfigFile = Path.Combine(DataDir, "config.json");
        MetaCacheFile = Path.Combine(CacheDir, "media_cache.json");
        DbFile = Path.Combine(DataDir, "clipforge.db");

        foreach (var d in new[] { DataDir, LogsDir, CacheDir, ThumbsDir, StripsDir, TracksDir, PeaksDir, CoversDir, BufferDir, RecordingsDir, ExportsDir })
            Directory.CreateDirectory(d);

        string localFf = Path.Combine(RootDir, "bin", "ffmpeg.exe");
        string besideFf = Path.Combine(baseDir, "bin", "ffmpeg.exe");
        string? customFf = Environment.GetEnvironmentVariable("CLIPFORGE_FFMPEG");
        if (!string.IsNullOrWhiteSpace(customFf) && File.Exists(customFf)) FfmpegExe = customFf;
        else if (File.Exists(localFf)) FfmpegExe = localFf;
        else if (File.Exists(besideFf)) FfmpegExe = besideFf;
        else FfmpegExe = "ffmpeg";
    }

    private static string? FindRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 6 && dir != null; i++)
        {
            // web/index.html is enough: a fresh source checkout has no bin/ folder yet
            if (File.Exists(Path.Combine(dir.FullName, "web", "index.html")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
