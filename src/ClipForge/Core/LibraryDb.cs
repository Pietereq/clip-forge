using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ClipForge.Core;

public sealed class UserFolder
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string color { get; set; } = "#14b8a6";
    public double created_at { get; set; }
    public int clip_count { get; set; }
}

public sealed class ClipUserMeta
{
    public string custom_title { get; set; } = "";
    public string description { get; set; } = "";
    public bool favorite { get; set; }
    public string? folder_id { get; set; }
    public string game_override { get; set; } = "";
    public List<double> markers { get; set; } = new();
}

public sealed class ExportHistoryEntry
{
    public string id { get; set; } = "";
    public string clip_id { get; set; } = "";
    public string game_name { get; set; } = "";
    public string source_title { get; set; } = "";
    public string output_path { get; set; } = "";
    public string filename { get; set; } = "";
    public long size_bytes { get; set; }
    public double size_mb { get; set; }
    public double target_mb { get; set; }
    public string format { get; set; } = "mp4";
    public double duration { get; set; }
    public double elapsed_sec { get; set; }
    public string encoder { get; set; } = "";
    public string resolution { get; set; } = "";
    public int video_kbps { get; set; }
    public bool copied { get; set; }
    public double created_at { get; set; }
}

public sealed class LibraryDb
{
    private readonly object _lock = new();
    private readonly string _connStr;

