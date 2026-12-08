using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ClipForge.Core;

public sealed class LocalServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<Guid, WebSocket> _wsClients = new();
    private readonly JsonSerializerOptions _json = new() { PropertyNameCaseInsensitive = true };

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LibraryDb Db { get; }
    public GameCatalog Catalog { get; }
    public ClipScanner Scanner { get; }
    public ClipRecorder Recorder { get; }
    public VoiceTriggerService Voice { get; }
    public WindhawkThemeWatcher ThemeWatcher { get; }

    public Action<string, string, string?, string, string>? OnShowNativeToast { get; set; }
    public Action<RecorderConfig>? OnHotkeysChanged { get; set; }
    public Action<object>? OnRecorderStateChanged { get; set; }

    public LocalServer()
    {
        Port = FindFreePort(8765);
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");

        Db = new LibraryDb();
        Catalog = new GameCatalog();
        Scanner = new ClipScanner(
            Catalog,
            Db,
            onUpdated: () => Broadcast(new { type = "library_updated" }),
            onNewClip: HandleNewClipDetected
        );
        Recorder = new ClipRecorder(
            Catalog,
            onClipSaved: (savedPath, relMarkers) =>
            {
                try
                {
                    if (relMarkers != null && relMarkers.Count > 0)
                    {
                        string cid = MediaEngine.ClipIdForPath(savedPath);
                        Db.UpdateClipMeta(cid, markers: relMarkers);
                    }
                    var cfg = ConfigStore.Load();
                    if (cfg.StorageQuotaGb > 0)
                    {
                        if (string.Equals(cfg.StorageQuotaMode, "auto", StringComparison.OrdinalIgnoreCase))
                            Scanner.EnforceStorageQuota(cfg.StorageQuotaGb, cfg.RecordingsDir);
                        else
                        {
                            var qSt = Scanner.GetStorageQuotaStatus(cfg.StorageQuotaGb, cfg.RecordingsDir);
                            Broadcast(new { type = "storage_quota_status", status = qSt });
                        }
                    }
                }
                catch { }
                Scanner.ScheduleRescan();
            },
            onStateChanged: st =>
            {
                Broadcast(new { type = "recorder_state", state = st });
                try { Voice?.SyncState(ConfigStore.Load().Recorder, Recorder.IsReplayActive); } catch { }
                try { OnRecorderStateChanged?.Invoke(st); } catch { }
            }
        );
        Voice = new VoiceTriggerService(
            onTriggered: (phrase, heard, isTest) =>
            {
                if (isTest)
                {
                    try { Win32Helpers.PlayClipSavedChime(); } catch { }
                    Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = true, saved = false });
                    return;
                }
                if (Recorder.IsReplayActive)
                {
                    try
                    {
                        var (outPath, fileName) = Recorder.SaveReplayClip();
                        Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = false, saved = true, filename = fileName, path = outPath });
                    }
                    catch (Exception ex)
                    {
                        Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = false, saved = false, error = ex.Message });
                    }
                }
                else
                {
                    Broadcast(new { type = "voice_triggered", phrase, heard, test_mode = false, saved = false });
                }
            },
            onStatusChanged: vst => Broadcast(new { type = "voice_state", state = vst }),
            onHeard: (text, isFinal) => Broadcast(new { type = "voice_heard", text, is_final = isFinal })
        );
        ThemeWatcher = new WindhawkThemeWatcher(color =>
        {
            var cfg = ConfigStore.Load();
            if (cfg.SyncWindhawkAccent) Broadcast(new { type = "accent_updated", color });
        });
    }

    public void Start()
    {
        _listener.Start();
        ThemeWatcher.Start();

        Task.Run(() =>
        {
            MediaEngine.PruneTempCache();
            MediaEngine.IsNvencAvailable();
            Scanner.Scan();
            Scanner.StartWatching();
            Broadcast(new { type = "library_updated" });
        });

        // Silently check GitHub Releases for a newer version 3s after boot
        Task.Run(async () =>
        {
            await Task.Delay(3000);
            var upd = await UpdateService.CheckForUpdatesAsync();
            if (upd.update_available)
                Broadcast(new { type = "update_available", update = upd });
        });

        Task.Run(AcceptLoop);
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

    public void Broadcast(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        var seg = new ArraySegment<byte>(bytes);

        foreach (var kv in _wsClients.ToArray())
        {
            if (kv.Value.State != WebSocketState.Open)
            {
                _wsClients.TryRemove(kv.Key, out _);
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await kv.Value.SendAsync(seg, WebSocketMessageType.Text, true, CancellationToken.None); }
                catch { _wsClients.TryRemove(kv.Key, out _); }
            });
        }
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleRequest(ctx));
        }
    }

    private async Task HandleRequest(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string path = req.Url?.AbsolutePath ?? "/";
        string method = req.HttpMethod.ToUpperInvariant();

        try
        {
            if (path == "/ws" && req.IsWebSocketRequest)
            {
                await HandleWebSocket(ctx);
                return;
            }

            if (method == "GET" && path == "/")
            {
                await SendFile(res, Path.Combine(AppPaths.WebDir, "index.html"), "text/html; charset=utf-8");
                return;
            }
            if (method == "GET" && path.StartsWith("/static/"))
            {
                string rel = path[8..].Replace('/', Path.DirectorySeparatorChar);
                string fp = Path.GetFullPath(Path.Combine(AppPaths.WebDir, rel));
                if (!fp.StartsWith(Path.GetFullPath(AppPaths.WebDir), StringComparison.OrdinalIgnoreCase) || !File.Exists(fp))
                {
                    res.StatusCode = 404; res.Close(); return;
                }
                string ct = Path.GetExtension(fp).ToLowerInvariant() switch
                {
                    ".css" => "text/css; charset=utf-8",
                    ".js" => "application/javascript; charset=utf-8",
                    ".svg" => "image/svg+xml",
                    ".png" => "image/png",
                    _ => "application/octet-stream"
                };
                await SendFile(res, fp, ct);
                return;
            }

            // ---------- API Routes ----------
            if (method == "GET" && path == "/api/status")
            {
                var cfg = ConfigStore.Load();
                string? wh = WindhawkThemeWatcher.ReadLiveArtColor();
                await SendJson(res, new
                {
                    nvenc_available = MediaEngine.IsNvencAvailable(),
                    hevc_nvenc_available = MediaEngine.IsEncoderAvailable("hevc_nvenc"),
                    av1_nvenc_available = MediaEngine.IsEncoderAvailable("av1_nvenc"),
                    ffmpeg_path = AppPaths.FfmpegExe,
                    steam_detected = Catalog.SteamRoot != null,
                    steam_games_indexed = Catalog.Count,
                    watch_folders = cfg.WatchFolders,
                    export_dir = cfg.ExportDir,
                    recordings_dir = cfg.RecordingsDir,
                    storage_quota_gb = cfg.StorageQuotaGb,
                    storage_quota_mode = cfg.StorageQuotaMode,
                    grouped_audio_mixer = cfg.GroupedAudioMixer,
                    default_export_codec = cfg.DefaultExportCodec,
                    prefer_nvenc = cfg.PreferNvenc,
                    auto_copy_clipboard = cfg.AutoCopyClipboard,
                    toast_notifications = cfg.ToastNotifications,
                    clip_sound_enabled = cfg.ClipSoundEnabled,
                    start_with_windows = Win32Helpers.IsAutostartEnabled() || cfg.StartWithWindows,
                    start_minimized_replay = cfg.StartMinimizedReplay,
                    theme_preset = cfg.ThemePreset,
                    ui_density = cfg.UiDensity,
                    ui_corners = cfg.UiCorners,
                    ui_surface = cfg.UiSurface,
                    ui_scale = cfg.UiScale,
                    sidebar_compact = cfg.SidebarCompact,
                    accent_mode = cfg.AccentMode,
                    accent_fallback = cfg.AccentFallback,
                    app_version = UpdateService.CurrentVersion,
                    github_repo = UpdateService.GitHubRepo,
                    update_info = UpdateService.LastResult,
                    sync_windhawk_accent = cfg.SyncWindhawkAccent,
                    windhawk_color = wh,
                    accent_color = GetActiveAccent(cfg),
                    default_target_mb = cfg.DefaultTargetMb,
                    discord_webhook_url = cfg.DiscordWebhookUrl,
                    catbox_userhash = cfg.CatboxUserHash,
                    game_profiles = cfg.GameProfiles,
                    recorder_config = cfg.Recorder,
                    recorder_state = Recorder.Status(),
                    voice_state = Voice.Status(cfg.Recorder)
                });
                return;
            }

            if (method == "POST" && path == "/api/config")
            {
                using var doc = await ReadJson(req);
                var root = doc.RootElement;
                var cfg = ConfigStore.Load();
                if (root.TryGetProperty("prefer_nvenc", out var v1)) cfg.PreferNvenc = v1.GetBoolean();
                if (root.TryGetProperty("auto_copy_clipboard", out var v2)) cfg.AutoCopyClipboard = v2.GetBoolean();
                if (root.TryGetProperty("toast_notifications", out var v3)) cfg.ToastNotifications = v3.GetBoolean();
                if (root.TryGetProperty("clip_sound_enabled", out var v3b)) cfg.ClipSoundEnabled = v3b.GetBoolean();
                if (root.TryGetProperty("start_with_windows", out var v3c)) cfg.StartWithWindows = v3c.GetBoolean();
                if (root.TryGetProperty("start_minimized_replay", out var v3d)) cfg.StartMinimizedReplay = v3d.GetBoolean();
                if (root.TryGetProperty("start_with_windows", out _) || root.TryGetProperty("start_minimized_replay", out _))
                    Win32Helpers.SetAutostart(cfg.StartWithWindows, cfg.StartMinimizedReplay);
                if (root.TryGetProperty("theme_preset", out var v4) && v4.GetString() is string tp) cfg.ThemePreset = tp;
                if (root.TryGetProperty("ui_density", out var v4b) && v4b.GetString() is string ud) cfg.UiDensity = ud;
                if (root.TryGetProperty("ui_corners", out var v4c) && v4c.GetString() is string uc) cfg.UiCorners = uc;
                if (root.TryGetProperty("ui_surface", out var v4s) && v4s.GetString() is string us) cfg.UiSurface = us;
                if (root.TryGetProperty("ui_scale", out var v4d) && v4d.ValueKind == JsonValueKind.Number) cfg.UiScale = Math.Clamp(v4d.GetInt32(), 85, 115);
                if (root.TryGetProperty("sidebar_compact", out var v4sc)) cfg.SidebarCompact = v4sc.GetBoolean();
                if (root.TryGetProperty("accent_mode", out var v4am) && v4am.GetString() is string am) cfg.AccentMode = am;
                if (root.TryGetProperty("accent_fallback", out var v4af) && v4af.GetString() is string af) cfg.AccentFallback = af;
                if (root.TryGetProperty("sync_windhawk_accent", out var v5)) cfg.SyncWindhawkAccent = v5.GetBoolean();
                if (root.TryGetProperty("storage_quota_gb", out var vSq) && vSq.ValueKind == JsonValueKind.Number)
                    cfg.StorageQuotaGb = Math.Clamp(vSq.GetInt32(), 0, 2000);
                if (root.TryGetProperty("storage_quota_mode", out var vSqm) && vSqm.GetString() is string sqm)
                    cfg.StorageQuotaMode = sqm is "auto" or "ask" ? sqm : "ask";
                if (root.TryGetProperty("grouped_audio_mixer", out var vGam))
                    cfg.GroupedAudioMixer = vGam.GetBoolean();
                if (root.TryGetProperty("default_export_codec", out var vEc) && vEc.GetString() is string ec)
                    cfg.DefaultExportCodec = ec;
                if (root.TryGetProperty("discord_webhook_url", out var vWh) && vWh.ValueKind == JsonValueKind.String)
                    cfg.DiscordWebhookUrl = (vWh.GetString() ?? "").Trim();
                if (root.TryGetProperty("catbox_userhash", out var vCh) && vCh.ValueKind == JsonValueKind.String)
                    cfg.CatboxUserHash = (vCh.GetString() ?? "").Trim();
                if (root.TryGetProperty("game_profiles", out var vGp) && vGp.ValueKind == JsonValueKind.Array)
                {
                    var parsed = JsonSerializer.Deserialize<List<GameProfile>>(vGp.GetRawText(), _json) ?? new();
                    cfg.GameProfiles = parsed
                        .Where(p => !string.IsNullOrWhiteSpace(p.GameName))
                        .Select(p => new GameProfile
                        {
                            GameName = p.GameName.Trim(),
                            Resolution = string.IsNullOrWhiteSpace(p.Resolution) ? "1080p" : p.Resolution,
                            Fps = Math.Clamp(p.Fps <= 0 ? 60 : p.Fps, 15, 120),
                            Quality = string.IsNullOrWhiteSpace(p.Quality) ? "high" : p.Quality,
                            BufferSeconds = Math.Clamp(p.BufferSeconds <= 0 ? 60 : p.BufferSeconds, 30, 7200),
                            MuteMedia = p.MuteMedia
                        })
                        .ToList();
                }
                if (root.TryGetProperty("recorder", out var vRec) && vRec.ValueKind == JsonValueKind.Object)
                {
                    string oldHk = $"{cfg.Recorder.Hotkey}|{cfg.Recorder.SecondaryHotkey}|{cfg.Recorder.MarkerHotkey}";
                    bool oldInd = cfg.Recorder.InGameIndicator;
                    ApplyRecorderPatch(cfg.Recorder, vRec);
                    string newHk = $"{cfg.Recorder.Hotkey}|{cfg.Recorder.SecondaryHotkey}|{cfg.Recorder.MarkerHotkey}";
                    if (newHk != oldHk) OnHotkeysChanged?.Invoke(cfg.Recorder);
                    if (cfg.Recorder.InGameIndicator != oldInd) OnRecorderStateChanged?.Invoke(Recorder.Status());
                }
                ConfigStore.Save(cfg);
                Voice.SyncState(cfg.Recorder, Recorder.IsReplayActive);
                if (cfg.StorageQuotaGb > 0 && string.Equals(cfg.StorageQuotaMode, "auto", StringComparison.OrdinalIgnoreCase))
                    _ = Task.Run(() => { if (Scanner.EnforceStorageQuota(cfg.StorageQuotaGb, cfg.RecordingsDir) > 0) Scanner.ScheduleRescan(); });
                string acc = GetActiveAccent(cfg);
                Broadcast(new { type = "accent_updated", color = acc, theme = cfg.ThemePreset });
                await SendJson(res, new { ok = true, config = cfg, accent_color = acc });
                return;
            }

            if (method == "GET" && path == "/api/update/check")
            {
                var upd = await UpdateService.CheckForUpdatesAsync();
                if (upd.update_available) Broadcast(new { type = "update_available", update = upd });
                await SendJson(res, upd);
                return;
            }

            if (method == "POST" && path == "/api/update/install")
            {
                var upd = UpdateService.LastResult ?? await UpdateService.CheckForUpdatesAsync();
                if (string.IsNullOrEmpty(upd.download_url))
                {
                    res.StatusCode = 400;
                    await SendJson(res, new { detail = "Brak pliku instalatora w najnowszym wydaniu GitHub" });
                    return;
                }
                string setupPath = await UpdateService.DownloadInstallerAsync(
                    upd.download_url,
                    pct => Broadcast(new { type = "update_progress", percent = pct })
                );
                await SendJson(res, new { ok = true, installer_path = setupPath });
                _ = Task.Run(async () =>
                {
                    await Task.Delay(350);
                    UpdateService.LaunchInstallerAndExit(setupPath);
                });
                return;
            }

            if (method == "POST" && path == "/api/sound/test")
            {
                Win32Helpers.PlayClipSavedChime();
                await SendJson(res, new { ok = true });
                return;
            }

            if (method == "DELETE" && path.StartsWith("/api/clips/") && !path.EndsWith("/meta"))
            {
                string cid = Uri.UnescapeDataString(path[11..]);
                var clip = Scanner.GetClip(cid);
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }
                bool moved = Win32Helpers.MoveToRecycleBin(clip.path);
                if (!moved) { res.StatusCode = 500; await SendJson(res, new { detail = "Nie udało się przenieść pliku do Kosza" }); return; }
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, deleted_id = cid });
                return;
            }

            if (method == "POST" && path == "/api/toast/test")
            {
                var cfg = ConfigStore.Load();
                if (cfg.ClipSoundEnabled) Win32Helpers.PlayClipSavedChime();
                var snap = Scanner.Snapshot();
                string cid = "";
                string gname = "Clip Forge";
                string title = "Przykładowy klip — 1080p60 • 3 ścieżki audio";
                string? thumb = null;
                var firstClip = GetFirstClip();
                if (firstClip != null)
                {
                    cid = firstClip.id;
                    gname = firstClip.game_name;
                    title = firstClip.title;
                    thumb = MediaEngine.EnsureThumbnail(firstClip.path, firstClip.id, firstClip.duration);
                }
                OnShowNativeToast?.Invoke(cid, gname, thumb, title, GetActiveAccent(cfg));
                await SendJson(res, new { ok = true });
                return;
            }

            if (method == "GET" && path == "/api/library")
            {
                await SendJson(res, Scanner.Snapshot());
                return;
            }

            if (method == "POST" && path == "/api/rescan")
            {
                Catalog.Refresh();
                var snap = Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, snap);
                return;
            }

            if (method == "POST" && path == "/api/folders/pick")
            {
                string? chosen = Win32Helpers.PickFolderDialog();
                if (string.IsNullOrEmpty(chosen)) { await SendJson(res, new { ok = false, cancelled = true }); return; }
                string full = Path.GetFullPath(chosen);
                var cfg = ConfigStore.Load();
                if (!cfg.WatchFolders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase)))
                {
                    cfg.WatchFolders.Add(full);
                    ConfigStore.Save(cfg);
                    Scanner.StartWatching();
                    Scanner.Scan();
                    Broadcast(new { type = "library_updated" });
                }
                await SendJson(res, new { ok = true, path = full, watch_folders = cfg.WatchFolders });
                return;
            }

            if (method == "POST" && path == "/api/folders/remove")
            {
                using var doc = await ReadJson(req);
                string target = doc.RootElement.GetProperty("path").GetString() ?? "";
                var cfg = ConfigStore.Load();
                cfg.WatchFolders = cfg.WatchFolders.Where(f => !string.Equals(f, target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (!string.IsNullOrWhiteSpace(target) && !cfg.DismissedWatchFolders.Any(d => string.Equals(d, target, StringComparison.OrdinalIgnoreCase)))
                    cfg.DismissedWatchFolders.Add(target);
                ConfigStore.Save(cfg);
                Scanner.StartWatching();
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, watch_folders = cfg.WatchFolders });
                return;
            }

            if (method == "POST" && path == "/api/folders/auto-detect")
            {
                var cfg = ConfigStore.Load();
                var added = ConfigStore.MergeExternalFolders(cfg, ignoreDismissed: true);
                foreach (var a in added)
                    cfg.DismissedWatchFolders.RemoveAll(d => string.Equals(d, a, StringComparison.OrdinalIgnoreCase));
                ConfigStore.Save(cfg);
                if (added.Count > 0)
                {
                    Scanner.StartWatching();
                    Scanner.Scan();
                    Broadcast(new { type = "library_updated" });
                }
                await SendJson(res, new { ok = true, added, detected = ConfigStore.DetectExternalClipFolders(), watch_folders = cfg.WatchFolders });
                return;
            }

            if (method == "GET" && path == "/api/voice/status")
            {
                await SendJson(res, Voice.Status());
                return;
            }

            if (method == "POST" && path == "/api/voice/download-model")
            {
                string? lang = null;
                try
                {
                    using var doc = await ReadJson(req);
                    if (doc.RootElement.TryGetProperty("language", out var lEl) && lEl.ValueKind == JsonValueKind.String)
                        lang = lEl.GetString();
                }
                catch { }
                var cfg = ConfigStore.Load();
                lang ??= cfg.Recorder.VoiceLanguage;
                bool ok = await Voice.EnsureModelAsync(lang, (pct, stage) =>
                {
                    Broadcast(new { type = "voice_model_progress", language = lang, percent = Math.Round(pct, 1), stage });
                });
                Voice.SyncState(cfg.Recorder, Recorder.IsReplayActive);
                await SendJson(res, new { ok, state = Voice.Status(cfg.Recorder) });
                return;
            }

            if (method == "POST" && path == "/api/voice/test")
            {
                using var doc = await ReadJson(req);
                bool enabled = doc.RootElement.TryGetProperty("enabled", out var eEl) && eEl.GetBoolean();
                var cfg = ConfigStore.Load();
                if (enabled && !VoiceTriggerService.IsModelInstalled(cfg.Recorder.VoiceLanguage))
                {
                    res.StatusCode = 400;
                    await SendJson(res, new { detail = "Najpierw pobierz model głosowy (Polski / English).", needs_model = true });
                    return;
                }
                Voice.SetTestMode(enabled, cfg.Recorder, Recorder.IsReplayActive);
                await SendJson(res, new { ok = true, state = Voice.Status(cfg.Recorder) });
                return;
            }

            if (method == "POST" && path == "/api/voice/check-phrase")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                string heard = r.TryGetProperty("heard", out var hEl) ? hEl.GetString() ?? "" : "";
                var cfg = ConfigStore.Load();
                string phrases = r.TryGetProperty("phrases", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? cfg.Recorder.VoicePhrases) : cfg.Recorder.VoicePhrases;
                string sens = r.TryGetProperty("sensitivity", out var sEl) && sEl.ValueKind == JsonValueKind.String ? (sEl.GetString() ?? cfg.Recorder.VoiceSensitivity) : cfg.Recorder.VoiceSensitivity;
                string? matched = VoiceTriggerService.MatchAnyPhrase(heard, phrases, sens);
                await SendJson(res, new { ok = true, matched_phrase = matched, triggered = matched != null });
                return;
            }

            if (method == "POST" && path == "/api/user-folders")
            {
                using var doc = await ReadJson(req);
                string name = doc.RootElement.GetProperty("name").GetString() ?? "";
                string color = doc.RootElement.TryGetProperty("color", out var c) ? c.GetString() ?? "#14b8a6" : "#14b8a6";
                var f = Db.CreateFolder(name, color);
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, folder = f, folders = Db.ListFolders() });
                return;
            }

            if (method == "DELETE" && path.StartsWith("/api/user-folders/"))
            {
                string fid = Uri.UnescapeDataString(path[18..]);
                Db.DeleteFolder(fid);
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, folders = Db.ListFolders() });
                return;
            }

            if (method == "PATCH" && path.StartsWith("/api/clips/") && path.EndsWith("/meta"))
            {
                string cid = path[11..^5];
                if (Scanner.GetClip(cid) == null) { res.StatusCode = 404; res.Close(); return; }
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                string? title = r.TryGetProperty("custom_title", out var p1) && p1.ValueKind == JsonValueKind.String ? p1.GetString() : null;
                string? desc = r.TryGetProperty("description", out var p2) && p2.ValueKind == JsonValueKind.String ? p2.GetString() : null;
                bool? fav = r.TryGetProperty("favorite", out var p3) && p3.ValueKind is JsonValueKind.True or JsonValueKind.False ? p3.GetBoolean() : null;
                bool hasFolder = r.TryGetProperty("folder_id", out var p4);
                string? fid = hasFolder && p4.ValueKind == JsonValueKind.String ? p4.GetString() : null;
                string? gameOv = r.TryGetProperty("game_override", out var p5) && p5.ValueKind == JsonValueKind.String ? p5.GetString() : null;

                var updated = Db.UpdateClipMeta(cid, title, desc, fav, hasFolder, fid, gameOv);
                var snap = Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, meta = updated, library = snap });
                return;
            }

            // Covers (local Steam librarycache priority scanner + optional HTTP fallback cached on disk)
            if (method == "GET" && path.StartsWith("/api/covers/"))
            {
                var segs = path[12..].Split('/');
                if (segs.Length == 2)
                {
                    var g = Scanner.GetGame(segs[0]);
                    string? fp = segs[1] switch
                    {
                        "hero" => g?.CoverHeroPath,
                        "header" => g?.CoverHeaderPath,
                        _ => g?.CoverPortraitPath
                    } ?? g?.CoverHeaderPath ?? g?.CoverPortraitPath ?? g?.CoverHeroPath;

                    // Step 5: Optional HTTP fallback when missing locally (cached to data/cache/covers/)
                    if ((fp == null || !File.Exists(fp)) && g?.steam_appid != null && g.steam_appid.All(char.IsDigit))
                    {
                        fp = await GameCatalog.TryFetchSteamCoverHttpAsync(g.steam_appid);
                        if (fp != null)
                        {
                            g.CoverHeaderPath ??= fp;
                            g.CoverPortraitPath ??= fp;
                            g.CoverHeroPath ??= fp;
                        }
                    }

                    if (fp != null && File.Exists(fp))
                    {
                        string ctype = fp.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                        res.Headers["Cache-Control"] = "public, max-age=86400";
                        await SendFile(res, fp, ctype);
                        return;
                    }
                }
                res.StatusCode = 404; res.Close(); return;
            }

            // Clip Media Endpoints: /api/clips/{id}/thumb | stream | audio/{idx} | peaks/{idx}
            if (method == "GET" && path.StartsWith("/api/clips/"))
            {
                var parts = path[11..].Split('/');
                if (parts.Length >= 2)
                {
                    var clip = Scanner.GetClip(parts[0]);
                    if (clip == null) { res.StatusCode = 404; res.Close(); return; }

                    if (parts[1] == "thumb")
                    {
                        string? thumb = MediaEngine.EnsureThumbnail(clip.path, clip.id, clip.duration);
                        if (thumb != null && File.Exists(thumb))
                        {
                            res.Headers["Cache-Control"] = "public, max-age=3600";
                            await SendFile(res, thumb, "image/jpeg");
                            return;
                        }
                    }
                    else if (parts[1] == "stream")
                    {
                        string ct = Path.GetExtension(clip.path).ToLowerInvariant() switch
                        {
                            ".webm" => "video/webm",
                            ".mkv" => "video/x-matroska",
                            ".mov" => "video/quicktime",
                            _ => "video/mp4"
                        };
                        await SendFileRange(req, res, clip.path, ct);
                        return;
                    }
                    else if (parts[1] == "audio" && parts.Length == 3 && int.TryParse(parts[2], out int aIdx))
                    {
                        string? tp = MediaEngine.EnsureAudioTrack(clip.path, clip.id, aIdx);
                        if (tp != null && File.Exists(tp))
                        {
                            string act = tp.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ? "audio/webm" : "audio/mp4";
                            await SendFileRange(req, res, tp, act);
                            return;
                        }
                    }
                    else if (parts[1] == "peaks" && parts.Length == 3 && int.TryParse(parts[2], out int pIdx))
                    {
                        var peaks = MediaEngine.EnsureAudioPeaks(clip.path, clip.id, pIdx, 260);
                        await SendJson(res, new { index = pIdx, peaks });
                        return;
                    }
                }
                res.StatusCode = 404; res.Close(); return;
            }

            // Recorder Sources with Live Window & Monitor Thumbnails (Screenshot 1!)
            if (method == "GET" && path == "/api/recorder/sources")
            {
                bool previews = req.QueryString["previews"] != "0";
                var monitors = WindowPreviewer.CaptureMonitors(previews);
                var windows = WindowPreviewer.CaptureWindows(previews, 16);
                var apps = WasapiEngine.ListAudioApps(excludeSystemNoise: true);
                var mics = WasapiEngine.ListMicrophones();
                var cfg = ConfigStore.Load();
                await SendJson(res, new
                {
                    monitors,
                    windows,
                    audio_apps = apps,
                    microphones = mics,
                    config = cfg.Recorder,
                    state = Recorder.Status()
                });
                return;
            }

            if (method == "POST" && path == "/api/recorder/start")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                string mode = r.TryGetProperty("mode", out var pm) ? pm.GetString() ?? "replay" : "replay";
                var cfg = ConfigStore.Load();
                var manualApps = new List<AudioAppItem>();

                if (r.TryGetProperty("settings", out var sEl) && sEl.ValueKind == JsonValueKind.Object)
                {
                    string oldHk = $"{cfg.Recorder.Hotkey}|{cfg.Recorder.SecondaryHotkey}|{cfg.Recorder.MarkerHotkey}";
                    ApplyRecorderPatch(cfg.Recorder, sEl);
                    string newHk = $"{cfg.Recorder.Hotkey}|{cfg.Recorder.SecondaryHotkey}|{cfg.Recorder.MarkerHotkey}";
                    if (newHk != oldHk) OnHotkeysChanged?.Invoke(cfg.Recorder);

                    if (sEl.TryGetProperty("selected_audio_apps", out var saEl) && saEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in saEl.EnumerateArray())
                        {
                            manualApps.Add(new AudioAppItem
                            {
                                pid = item.TryGetProperty("pid", out var pidEl) ? pidEl.GetUInt32() : 0,
                                process = item.TryGetProperty("process", out var prEl) ? prEl.GetString() ?? "" : "",
                                name = item.TryGetProperty("name", out var nmEl) ? nmEl.GetString() ?? "" : ""
                            });
                        }
                    }
                }
                ConfigStore.Save(cfg);
                var st = Recorder.Start(mode, cfg.Recorder, manualApps);
                await SendJson(res, new { ok = true, state = st });
                return;
            }

            if (method == "POST" && path == "/api/recorder/save-replay")
            {
                int? customSecs = null;
                try
                {
                    using var doc = await ReadJson(req);
                    if (doc.RootElement.TryGetProperty("custom_seconds", out var cs) && cs.ValueKind == JsonValueKind.Number)
                        customSecs = cs.GetInt32();
                }
                catch { }
                var (outPath, fileName) = Recorder.SaveReplayClip(customSecs);
                await SendJson(res, new { ok = true, path = outPath, filename = fileName });
                return;
            }

            if (method == "POST" && path == "/api/recorder/stop")
            {
                var st = Recorder.Stop();
                await SendJson(res, new { ok = true, state = st });
                return;
            }

            if (method == "POST" && path == "/api/recorder/marker")
            {
                int count = Recorder.AddMarker();
                await SendJson(res, new { ok = count > 0, markers_count = count });
                return;
            }

            if (method == "POST" && path == "/api/recorder/pick-buffer-dir")
            {
                var cfg = ConfigStore.Load();
                string? picked = Win32Helpers.PickFolderDialog(string.IsNullOrWhiteSpace(cfg.Recorder.DiskBufferDir) ? AppPaths.BufferDir : cfg.Recorder.DiskBufferDir);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    cfg.Recorder.DiskBufferDir = picked;
                    ConfigStore.Save(cfg);
                    await SendJson(res, new { ok = true, path = picked });
                }
                else await SendJson(res, new { ok = false });
                return;
            }

            if (method == "GET" && path == "/api/storage/status")
            {
                var cfg = ConfigStore.Load();
                var st = Scanner.GetStorageQuotaStatus(cfg.StorageQuotaGb, cfg.RecordingsDir);
                await SendJson(res, st);
                return;
            }

            if (method == "GET" && path == "/api/cache/stats")
            {
                var cfg = ConfigStore.Load();
                var stats = MediaEngine.GetDiskUsageBreakdown(cfg.RecordingsDir, cfg.ExportDir);
                await SendJson(res, stats);
                return;
            }

            if (method == "POST" && path == "/api/cache/clear")
            {
                long freed = MediaEngine.ClearSafeCache(!Recorder.IsActive);
                var cfg = ConfigStore.Load();
                var stats = MediaEngine.GetDiskUsageBreakdown(cfg.RecordingsDir, cfg.ExportDir);
                await SendJson(res, new { ok = true, freed_bytes = freed, freed_mb = Math.Round(freed / (1024.0 * 1024.0), 2), stats });
                return;
            }

            if (method == "POST" && path == "/api/clips/optimize")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var ids = r.TryGetProperty("clip_ids", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList()
                    : new List<string>();
                if (ids.Count == 0 && r.TryGetProperty("clip_id", out var singleId) && singleId.GetString() is string sid)
                    ids.Add(sid);

                bool delOrig = !r.TryGetProperty("delete_original", out var dEl) || dEl.GetBoolean();
                var cfg = ConfigStore.Load();
                long totalOld = 0, totalNew = 0;
                int optimized = 0, skipped = 0;
                string lastEnc = "";

                foreach (var id in ids)
                {
                    var c = Scanner.GetClip(id);
                    if (c == null || !File.Exists(c.path)) continue;
                    var resOpt = CompressorEngine.OptimizeClipInPlace(c.path, cfg.PreferNvenc, delOrig, cfg.Recorder.StripSilentTracks);
                    totalOld += resOpt.OldBytes;
                    totalNew += resOpt.NewBytes;
                    lastEnc = resOpt.Encoder;
                    if (resOpt.Skipped) skipped++;
                    else optimized++;
                }

                if (optimized > 0)
                {
                    Scanner.Scan();
                    Broadcast(new { type = "library_updated" });
                }

                await SendJson(res, new
                {
                    ok = true,
                    optimized,
                    skipped,
                    encoder = lastEnc,
                    old_mb = Math.Round(totalOld / (1024.0 * 1024.0), 2),
                    new_mb = Math.Round(totalNew / (1024.0 * 1024.0), 2),
                    saved_mb = Math.Round(Math.Max(0, totalOld - totalNew) / (1024.0 * 1024.0), 2)
                });
                return;
            }

            // Extract frame PNG -> copy directly to Windows Clipboard (Ctrl+V!)
            if (method == "POST" && path.StartsWith("/api/clips/") && path.EndsWith("/frame"))
            {
                string cid = Uri.UnescapeDataString(path[11..^6]);
                var clip = Scanner.GetClip(cid);
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                double t = r.TryGetProperty("time", out var te) ? te.GetDouble() : 0.0;
                string ar = r.TryGetProperty("aspect_ratio", out var are) ? are.GetString() ?? "original" : "original";
                double cx = r.TryGetProperty("crop_x", out var cxe) ? cxe.GetDouble() : 0.5;
                string? png = MediaEngine.ExtractFramePng(clip.path, t, ar, cx, clip.width, clip.height);
                if (png == null) { res.StatusCode = 500; await SendJson(res, new { detail = "Nie udało się wyodrębnić klatki PNG" }); return; }
                bool copied = Win32Helpers.CopyImageToClipboard(png);
                await SendJson(res, new { ok = true, path = png, copied });
                return;
            }

            // Ultra-fast Lossless Trim (-c copy, supports single & multi-segment Split cuts) + optional move original to Recycle Bin
            if (method == "POST" && path == "/api/clips/lossless-trim")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var clip = Scanner.GetClip(r.GetProperty("clip_id").GetString() ?? "");
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }
                double start = Math.Max(0, r.GetProperty("start").GetDouble());
                double end = r.GetProperty("end").GetDouble();
                bool delOrig = r.TryGetProperty("delete_original", out var dEl) && dEl.GetBoolean();
                var keepSegs = r.TryGetProperty("keep_segments", out var ks) && ks.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<KeepSegmentItem>>(ks.GetRawText(), _json) : null;
                var (outPath, fileName, sz, elapsed) = CompressorEngine.LosslessTrim(clip.path, start, end, delOrig, keepSegs);
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, output_path = outPath, filename = fileName, size_mb = Math.Round(sz / (1024.0 * 1024.0), 2), elapsed_sec = elapsed, deleted_original = delOrig });
                return;
            }

            // Bulk actions (Delete / Move to Folder / Merge compilation)
            if (method == "POST" && path == "/api/clips/bulk-delete")
            {
                using var doc = await ReadJson(req);
                var ids = doc.RootElement.TryGetProperty("clip_ids", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList()
                    : new List<string>();
                int deleted = 0;
                foreach (var id in ids)
                {
                    var c = Scanner.GetClip(id);
                    if (c != null && Win32Helpers.MoveToRecycleBin(c.path)) deleted++;
                }
                if (deleted > 0) { Scanner.Scan(); Broadcast(new { type = "library_updated" }); }
                await SendJson(res, new { ok = true, deleted });
                return;
            }

            if (method == "POST" && path == "/api/clips/bulk-meta")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var ids = r.TryGetProperty("clip_ids", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList()
                    : new List<string>();
                bool updFolder = r.TryGetProperty("folder_id", out var fEl);
                string? folderId = updFolder && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;
                bool? fav = r.TryGetProperty("favorite", out var favEl) ? favEl.GetBoolean() : null;
                foreach (var id in ids)
                    Db.UpdateClipMeta(id, favorite: fav, updateFolder: updFolder, folderId: folderId);
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, updated = ids.Count });
                return;
            }

            if (method == "POST" && path == "/api/clips/merge")
            {
                using var doc = await ReadJson(req);
                var ids = doc.RootElement.TryGetProperty("clip_ids", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => !string.IsNullOrEmpty(x)).ToList()
                    : new List<string>();
                var paths = ids.Select(id => Scanner.GetClip(id)?.path).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).Cast<string>().ToList();
                var cfg = ConfigStore.Load();
                var (outPath, fileName, sz, elapsed) = CompressorEngine.MergeClips(paths, cfg.RecordingsDir, cfg.PreferNvenc);
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
                await SendJson(res, new { ok = true, output_path = outPath, filename = fileName, size_mb = Math.Round(sz / (1024.0 * 1024.0), 2), elapsed_sec = elapsed });
                return;
            }

            // Plan & Compress
            if (method == "POST" && path == "/api/plan")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var clip = Scanner.GetClip(r.GetProperty("clip_id").GetString() ?? "");
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }
                var cfg = ConfigStore.Load();
                double start = r.GetProperty("start").GetDouble();
                double end = r.GetProperty("end").GetDouble();
                double targetMb = r.TryGetProperty("target_mb", out var tm) ? tm.GetDouble() : 10.0;
                string fmt = r.TryGetProperty("output_format", out var of) ? of.GetString() ?? "mp4" : "mp4";
                string ar = r.TryGetProperty("aspect_ratio", out var arp) ? arp.GetString() ?? "original" : "original";
                bool mute = r.TryGetProperty("mute_audio", out var ma) && ma.GetBoolean();
                int? maxH = r.TryGetProperty("max_height", out var mh) && mh.ValueKind == JsonValueKind.Number ? mh.GetInt32() : null;
                int? maxFps = r.TryGetProperty("max_fps", out var mf) && mf.ValueKind == JsonValueKind.Number ? mf.GetInt32() : null;
                string vCodec = r.TryGetProperty("video_codec", out var vc) ? vc.GetString() ?? "h264" : "h264";
                double speed = r.TryGetProperty("speed", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetDouble() : 1.0;

                double totalDur = end - start;
                if (r.TryGetProperty("keep_segments", out var ks) && ks.ValueKind == JsonValueKind.Array)
                {
                    var segs = JsonSerializer.Deserialize<List<KeepSegmentItem>>(ks.GetRawText(), _json);
                    if (segs != null && segs.Count > 0) totalDur = segs.Sum(x => Math.Max(0.2, x.end - x.start));
                }

                var plan = CompressorEngine.ComputePlan(totalDur, clip.width, clip.height, clip.fps, clip.has_audio, targetMb, fmt, ar, mute, maxH, maxFps, cfg.PreferNvenc, vCodec, speed);
                await SendJson(res, plan);
                return;
            }

            if (method == "POST" && path == "/api/compress")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var clip = Scanner.GetClip(r.GetProperty("clip_id").GetString() ?? "");
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }

                var cfg = ConfigStore.Load();
                double start = Math.Max(0, r.GetProperty("start").GetDouble());
                double end = Math.Min(clip.duration > 0 ? clip.duration : r.GetProperty("end").GetDouble(), r.GetProperty("end").GetDouble());
                double targetMb = r.TryGetProperty("target_mb", out var tm) ? tm.GetDouble() : 10.0;
                string fmt = r.TryGetProperty("output_format", out var of) ? of.GetString() ?? "mp4" : "mp4";
                string ar = r.TryGetProperty("aspect_ratio", out var arp) ? arp.GetString() ?? "original" : "original";
                double cropX = r.TryGetProperty("crop_x", out var cx) ? cx.GetDouble() : 0.5;
                bool mute = r.TryGetProperty("mute_audio", out var ma) && ma.GetBoolean();
                bool copyClip = !r.TryGetProperty("copy_to_clipboard", out var cp) || cp.GetBoolean();
                int? maxH = r.TryGetProperty("max_height", out var mh) && mh.ValueKind == JsonValueKind.Number ? mh.GetInt32() : null;
                int? maxFps = r.TryGetProperty("max_fps", out var mf) && mf.ValueKind == JsonValueKind.Number ? mf.GetInt32() : null;
                string vCodec = r.TryGetProperty("video_codec", out var vc) ? vc.GetString() ?? "h264" : "h264";
                double speed = r.TryGetProperty("speed", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetDouble() : 1.0;
                double fadeSec = r.TryGetProperty("audio_fade_sec", out var af) && af.ValueKind == JsonValueKind.Number ? af.GetDouble() : 0.0;
                bool keepSep = r.TryGetProperty("keep_separate_tracks", out var kst) && kst.GetBoolean();

                var trackMix = r.TryGetProperty("track_mix", out var tmx) && tmx.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<TrackMixItem>>(tmx.GetRawText(), _json) ?? new() : new();
                var muteSegs = r.TryGetProperty("mute_segments", out var ms) && ms.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<MuteSegmentItem>>(ms.GetRawText(), _json) ?? new() : new();
                var keepSegs = r.TryGetProperty("keep_segments", out var ks) && ks.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<KeepSegmentItem>>(ks.GetRawText(), _json) : null;
                var blurRegs = r.TryGetProperty("blur_regions", out var br) && br.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<BlurRegionItem>>(br.GetRawText(), _json) : null;
                var txtOv = r.TryGetProperty("text_overlay", out var to) && to.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<TextOverlayItem>(to.GetRawText(), _json) : null;

                string jobId = Guid.NewGuid().ToString("N")[..10];
                var result = CompressorEngine.Compress(
                    clip.path, cfg.ExportDir, clip.game_name, start, end,
                    clip.width, clip.height, clip.fps, clip.has_audio, clip.audio_tracks.Count,
                    targetMb, fmt, ar, cropX, mute, trackMix, muteSegs, maxH, maxFps, cfg.PreferNvenc,
                    (pct, stage) => Broadcast(new { type = "compress_progress", job_id = jobId, clip_id = clip.id, percent = Math.Round(pct, 1), stage }),
                    videoCodec: vCodec, speed: speed, audioFadeSec: fadeSec, keepSeparateTracks: keepSep, keepSegments: keepSegs,
                    blurRegions: blurRegs, textOverlay: txtOv
                );

                bool copied = copyClip && Win32Helpers.CopyFileToClipboard(result.output_path);
                var entry = new ExportHistoryEntry
                {
                    id = jobId,
                    clip_id = clip.id,
                    game_name = clip.game_name,
                    source_title = clip.title,
                    output_path = result.output_path,
                    filename = result.filename,
                    size_bytes = result.size_bytes,
                    size_mb = result.size_mb,
                    target_mb = targetMb,
                    format = result.plan.output_format,
                    duration = Math.Round(Math.Max(end - start, 0.5), 2),
                    elapsed_sec = result.elapsed_sec,
                    encoder = result.plan.encoder,
                    resolution = $"{result.plan.out_width}×{result.plan.out_height}@{result.plan.out_fps}",
                    video_kbps = result.plan.video_kbps,
                    copied = copied,
                    created_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0
                };
                var history = Db.AddExport(entry);
                await SendJson(res, new { ok = true, copied_to_clipboard = copied, export = entry, result, history });
                return;
            }

            if (method == "POST" && path == "/api/clips/export-audio")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                var clip = Scanner.GetClip(r.GetProperty("clip_id").GetString() ?? "");
                if (clip == null) { res.StatusCode = 404; res.Close(); return; }

                var cfg = ConfigStore.Load();
                double start = Math.Max(0, r.GetProperty("start").GetDouble());
                double end = Math.Min(clip.duration > 0 ? clip.duration : r.GetProperty("end").GetDouble(), r.GetProperty("end").GetDouble());
                string fmt = r.TryGetProperty("format", out var of) ? of.GetString() ?? "mp3" : "mp3";
                bool sbPreset = !r.TryGetProperty("soundboard_preset", out var sbp) || sbp.GetBoolean();
                double speed = r.TryGetProperty("speed", out var sp) && sp.ValueKind == JsonValueKind.Number ? sp.GetDouble() : 1.0;
                double fadeSec = r.TryGetProperty("audio_fade_sec", out var af) && af.ValueKind == JsonValueKind.Number ? af.GetDouble() : 0.0;
                bool copyClip = !r.TryGetProperty("copy_to_clipboard", out var cp) || cp.GetBoolean();

                var trackMix = r.TryGetProperty("track_mix", out var tmx) && tmx.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<TrackMixItem>>(tmx.GetRawText(), _json) ?? new() : new();
                var muteSegs = r.TryGetProperty("mute_segments", out var ms) && ms.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize<List<MuteSegmentItem>>(ms.GetRawText(), _json) ?? new() : new();

                var (outPath, fileName, sz, dur, elapsed) = CompressorEngine.ExportAudioSoundboard(
                    clip.path, cfg.ExportDir, clip.game_name, start, end, clip.audio_tracks.Count,
                    trackMix, muteSegs, fmt, sbPreset, speed, fadeSec
                );
                bool copied = copyClip && Win32Helpers.CopyFileToClipboard(outPath);
                await SendJson(res, new
                {
                    ok = true,
                    output_path = outPath,
                    filename = fileName,
                    size_bytes = sz,
                    size_kb = Math.Round(sz / 1024.0, 1),
                    duration = dur,
                    elapsed_sec = elapsed,
                    soundboard_preset = sbPreset,
                    copied_to_clipboard = copied
                });
                return;
            }

            if (method == "POST" && path == "/api/share/upload")
            {
                using var doc = await ReadJson(req);
                var r = doc.RootElement;
                string target = r.TryGetProperty("target", out var tEl) ? (tEl.GetString() ?? "catbox").ToLowerInvariant() : "catbox";
                string filePath = r.TryGetProperty("path", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? "") : "";
                string gameName = r.TryGetProperty("game_name", out var gEl) && gEl.ValueKind == JsonValueKind.String ? (gEl.GetString() ?? "Clip Forge") : "Clip Forge";
                string title = r.TryGetProperty("title", out var tiEl) && tiEl.ValueKind == JsonValueKind.String ? (tiEl.GetString() ?? "") : "";

                if (string.IsNullOrWhiteSpace(filePath) && r.TryGetProperty("clip_id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String)
                {
                    var clip = Scanner.GetClip(cidEl.GetString() ?? "");
                    if (clip == null) { res.StatusCode = 404; await SendJson(res, new { detail = "Klip nie istnieje" }); return; }
                    filePath = clip.path;
                    if (string.IsNullOrWhiteSpace(title)) title = clip.title;
                    gameName = clip.game_name;
                }

                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    res.StatusCode = 400;
                    await SendJson(res, new { detail = "Plik do wysłania nie istnieje" });
                    return;
                }
                if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(filePath);

                var cfg = ConfigStore.Load();
                if (target == "webhook")
                {
                    string? fallbackUrl = await ShareService.SendToDiscordWebhookAsync(filePath, cfg.DiscordWebhookUrl, gameName, title, cfg.CatboxUserHash);
                    await SendJson(res, new { ok = true, target = "webhook", url = fallbackUrl, used_catbox = !string.IsNullOrEmpty(fallbackUrl) });
                    return;
                }
                else
                {
                    string url = await ShareService.UploadToCatboxAsync(filePath, cfg.CatboxUserHash);
                    bool copied = Win32Helpers.CopyTextToClipboard(url);
                    await SendJson(res, new { ok = true, target = "catbox", url, copied });
                    return;
                }
            }

            if (method == "POST" && path == "/api/clipboard/copy")
            {
                using var doc = await ReadJson(req);
                string fp = doc.RootElement.GetProperty("path").GetString() ?? "";
                bool ok = Win32Helpers.CopyFileToClipboard(fp);
                await SendJson(res, new { ok, path = fp });
                return;
            }

            if (method == "POST" && path == "/api/explorer/reveal")
            {
                using var doc = await ReadJson(req);
                string fp = doc.RootElement.GetProperty("path").GetString() ?? "";
                bool ok = Win32Helpers.RevealInExplorer(fp);
                await SendJson(res, new { ok });
                return;
            }

            res.StatusCode = 404;
            res.Close();
        }
        catch (Exception ex)
        {
            try
            {
                res.StatusCode = 500;
                await SendJson(res, new { detail = ex.Message });
            }
            catch { }
        }
    }

    private ClipInfo? GetFirstClip()
    {
        var json = JsonSerializer.Serialize(Scanner.Snapshot());
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("clips", out var arr) && arr.GetArrayLength() > 0)
        {
            string? id = arr[0].GetProperty("id").GetString();
            if (id != null) return Scanner.GetClip(id);
        }
        return null;
    }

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

    private async Task HandleWebSocket(HttpListenerContext ctx)
    {
        var wsCtx = await ctx.AcceptWebSocketAsync(null);
        var ws = wsCtx.WebSocket;
        Guid id = Guid.NewGuid();
        _wsClients[id] = ws;
        var buf = new byte[1024];
        try
        {
            while (ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(buf, _cts.Token);
                if (res.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch { }
        finally
        {
            _wsClients.TryRemove(id, out _);
            try { ws.Dispose(); } catch { }
        }
    }

    private static async Task<JsonDocument> ReadJson(HttpListenerRequest req)
    {
        using var sr = new StreamReader(req.InputStream, Encoding.UTF8);
        string body = await sr.ReadToEndAsync();
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
    }

    private static async Task SendJson(HttpListenerResponse res, object obj)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj));
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private static async Task SendFile(HttpListenerResponse res, string path, string contentType)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        res.ContentType = contentType;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private static async Task SendFileRange(HttpListenerRequest req, HttpListenerResponse res, string path, string contentType)
    {
        if (!File.Exists(path)) { res.StatusCode = 404; res.Close(); return; }
        long fileLen = new FileInfo(path).Length;
        string? range = req.Headers["Range"];
        res.Headers["Accept-Ranges"] = "bytes";
        res.ContentType = contentType;

        long start = 0, end = fileLen - 1;
        if (!string.IsNullOrEmpty(range) && range.StartsWith("bytes="))
        {
            var parts = range[6..].Split('-');
            if (!string.IsNullOrEmpty(parts[0])) long.TryParse(parts[0], out start);
            if (parts.Length > 1 && !string.IsNullOrEmpty(parts[1])) long.TryParse(parts[1], out end);
            else end = Math.Min(start + 4 * 1024 * 1024 - 1, fileLen - 1);
            end = Math.Min(end, fileLen - 1);
            if (start >= fileLen || start > end)
            {
                res.StatusCode = 416;
                res.Headers["Content-Range"] = $"bytes */{fileLen}";
                res.Close();
                return;
            }
            res.StatusCode = 206;
            res.Headers["Content-Range"] = $"bytes {start}-{end}/{fileLen}";
        }

        long length = end - start + 1;
        res.ContentLength64 = length;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(start, SeekOrigin.Begin);
            byte[] buf = new byte[128 * 1024];
            long remaining = length;
            while (remaining > 0)
            {
                int read = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining)));
                if (read <= 0) break;
                await res.OutputStream.WriteAsync(buf.AsMemory(0, read));
                remaining -= read;
            }
        }
        catch { }
        finally
        {
            try { res.Close(); } catch { }
        }
    }

    private static int FindFreePort(int preferred)
    {
        for (int p = preferred; p < preferred + 40; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch { }
        }
        return 8799;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        ThemeWatcher.Dispose();
        Voice.Dispose();
        Recorder.Dispose();
        Scanner.Dispose();
    }
}
