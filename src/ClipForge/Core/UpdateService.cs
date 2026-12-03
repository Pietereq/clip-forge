using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ClipForge.Core;

public sealed class UpdateCheckResult
{
    public string current_version { get; set; } = UpdateService.CurrentVersion;
    public string latest_version { get; set; } = UpdateService.CurrentVersion;
    public bool update_available { get; set; }
    public string release_url { get; set; } = $"https://github.com/{UpdateService.GitHubRepo}/releases";
    public string release_notes { get; set; } = "";
    public string download_url { get; set; } = "";
    public string asset_name { get; set; } = "";
    public long asset_size { get; set; }
    public string? error { get; set; }
}

public static class UpdateService
{
    public const string CurrentVersion = "2.1.1";
    public const string GitHubRepo = "Pietereq/clip-forge";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"ClipForge/{CurrentVersion}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static UpdateCheckResult? LastResult { get; private set; }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync()
    {
        var result = new UpdateCheckResult();
        try
        {
            string url = $"https://api.github.com/repos/{GitHubRepo}/releases/latest";
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                result.error = resp.StatusCode == System.Net.HttpStatusCode.NotFound
                    ? "Brak opublikowanych wydań na GitHubie"
                    : $"GitHub API: HTTP {(int)resp.StatusCode}";
                LastResult = result;
                return result;
            }

            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tn) ? (tn.GetString() ?? "").Trim() : "";
            string cleanLatest = tag.TrimStart('v', 'V');
            result.latest_version = string.IsNullOrEmpty(cleanLatest) ? CurrentVersion : cleanLatest;
            result.release_url = root.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? result.release_url : result.release_url;
            result.release_notes = root.TryGetProperty("body", out var bd) ? bd.GetString() ?? "" : "";

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        result.asset_name = name;
                        result.download_url = a.TryGetProperty("browser_download_url", out var dl) ? dl.GetString() ?? "" : "";
                        result.asset_size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                        break;
                    }
                }
            }

            if (Version.TryParse(CurrentVersion, out var curV) && Version.TryParse(result.latest_version, out var latV))
                result.update_available = latV > curV;
        }
        catch (Exception ex)
        {
            result.error = ex.Message;
        }

        LastResult = result;
        return result;
    }

    public static async Task<string> DownloadInstallerAsync(string downloadUrl, Action<double>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl))
            throw new InvalidOperationException("Brak pliku instalatora w wydaniu GitHub");

        string target = Path.Combine(Path.GetTempPath(), "ClipForge-Setup-Update.exe");
        using var resp = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? -1L;
        await using var src = await resp.Content.ReadAsStreamAsync();
        await using var dst = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);

        byte[] buf = new byte[65536];
        long downloaded = 0;
        int read;
        while ((read = await src.ReadAsync(buf)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, read));
            downloaded += read;
            if (total > 0) onProgress?.Invoke(Math.Round((downloaded * 100.0) / total, 1));
        }
        onProgress?.Invoke(100.0);
        return target;
    }

    public static void LaunchInstallerAndExit(string installerPath)
    {
        string installDir = AppPaths.RootDir.Trim().Trim('"').TrimEnd('\\', '/');
        Process.Start(new ProcessStartInfo(installerPath)
        {
            UseShellExecute = true,
            Arguments = $"--update \"{installDir}\""
        });
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            (System.Windows.Application.Current as App)?.ExitApp();
        });
    }
}
