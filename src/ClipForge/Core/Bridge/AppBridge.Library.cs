using System.IO;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>Routes: library and watched folders.</summary>
public sealed partial class AppBridge
{
    private async Task<bool> LibraryRoutes(BridgeRequest req, BridgeResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/library")
        {
            res.Json(Scanner.Snapshot());
            return true;
        }

        if (method == "POST" && path == "/api/rescan")
        {
            Catalog.Refresh();
            var snap = Scanner.Scan();
            Broadcast(new { type = "library_updated" });
            res.Json(snap);
            return true;
        }

        if (method == "POST" && path == "/api/folders/pick")
        {
            string? chosen = Win32Helpers.PickFolderDialog();
            if (string.IsNullOrEmpty(chosen)) { res.Json(new { ok = false, cancelled = true }); return true; }
            string full = Path.GetFullPath(chosen);
            var cfg = ConfigStore.Load();
            if (!cfg.WatchFolders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase)))
            {
                cfg = ConfigStore.Update(c => c.WatchFolders.Add(full));
                Scanner.StartWatching();
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
            }
            res.Json(new { ok = true, path = full, watch_folders = cfg.WatchFolders });
            return true;
        }

        if (method == "POST" && path == "/api/folders/remove")
        {
            using var doc = req.ReadJson();
            string target = doc.RootElement.GetProperty("path").GetString() ?? "";
            var cfg = ConfigStore.Update(c =>
            {
                c.WatchFolders.RemoveAll(f => string.Equals(f, target, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(target) && !c.DismissedWatchFolders.Contains(target, StringComparer.OrdinalIgnoreCase))
                    c.DismissedWatchFolders.Add(target);
            });
            Scanner.StartWatching();
            Scanner.Scan();
            Broadcast(new { type = "library_updated" });
            res.Json(new { ok = true, watch_folders = cfg.WatchFolders });
            return true;
        }

        if (method == "POST" && path == "/api/folders/auto-detect")
        {
            var added = new List<string>();
            var cfg = ConfigStore.Update(c =>
            {
                added = ConfigStore.MergeExternalFolders(c, ignoreDismissed: true);
                c.DismissedWatchFolders.RemoveAll(d => added.Contains(d, StringComparer.OrdinalIgnoreCase));
            });
            if (added.Count > 0)
            {
                Scanner.StartWatching();
                Scanner.Scan();
                Broadcast(new { type = "library_updated" });
            }
            res.Json(new { ok = true, added, detected = ConfigStore.DetectExternalClipFolders(), watch_folders = cfg.WatchFolders });
            return true;
        }

        if (method == "POST" && path == "/api/user-folders")
        {
            using var doc = req.ReadJson();
            string name = doc.RootElement.GetProperty("name").GetString() ?? "";
            string color = doc.RootElement.TryGetProperty("color", out var c) ? c.GetString() ?? "#14b8a6" : "#14b8a6";
            var f = Db.CreateFolder(name, color);
            Broadcast(new { type = "library_updated" });
            res.Json(new { ok = true, folder = f, folders = Db.ListFolders() });
            return true;
        }

        if (method == "DELETE" && path.StartsWith("/api/user-folders/"))
        {
            string fid = Uri.UnescapeDataString(path[18..]);
            Db.DeleteFolder(fid);
            Scanner.Scan();
            Broadcast(new { type = "library_updated" });
            res.Json(new { ok = true, folders = Db.ListFolders() });
            return true;
        }

        return false;
    }
}
