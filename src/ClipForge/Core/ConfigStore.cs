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

/// <summary>A program seen or added as a game. Ignored entries are the ones marked "to nie jest gra".</summary>
public sealed class KnownGame
{
    [JsonPropertyName("process")] public string Process { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = ""; // steam | epic | riot | windows | engine | fullscreen | manual
    [JsonPropertyName("ignored")] public bool Ignored { get; set; }
    [JsonPropertyName("last_seen")] public double LastSeen { get; set; }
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
    [JsonPropertyName("voice_clip_enabled")] public bool VoiceClipEnabled { get; set; } = false;
    [JsonPropertyName("voice_language")] public string VoiceLanguage { get; set; } = "pl"; // "pl" | "en"
    [JsonPropertyName("voice_phrases")] public string VoicePhrases { get; set; } = "klipuj, zapisz klip, zapisz to, nagraj to, clip that";
    [JsonPropertyName("voice_cooldown_seconds")] public int VoiceCooldownSeconds { get; set; } = 8;
    [JsonPropertyName("voice_sensitivity")] public string VoiceSensitivity { get; set; } = "normal"; // "strict" | "normal" | "relaxed"
}

public sealed class AppConfig
{
    [JsonPropertyName("watch_folders")] public List<string> WatchFolders { get; set; } = new();
    [JsonPropertyName("dismissed_watch_folders")] public List<string> DismissedWatchFolders { get; set; } = new();
    [JsonPropertyName("recordings_dir")] public string RecordingsDir { get; set; } = AppPaths.RecordingsDir;
    [JsonPropertyName("export_dir")] public string ExportDir { get; set; } = AppPaths.ExportsDir;
    [JsonPropertyName("default_target_mb")] public double DefaultTargetMb { get; set; } = 10.0;
    [JsonPropertyName("default_export_codec")] public string DefaultExportCodec { get; set; } = "h264";
    [JsonPropertyName("storage_quota_gb")] public int StorageQuotaGb { get; set; } = 0; // 0 = unlimited
    [JsonPropertyName("storage_quota_mode")] public string StorageQuotaMode { get; set; } = "ask"; // "ask" | "auto"
    [JsonPropertyName("grouped_audio_mixer")] public bool GroupedAudioMixer { get; set; } = true;
    [JsonPropertyName("encoder_preference")] public string EncoderPreference { get; set; } = ""; // auto | nvenc | amf | qsv | cpu
    [JsonPropertyName("ui_language")] public string UiLanguage { get; set; } = "pl"; // pl | en
    [JsonPropertyName("close_to_tray")] public bool CloseToTray { get; set; } = true;
    [JsonPropertyName("tray_hint_shown")] public bool TrayHintShown { get; set; } = false;
    [JsonPropertyName("online_game_lookup")] public bool OnlineGameLookup { get; set; } = true;
    [JsonPropertyName("known_games")] public List<KnownGame> KnownGames { get; set; } = new();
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

