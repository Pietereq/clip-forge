using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipForge.Core;

public sealed class GameProfile
{
    [JsonPropertyName("game_name")] public string GameName { get; set; } = "";
    [JsonPropertyName("resolution")] public string Resolution { get; set; } = "1080p";
    [JsonPropertyName("fps")] public int Fps { get; set; } = 60;
    [JsonPropertyName("quality")] public string Quality { get; set; } = "high";
    [JsonPropertyName("buffer_seconds")] public int BufferSeconds { get; set; } = 60;
    [JsonPropertyName("mute_media")] public bool MuteMedia { get; set; } = false;
}

public sealed class RecorderConfig
{
    [JsonPropertyName("capture_mode")] public string CaptureMode { get; set; } = "monitor"; // "monitor" | "all_screens" | "window"
    [JsonPropertyName("monitor_index")] public int MonitorIndex { get; set; } = 0;
    [JsonPropertyName("window_title")] public string WindowTitle { get; set; } = "";
    [JsonPropertyName("window_hwnd")] public long WindowHwnd { get; set; } = 0;
    [JsonPropertyName("resolution")] public string Resolution { get; set; } = "1080p";
    [JsonPropertyName("fps")] public int Fps { get; set; } = 60;
    [JsonPropertyName("quality")] public string Quality { get; set; } = "high";
    [JsonPropertyName("video_codec")] public string VideoCodec { get; set; } = "auto"; // "auto" (AV1/HEVC/H264) | "av1" | "hevc" | "h264"
    [JsonPropertyName("audio_codec")] public string AudioCodec { get; set; } = "opus"; // "opus" (96k VBR, ~0k on silence) | "aac" (128k)
    [JsonPropertyName("strip_silent_tracks")] public bool StripSilentTracks { get; set; } = true;
    [JsonPropertyName("mic_live_denoise")] public bool MicLiveDenoise { get; set; } = false;
    [JsonPropertyName("buffer_seconds")] public int BufferSeconds { get; set; } = 60;
    [JsonPropertyName("ram_buffer")] public bool RamBuffer { get; set; } = true;
    [JsonPropertyName("buffer_storage_mode")] public string BufferStorageMode { get; set; } = "auto"; // "auto" | "ram" | "disk"
    [JsonPropertyName("ram_buffer_limit_mb")] public int RamBufferLimitMb { get; set; } = 512;
    [JsonPropertyName("disk_buffer_dir")] public string DiskBufferDir { get; set; } = "";
    [JsonPropertyName("hotkey")] public string Hotkey { get; set; } = "Alt+F10";
    [JsonPropertyName("secondary_hotkey")] public string SecondaryHotkey { get; set; } = "Alt+F9";
    [JsonPropertyName("secondary_buffer_seconds")] public int SecondaryBufferSeconds { get; set; } = 30;
    [JsonPropertyName("marker_hotkey")] public string MarkerHotkey { get; set; } = "Alt+F8";
    [JsonPropertyName("auto_capture_all_apps")] public bool AutoCaptureAllApps { get; set; } = true;
    [JsonPropertyName("dynamic_audio_refresh")] public bool DynamicAudioRefresh { get; set; } = true;
    [JsonPropertyName("capture_system_audio")] public bool CaptureSystemAudio { get; set; } = false;
    [JsonPropertyName("capture_mic")] public bool CaptureMic { get; set; } = true;
    [JsonPropertyName("mic_device_id")] public string MicDeviceId { get; set; } = "default";
    [JsonPropertyName("audio_apps")] public List<string> AudioApps { get; set; } = new();
    [JsonPropertyName("auto_detect_game_name")] public bool AutoDetectGameName { get; set; } = true;
    [JsonPropertyName("auto_record_games_only")] public bool AutoRecordGamesOnly { get; set; } = false;
    [JsonPropertyName("pause_on_drm_privacy")] public bool PauseOnDrmPrivacy { get; set; } = true;
    [JsonPropertyName("drm_custom_keywords")] public string DrmCustomKeywords { get; set; } = "";
    [JsonPropertyName("drm_excluded_keywords")] public string DrmExcludedKeywords { get; set; } = "";
    [JsonPropertyName("hdr_tonemap")] public bool HdrTonemap { get; set; } = false;
    [JsonPropertyName("in_game_indicator")] public bool InGameIndicator { get; set; } = false;
}

