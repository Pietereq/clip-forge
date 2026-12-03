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

    private static (string? portrait, string? header, string? hero) FindCovers(string libcache, string appid)
    {
        if (!Directory.Exists(libcache)) return (null, null, null);
        string? portrait = null, header = null, hero = null;

        string nested = Path.Combine(libcache, appid);
        if (Directory.Exists(nested))
        {
            foreach (var n in new[] { "library_600x900.jpg", "library_capsule.jpg", "library_600x900.png" })
                if (File.Exists(Path.Combine(nested, n))) { portrait = Path.Combine(nested, n); break; }
            foreach (var n in new[] { "header.jpg", "header.png" })
                if (File.Exists(Path.Combine(nested, n))) { header = Path.Combine(nested, n); break; }
            foreach (var n in new[] { "library_hero.jpg", "library_hero.png" })
                if (File.Exists(Path.Combine(nested, n))) { hero = Path.Combine(nested, n); break; }

            if (portrait == null || header == null || hero == null)
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(nested))
                    {
                        if (portrait == null)
                            foreach (var n in new[] { "library_600x900.jpg", "library_capsule.jpg" })
                                if (File.Exists(Path.Combine(sub, n))) { portrait = Path.Combine(sub, n); break; }
                        if (header == null && File.Exists(Path.Combine(sub, "header.jpg")))
                            header = Path.Combine(sub, "header.jpg");
                        if (hero == null && File.Exists(Path.Combine(sub, "library_hero.jpg")))
                            hero = Path.Combine(sub, "library_hero.jpg");
                    }
                }
                catch { }
            }
        }

        if (portrait == null)
            foreach (var suf in new[] { "_library_600x900.jpg", "_library_capsule.jpg" })
                if (File.Exists(Path.Combine(libcache, appid + suf))) { portrait = Path.Combine(libcache, appid + suf); break; }
        if (header == null && File.Exists(Path.Combine(libcache, appid + "_header.jpg")))
            header = Path.Combine(libcache, appid + "_header.jpg");
        if (hero == null && File.Exists(Path.Combine(libcache, appid + "_library_hero.jpg")))
            hero = Path.Combine(libcache, appid + "_library_hero.jpg");

        return (portrait, header, hero);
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

    public List<object> ListAll() => _byAppId.Values
        .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => (object)new { appid = g.AppId, name = g.Name, platform = g.Platform, has_cover = g.CoverPortrait != null || g.CoverHeader != null })
        .ToList();
}
