using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClipForge.Core;

public sealed class CatalogGame
{
    public string AppId { get; set; } = "";
    public string Name { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string Platform { get; set; } = "Steam";
    public string? CoverPortrait { get; set; }
    public string? CoverHeader { get; set; }
    public string? CoverHero { get; set; }
}

public sealed class GameCatalog
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs2"] = "counterstrike2",
        ["csgo"] = "counterstrike2",
        ["gtav"] = "grandtheftautov",
        ["gta5"] = "grandtheftautov",
        ["rdr2"] = "reddeadredemption2",
        ["r6"] = "tomclancysrainbowsixsiege",
        ["apex"] = "apexlegends",
        ["r5apex"] = "apexlegends",
        ["dota2"] = "dota2",
        ["pubg"] = "pubgbattlegrounds",
        ["marvelrivals"] = "marvelrivals",
        ["eldenring"] = "eldenring",
        ["cyberpunk2077"] = "cyberpunk2077",
        ["bg3"] = "baldursgate3",
        ["helldivers2"] = "helldivers2",
        ["deadlock"] = "deadlock",
        ["tf2"] = "teamfortress2",
        ["rl"] = "rocketleague",
        ["valorant"] = "valorant",
        ["lol"] = "leagueoflegends",
        ["fortnite"] = "fortnite",
        ["overwatch"] = "overwatch2",
    };

    private static readonly Dictionary<string, string> KnownSteamIds = new()
    {
        ["730"] = "Counter-Strike 2",
        ["570"] = "Dota 2",
        ["440"] = "Team Fortress 2",
        ["2767030"] = "Marvel Rivals",
        ["1172470"] = "Apex Legends",
        ["578080"] = "PUBG: BATTLEGROUNDS",
        ["252490"] = "Rust",
        ["271590"] = "Grand Theft Auto V",
        ["359550"] = "Tom Clancy's Rainbow Six Siege",
        ["1938090"] = "Call of Duty",
        ["1091500"] = "Cyberpunk 2077",
        ["1245620"] = "ELDEN RING",
        ["553850"] = "HELLDIVERS 2",
        ["1422450"] = "Deadlock",
        ["431240"] = "Golf With Your Friends",
        ["252950"] = "Rocket League",
    };

    public string? SteamRoot { get; private set; }
    private readonly Dictionary<string, CatalogGame> _byAppId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CatalogGame> _byCompact = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _byAppId.Count;

    public GameCatalog()
    {
        SteamRoot = FindSteamRoot();
        Refresh();
    }

    private static string Compact(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");

    private static string? FindSteamRoot()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string p && Directory.Exists(p))
                return p;
        }
        catch { }

        foreach (var c in new[] { @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam", @"D:\Steam", @"E:\Steam" })
            if (Directory.Exists(Path.Combine(c, "steamapps"))) return c;
        return null;
    }

    private static List<string> ParseLibraryFolders(string steamRoot)
    {
        var libs = new List<string> { steamRoot };
        string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) return libs;
        try
        {
            string txt = File.ReadAllText(vdf);
            foreach (Match m in Regex.Matches(txt, @"""path""\s+""([^""]+)"""))
            {
                string p = m.Groups[1].Value.Replace(@"\\", @"\");
                if (Directory.Exists(p) && !libs.Contains(p, StringComparer.OrdinalIgnoreCase))
                    libs.Add(p);
            }
        }
        catch { }
        return libs;
    }

    private static bool IsHashDirName(string name)
    {
        if (name.Length < 16) return false;
        foreach (char c in name)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }

    private static bool IsValidImageExt(string ext) =>
        ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".png", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Priority-based local Steam librarycache scanner (supports modern SHA-1 hash subfolders,
    /// ignores *blur* files, and falls back to portrait/icon files).
    /// </summary>
    private static (string? portrait, string? header, string? hero) FindCovers(string libcache, string appid)
    {
        if (!Directory.Exists(libcache)) return (null, null, null);

        string nested = Path.Combine(libcache, appid);
        string? header = null;
        string? portrait = null;
        string? hero = null;

        // Step 2: Check direct header candidates first in exact priority order
        string[] directHeaderCandidates =
        {
            Path.Combine(nested, "header.jpg"),
            Path.Combine(nested, "library_header.jpg"),
            Path.Combine(nested, "header_polish.jpg"),
            Path.Combine(nested, "library_header_polish.jpg"),
            Path.Combine(nested, "header_english.jpg"),
            Path.Combine(nested, "library_header_english.jpg"),
            Path.Combine(libcache, $"{appid}_header.jpg"),
        };
        foreach (var cand in directHeaderCandidates)
        {
            if (File.Exists(cand)) { header = cand; break; }
        }

        // Step 3: Scan <SteamPath>\appcache\librarycache\<appid>\* (all hash subfolders + loose files), ignoring *blur*
        int bestHeaderPrio = int.MaxValue;
        string? bestHeaderFile = null;

        if (Directory.Exists(nested))
        {
            try
            {
                var allFiles = Directory.EnumerateFiles(nested, "*.*", SearchOption.AllDirectories);
                foreach (var fp in allFiles)
                {
                    string fileName = Path.GetFileName(fp);
                    string lowName = fileName.ToLowerInvariant();
                    string ext = Path.GetExtension(lowName);

                    if (!IsValidImageExt(ext)) continue;
                    if (lowName.Contains("blur")) continue;

                    string parentDir = Path.GetDirectoryName(fp) ?? "";
                    bool inSubdir = !string.Equals(Path.GetFullPath(parentDir), Path.GetFullPath(nested), StringComparison.OrdinalIgnoreCase);
                    bool inHashSubdir = inSubdir && IsHashDirName(Path.GetFileName(parentDir));

                    // Also track dedicated portrait & hero assets for rich UI views
                    if (portrait == null && (lowName.Contains("600x900") || lowName.Contains("capsule")) && !lowName.Contains("header"))
                        portrait = fp;
                    if (hero == null && lowName.Contains("hero"))
                        hero = fp;

                    if (header == null)
                    {
                        int prio = int.MaxValue;

                        // Prio 1: <hash>\library_header.jpg or <hash>\header.jpg
                        if (inHashSubdir && (lowName == "library_header.jpg" || lowName == "header.jpg"))
                            prio = 1;
                        // Prio 2: <hash>\*header_polish.jpg / *header_english.jpg or loose *header*.jpg/.png
                        else if ((inHashSubdir && (lowName.EndsWith("header_polish.jpg") || lowName.EndsWith("header_english.jpg")))
                              || (!inSubdir && lowName.Contains("header")))
                            prio = 2;
                        // Prio 3: any *header*.jpg/.png inside a hash subfolder
                        else if (inHashSubdir && lowName.Contains("header"))
                            prio = 3;
                        // Prio 4: *hero*.jpg (e.g. library_hero.jpg)
                        else if (lowName.Contains("hero"))
                            prio = 4;
                        // Prio 5: *capsule*.jpg or *600x900*.jpg
                        else if (lowName.Contains("capsule") || lowName.Contains("600x900"))
                            prio = 5;
                        // Prio 6: any other .jpg inside hash subfolder (without blur)
                        else if (inHashSubdir && (ext == ".jpg" || ext == ".jpeg"))
                            prio = 6;
                        // Prio 7: any other .jpg/.png (without blur)
                        else if (ext == ".jpg" || ext == ".jpeg" || ext == ".png")
                            prio = 7;

                        if (prio < bestHeaderPrio)
                        {
                            bestHeaderPrio = prio;
                            bestHeaderFile = fp;
                        }
                    }
                }
            }
            catch { }
        }

        if (header == null && bestHeaderFile != null)
            header = bestHeaderFile;

        // Legacy flat hero/portrait checks
        if (hero == null)
        {
            string flatHero = Path.Combine(libcache, $"{appid}_library_hero.jpg");
            if (File.Exists(flatHero)) hero = flatHero;
        }
        if (portrait == null)
        {
            foreach (var p in new[]
            {
                Path.Combine(nested, "library_600x900.jpg"),
                Path.Combine(libcache, $"{appid}_library_600x900.jpg"),
                Path.Combine(libcache, $"{appid}_library_capsule.jpg"),
            })
            {
                if (File.Exists(p)) { portrait = p; break; }
            }
        }

        // Step 4: Local fallback (<appid>\library_600x900.jpg, <appid>_library_600x900.jpg, <appid>_icon.jpg, <appid>\icon.jpg)
        if (header == null)
        {
            foreach (var fb in new[]
            {
                Path.Combine(nested, "library_600x900.jpg"),
                Path.Combine(libcache, $"{appid}_library_600x900.jpg"),
                Path.Combine(libcache, $"{appid}_icon.jpg"),
                Path.Combine(nested, "icon.jpg"),
            })
            {
                if (File.Exists(fb)) { header = fb; break; }
            }
        }

        // Check if we already cached an HTTP fallback cover offline earlier
        if (header == null)
        {
            string cachedHttp = Path.Combine(AppPaths.CoversDir, $"{appid}_header.jpg");
            if (File.Exists(cachedHttp) && new FileInfo(cachedHttp).Length > 512)
                header = cachedHttp;
        }

        // Ensure portrait falls back to header if no dedicated vertical capsule exists
        portrait ??= header;

        return (portrait, header, hero ?? header);
    }

    private void Register(CatalogGame g)
    {
        _byAppId[g.AppId] = g;
        _byCompact[Compact(g.Name)] = g;
        if (!string.IsNullOrWhiteSpace(g.InstallDir))
            _byCompact.TryAdd(Compact(g.InstallDir), g);
    }

    public void Refresh()
    {
        _byAppId.Clear();
        _byCompact.Clear();

        if (SteamRoot != null)
        {
            string libcache = Path.Combine(SteamRoot, "appcache", "librarycache");
            foreach (var lib in ParseLibraryFolders(SteamRoot))
            {
                string sa = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(sa)) continue;
                foreach (var acf in Directory.EnumerateFiles(sa, "appmanifest_*.acf"))
                {
                    try
                    {
                        string content = File.ReadAllText(acf);
                        var mId = Regex.Match(content, @"""appid""\s+""(\d+)""");
                        var mName = Regex.Match(content, @"""name""\s+""([^""]+)""");
                        var mInst = Regex.Match(content, @"""installdir""\s+""([^""]+)""");
                        if (!mId.Success || !mName.Success) continue;
                        string name = mName.Groups[1].Value;
                        string low = name.ToLowerInvariant();
                        if (low.Contains("steamworks common") || low.Contains("proton ") || low.Contains("steam linux runtime"))
                            continue;
                        string appid = mId.Groups[1].Value;
                        var (p, h, hr) = FindCovers(libcache, appid);
                        Register(new CatalogGame
                        {
                            AppId = appid,
                            Name = name,
                            InstallDir = mInst.Success ? mInst.Groups[1].Value : "",
                            Platform = "Steam",
                            CoverPortrait = p,
                            CoverHeader = h,
                            CoverHero = hr
                        });
                    }
                    catch { }
                }
            }
        }

        // Epic Games
        string epicDir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        if (Directory.Exists(epicDir))
        {
            foreach (var f in Directory.EnumerateFiles(epicDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    string name = doc.RootElement.TryGetProperty("DisplayName", out var dn) ? dn.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || _byCompact.ContainsKey(Compact(name))) continue;
                    string app = doc.RootElement.TryGetProperty("AppName", out var an) ? an.GetString() ?? name : name;
                    string loc = doc.RootElement.TryGetProperty("InstallLocation", out var il) ? il.GetString() ?? "" : "";
                    Register(new CatalogGame
                    {
                        AppId = "epic:" + app,
                        Name = name,
                        InstallDir = string.IsNullOrEmpty(loc) ? "" : Path.GetFileName(loc),
                        Platform = "Epic"
                    });
                }
                catch { }
            }
        }

        // Riot Games
        string riotFile = @"C:\ProgramData\Riot Games\RiotClientInstalls.json";
        if (File.Exists(riotFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(riotFile));
                if (doc.RootElement.TryGetProperty("associated_client", out var ac) && ac.ValueKind == JsonValueKind.Object)
                {
                    var known = new (string needle, string id, string name)[]
                    {
                        ("valorant", "riot:valorant", "VALORANT"),
                        ("league", "riot:lol", "League of Legends"),
                        ("bacon", "riot:lor", "Legends of Runeterra"),
                    };
                    foreach (var prop in ac.EnumerateObject())
                    {
                        string low = prop.Name.ToLowerInvariant();
                        foreach (var (needle, rid, rname) in known)
                        {
                            if (low.Contains(needle) && !_byCompact.ContainsKey(Compact(rname)))
                            {
                                Register(new CatalogGame { AppId = rid, Name = rname, Platform = "Riot" });
                            }
                        }
                    }
                }
            }
            catch { }
        }
    }

    public CatalogGame? GetByAppId(string appid)
    {
        if (_byAppId.TryGetValue(appid, out var g)) return g;
        if (SteamRoot != null)
        {
            string libcache = Path.Combine(SteamRoot, "appcache", "librarycache");
            var (p, h, hr) = FindCovers(libcache, appid);
            if (p != null || h != null || hr != null || KnownSteamIds.ContainsKey(appid))
            {
                return new CatalogGame
                {
                    AppId = appid,
                    Name = KnownSteamIds.TryGetValue(appid, out var nm) ? nm : $"Steam App {appid}",
                    Platform = "Steam",
                    CoverPortrait = p,
                    CoverHeader = h,
                    CoverHero = hr
                };
            }
        }
        return null;
    }

    public CatalogGame? MatchGame(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return null;
        string comp = Compact(rawName);
        if (Aliases.TryGetValue(comp, out var alias) && _byCompact.TryGetValue(alias, out var ga))
            return ga;
        if (_byCompact.TryGetValue(comp, out var g)) return g;

        if (comp.Length >= 4)
        {
            CatalogGame? best = null;
            double bestScore = 0;
            foreach (var kv in _byCompact)
            {
                if (kv.Key.Contains(comp) || comp.Contains(kv.Key))
                {
                    double score = (double)Math.Min(comp.Length, kv.Key.Length) / Math.Max(comp.Length, kv.Key.Length);
                    if (score >= 0.72 && score > bestScore)
                    {
                        bestScore = score;
                        best = kv.Value;
                    }
                }
            }
            if (best != null) return best;
        }
        return null;
    }

    public static async Task<string?> TryFetchSteamCoverHttpAsync(string appid)
    {
        if (string.IsNullOrWhiteSpace(appid) || !appid.All(char.IsDigit)) return null;
        string cached = Path.Combine(AppPaths.CoversDir, $"{appid}_header.jpg");
        if (File.Exists(cached) && new FileInfo(cached).Length > 512) return cached;

        string[] urls =
        {
            $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appid}/header.jpg",
            $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{appid}/header.jpg"
        };

        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClipForge/2.1");

        foreach (var url in urls)
        {
            try
            {
                using var resp = await http.GetAsync(url);
                if (!resp.IsSuccessStatusCode) continue;
                byte[] data = await resp.Content.ReadAsByteArrayAsync();
                if (data.Length > 512)
                {
                    Directory.CreateDirectory(AppPaths.CoversDir);
                    await File.WriteAllBytesAsync(cached, data);
                    return cached;
                }
            }
            catch { }
        }
        return null;
    }

    public List<object> ListAll() => _byAppId.Values
        .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => (object)new { appid = g.AppId, name = g.Name, platform = g.Platform, has_cover = g.CoverPortrait != null || g.CoverHeader != null })
        .ToList();
}
