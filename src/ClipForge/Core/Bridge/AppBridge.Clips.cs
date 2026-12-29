using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: single clips: media, covers, metadata.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> ClipsRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "DELETE" && path.StartsWith("/api/clips/") && !path.EndsWith("/meta"))
        {
            string cid = Uri.UnescapeDataString(path[11..]);
            var clip = Scanner.GetClip(cid);
            if (clip == null) { res.NotFound(); return true; }
            bool moved = Win32Helpers.MoveToRecycleBin(clip.path);
            if (!moved) { res.StatusCode = 500; res.Json(new { detail = "Nie udało się przenieść pliku do Kosza" }); return true; }
            Scanner.Scan();
            Broadcast(new { type = "library_updated" });
            res.Json(new { ok = true, deleted_id = cid });
            return true;
        }

        if (method == "PATCH" && path.StartsWith("/api/clips/") && path.EndsWith("/meta"))
        {
            string cid = path[11..^5];
            if (Scanner.GetClip(cid) == null) { res.NotFound(); return true; }
            using var doc = req.ReadJson();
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
            res.Json(new { ok = true, meta = updated, library = snap });
            return true;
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
                    await res.FileAsync(fp, ctype);
                    return true;
                }
            }
            res.NotFound(); return true;
        }

        // Clip Media Endpoints: /api/clips/{id}/thumb | stream | audio/{idx} | peaks/{idx}
        if (method == "GET" && path.StartsWith("/api/clips/"))
        {
            var parts = path[11..].Split('/');
            if (parts.Length >= 2)
            {
                var clip = Scanner.GetClip(parts[0]);
                if (clip == null) { res.NotFound(); return true; }

                if (parts[1] == "thumb")
                {
                    string? thumb = MediaEngine.EnsureThumbnail(clip.path, clip.id, clip.duration);
                    if (thumb != null && File.Exists(thumb))
                    {
                        res.Headers["Cache-Control"] = "public, max-age=3600";
                        await res.FileAsync(thumb, "image/jpeg");
                        return true;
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
                    await res.FileRangeAsync(clip.path, ct, req.Range);
                    return true;
                }
                else if (parts[1] == "audio" && parts.Length == 3 && int.TryParse(parts[2], out int aIdx))
                {
                    string? tp = MediaEngine.EnsureAudioTrack(clip.path, clip.id, aIdx);
                    if (tp != null && File.Exists(tp))
                    {
                        string act = tp.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ? "audio/webm" : "audio/mp4";
                        await res.FileRangeAsync(tp, act, req.Range);
                        return true;
                    }
                }
                else if (parts[1] == "peaks" && parts.Length == 3 && int.TryParse(parts[2], out int pIdx))
                {
                    var peaks = MediaEngine.EnsureAudioPeaks(clip.path, clip.id, pIdx, 260);
                    res.Json(new { index = pIdx, peaks });
                    return true;
                }
            }
            res.NotFound(); return true;
        }

        // Extract frame PNG -> copy directly to Windows Clipboard (Ctrl+V!)
        if (method == "POST" && path.StartsWith("/api/clips/") && path.EndsWith("/frame"))
        {
            string cid = Uri.UnescapeDataString(path[11..^6]);
            var clip = Scanner.GetClip(cid);
            if (clip == null) { res.NotFound(); return true; }
            using var doc = req.ReadJson();
            var r = doc.RootElement;
            double t = r.TryGetProperty("time", out var te) ? te.GetDouble() : 0.0;
            string ar = r.TryGetProperty("aspect_ratio", out var are) ? are.GetString() ?? "original" : "original";
            double cx = r.TryGetProperty("crop_x", out var cxe) ? cxe.GetDouble() : 0.5;
            string? png = MediaEngine.ExtractFramePng(clip.path, t, ar, cx, clip.width, clip.height);
            if (png == null) { res.StatusCode = 500; res.Json(new { detail = "Nie udało się wyodrębnić klatki PNG" }); return true; }
            bool copied = Win32Helpers.CopyImageToClipboard(png);
            res.Json(new { ok = true, path = png, copied });
            return true;
        }

        // Bulk actions (Delete / Move to Folder / Merge compilation)
        if (method == "POST" && path == "/api/clips/bulk-delete")
        {
            using var doc = req.ReadJson();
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
            res.Json(new { ok = true, deleted });
            return true;
        }

        if (method == "POST" && path == "/api/clips/bulk-meta")
        {
            using var doc = req.ReadJson();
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
            res.Json(new { ok = true, updated = ids.Count });
            return true;
        }

        return false;
    }
}
