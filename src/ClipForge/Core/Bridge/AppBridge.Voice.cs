using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: voice trigger.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> VoiceRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/voice/status")
        {
            res.Json(Voice.Status());
            return true;
        }

        if (method == "POST" && path == "/api/voice/download-model")
        {
            using var doc = req.ReadJson();
            string? lang = doc.RootElement.TryGetProperty("language", out var lEl) && lEl.ValueKind == JsonValueKind.String ? lEl.GetString() : null;
            var cfg = ConfigStore.Load();
            lang ??= cfg.Recorder.VoiceLanguage;
            bool ok = await Voice.EnsureModelAsync(lang, (pct, stage) =>
            {
                Broadcast(new { type = "voice_model_progress", language = lang, percent = Math.Round(pct, 1), stage });
            });
            Voice.SyncState(cfg.Recorder, Recorder.IsReplayActive);
            res.Json(new { ok, state = Voice.Status(cfg.Recorder) });
            return true;
        }

        if (method == "POST" && path == "/api/voice/test")
        {
            using var doc = req.ReadJson();
            bool enabled = doc.RootElement.TryGetProperty("enabled", out var eEl) && eEl.GetBoolean();
            var cfg = ConfigStore.Load();
            if (enabled && !VoiceTriggerService.IsModelInstalled(cfg.Recorder.VoiceLanguage))
            {
                res.StatusCode = 400;
                res.Json(new { detail = "Najpierw pobierz model głosowy (Polski / English).", needs_model = true });
                return true;
            }
            Voice.SetTestMode(enabled, cfg.Recorder, Recorder.IsReplayActive);
            res.Json(new { ok = true, state = Voice.Status(cfg.Recorder) });
            return true;
        }

        if (method == "POST" && path == "/api/voice/check-phrase")
        {
            using var doc = req.ReadJson();
            var r = doc.RootElement;
            string heard = r.TryGetProperty("heard", out var hEl) ? hEl.GetString() ?? "" : "";
            var cfg = ConfigStore.Load();
            string phrases = r.TryGetProperty("phrases", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? cfg.Recorder.VoicePhrases) : cfg.Recorder.VoicePhrases;
            string sens = r.TryGetProperty("sensitivity", out var sEl) && sEl.ValueKind == JsonValueKind.String ? (sEl.GetString() ?? cfg.Recorder.VoiceSensitivity) : cfg.Recorder.VoiceSensitivity;
            string? matched = VoiceTriggerService.MatchAnyPhrase(heard, phrases, sens);
            res.Json(new { ok = true, matched_phrase = matched, triggered = matched != null });
            return true;
        }

        return false;
    }
}
