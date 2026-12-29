using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: sharing and clipboard.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> ShareRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "POST" && path == "/api/share/upload")
        {
            using var doc = req.ReadJson();
            var r = doc.RootElement;
            string target = r.TryGetProperty("target", out var tEl) ? (tEl.GetString() ?? "catbox").ToLowerInvariant() : "catbox";
            string filePath = r.TryGetProperty("path", out var pEl) && pEl.ValueKind == JsonValueKind.String ? (pEl.GetString() ?? "") : "";
            string gameName = r.TryGetProperty("game_name", out var gEl) && gEl.ValueKind == JsonValueKind.String ? (gEl.GetString() ?? "Clip Forge") : "Clip Forge";
            string title = r.TryGetProperty("title", out var tiEl) && tiEl.ValueKind == JsonValueKind.String ? (tiEl.GetString() ?? "") : "";

            if (string.IsNullOrWhiteSpace(filePath) && r.TryGetProperty("clip_id", out var cidEl) && cidEl.ValueKind == JsonValueKind.String)
            {
                var clip = Scanner.GetClip(cidEl.GetString() ?? "");
                if (clip == null) { res.StatusCode = 404; res.Json(new { detail = "Klip nie istnieje" }); return true; }
                filePath = clip.path;
                if (string.IsNullOrWhiteSpace(title)) title = clip.title;
                gameName = clip.game_name;
            }

            string? allowed = AllowedFile(filePath);
            if (allowed == null) { res.Fail(400, "Można wysłać tylko klipy z biblioteki i pliki wyeksportowane przez Clip Forge"); return true; }
            filePath = allowed;
            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(filePath);

            var cfg = ConfigStore.Load();
            if (target == "webhook")
            {
                string? fallbackUrl = await ShareService.SendToDiscordWebhookAsync(filePath, cfg.DiscordWebhookUrl, gameName, title, cfg.CatboxUserHash);
                res.Json(new { ok = true, target = "webhook", url = fallbackUrl, used_catbox = !string.IsNullOrEmpty(fallbackUrl) });
                return true;
            }
            else
            {
                string url = await ShareService.UploadToCatboxAsync(filePath, cfg.CatboxUserHash);
                bool copied = Win32Helpers.CopyTextToClipboard(url);
                res.Json(new { ok = true, target = "catbox", url, copied });
                return true;
            }
        }

        if (method == "POST" && path == "/api/clipboard/copy")
        {
            using var doc = req.ReadJson();
            string? fp = AllowedFile(doc.RootElement.GetProperty("path").GetString());
            if (fp == null) { res.Fail(400, "Tego pliku już nie ma albo nie należy do biblioteki"); return true; }
            bool ok = Win32Helpers.CopyFileToClipboard(fp);
            res.Json(new { ok, path = fp });
            return true;
        }

        if (method == "POST" && path == "/api/explorer/reveal")
        {
            using var doc = req.ReadJson();
            string? fp = AllowedFile(doc.RootElement.GetProperty("path").GetString());
            if (fp == null) { res.Fail(400, "Tego pliku już nie ma albo nie należy do biblioteki"); return true; }
            bool ok = Win32Helpers.RevealInExplorer(fp);
            res.Json(new { ok });
            return true;
        }

        return false;
    }
}
