using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: recording and Replay.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> RecorderRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        // Recorder Sources with Live Window & Monitor Thumbnails (Screenshot 1!)
        if (method == "GET" && path == "/api/recorder/sources")
        {
            bool previews = req.Query.GetValueOrDefault("previews") != "0";
            var monitors = WindowPreviewer.CaptureMonitors(previews);
            var windows = WindowPreviewer.CaptureWindows(previews, 16);
            var apps = WasapiEngine.ListAudioApps(excludeSystemNoise: true);
            var mics = WasapiEngine.ListMicrophones();
            var cfg = ConfigStore.Load();
            res.Json(new
            {
                monitors,
                windows,
                audio_apps = apps,
                microphones = mics,
                config = cfg.Recorder,
                state = Recorder.Status()
            });
            return true;
        }

        if (method == "POST" && path == "/api/recorder/start")
        {
            using var doc = req.ReadJson();
            var r = doc.RootElement;
            string mode = Text(r, "mode", "replay") == "recording" ? "recording" : "replay";
            var manualApps = new List<AudioAppItem>();

            if (r.TryGetProperty("settings", out var sEl) && sEl.ValueKind == JsonValueKind.Object)
            {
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
            bool hotkeys = false;
            var cfg = ConfigStore.Update(c =>
            {
                if (!r.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Object) return;
                string Keys() => $"{c.Recorder.Hotkey}|{c.Recorder.SecondaryHotkey}|{c.Recorder.MarkerHotkey}";
                string before = Keys();
                ApplyRecorderPatch(c.Recorder, s);
                hotkeys = Keys() != before;
            });
            if (hotkeys) OnHotkeysChanged?.Invoke(cfg.Recorder);
            var st = Recorder.Start(mode, cfg.Recorder, manualApps);
            res.Json(new { ok = true, state = st });
            return true;
        }

        if (method == "POST" && path == "/api/recorder/save-replay")
        {
            using var doc = req.ReadJson();
            int? customSecs = OptionalInt(doc.RootElement, "custom_seconds");
            var (outPath, fileName) = Recorder.SaveReplayClip(customSecs);
            res.Json(new { ok = true, path = outPath, filename = fileName });
            return true;
        }

        if (method == "POST" && path == "/api/recorder/stop")
        {
            var st = Recorder.Stop();
            res.Json(new { ok = true, state = st });
            return true;
        }

        if (method == "POST" && path == "/api/recorder/marker")
        {
            int count = Recorder.AddMarker();
            res.Json(new { ok = count > 0, markers_count = count });
            return true;
        }

        if (method == "POST" && path == "/api/recorder/pick-buffer-dir")
        {
            var cfg = ConfigStore.Load();
            string? picked = Win32Helpers.PickFolderDialog(string.IsNullOrWhiteSpace(cfg.Recorder.DiskBufferDir) ? AppPaths.BufferDir : cfg.Recorder.DiskBufferDir);
            if (!string.IsNullOrWhiteSpace(picked))
            {
                ConfigStore.Update(c => c.Recorder.DiskBufferDir = picked);
                res.Json(new { ok = true, path = picked });
            }
            else res.Json(new { ok = false });
            return true;
        }

        return false;
    }
}
