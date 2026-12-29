using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: status and preferences.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> SettingsRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/encoders")
        {
            // Separate from the status: the first check starts every encoder and takes a few seconds
            res.Json(new { encoders = await Task.Run(EncoderCatalog.ListHardware) });
            return true;
        }

        if (method == "GET" && path == "/api/status")
        {
            var cfg = ConfigStore.Load();
            string? wh = WindhawkThemeWatcher.ReadLiveArtColor();
            res.Json(new
            {
                encoder_preference = cfg.EncoderPreference,
                ui_language = cfg.UiLanguage,
                close_to_tray = cfg.CloseToTray,
                online_game_lookup = cfg.OnlineGameLookup,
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
                voice_state = Voice.Status(cfg.Recorder),
                jobs = Jobs.Snapshot()
            });
            return true;
        }

        if (method == "POST" && path == "/api/config")
        {
            using var doc = req.ReadJson();
            var root = doc.RootElement;
            bool hotkeys = false, indicator = false, language = false, autostart = false;
            var cfg = ConfigStore.Update(cfg =>
            {
                if (root.TryGetProperty("encoder_preference", out var vEp) && vEp.GetString() is "auto" or "nvenc" or "amf" or "qsv" or "cpu") cfg.EncoderPreference = vEp.GetString()!;
                if (root.TryGetProperty("ui_language", out var vLang) && vLang.GetString() is "pl" or "en")
                {
                    language = cfg.UiLanguage != vLang.GetString();
                    cfg.UiLanguage = vLang.GetString()!;
                }
                if (root.TryGetProperty("close_to_tray", out var vCt)) cfg.CloseToTray = vCt.GetBoolean();
                if (root.TryGetProperty("online_game_lookup", out var vOg)) cfg.OnlineGameLookup = vOg.GetBoolean();
                if (root.TryGetProperty("auto_copy_clipboard", out var v2)) cfg.AutoCopyClipboard = v2.GetBoolean();
                if (root.TryGetProperty("toast_notifications", out var v3)) cfg.ToastNotifications = v3.GetBoolean();
                if (root.TryGetProperty("clip_sound_enabled", out var v3b)) cfg.ClipSoundEnabled = v3b.GetBoolean();
                if (root.TryGetProperty("start_with_windows", out var v3c)) cfg.StartWithWindows = v3c.GetBoolean();
                if (root.TryGetProperty("start_minimized_replay", out var v3d)) cfg.StartMinimizedReplay = v3d.GetBoolean();
                if (root.TryGetProperty("start_with_windows", out _) || root.TryGetProperty("start_minimized_replay", out _))
                    autostart = true;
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
                    hotkeys = newHk != oldHk;
                    indicator = cfg.Recorder.InGameIndicator != oldInd;
                }
            });
            if (autostart && !AppPaths.IsCustomDataDir) Win32Helpers.SetAutostart(cfg.StartWithWindows, cfg.StartMinimizedReplay);
            if (hotkeys) OnHotkeysChanged?.Invoke(cfg.Recorder);
            if (indicator) OnRecorderStateChanged?.Invoke(Recorder.Status());
            if (language) OnLanguageChanged?.Invoke(cfg.UiLanguage);
            Voice.SyncState(cfg.Recorder, Recorder.IsReplayActive);
            if (cfg.StorageQuotaGb > 0 && string.Equals(cfg.StorageQuotaMode, "auto", StringComparison.OrdinalIgnoreCase))
                _ = Task.Run(() => { if (Scanner.EnforceStorageQuota(cfg.StorageQuotaGb, cfg.RecordingsDir) > 0) Scanner.ScheduleRescan(); });
            string acc = GetActiveAccent(cfg);
            Broadcast(new { type = "accent_updated", color = acc, theme = cfg.ThemePreset });
            res.Json(new { ok = true, config = cfg, accent_color = acc });
            return true;
        }

        if (method == "POST" && path == "/api/sound/test")
        {
            Win32Helpers.PlayClipSavedChime();
            res.Json(new { ok = true });
            return true;
        }

        if (method == "POST" && path == "/api/toast/test")
        {
            var cfg = ConfigStore.Load();
            if (cfg.ClipSoundEnabled) Win32Helpers.PlayClipSavedChime();
            string cid = "";
            string gname = "Clip Forge";
            string title = "Przykładowy klip — 1080p60 • 3 ścieżki audio";
            string? thumb = null;
            var firstClip = Scanner.GetNewestClip();
            if (firstClip != null)
            {
                cid = firstClip.id;
                gname = firstClip.game_name;
                title = firstClip.title;
                thumb = MediaEngine.EnsureThumbnail(firstClip.path, firstClip.id, firstClip.duration);
            }
            OnShowNativeToast?.Invoke(cid, gname, thumb, title, GetActiveAccent(cfg));
            res.Json(new { ok = true });
            return true;
        }

        return false;
    }
}
