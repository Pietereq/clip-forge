using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: app updates.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> UpdateRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/update/check")
        {
            var upd = await UpdateService.CheckForUpdatesAsync();
            if (upd.update_available) Broadcast(new { type = "update_available", update = upd });
            res.Json(upd);
            return true;
        }

        if (method == "POST" && path == "/api/update/install")
        {
            var upd = UpdateService.LastResult ?? await UpdateService.CheckForUpdatesAsync();
            if (string.IsNullOrEmpty(upd.download_url))
            {
                res.StatusCode = 400;
                res.Json(new { detail = "Brak pliku instalatora w najnowszym wydaniu GitHub" });
                return true;
            }
            // The installer closes the app, which would cut a recording or an export short
            if (Recorder.IsRecording) { res.Fail(409, "Trwa nagrywanie. Zatrzymaj je i spróbuj ponownie."); return true; }
            if (Jobs.HasActive) { res.Fail(409, "Trwa eksport. Poczekaj na koniec albo go anuluj."); return true; }
            string setupPath = await UpdateService.DownloadInstallerAsync(
                upd,
                pct => Broadcast(new { type = "update_progress", percent = pct })
            );
            res.Json(new { ok = true, installer_path = setupPath });
            _ = Task.Run(async () =>
            {
                await Task.Delay(350);
                UpdateService.LaunchInstallerAndExit(setupPath);
            });
            return true;
        }

        return false;
    }
}