public sealed class AppConfig
{
    [JsonPropertyName("watch_folders")] public List<string> WatchFolders { get; set; } = new();
    [JsonPropertyName("recordings_dir")] public string RecordingsDir { get; set; } = AppPaths.RecordingsDir;
    [JsonPropertyName("export_dir")] public string ExportDir { get; set; } = AppPaths.ExportsDir;
    [JsonPropertyName("default_target_mb")] public double DefaultTargetMb { get; set; } = 10.0;
    [JsonPropertyName("default_export_codec")] public string DefaultExportCodec { get; set; } = "h264";
    [JsonPropertyName("storage_quota_gb")] public int StorageQuotaGb { get; set; } = 0; // 0 = unlimited
    [JsonPropertyName("storage_quota_mode")] public string StorageQuotaMode { get; set; } = "ask"; // "ask" | "auto"
    [JsonPropertyName("grouped_audio_mixer")] public bool GroupedAudioMixer { get; set; } = true;
    [JsonPropertyName("prefer_nvenc")] public bool PreferNvenc { get; set; } = true;
    [JsonPropertyName("auto_copy_clipboard")] public bool AutoCopyClipboard { get; set; } = true;
    [JsonPropertyName("toast_notifications")] public bool ToastNotifications { get; set; } = true;
    [JsonPropertyName("clip_sound_enabled")] public bool ClipSoundEnabled { get; set; } = true;
    [JsonPropertyName("start_with_windows")] public bool StartWithWindows { get; set; } = false;
    [JsonPropertyName("start_minimized_replay")] public bool StartMinimizedReplay { get; set; } = true;
    [JsonPropertyName("theme_preset")] public string ThemePreset { get; set; } = "resolve";
    [JsonPropertyName("ui_density")] public string UiDensity { get; set; } = "standard"; // compact | standard | large
    [JsonPropertyName("ui_corners")] public string UiCorners { get; set; } = "sharp";    // sharp | standard | soft
    [JsonPropertyName("ui_surface")] public string UiSurface { get; set; } = "flat";     // flat | elevated | contrast
    [JsonPropertyName("ui_scale")] public int UiScale { get; set; } = 100;               // 90 | 100 | 110
    [JsonPropertyName("sidebar_compact")] public bool SidebarCompact { get; set; } = false;
    [JsonPropertyName("sync_windhawk_accent")] public bool SyncWindhawkAccent { get; set; } = false;
    [JsonPropertyName("accent_mode")] public string AccentMode { get; set; } = "theme";  // theme | custom
    [JsonPropertyName("accent_fallback")] public string AccentFallback { get; set; } = "#e4e4e7";
    [JsonPropertyName("discord_webhook_url")] public string DiscordWebhookUrl { get; set; } = "";
    [JsonPropertyName("catbox_userhash")] public string CatboxUserHash { get; set; } = "";
    [JsonPropertyName("game_profiles")] public List<GameProfile> GameProfiles { get; set; } = new();
    [JsonPropertyName("recorder")] public RecorderConfig Recorder { get; set; } = new();
}

public static class ConfigStore
{
    private static readonly object LockObj = new();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static List<string> DetectDefaultWatchFolders()
    {
        var result = new List<string> { Path.GetFullPath(AppPaths.RecordingsDir) };
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string ss = Path.Combine(videos, "SteelSeries Moments");
        if (Directory.Exists(ss)) result.Add(Path.GetFullPath(ss));
        else if (Directory.Exists(videos)) result.Add(Path.GetFullPath(videos));
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static AppConfig Load()
    {
        lock (LockObj)
        {
            AppConfig? cfg = null;
            if (File.Exists(AppPaths.ConfigFile))
            {
                try
                {
                    cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile), JsonOpts);
                }
                catch { }
            }
            cfg ??= new AppConfig();
            if (cfg.WatchFolders == null || cfg.WatchFolders.Count == 0)
                cfg.WatchFolders = DetectDefaultWatchFolders();

            string recFull = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.RecordingsDir) ? AppPaths.RecordingsDir : cfg.RecordingsDir);
            cfg.RecordingsDir = recFull;
            if (!cfg.WatchFolders.Any(f => string.Equals(Path.GetFullPath(f), recFull, StringComparison.OrdinalIgnoreCase)))
                cfg.WatchFolders.Insert(0, recFull);

            if (string.IsNullOrWhiteSpace(cfg.ExportDir)) cfg.ExportDir = AppPaths.ExportsDir;
            cfg.GameProfiles ??= new();
            cfg.Recorder ??= new RecorderConfig();
            return cfg;
        }
    }

    public static void Save(AppConfig cfg)
    {
        lock (LockObj)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(AppPaths.ConfigFile, JsonSerializer.Serialize(cfg, JsonOpts));
        }
    }
}
