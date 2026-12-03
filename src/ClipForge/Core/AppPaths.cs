using System.IO;

namespace ClipForge.Core;

public static class AppPaths
{
    public static string RootDir { get; }
    public static string DataDir { get; }
    public static string CacheDir { get; }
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

        DataDir = Path.Combine(RootDir, "data");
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

        foreach (var d in new[] { DataDir, CacheDir, ThumbsDir, StripsDir, TracksDir, PeaksDir, CoversDir, BufferDir, RecordingsDir, ExportsDir })
            Directory.CreateDirectory(d);

        string localFf = Path.Combine(RootDir, "bin", "ffmpeg.exe");
        string besideFf = Path.Combine(baseDir, "bin", "ffmpeg.exe");
        if (File.Exists(localFf)) FfmpegExe = localFf;
        else if (File.Exists(besideFf)) FfmpegExe = besideFf;
        else FfmpegExe = "ffmpeg";
    }

    private static string? FindRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 6 && dir != null; i++)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "web")) &&
                Directory.Exists(Path.Combine(dir.FullName, "bin")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }
}
