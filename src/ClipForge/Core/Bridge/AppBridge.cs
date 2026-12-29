using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>
/// The program behind the window. The page asks for data through WebView2 directly and gets events back the same way,
/// so nothing listens on a network port and no other program or website can reach it.
/// </summary>
public sealed partial class AppBridge : IDisposable
{
    private static readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };

    public LibraryDb Db { get; }
    public GameCatalog Catalog { get; }
    public ClipScanner Scanner { get; }
    public ClipRecorder Recorder { get; }
    public VoiceTriggerService Voice { get; }
    public WindhawkThemeWatcher ThemeWatcher { get; }
    public JobQueue Jobs { get; }

    public Action<string, string, string?, string, string>? OnShowNativeToast { get; set; }
    public Action<RecorderConfig>? OnHotkeysChanged { get; set; }
    public Action<object>? OnRecorderStateChanged { get; set; }
    public Action<string>? OnLanguageChanged { get; set; }

    /// <summary>Set by the window: delivers one JSON message to the page.</summary>
    public Action<string>? PostToPage { get; set; }

    public AppBridge()
    {
        Db = new LibraryDb();
        Catalog = new GameCatalog();
        Scanner = new ClipScanner(Catalog, Db, onUpdated: NotifyLibrary, onNewClip: HandleNewClipDetected);
        Jobs = new JobQueue(
            onChanged: job =>
            {
                Broadcast(new { type = "jobs", jobs = Jobs!.Snapshot() });
                if (job.IsFinished) Broadcast(new { type = "job_done", job });
            },
            onProgress: job => Broadcast(new { type = "job_progress", job_id = job.id, job.clip_id, job.percent, job.stage }));
        Recorder = new ClipRecorder(Catalog, onClipSaved: HandleClipSaved, onStateChanged: HandleRecorderState);
        Voice = new VoiceTriggerService(
            onTriggered: HandleVoice,
            onStatusChanged: vst => Broadcast(new { type = "voice_state", state = vst }),
            onHeard: (text, isFinal) => Broadcast(new { type = "voice_heard", text, is_final = isFinal }));
        ThemeWatcher = new WindhawkThemeWatcher(color =>
        {
            if (ConfigStore.Load().SyncWindhawkAccent) Broadcast(new { type = "accent_updated", color });
        });
    }

    public void Start()
    {
        ThemeWatcher.Start();
        Recorder.StartBackgroundWork();

        RunInBackground("Nie udało się wczytać biblioteki", () =>
        {
            MediaEngine.PruneTempCache();
            Scanner.Scan();
            Scanner.StartWatching();
            NotifyLibrary();
            EncoderCatalog.ListHardware(); // checked once now, so Settings and the first export do not wait
        });
        RunInBackground("Nie udało się sprawdzić aktualizacji", () =>
        {
            Thread.Sleep(3000);
            var upd = UpdateService.CheckForUpdatesAsync().GetAwaiter().GetResult();
            if (upd.update_available) Broadcast(new { type = "update_available", update = upd });
        });
    }

    private static void RunInBackground(string failText, Action work) => Task.Run(() =>
    {
        try { work(); }
        catch (Exception ex) { Log.Error("start", failText, ex); }
    });

    /// <summary>Answers one request of the page.</summary>
    public async Task<BridgeResponse> HandleAsync(BridgeRequest req)
    {
        var res = new BridgeResponse();
        try
        {
            string path = req.Path, method = req.Method;
            if (method == "GET" && (path == "/" || path == "/index.html"))
            {
                await res.FileAsync(Path.Combine(AppPaths.WebDir, "index.html"), "text/html; charset=utf-8");
                res.Headers["Content-Security-Policy"] = PagePolicy;
                res.Headers["Cache-Control"] = "no-store";
                return res;
            }
            if (method == "GET" && path.StartsWith("/static/", StringComparison.Ordinal))
            {
                await ServeStatic(res, Uri.UnescapeDataString(path[8..]));
                return res;
            }
            bool handled = await SettingsRoutes(req, res, method, path)
                || await JobRoutes(req, res, method, path)
                || await GameRoutes(req, res, method, path)
                || await UpdateRoutes(req, res, method, path)
                || await LibraryRoutes(req, res, method, path)
                || await ExportRoutes(req, res, method, path)
                || await ClipsRoutes(req, res, method, path)
                || await VoiceRoutes(req, res, method, path)
                || await RecorderRoutes(req, res, method, path)
                || await StorageRoutes(req, res, method, path)
                || await ShareRoutes(req, res, method, path);
            if (!handled) res.Fail(404, "Nieznane polecenie");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException)
        {
            Log.Warn("okno", $"Błędne dane dla {req.Method} {req.Path}", ex);
            res.Fail(400, "Nieprawidłowe dane");
        }
        catch (Exception ex)
        {
            Log.Error("okno", $"{req.Method} {req.Path}", ex);
            res.Fail(500, ex.Message);
        }
        return res;
    }

    private const string PagePolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "media-src 'self' blob:; connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static async Task ServeStatic(BridgeResponse res, string name)
    {
        string? file = IsInside(Path.Combine(AppPaths.WebDir, name), AppPaths.WebDir) ? Path.GetFullPath(Path.Combine(AppPaths.WebDir, name)) : null;
        if (file == null || !File.Exists(file)) { res.NotFound(); return; }
        await res.FileAsync(file, Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            _ => "application/octet-stream"
        });
        res.Headers["Cache-Control"] = "no-store";
    }

    internal static bool IsInside(string path, string dir)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Only the user's clips and files made by this app may be copied, shown in Explorer or sent to the internet.
    /// Returns the full path, or null when the file is something else.
    /// </summary>
    internal string? AllowedFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        string full = Path.GetFullPath(path);
        if (!File.Exists(full)) return null;
        if (Scanner.ContainsPath(full) || Db.IsExportedFile(full)) return full;
        return MediaExtensions.Contains(Path.GetExtension(full)) && IsInside(full, ConfigStore.Load().ExportDir) ? full : null;
    }

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".gif", ".mp3", ".ogg", ".wav", ".m4a", ".opus"
    };

    private void NotifyLibrary() => Broadcast(new { type = "library_updated" });

    private void HandleClipSaved(string savedPath, List<double> markers)
    {
        try
        {
            if (markers.Count > 0) Db.UpdateClipMeta(MediaEngine.ClipIdForPath(savedPath), markers: markers);
            var cfg = ConfigStore.Load();
            if (cfg.StorageQuotaGb > 0)
            {
                if (string.Equals(cfg.StorageQuotaMode, "auto", StringComparison.OrdinalIgnoreCase))
                    Scanner.EnforceStorageQuota(cfg.StorageQuotaGb, cfg.RecordingsDir);
                else
                    Broadcast(new { type = "storage_quota_status", status = Scanner.GetStorageQuotaStatus(cfg.StorageQuotaGb, cfg.RecordingsDir) });
            }
        }
        catch (Exception ex) { Log.Error("biblioteka", "Nie udało się dokończyć zapisu klipu w bibliotece", ex); }
        Scanner.ScheduleRescan();
    }

    private void HandleRecorderState(object st)
    {
        Broadcast(new { type = "recorder_state", state = st });
        Voice.SyncState(ConfigStore.Load().Recorder, Recorder.IsReplayActive);
        OnRecorderStateChanged?.Invoke(st);
    }

    private void HandleVoice(string phrase, string heard, bool isTest)
    {
        if (isTest)
        {
            Win32Helpers.PlayClipSavedChime();
            Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = true, saved = false });
            return;
        }
        if (!Recorder.IsReplayActive)
        {
            Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = false, saved = false });
            return;
        }
        // Not on the listening thread: saving takes a moment and would leave a gap in what is heard
        Task.Run(() =>
        {
            string? error = SaveReplay(null, out string path, out string filename);
            Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = false, saved = error == null, filename, path, error });
        });
    }

    /// <summary>Saves the buffer for a hotkey, voice or the tray menu. A failure is always heard and shown. Returns the error text or null.</summary>
    public string? SaveReplay(int? seconds, out string path, out string filename)
    {
        path = filename = "";
        try
        {
            (path, filename) = Recorder.SaveReplayClip(seconds);
            return null;
        }
        catch (Exception ex)
        {
            Win32Helpers.PlayErrorAlertSound();
            Broadcast(new { type = "save_failed", error = ex.Message });
            return ex.Message;
        }
    }

    private void HandleNewClipDetected(ClipInfo clip)
    {
        Broadcast(new { type = "new_clip", clip_id = clip.id, title = clip.title, game_name = clip.game_name });
        var cfg = ConfigStore.Load();
        if (cfg.ClipSoundEnabled)
            Win32Helpers.PlayClipSavedChime();
        if (!cfg.ToastNotifications) return;

        string? thumb = MediaEngine.EnsureThumbnail(clip.path, clip.id, clip.duration);
        string accent = GetActiveAccent(cfg);
        OnShowNativeToast?.Invoke(clip.id, clip.game_name, thumb, clip.title, accent);
    }

    public string GetActiveAccent(AppConfig cfg)
    {
        string? wh = WindhawkThemeWatcher.ReadLiveArtColor();
        if (cfg.SyncWindhawkAccent && !string.IsNullOrEmpty(wh)) return wh;
        if (cfg.AccentMode == "custom" && !string.IsNullOrWhiteSpace(cfg.AccentFallback))
            return cfg.AccentFallback;
        return cfg.ThemePreset switch
        {
            "resolve" => "#e4e4e7",
            "linear" => "#a1a1aa",
            "oled" => "#f4f4f5",
            "ableton" => "#f59e0b",
            "nord" => "#88c0d0",
            "catppuccin" => "#b4befe",
            "crimson" => "#e11d48",
            "light" => "#2563eb",
            _ => "#e4e4e7"
        };
    }

    public void Broadcast(object payload) => PostToPage?.Invoke(JsonSerializer.Serialize(payload));

    private static void ApplyRecorderPatch(RecorderConfig rec, JsonElement el)
    {
        if (el.TryGetProperty("capture_mode", out var p1) && p1.GetString() is string cm) rec.CaptureMode = cm;
        if (el.TryGetProperty("monitor_index", out var p2)) rec.MonitorIndex = p2.GetInt32();
        if (el.TryGetProperty("window_title", out var p3) && p3.GetString() is string wt) rec.WindowTitle = wt;
        if (el.TryGetProperty("window_hwnd", out var p4) && p4.ValueKind == JsonValueKind.Number) rec.WindowHwnd = p4.GetInt64();
        if (el.TryGetProperty("resolution", out var p5) && p5.GetString() is string rv) rec.Resolution = rv;
        if (el.TryGetProperty("fps", out var p6)) rec.Fps = p6.GetInt32();
        if (el.TryGetProperty("quality", out var p7) && p7.GetString() is string qv) rec.Quality = qv;
        if (el.TryGetProperty("video_codec", out var pVc) && pVc.GetString() is string vc) rec.VideoCodec = vc;
        if (el.TryGetProperty("audio_codec", out var pAc) && pAc.GetString() is string ac) rec.AudioCodec = ac;
        if (el.TryGetProperty("strip_silent_tracks", out var pSst)) rec.StripSilentTracks = pSst.GetBoolean();
        if (el.TryGetProperty("mic_live_denoise", out var pMld)) rec.MicLiveDenoise = pMld.GetBoolean();
        if (el.TryGetProperty("buffer_seconds", out var p8)) rec.BufferSeconds = Math.Clamp(p8.GetInt32(), 30, 7200);
        if (el.TryGetProperty("ram_buffer", out var pRb)) rec.RamBuffer = pRb.GetBoolean();
        if (el.TryGetProperty("buffer_storage_mode", out var pBsm) && pBsm.GetString() is string bsm)
            rec.BufferStorageMode = bsm is "auto" or "ram" or "disk" ? bsm : "auto";
        if (el.TryGetProperty("ram_buffer_limit_mb", out var pRbl) && pRbl.ValueKind == JsonValueKind.Number)
            rec.RamBufferLimitMb = Math.Clamp(pRbl.GetInt32(), 128, 2048);
        if (el.TryGetProperty("disk_buffer_dir", out var pDbd) && pDbd.GetString() is string dbd)
            rec.DiskBufferDir = dbd;
        if (el.TryGetProperty("hotkey", out var p9) && p9.GetString() is string hk) rec.Hotkey = hk;
        if (el.TryGetProperty("secondary_hotkey", out var pHk2) && pHk2.GetString() is string hk2) rec.SecondaryHotkey = hk2;
        if (el.TryGetProperty("secondary_buffer_seconds", out var pSb2)) rec.SecondaryBufferSeconds = Math.Clamp(pSb2.GetInt32(), 10, 7200);
        if (el.TryGetProperty("marker_hotkey", out var pMk) && pMk.GetString() is string mk) rec.MarkerHotkey = mk;
        if (el.TryGetProperty("auto_capture_all_apps", out var p10)) rec.AutoCaptureAllApps = p10.GetBoolean();
        if (el.TryGetProperty("dynamic_audio_refresh", out var pDar)) rec.DynamicAudioRefresh = pDar.GetBoolean();
        if (el.TryGetProperty("capture_system_audio", out var p11)) rec.CaptureSystemAudio = p11.GetBoolean();
        if (el.TryGetProperty("capture_mic", out var p12)) rec.CaptureMic = p12.GetBoolean();
        if (el.TryGetProperty("mic_device_id", out var p13) && p13.GetString() is string md) rec.MicDeviceId = md;
        if (el.TryGetProperty("audio_apps", out var p14) && p14.ValueKind == JsonValueKind.Array)
            rec.AudioApps = p14.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList();
        if (el.TryGetProperty("auto_detect_game_name", out var pAdg)) rec.AutoDetectGameName = pAdg.GetBoolean();
        if (el.TryGetProperty("auto_record_games_only", out var pArg)) rec.AutoRecordGamesOnly = pArg.GetBoolean();
        if (el.TryGetProperty("pause_on_drm_privacy", out var pDrm)) rec.PauseOnDrmPrivacy = pDrm.GetBoolean();
        if (el.TryGetProperty("drm_custom_keywords", out var pDck) && pDck.GetString() is string dck) rec.DrmCustomKeywords = dck;
        if (el.TryGetProperty("drm_excluded_keywords", out var pDek) && pDek.GetString() is string dek) rec.DrmExcludedKeywords = dek;
        if (el.TryGetProperty("hdr_tonemap", out var pHdr)) rec.HdrTonemap = pHdr.GetBoolean();
        if (el.TryGetProperty("in_game_indicator", out var pInd)) rec.InGameIndicator = pInd.GetBoolean();
        if (el.TryGetProperty("voice_clip_enabled", out var pVe)) rec.VoiceClipEnabled = pVe.GetBoolean();
        if (el.TryGetProperty("voice_language", out var pVl) && pVl.GetString() is string vl)
            rec.VoiceLanguage = vl.Equals("en", StringComparison.OrdinalIgnoreCase) ? "en" : "pl";
        if (el.TryGetProperty("voice_phrases", out var pVp) && pVp.ValueKind == JsonValueKind.String)
            rec.VoicePhrases = (pVp.GetString() ?? "").Trim();
        if (el.TryGetProperty("voice_cooldown_seconds", out var pVc2) && pVc2.ValueKind == JsonValueKind.Number)
            rec.VoiceCooldownSeconds = Math.Clamp(pVc2.GetInt32(), 2, 60);
        if (el.TryGetProperty("voice_sensitivity", out var pVs) && pVs.GetString() is string vs)
            rec.VoiceSensitivity = vs is "strict" or "normal" or "relaxed" ? vs : "normal";
    }

    private static List<string> ReadIds(JsonElement r)
    {
        var ids = r.TryGetProperty("clip_ids", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Distinct().ToList()
            : new List<string>();
        if (ids.Count == 0 && r.TryGetProperty("clip_id", out var one) && one.GetString() is { Length: > 0 } id) ids.Add(id);
        return ids;
    }

    private static List<T>? ReadList<T>(JsonElement r, string name) =>
        r.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array ? JsonSerializer.Deserialize<List<T>>(el.GetRawText(), _json) : null;

    private static string Text(JsonElement r, string name, string fallback) =>
        r.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? fallback : fallback;

    private static double Number(JsonElement r, string name, double fallback) =>
        r.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : fallback;

    private static int? OptionalInt(JsonElement r, string name) =>
        r.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number ? (int)el.GetDouble() : null;

    private static bool Flag(JsonElement r, string name, bool fallback) =>
        r.TryGetProperty(name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : fallback;

    private static double Mb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 2);

    public void Dispose()
    {
        PostToPage = null;
        ThemeWatcher.Dispose();
        Jobs.Dispose();
        Voice.Dispose();
        Recorder.Dispose();
        Scanner.Dispose();
    }
}
