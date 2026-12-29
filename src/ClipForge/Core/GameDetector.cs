using System.IO;
using Microsoft.Win32;

namespace ClipForge.Core;

public sealed record DetectedGame(string Name, string Process, string Source);

/// <summary>
/// Decides whether the window in front is a game. Needs evidence (a game folder, the Windows game list,
/// a game engine window or a true full-screen window) instead of trusting any large window title.
/// </summary>
public static class GameDetector
{
    private static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows
        "explorer", "ShellExperienceHost", "SearchHost", "StartMenuExperienceHost", "ApplicationFrameHost", "SystemSettings",
        "LockApp", "LogonUI", "TextInputHost", "dwm", "taskmgr", "mstsc", "ScreenClippingHost", "SnippingTool", "PowerToys", "windhawk",
        // Browsers
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "zen", "arc", "librewolf", "waterfox", "thorium", "chromium", "floorp",
        // Chat and assistants
        "Discord", "DiscordCanary", "DiscordPTB", "Vesktop", "Slack", "Teams", "ms-teams", "Telegram", "WhatsApp", "Signal", "Zoom", "claude", "ChatGPT", "Notion", "Obsidian",
        // Music and video
        "Spotify", "vlc", "mpv", "mpc-hc64", "mpc-be64", "PotPlayerMini64", "Plex", "Stremio", "Kodi", "Netflix", "PrimeVideo",
        // Work
        "Code", "Cursor", "devenv", "rider64", "idea64", "pycharm64", "WindowsTerminal", "cmd", "powershell", "pwsh", "notepad", "notepad++",
        "WINWORD", "EXCEL", "POWERPNT", "OUTLOOK", "Acrobat", "SumatraPDF", "blender", "Photoshop", "Figma", "Resolve", "Adobe Premiere Pro", "AfterFX",
        "UnrealEditor", "Unity", "Unity Hub", "godot", "RobloxStudioBeta",
        // Capture tools and launchers
        "ClipForge", "obs64", "Medal", "Overwolf", "NVIDIA App", "NVIDIA Overlay", "nvcontainer", "SteelSeriesGG", "SteelSeriesGGClient",
        "steam", "steamwebhelper", "EpicGamesLauncher", "RiotClientUx", "RiotClientServices", "RiotClientUxRender", "LeagueClientUx", "Battle.net",
        "EADesktop", "UbisoftConnect", "upc", "GalaxyClient", "XboxPcApp", "GameBar", "wallpaper32", "wallpaper64", "ui32", "LosslessScaling"
    };

    // Windows drawn by these toolkits are ordinary programs unless the folder or the Windows game list says otherwise
    private static readonly string[] AppWindowClasses =
    {
        "Chrome_WidgetWin", "MozillaWindowClass", "ApplicationFrameWindow", "CabinetWClass", "HwndWrapper[", "WindowsForms10.",
        "Qt5", "Qt6", "ConsoleWindowClass", "CASCADIA_HOSTING", "OpusApp", "XLMAIN", "PPTFrameClass", "screenClass", "Progman", "WorkerW",
        "WinUIDesktopWin32WindowClass", "AcrobatSDIWindow", "SunAwtFrame", "TscShellContainerClass", "#32770"
    };

    private static readonly string[] EngineWindowClasses = { "UnityWndClass", "UnrealWindow", "Valve001", "R6Game", "CryENGINE", "GxWindowClass" };

    public static bool IsKnownNonGame(string process) => NonGameProcesses.Contains(process);

    public static DetectedGame? Detect(ForegroundAppInfo? info, GameCatalog? catalog, IReadOnlyList<KnownGame>? known = null)
        => Detect(info, catalog, known, IsOnWindowsGameList);

    internal static DetectedGame? Detect(ForegroundAppInfo? info, GameCatalog? catalog, IReadOnlyList<KnownGame>? known, Func<string, bool> onWindowsList)
    {
        if (info == null || string.IsNullOrWhiteSpace(info.ProcessName)) return null;
        string proc = info.ProcessName;
        var mine = known?.FirstOrDefault(k => string.Equals(k.Process, proc, StringComparison.OrdinalIgnoreCase));

        // The user's own decision always wins, in both directions
        if (mine != null)
        {
            if (mine.Ignored) return null;
            if (mine.Source == "manual") return new DetectedGame(mine.Name, proc, "manual");
        }
        if (NonGameProcesses.Contains(proc)) return null;

        var byPath = catalog?.MatchByPath(info.ExePath);
        if (byPath != null) return new DetectedGame(byPath.Name, proc, byPath.Platform.ToLowerInvariant());

        string? famous = FamousGame(proc, info.WindowTitle);
        if (famous != null) return new DetectedGame(famous, proc, "windows");

        bool plainApp = AppWindowClasses.Any(c => info.WindowClass.StartsWith(c, StringComparison.OrdinalIgnoreCase));
        if (!plainApp && catalog != null)
        {
            var cg = catalog.MatchExact(info.WindowTitle) ?? catalog.MatchExact(proc);
            if (cg != null) return new DetectedGame(cg.Name, proc, cg.Platform.ToLowerInvariant());
        }

        string name = !string.IsNullOrWhiteSpace(mine?.Name) ? mine!.Name : CleanTitle(info.WindowTitle, proc);
        if (info.ExePath.Length > 0 && onWindowsList(info.ExePath)) return new DetectedGame(name, proc, "windows");
        if (plainApp) return null;
        if (EngineWindowClasses.Contains(info.WindowClass, StringComparer.OrdinalIgnoreCase)) return new DetectedGame(name, proc, "engine");
        if (info.IsFullscreen && !string.IsNullOrWhiteSpace(info.WindowTitle) && info.WindowTitle.Length <= 80)
            return new DetectedGame(name, proc, "fullscreen");
        return null;
    }

    private static string? FamousGame(string process, string title)
    {
        string p = process.ToLowerInvariant();
        if (p.StartsWith("valorant")) return "VALORANT";
        if (p is "robloxplayerbeta" or "robloxplayer") return "Roblox";
        if (p == "league of legends") return "League of Legends";
        if (p.StartsWith("fortniteclient")) return "Fortnite";
        if (p == "minecraft.windows") return "Minecraft";
        if (p is "javaw" or "java" && title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase)) return "Minecraft";
        return null;
    }

    private static string CleanTitle(string title, string process)
    {
        string t = title.Trim();
        return t.Length is > 0 and <= 60 ? t : process;
    }

    private static readonly object ListLock = new();
    private static HashSet<string> _windowsGames = new(StringComparer.OrdinalIgnoreCase);
    private static long _windowsGamesReadAt = -1;

    /// <summary>Windows keeps its own list of programs the Game Bar recognised as games.</summary>
    private static bool IsOnWindowsGameList(string exePath)
    {
        lock (ListLock)
        {
            long now = Environment.TickCount64;
            if (_windowsGamesReadAt < 0 || now - _windowsGamesReadAt > 60_000)
            {
                _windowsGamesReadAt = now;
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
                    foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
                    {
                        using var k = root!.OpenSubKey(name);
                        if (k?.GetValue("MatchedExeFullPath") is string p && p.Length > 0) set.Add(p);
                    }
                }
                catch (Exception ex) { Log.WarnThrottled("gry", "Nie udało się odczytać listy gier Windows", ex); }
                _windowsGames = set;
            }
            return _windowsGames.Contains(exePath);
        }
    }

    /// <summary>Remembers a game so it shows up on the list in Settings. Writes at most once an hour per game.</summary>
    public static void Remember(DetectedGame game)
    {
        double now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cur = ConfigStore.Load().KnownGames.FirstOrDefault(k => Same(k, game.Process));
        if (cur != null && now - cur.LastSeen < 3600 && cur.Name == game.Name) return;
        ConfigStore.Update(cfg =>
        {
            var k = cfg.KnownGames.FirstOrDefault(x => Same(x, game.Process));
            if (k == null) cfg.KnownGames.Add(k = new KnownGame { Process = game.Process });
            if (k.Source != "manual") { k.Name = game.Name; k.Source = game.Source; }
            k.LastSeen = now;
            if (cfg.KnownGames.Count > 200)
                cfg.KnownGames = cfg.KnownGames.OrderByDescending(x => x.Ignored || x.Source == "manual").ThenByDescending(x => x.LastSeen).Take(200).ToList();
        });
    }

    private static bool Same(KnownGame k, string process) => string.Equals(k.Process, process, StringComparison.OrdinalIgnoreCase);
}