    public LibraryDb()
    {
        _connStr = $"Data Source={AppPaths.DbFile}";
        InitSchema();
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connStr);
        c.Open();
        return c;
    }

    private void InitSchema()
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS user_folders (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    color TEXT DEFAULT '#14b8a6',
                    created_at REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS clip_meta (
                    clip_id TEXT PRIMARY KEY,
                    custom_title TEXT DEFAULT '',
                    description TEXT DEFAULT '',
                    favorite INTEGER DEFAULT 0,
                    folder_id TEXT DEFAULT NULL,
                    game_override TEXT DEFAULT '',
                    markers_json TEXT DEFAULT '[]',
                    updated_at REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS export_history (
                    id TEXT PRIMARY KEY,
                    clip_id TEXT,
                    game_name TEXT,
                    source_title TEXT,
                    output_path TEXT NOT NULL,
                    filename TEXT NOT NULL,
                    size_bytes INTEGER NOT NULL,
                    size_mb REAL NOT NULL,
                    target_mb REAL NOT NULL,
                    format TEXT DEFAULT 'mp4',
                    duration REAL NOT NULL,
                    elapsed_sec REAL NOT NULL,
                    encoder TEXT,
                    resolution TEXT,
                    video_kbps INTEGER,
                    copied INTEGER DEFAULT 0,
                    created_at REAL NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();

            // Safe migration for existing databases
            try
            {
                using var mig = conn.CreateCommand();
                mig.CommandText = "ALTER TABLE clip_meta ADD COLUMN markers_json TEXT DEFAULT '[]'";
                mig.ExecuteNonQuery();
            }
            catch (Exception ignored) { Log.Ignored(ignored); }
        }
    }

    public List<UserFolder> ListFolders()
    {
        lock (_lock)
        {
            var list = new List<UserFolder>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT f.id, f.name, f.color, f.created_at, COUNT(m.clip_id) AS clip_count
                FROM user_folders f
                LEFT JOIN clip_meta m ON m.folder_id = f.id
                GROUP BY f.id
                ORDER BY f.created_at ASC
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new UserFolder
                {
                    id = r.GetString(0),
                    name = r.GetString(1),
                    color = r.IsDBNull(2) ? "#14b8a6" : r.GetString(2),
                    created_at = r.GetDouble(3),
                    clip_count = r.GetInt32(4)
                });
            }
            return list;
        }
    }

    public UserFolder CreateFolder(string name, string color = "#14b8a6")
    {
        string clean = name.Trim();
        if (clean.Length > 48) clean = clean[..48];
        if (string.IsNullOrEmpty(clean)) throw new ArgumentException("Nazwa folderu nie może być pusta");

        var f = new UserFolder
        {
            id = Guid.NewGuid().ToString("N")[..10],
            name = clean,
            color = string.IsNullOrWhiteSpace(color) ? "#14b8a6" : color,
            created_at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0
        };
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO user_folders (id, name, color, created_at) VALUES ($id, $n, $c, $t)";
            cmd.Parameters.AddWithValue("$id", f.id);
            cmd.Parameters.AddWithValue("$n", f.name);
            cmd.Parameters.AddWithValue("$c", f.color);
            cmd.Parameters.AddWithValue("$t", f.created_at);
            cmd.ExecuteNonQuery();
        }
        return f;
    }

    public void DeleteFolder(string folderId)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clip_meta SET folder_id = NULL WHERE folder_id = $id; DELETE FROM user_folders WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", folderId);
            cmd.ExecuteNonQuery();
        }
    }

    public Dictionary<string, ClipUserMeta> GetAllClipMeta()
    {
        lock (_lock)
        {
            var dict = new Dictionary<string, ClipUserMeta>(StringComparer.OrdinalIgnoreCase);
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT clip_id, custom_title, description, favorite, folder_id, game_override, markers_json FROM clip_meta";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var markers = new List<double>();
                if (!r.IsDBNull(6))
                {
                    try { markers = JsonSerializer.Deserialize<List<double>>(r.GetString(6)) ?? new(); } catch (Exception ignored) { Log.Ignored(ignored); }
                }
                dict[r.GetString(0)] = new ClipUserMeta
                {
                    custom_title = r.IsDBNull(1) ? "" : r.GetString(1),
                    description = r.IsDBNull(2) ? "" : r.GetString(2),
                    favorite = !r.IsDBNull(3) && r.GetInt32(3) != 0,
                    folder_id = r.IsDBNull(4) ? null : r.GetString(4),
                    game_override = r.IsDBNull(5) ? "" : r.GetString(5),
                    markers = markers
                };
            }
            return dict;
        }
    }

    public ClipUserMeta UpdateClipMeta(
        string clipId,
        string? customTitle = null,
        string? description = null,
        bool? favorite = null,
        bool updateFolder = false,
        string? folderId = null,
        string? gameOverride = null,
        List<double>? markers = null)
    {
        lock (_lock)
        {
            var all = GetAllClipMeta();
            var cur = all.TryGetValue(clipId, out var existing) ? existing : new ClipUserMeta();

            if (customTitle != null) cur.custom_title = customTitle.Trim();
            if (description != null) cur.description = description.Trim();
            if (favorite.HasValue) cur.favorite = favorite.Value;
            if (updateFolder) cur.folder_id = string.IsNullOrWhiteSpace(folderId) ? null : folderId;
            if (gameOverride != null) cur.game_override = gameOverride.Trim();
            if (markers != null) cur.markers = markers;

            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO clip_meta (clip_id, custom_title, description, favorite, folder_id, game_override, markers_json, updated_at)
                VALUES ($id, $t, $d, $f, $fid, $g, $mj, $u)
                ON CONFLICT(clip_id) DO UPDATE SET
                    custom_title = excluded.custom_title,
                    description = excluded.description,
                    favorite = excluded.favorite,
                    folder_id = excluded.folder_id,
                    game_override = excluded.game_override,
                    markers_json = excluded.markers_json,
                    updated_at = excluded.updated_at
                """;
            cmd.Parameters.AddWithValue("$id", clipId);
            cmd.Parameters.AddWithValue("$t", cur.custom_title);
            cmd.Parameters.AddWithValue("$d", cur.description);
            cmd.Parameters.AddWithValue("$f", cur.favorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$fid", (object?)cur.folder_id ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$g", cur.game_override);
            cmd.Parameters.AddWithValue("$mj", JsonSerializer.Serialize(cur.markers ?? new List<double>()));
            cmd.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
            cmd.ExecuteNonQuery();
            return cur;
        }
    }

    /// <summary>
    /// Gives a new file the title, description, star, folder, game and markers of the clip it was made from.
    /// The identifier comes from the file path, so without this an optimized or trimmed clip would lose them.
    /// </summary>
    public void CopyClipMeta(string fromId, string toId, IReadOnlyList<KeepSegmentItem>? keptSegments = null)
    {
        if (string.Equals(fromId, toId, StringComparison.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            if (!GetAllClipMeta().TryGetValue(fromId, out var m)) return;
            UpdateClipMeta(toId, m.custom_title, m.description, m.favorite, true, m.folder_id, m.game_override,
                keptSegments == null ? m.markers : ShiftMarkers(m.markers, keptSegments));
        }
    }

    /// <summary>Moves markers to their new time after cutting and drops those that fell into a removed part.</summary>
    public static List<double> ShiftMarkers(IEnumerable<double> markers, IReadOnlyList<KeepSegmentItem> kept)
    {
        var result = new List<double>();
        foreach (double m in markers)
        {
            double before = 0;
            foreach (var s in kept)
            {
                if (m >= s.start && m <= s.end) { result.Add(Math.Round(before + m - s.start, 2)); break; }
                before += s.end - s.start;
            }
        }
        return result;
    }

    public bool IsExportedFile(string path)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM export_history WHERE output_path = $p COLLATE NOCASE LIMIT 1";
            cmd.Parameters.AddWithValue("$p", path);
            return cmd.ExecuteScalar() != null;
        }
    }

    public List<ExportHistoryEntry> AddExport(ExportHistoryEntry e)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO export_history
                (id, clip_id, game_name, source_title, output_path, filename, size_bytes, size_mb,
                 target_mb, format, duration, elapsed_sec, encoder, resolution, video_kbps, copied, created_at)
                VALUES ($id, $cid, $gn, $st, $op, $fn, $sb, $sm, $tm, $fmt, $dur, $el, $enc, $res, $vk, $cp, $ca)
                """;
            cmd.Parameters.AddWithValue("$id", e.id);
            cmd.Parameters.AddWithValue("$cid", e.clip_id);
            cmd.Parameters.AddWithValue("$gn", e.game_name);
            cmd.Parameters.AddWithValue("$st", e.source_title);
            cmd.Parameters.AddWithValue("$op", e.output_path);
            cmd.Parameters.AddWithValue("$fn", e.filename);
            cmd.Parameters.AddWithValue("$sb", e.size_bytes);
            cmd.Parameters.AddWithValue("$sm", e.size_mb);
            cmd.Parameters.AddWithValue("$tm", e.target_mb);
            cmd.Parameters.AddWithValue("$fmt", e.format);
            cmd.Parameters.AddWithValue("$dur", e.duration);
            cmd.Parameters.AddWithValue("$el", e.elapsed_sec);
            cmd.Parameters.AddWithValue("$enc", e.encoder);
            cmd.Parameters.AddWithValue("$res", e.resolution);
            cmd.Parameters.AddWithValue("$vk", e.video_kbps);
            cmd.Parameters.AddWithValue("$cp", e.copied ? 1 : 0);
            cmd.Parameters.AddWithValue("$ca", e.created_at);
            cmd.ExecuteNonQuery();
        }
        return ListExports();
    }

    public List<ExportHistoryEntry> ListExports(int limit = 50)
    {
        lock (_lock)
        {
            var list = new List<ExportHistoryEntry>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, clip_id, game_name, source_title, output_path, filename, size_bytes, size_mb, target_mb, format, duration, elapsed_sec, encoder, resolution, video_kbps, copied, created_at FROM export_history ORDER BY created_at DESC LIMIT $lim";
            cmd.Parameters.AddWithValue("$lim", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ExportHistoryEntry
                {
                    id = r.GetString(0),
                    clip_id = r.IsDBNull(1) ? "" : r.GetString(1),
                    game_name = r.IsDBNull(2) ? "" : r.GetString(2),
                    source_title = r.IsDBNull(3) ? "" : r.GetString(3),
                    output_path = r.GetString(4),
                    filename = r.GetString(5),
                    size_bytes = r.GetInt64(6),
                    size_mb = r.GetDouble(7),
                    target_mb = r.GetDouble(8),
                    format = r.IsDBNull(9) ? "mp4" : r.GetString(9),
                    duration = r.GetDouble(10),
                    elapsed_sec = r.GetDouble(11),
                    encoder = r.IsDBNull(12) ? "" : r.GetString(12),
                    resolution = r.IsDBNull(13) ? "" : r.GetString(13),
                    video_kbps = r.IsDBNull(14) ? 0 : r.GetInt32(14),
                    copied = !r.IsDBNull(15) && r.GetInt32(15) != 0,
                    created_at = r.GetDouble(16)
                });
            }
            return list;
        }
    }
}
