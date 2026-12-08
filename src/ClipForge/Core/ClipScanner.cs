using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipForge.Core;

public sealed class ClipInfo
{
    public string id { get; set; } = "";
    public string path { get; set; } = "";
    public string filename { get; set; } = "";
    public string title { get; set; } = "";
    public string original_title { get; set; } = "";
    public string description { get; set; } = "";
    public bool favorite { get; set; }
    public string? folder_id { get; set; }
    public string game_id { get; set; } = "";
    public string game_name { get; set; } = "";
    public string? steam_appid { get; set; }
    public string source { get; set; } = "";
    public long size { get; set; }
    public double mtime { get; set; }
    public double duration { get; set; }
    public int width { get; set; }
    public int height { get; set; }
    public double fps { get; set; }
    public string vcodec { get; set; } = "";
    public bool has_audio { get; set; }
    public List<AudioTrackInfo> audio_tracks { get; set; } = new();
    public int bitrate_kbps { get; set; }
    public List<double> markers { get; set; } = new();
}

public sealed class GameGroup
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string? steam_appid { get; set; }
    public bool has_portrait { get; set; }
    public bool has_header { get; set; }
    public bool has_hero { get; set; }
    public string? CoverPortraitPath { get; set; }
    public string? CoverHeaderPath { get; set; }
    public string? CoverHeroPath { get; set; }
    public int clip_count { get; set; }
    public long total_size { get; set; }
    public double latest_mtime { get; set; }
}

