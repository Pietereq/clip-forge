using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: disk usage.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> StorageRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/storage/status")
        {
            var cfg = ConfigStore.Load();
            var st = Scanner.GetStorageQuotaStatus(cfg.StorageQuotaGb, cfg.RecordingsDir);
            res.Json(st);
            return true;
        }

        if (method == "GET" && path == "/api/cache/stats")
        {
            var cfg = ConfigStore.Load();
            var stats = MediaEngine.GetDiskUsageBreakdown(cfg.RecordingsDir, cfg.ExportDir);
            res.Json(stats);
            return true;
        }

        if (method == "POST" && path == "/api/cache/clear")
        {
            long freed = MediaEngine.ClearSafeCache(!Recorder.IsActive);
            var cfg = ConfigStore.Load();
            var stats = MediaEngine.GetDiskUsageBreakdown(cfg.RecordingsDir, cfg.ExportDir);
            res.Json(new { ok = true, freed_bytes = freed, freed_mb = Math.Round(freed / (1024.0 * 1024.0), 2), stats });
            return true;
        }

        return false;
    }
}
