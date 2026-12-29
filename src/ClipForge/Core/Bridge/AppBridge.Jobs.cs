using System.Diagnostics;
using System.IO;

namespace ClipForge.Core;

/// <summary>Routes: the export queue, the game list and diagnostics.</summary>
public sealed partial class AppBridge
{
    private Task<bool> JobRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/jobs")
        {
            res.Json(new { jobs = Jobs.Snapshot() });
            return Task.FromResult(true);
        }
        if (method == "POST" && path == "/api/jobs/clear")
        {
            Jobs.ClearFinished();
            res.Json(new { ok = true, jobs = Jobs.Snapshot() });
            return Task.FromResult(true);
        }
        if (method == "POST" && path.StartsWith("/api/jobs/", StringComparison.Ordinal) && path.EndsWith("/cancel", StringComparison.Ordinal))
        {
            res.Json(new { ok = Jobs.Cancel(path[10..^7]) });
            return Task.FromResult(true);
        }

        if (method == "GET" && path == "/api/diagnostics")
        {
            var cfg = ConfigStore.Load();
            using var me = Process.GetCurrentProcess();
            res.Json(new
            {
                app_version = UpdateService.CurrentVersion,
                windows = Environment.OSVersion.Version.ToString(),
                recorder = Recorder.Diagnostics(),
                encoders = EncoderCatalog.ListHardware(),
                encoder_preference = cfg.EncoderPreference,
                export_encoder = EncoderCatalog.Resolve(cfg.EncoderPreference, cfg.DefaultExportCodec).Label,
                memory_mb = Math.Round(me.PrivateMemorySize64 / 1048576.0),
                log_path = Log.FilePath,
                problems = Log.Recent()
            });
            return Task.FromResult(true);
        }
        if (method == "POST" && path == "/api/diagnostics/clear")
        {
            Log.ClearRecent();
            res.Json(new { ok = true });
            return Task.FromResult(true);
        }
        if (method == "POST" && path == "/api/diagnostics/open-log")
        {
            res.Json(new { ok = File.Exists(Log.FilePath) && Win32Helpers.RevealInExplorer(Log.FilePath) });
            return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }

    private Task<bool> GameRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/games")
        {
            var known = ConfigStore.Load().KnownGames;
            res.Json(new
            {
                games = known.OrderBy(k => k.Ignored).ThenByDescending(k => k.LastSeen),
                running = WindowPreviewer.CaptureWindows(withThumbnails: false, maxCount: 40)
                    .Where(w => !known.Any(k => string.Equals(k.Process, w.process, StringComparison.OrdinalIgnoreCase)))
                    .GroupBy(w => w.process, StringComparer.OrdinalIgnoreCase).Select(g => new { g.First().process, g.First().title })
            });
            return Task.FromResult(true);
        }
        if (method == "POST" && path == "/api/games")
        {
            using var doc = req.ReadJson();
            var r = doc.RootElement;
            string process = Text(r, "process", "").Trim();
            if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];
            if (process.Length == 0) { res.Fail(400, "Brak nazwy programu"); return Task.FromResult(true); }
            bool remove = Flag(r, "remove", false);
            string name = Text(r, "name", "").Trim();
            bool? ignored = r.TryGetProperty("ignored", out _) ? Flag(r, "ignored", false) : null;

            ConfigStore.Update(cfg =>
            {
                var k = cfg.KnownGames.FirstOrDefault(x => string.Equals(x.Process, process, StringComparison.OrdinalIgnoreCase));
                if (remove) { if (k != null) cfg.KnownGames.Remove(k); return; }
                if (k == null)
                {
                    k = new KnownGame { Process = process, Name = name.Length > 0 ? name : process, Source = "manual", LastSeen = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
                    cfg.KnownGames.Add(k);
                }
                else if (name.Length > 0 && name != k.Name)
                {
                    k.Name = name;
                    k.Source = "manual"; // a name typed by the user must not be replaced by the detected one
                }
                if (ignored.HasValue) k.Ignored = ignored.Value;
            });
            res.Json(new { ok = true });
            return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }
}