public sealed class ClipScanner : IDisposable
{
    private static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "videos", "captures", "clips", "recordings", "obs", "shadowplay",
        "desktop", "steelseries moments", "medal", "medal.tv", "medaltv", "medalclips",
        "gamerecordings", "movies", "exports", "downloads"
    };

    private readonly GameCatalog _catalog;
    private readonly LibraryDb _db;
    private readonly Action _onUpdated;
    private readonly Action<ClipInfo> _onNewClip;

    private readonly object _lock = new();
    private Dictionary<string, ClipInfo> _clips = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, GameGroup> _games = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = new();
    private System.Threading.Timer? _debounce;
    private bool _initialDone;
    private double _lastScanTs;

    public ClipScanner(GameCatalog catalog, LibraryDb db, Action onUpdated, Action<ClipInfo> onNewClip)
    {
        _catalog = catalog;
        _db = db;
        _onUpdated = onUpdated;
        _onNewClip = onNewClip;
    }

    public void StartWatching()
    {
        StopWatching();
        var cfg = ConfigStore.Load();
        foreach (var folder in cfg.WatchFolders)
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                var w = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler onEv = (_, e) =>
                {
                    if (AppPaths.VideoExtensions.Contains(Path.GetExtension(e.FullPath)))
                        ScheduleRescan();
                };
                w.Created += onEv;
                w.Deleted += onEv;
                w.Renamed += (_, e) =>
                {
                    if (AppPaths.VideoExtensions.Contains(Path.GetExtension(e.FullPath)))
                        ScheduleRescan();
                };
                _watchers.Add(w);
            }
            catch { }
        }
    }

    public void StopWatching()
    {
        foreach (var w in _watchers) { try { w.Dispose(); } catch { } }
        _watchers.Clear();
    }

    public void ScheduleRescan()
    {
        lock (_lock)
        {
            _debounce?.Dispose();
            _debounce = new System.Threading.Timer(_ => RescanAndNotify(), null, 1600, Timeout.Infinite);
        }
    }

    private void RescanAndNotify()
    {
        HashSet<string> prev;
        lock (_lock) prev = new HashSet<string>(_clips.Keys, StringComparer.OrdinalIgnoreCase);

        Scan();

        if (_initialDone)
        {
            List<ClipInfo> added;
            lock (_lock)
                added = _clips.Values.Where(c => !prev.Contains(c.id)).OrderByDescending(c => c.mtime).ToList();

            foreach (var c in added.Take(2))
            {
                try { _onNewClip(c); } catch { }
            }
        }
        try { _onUpdated(); } catch { }
    }

    public object Scan()
    {
        var cfg = ConfigStore.Load();
        var watchRoots = cfg.WatchFolders.Where(Directory.Exists).Select(Path.GetFullPath).ToList();
        string exportDirFull = Path.GetFullPath(cfg.ExportDir);
        var dbMeta = _db.GetAllClipMeta();

        var found = new List<FileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in watchRoots)
        {
            CollectVideos(root, exportDirFull, seen, found);
        }

        found.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));

        // Unlimited practical cap (supports multi-year libraries smoothly via cached ffprobe metadata)
        var topFiles = found.Take(10000).ToList();
        var probed = new System.Collections.Concurrent.ConcurrentDictionary<string, VideoMeta>();
        Parallel.ForEach(topFiles, new ParallelOptions { MaxDegreeOfParallelism = 8 }, fi =>
        {
            var m = MediaEngine.ProbeVideo(fi.FullName, saveImmediately: false);
            if (m != null) probed[fi.FullName] = m;
        });
        MediaEngine.FlushMetaCache();

        var newClips = new Dictionary<string, ClipInfo>(StringComparer.OrdinalIgnoreCase);
        var newGames = new Dictionary<string, GameGroup>(StringComparer.OrdinalIgnoreCase);

        foreach (var fi in topFiles)
        {
            string cid = MediaEngine.ClipIdForPath(fi.FullName);
            if (!probed.TryGetValue(fi.FullName, out var meta)) continue;

            dbMeta.TryGetValue(cid, out var um);
            string gameName;
            CatalogGame? cg;
            if (!string.IsNullOrWhiteSpace(um?.game_override))
            {
                cg = _catalog.MatchGame(um.game_override);
                gameName = cg?.Name ?? um.game_override;
            }
            else
            {
                (gameName, cg) = InferGame(fi.FullName, watchRoots);
            }

            string origTitle = CleanTitle(fi.FullName, gameName);
            string displayTitle = !string.IsNullOrWhiteSpace(um?.custom_title) ? um.custom_title : origTitle;
            string gid = GameSlug(gameName);

            var clip = new ClipInfo
            {
                id = cid,
                path = fi.FullName,
                filename = fi.Name,
                title = displayTitle,
                original_title = origTitle,
                description = um?.description ?? "",
                favorite = um?.favorite ?? false,
                folder_id = um?.folder_id,
                game_id = gid,
                game_name = gameName,
                steam_appid = cg?.AppId,
                source = DetectSource(fi.FullName),
                size = meta.size,
                mtime = meta.mtime,
                duration = meta.duration,
                width = meta.width,
                height = meta.height,
                fps = meta.fps,
                vcodec = meta.vcodec,
                has_audio = meta.has_audio,
                audio_tracks = meta.audio_tracks,
                bitrate_kbps = meta.bitrate_kbps,
                markers = um?.markers ?? new List<double>()
            };
            newClips[cid] = clip;

            if (!newGames.TryGetValue(gid, out var g))
            {
                bool isSteamNumeric = !string.IsNullOrEmpty(cg?.AppId) && cg.AppId.All(char.IsDigit);
                g = new GameGroup
                {
                    id = gid,
                    name = gameName,
                    steam_appid = cg?.AppId,
                    has_portrait = cg?.CoverPortrait != null || isSteamNumeric,
                    has_header = cg?.CoverHeader != null || isSteamNumeric,
                    has_hero = cg?.CoverHero != null || isSteamNumeric,
                    CoverPortraitPath = cg?.CoverPortrait,
                    CoverHeaderPath = cg?.CoverHeader,
                    CoverHeroPath = cg?.CoverHero
                };
                newGames[gid] = g;
            }
            g.clip_count++;
            g.total_size += clip.size;
            if (clip.mtime > g.latest_mtime) g.latest_mtime = clip.mtime;
        }

        lock (_lock)
        {
            _clips = newClips;
            _games = newGames;
            _lastScanTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            _initialDone = true;
        }

        // Background-resolve uninstalled Steam games (e.g. Garry's Mod, Witcher 3, Schedule I)
        // to their Steam AppID -> immediately pulls local librarycache covers and refreshes UI!
        var unmatchedGames = newGames.Values
            .Where(g => string.IsNullOrEmpty(g.steam_appid) || !g.steam_appid.All(char.IsDigit))
            .Select(g => (g.id, g.name))
            .ToList();

        if (unmatchedGames.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                int anyResolved = 0;
                await Parallel.ForEachAsync(unmatchedGames, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (item, _) =>
                {
                    var (gid, gname) = item;
                    var resolved = await _catalog.ResolveUnmatchedSteamGameAsync(gname);
                    if (resolved == null) return;
                    lock (_lock)
                    {
                        if (_games.TryGetValue(gid, out var grp))
                        {
                            grp.steam_appid = resolved.AppId;
                            grp.CoverPortraitPath = resolved.CoverPortrait;
                            grp.CoverHeaderPath = resolved.CoverHeader;
                            grp.CoverHeroPath = resolved.CoverHero;
                            grp.has_portrait = true;
                            grp.has_header = true;
                            grp.has_hero = true;
                            Interlocked.Exchange(ref anyResolved, 1);
                        }
                    }
                });
                if (anyResolved != 0)
                {
                    try { _onUpdated(); } catch { }
                }
            });
        }

        return Snapshot();
    }

    private static void CollectVideos(string dir, string exportDirFull, HashSet<string> seen, List<FileInfo> found)
    {
        try
        {
            if (string.Equals(Path.GetFullPath(dir), exportDirFull, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(file);
                if (!AppPaths.VideoExtensions.Contains(ext)) continue;
                string name = Path.GetFileName(file);
                if (name.StartsWith('.') || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    continue;
                string full = Path.GetFullPath(file);
                if (!seen.Add(full)) continue;
                try
                {
                    var fi = new FileInfo(full);
                    if (fi.Length > 16384) found.Add(fi);
                }
                catch { }
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                string dn = Path.GetFileName(sub).ToLowerInvariant();
                if (dn.StartsWith('.') || dn is "$recycle.bin" or "system volume information" or "cache" or "thumbs" or "thumbnails" or "replay_buffer" or "editor" or "temp" or "overlays")
                    continue;
                CollectVideos(sub, exportDirFull, seen, found);
            }
        }
        catch { }
    }

    private (string Name, CatalogGame? Game) InferGame(string fullPath, List<string> watchRoots)
    {
        string stem = Path.GetFileNameWithoutExtension(fullPath);
        string parent = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? "");

        foreach (var part in new[] { stem, parent })
        {
            var m = Regex.Match(part, @"^(?:appid|clip|bg)_(\d+)_", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var cg = _catalog.GetByAppId(m.Groups[1].Value);
                if (cg != null) return (cg.Name, cg);
                return ($"Steam App {m.Groups[1].Value}", null);
            }
        }

        string fileCand = "";
        // Medal.tv clip naming: MedalTVCounterStrike220260412193022.mp4 or MedalTVValorant20250314182210-tr-edit.mp4
        var mMedal = Regex.Match(stem, @"^MedalTV([A-Za-z0-9 _\-]+?)(?:20\d{12})(?:[-_].*)?$", RegexOptions.IgnoreCase);
        if (mMedal.Success)
        {
            string mc = mMedal.Groups[1].Value.Trim(' ', '_', '-', '.');
            if (!string.IsNullOrEmpty(mc)) fileCand = SplitCamel(mc);
        }
        else
        {
            var mp = Regex.Match(stem, @"^(.+?)[\s_\-]+(?:Replay[\s_\-]+)?(?:\d{4}[.\-]\d{2}[.\-]\d{2}[\s_\-]+\d{2}[.\-]\d{2}[.\-]\d{2}|\d{8}[_\-]\d{6})");
            if (mp.Success)
            {
                string c = mp.Groups[1].Value.Trim(' ', '_', '-', '.');
                if (!string.IsNullOrEmpty(c) && c.ToLowerInvariant() is not ("replay" or "clip" or "clipforge" or "recording" or "video" or "desktop" or "screen" or "medal" or "medaltv"))
                    fileCand = c;
            }
        }

        string folderCand = "";
        foreach (var root in watchRoots)
        {
            if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string rel = Path.GetRelativePath(root, fullPath);
                var parts = rel.Split(Path.DirectorySeparatorChar);
                if (parts.Length >= 2)
                {
                    for (int i = parts.Length - 2; i >= 0; i--)
                    {
                        if (!GenericFolders.Contains(parts[i])) { folderCand = parts[i]; break; }
                    }
                }
                break;
            }
        }
        if (string.IsNullOrEmpty(folderCand) && !GenericFolders.Contains(parent)) folderCand = parent;

        foreach (var cand in new[] { folderCand, fileCand })
        {
            if (string.IsNullOrWhiteSpace(cand)) continue;
            var cg = _catalog.MatchGame(cand);
            if (cg != null) return (cg.Name, cg);
        }

        if (!string.IsNullOrEmpty(folderCand)) return (SplitCamel(folderCand), null);
        if (!string.IsNullOrEmpty(fileCand))
        {
            if (fileCand.Equals("DESKTOPCAPTURE", StringComparison.OrdinalIgnoreCase))
                return ("Pulpit / Ekran", null);
            return (SplitCamel(fileCand), null);
        }

        string src = DetectSource(fullPath);
        return src switch
        {
            "Clip Forge" => ("Nagrania Clip Forge", null),
            "SteelSeries" => ("SteelSeries Moments", null),
            "Medal" => ("Medal.tv", null),
            "OBS" => ("OBS / Nagrania", null),
            _ => ("Inne nagrania", null)
        };
    }

    private static string DetectSource(string fullPath)
    {
        string low = fullPath.ToLowerInvariant();
        string name = Path.GetFileName(fullPath);
        if (string.Equals(Path.GetDirectoryName(fullPath), Path.GetFullPath(AppPaths.RecordingsDir), StringComparison.OrdinalIgnoreCase))
            return "Clip Forge";
        if (low.Contains("steelseries") || Regex.IsMatch(name, @"^appid_\d+__", RegexOptions.IgnoreCase))
            return "SteelSeries";
        if (low.Contains(@"\medal\") || low.Contains(@"\medalclips\") || low.Contains("medaltv") || name.StartsWith("MedalTV", StringComparison.OrdinalIgnoreCase))
            return "Medal";
        if (low.Contains("gamerecordings") || Regex.IsMatch(name, @"^(clip|bg)_\d+_", RegexOptions.IgnoreCase))
            return "Steam";
        if (Regex.IsMatch(name, @"\d{4}\.\d{2}\.\d{2}\s*-\s*\d{2}\.\d{2}\.\d{2}"))
            return "ShadowPlay";
        if (Regex.IsMatch(name, @"^\d{4}-\d{2}-\d{2}[\s_]\d{2}-\d{2}-\d{2}"))
            return "OBS";
        return "Lokalny";
    }

    private static string CleanTitle(string fullPath, string gameName)
    {
        string stem = Regex.Replace(Path.GetFileNameWithoutExtension(fullPath), @"\.DVR$", "", RegexOptions.IgnoreCase);
        var m = Regex.Match(stem, @"^appid_\d+__(\d{4}-\d{2}-\d{2})__(\d{2})-(\d{2})-(\d{2})", RegexOptions.IgnoreCase);
        if (m.Success) return $"{gameName} — {m.Groups[1].Value} {m.Groups[2].Value}:{m.Groups[3].Value}";
        var m2 = Regex.Match(stem, @"^(.+?)__(\d{4}-\d{2}-\d{2})__(\d{2})-(\d{2})-(\d{2})");
        if (m2.Success) return $"{gameName} — {m2.Groups[2].Value} {m2.Groups[3].Value}:{m2.Groups[4].Value}";
        var mMedal = Regex.Match(stem, @"^MedalTV.+?(20\d{2})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})", RegexOptions.IgnoreCase);
        if (mMedal.Success) return $"{gameName} — {mMedal.Groups[1].Value}-{mMedal.Groups[2].Value}-{mMedal.Groups[3].Value} {mMedal.Groups[4].Value}:{mMedal.Groups[5].Value}";
        return stem;
    }

    private static string SplitCamel(string s)
    {
        // Preserve intentional CamelCase tokens in hyphenated names (e.g. PowerWash-Simulator, GeoGuessr-Steam-Edition, tModLoader)
        if (s.Contains('-') || s.Contains('_'))
        {
            s = Regex.Replace(s, @"[_\-]+", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }
        // Keep known single-word stylized names intact
        if (s.Equals("tModLoader", StringComparison.OrdinalIgnoreCase)) return "tModLoader";
        s = Regex.Replace(s, @"([a-z])([A-Z])", "$1 $2");
        s = Regex.Replace(s, @"([A-Za-z])(\d)", "$1 $2");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string GameSlug(string name)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant().Trim()));
        return Convert.ToHexString(hash).ToLowerInvariant()[..12];
    }

    public ClipInfo? GetClip(string id) { lock (_lock) return _clips.TryGetValue(id, out var c) ? c : null; }
    public GameGroup? GetGame(string id) { lock (_lock) return _games.TryGetValue(id, out var g) ? g : null; }

    public int EnforceStorageQuota(int quotaGb, string recordingsDir)
    {
        if (quotaGb <= 0 || !Directory.Exists(recordingsDir)) return 0;
        long maxBytes = quotaGb * 1024L * 1024L * 1024L;
        var dbMeta = _db.GetAllClipMeta();

        var files = Directory.EnumerateFiles(recordingsDir)
            .Where(f => AppPaths.VideoExtensions.Contains(Path.GetExtension(f)))
            .Select(f => { try { return new FileInfo(f); } catch { return null; } })
            .Where(fi => fi != null)
            .Cast<FileInfo>()
            .OrderBy(fi => fi.LastWriteTimeUtc) // oldest first
            .ToList();

        long total = files.Sum(f => f.Length);
        int removed = 0;
        foreach (var fi in files)
        {
            if (total <= maxBytes) break;
            string cid = MediaEngine.ClipIdForPath(fi.FullName);
            if (dbMeta.TryGetValue(cid, out var um) && um.favorite) continue; // never auto-delete favorites!
            if (Win32Helpers.MoveToRecycleBin(fi.FullName))
            {
                total -= fi.Length;
                removed++;
            }
        }
        return removed;
    }

    public object GetStorageQuotaStatus(int quotaGb, string recordingsDir)
    {
        long quotaBytes = quotaGb > 0 ? quotaGb * 1024L * 1024L * 1024L : 0;
        long totalBytes = 0;
        var suggestions = new List<object>();

        List<ClipInfo> allClips;
        lock (_lock) allClips = _clips.Values.ToList();

        // Include watched clips (preferring recordingsDir if it has clips, otherwise all clips in library)
        string recNorm = !string.IsNullOrWhiteSpace(recordingsDir) ? Path.GetFullPath(recordingsDir) : "";
        var scoped = allClips.Where(c => !string.IsNullOrEmpty(recNorm) &&
            Path.GetFullPath(c.path).StartsWith(recNorm, StringComparison.OrdinalIgnoreCase)).ToList();
        if (scoped.Count == 0) scoped = allClips;

        totalBytes = scoped.Sum(c => c.size);
        bool exceeded = quotaBytes > 0 && totalBytes > quotaBytes;
        long overBytes = exceeded ? totalBytes - quotaBytes : 0;

        if (exceeded)
        {
            long acc = 0;
            // Suggest oldest non-favorite clips until we free enough to sit comfortably 10% below quota
            long targetFree = overBytes + Math.Min(quotaBytes / 10, 2L * 1024 * 1024 * 1024);
            foreach (var c in scoped.Where(x => !x.favorite).OrderBy(x => x.mtime))
            {
                suggestions.Add(new
                {
                    c.id, c.title, c.game_name, c.mtime, c.duration, c.size, c.path
                });
                acc += c.size;
                if (acc >= targetFree && suggestions.Count >= 3) break;
                if (suggestions.Count >= 40) break;
            }
        }

        return new
        {
            quota_gb = quotaGb,
            quota_bytes = quotaBytes,
            total_bytes = totalBytes,
            exceeded,
            over_bytes = overBytes,
            suggestions
        };
    }

    public object Snapshot()
    {
        lock (_lock)
        {
            var games = _games.Values
                .OrderByDescending(g => g.latest_mtime)
                .Select(g => new
                {
                    g.id, g.name, g.steam_appid, g.has_portrait, g.has_header, g.has_hero,
                    g.clip_count, g.total_size, g.latest_mtime
                }).ToList();
            var clips = _clips.Values.OrderByDescending(c => c.mtime).ToList();
            return new
            {
                games,
                clips,
                folders = _db.ListFolders(),
                history = _db.ListExports(),
                steam_games = _catalog.ListAll(),
                total_clips = clips.Count,
                total_games = games.Count,
                favorites_count = clips.Count(c => c.favorite),
                scanned_at = _lastScanTs
            };
        }
    }

    public void Dispose()
    {
        _debounce?.Dispose();
        StopWatching();
    }
}