    public static List<string> DetectMedalFolders()
    {
        var found = new List<string>();
        void TryAdd(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                string full = Path.GetFullPath(p.Trim());
                if (Directory.Exists(full) && !found.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase)))
                    found.Add(full);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        // 1. Read Medal.tv's own settings.json (finds custom clip locations on any drive!)
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var cfgFile in new[]
        {
            Path.Combine(appData, "Medal", "store", "settings.json"),
            Path.Combine(appData, "Medal", "settings.json"),
            Path.Combine(localAppData, "Medal", "store", "settings.json"),
            Path.Combine(localAppData, "Medal", "settings.json")
        })
        {
            if (!File.Exists(cfgFile)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfgFile));
                ExtractMedalClipPaths(doc.RootElement, TryAdd);
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }

        // 2. Standard Videos\Medal paths
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string vMedalClips = Path.Combine(videos, "Medal", "Clips");
        string vMedal = Path.Combine(videos, "Medal");
        if (Directory.Exists(vMedalClips)) TryAdd(vMedalClips);
        else if (Directory.Exists(vMedal)) TryAdd(vMedal);

        // 3. Standard root drive Medal\Clips paths (C:\Medal\Clips, D:\Medal\Clips, ...)
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                string root = drv.RootDirectory.FullName;
                string dClips = Path.Combine(root, "Medal", "Clips");
                string dMedal = Path.Combine(root, "Medal");
                string dMedalClips = Path.Combine(root, "MedalClips");
                if (Directory.Exists(dClips)) TryAdd(dClips);
                else if (Directory.Exists(dMedalClips)) TryAdd(dMedalClips);
                else if (Directory.Exists(dMedal)) TryAdd(dMedal);
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }

        return found;
    }

    private static void ExtractMedalClipPaths(JsonElement el, Action<string?> onPath)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                string k = prop.Name.ToLowerInvariant();
                if (prop.Value.ValueKind == JsonValueKind.String &&
                    (k.Contains("clip") || k.Contains("rec")) &&
                    (k.Contains("folder") || k.Contains("dir") || k.Contains("path") || k.Contains("location")))
                {
                    string? val = prop.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(val) && Path.IsPathRooted(val))
                        onPath(val);
                }
                else if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    ExtractMedalClipPaths(prop.Value, onPath);
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                ExtractMedalClipPaths(item, onPath);
        }
    }

    public static List<string> DetectExternalClipFolders()
    {
        var result = new List<string>();
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string ss = Path.Combine(videos, "SteelSeries Moments");
        if (Directory.Exists(ss)) result.Add(Path.GetFullPath(ss));

        foreach (var mf in DetectMedalFolders())
        {
            if (!result.Any(x => string.Equals(x, mf, StringComparison.OrdinalIgnoreCase)))
                result.Add(mf);
        }
        return result;
    }

    private static bool IsCoveredByExistingFolder(string candidate, List<string> existing)
    {
        string cand = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var ex in existing)
        {
            string exFull = Path.GetFullPath(ex).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(cand, exFull, StringComparison.OrdinalIgnoreCase)) return true;
            if (cand.StartsWith(exFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static List<string> DetectDefaultWatchFolders()
    {
        var result = new List<string> { Path.GetFullPath(AppPaths.RecordingsDir) };
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string ss = Path.Combine(videos, "SteelSeries Moments");
        if (Directory.Exists(ss)) result.Add(Path.GetFullPath(ss));
        foreach (var mf in DetectMedalFolders())
        {
            if (!IsCoveredByExistingFolder(mf, result)) result.Add(mf);
        }
        if (result.Count == 1 && Directory.Exists(videos)) result.Add(Path.GetFullPath(videos));
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Auto-discovers newly present Medal / SteelSeries folders and merges them unless previously dismissed by user.</summary>
    public static List<string> MergeExternalFolders(AppConfig cfg, bool ignoreDismissed = false)
    {
        cfg.WatchFolders ??= new();
        cfg.DismissedWatchFolders ??= new();
        var added = new List<string>();
        foreach (var ext in DetectExternalClipFolders())
        {
            if (!ignoreDismissed && cfg.DismissedWatchFolders.Any(d => string.Equals(Path.GetFullPath(d), ext, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (IsCoveredByExistingFolder(ext, cfg.WatchFolders))
                continue;
            cfg.WatchFolders.Add(ext);
            added.Add(ext);
        }
        return added;
    }

    private static string? _cachedJson;
    private static DateTime _cachedStampUtc;
    private static bool _externalFoldersChecked;

    /// <summary>Returns a private copy: change it freely, then call Save, or better use Update.</summary>
    public static AppConfig Load()
    {
        lock (LockObj)
        {
            AppConfig cfg = ReadFromDisk();
            bool dirty = Normalize(cfg);
            if (!_externalFoldersChecked)
            {
                _externalFoldersChecked = true;
                dirty |= MergeExternalFolders(cfg).Count > 0;
            }
            if (dirty)
            {
                try { Save(cfg); }
                catch (Exception ex) { Log.Warn("ustawienia", "Nie udało się zapisać uzupełnionych ustawień", ex); }
            }
            return cfg;
        }
    }

    /// <summary>Reads, changes and writes the settings as one step, so parallel changes do not overwrite each other.</summary>
    public static AppConfig Update(Action<AppConfig> change)
    {
        lock (LockObj)
        {
            var cfg = Load();
            change(cfg);
            Save(cfg);
            return cfg;
        }
    }

    public static void Save(AppConfig cfg)
    {
        lock (LockObj)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            string json = JsonSerializer.Serialize(cfg, JsonOpts);
            AtomicFile.WriteAllText(AppPaths.ConfigFile, json, keepBackup: true);
            _cachedJson = json;
            _cachedStampUtc = File.GetLastWriteTimeUtc(AppPaths.ConfigFile);
        }
    }

    private static AppConfig ReadFromDisk()
    {
        string file = AppPaths.ConfigFile;
        string backup = file + ".bak";
        if (!File.Exists(file) && !File.Exists(backup)) return new AppConfig();

        if (_cachedJson != null && File.Exists(file) && File.GetLastWriteTimeUtc(file) == _cachedStampUtc)
            return JsonSerializer.Deserialize<AppConfig>(_cachedJson, JsonOpts) ?? new AppConfig();

        if (File.Exists(file))
        {
            try
            {
                string json = File.ReadAllText(file);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? throw new JsonException("pusty plik ustawień");
                _cachedJson = json;
                _cachedStampUtc = File.GetLastWriteTimeUtc(file);
                return cfg;
            }
            catch (JsonException ex)
            {
                Log.Error("ustawienia", "Plik ustawień jest uszkodzony, wczytuję kopię zapasową", ex);
                try { File.Copy(file, $"{file}.uszkodzony-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
                catch (Exception copyEx) { Log.Warn("ustawienia", "Nie udało się odłożyć uszkodzonego pliku", copyEx); }
            }
        }

        if (File.Exists(backup))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(backup), JsonOpts);
                if (cfg != null) { Save(cfg); return cfg; }
            }
            catch (Exception ex) { Log.Error("ustawienia", "Kopia zapasowa ustawień też jest nieczytelna", ex); }
        }
        return new AppConfig();
    }

    /// <summary>Fills in missing values. Returns true when something had to be added.</summary>
    private static bool Normalize(AppConfig cfg)
    {
        bool changed = false;
        cfg.DismissedWatchFolders ??= new();
        cfg.GameProfiles ??= new();
        cfg.KnownGames ??= new();
        cfg.Recorder ??= new RecorderConfig();
        cfg.Recorder.AudioApps ??= new();
        if (string.IsNullOrWhiteSpace(cfg.ExportDir)) cfg.ExportDir = AppPaths.ExportsDir;
        if (cfg.WatchFolders == null || cfg.WatchFolders.Count == 0)
        {
            cfg.WatchFolders = DetectDefaultWatchFolders();
            changed = true;
        }

        string recFull = Path.GetFullPath(string.IsNullOrWhiteSpace(cfg.RecordingsDir) ? AppPaths.RecordingsDir : cfg.RecordingsDir);
        cfg.RecordingsDir = recFull;
        if (!cfg.WatchFolders.Any(f => string.Equals(Path.GetFullPath(f), recFull, StringComparison.OrdinalIgnoreCase)))
        {
            cfg.WatchFolders.Insert(0, recFull);
            changed = true;
        }

        // Older versions only had an on/off switch for NVENC
        if (cfg.EncoderPreference is not ("auto" or "nvenc" or "amf" or "qsv" or "cpu"))
        {
            cfg.EncoderPreference = cfg.PreferNvenc ? "auto" : "cpu";
            changed = true;
        }
        cfg.PreferNvenc = cfg.EncoderPreference != "cpu";
        if (cfg.UiLanguage is not ("pl" or "en")) cfg.UiLanguage = "pl";
        return changed;
    }
}
