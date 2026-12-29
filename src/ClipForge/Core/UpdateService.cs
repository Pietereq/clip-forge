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
    /// <summary>SHA-256 that GitHub calculated for the installer, lower-case hex.</summary>
    public string sha256 { get; set; } = "";
    public string? error { get; set; }
}

public static class UpdateService
{
    public const string CurrentVersion = "2.6.0";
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
                        result.sha256 = ParseDigest(a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null);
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

    /// <summary>Reads "sha256:ab12…" and returns the hash, or an empty text when it is missing or malformed.</summary>
    public static string ParseDigest(string? digest)
    {
        const string prefix = "sha256:";
        if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
        string hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : "";
    }

    /// <summary>Downloads the installer and refuses it when its checksum differs from the one published by GitHub.</summary>
    public static async Task<string> DownloadInstallerAsync(UpdateCheckResult update, Action<double>? onProgress = null)
    {
        if (string.IsNullOrWhiteSpace(update.download_url))
            throw new InvalidOperationException("Brak pliku instalatora w wydaniu GitHub");
        if (!update.download_url.StartsWith($"https://github.com/{GitHubRepo}/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Adres instalatora nie prowadzi do repozytorium Clip Forge");
        if (update.sha256.Length == 0)
            throw new InvalidOperationException("GitHub nie podał sumy kontrolnej instalatora, więc nie mogę go bezpiecznie sprawdzić. Pobierz go ręcznie ze strony wydania.");

        string dir = Path.Combine(Path.GetTempPath(), "ClipForge-Update-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, "ClipForge-Setup.exe");
        try
        {
            using var resp = await Http.GetAsync(update.download_url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? update.asset_size;
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync())
            await using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buf = new byte[65536];
                long downloaded = 0;
                double lastPct = -1;
                int read;
                while ((read = await src.ReadAsync(buf)) > 0)
                {
                    hash.AppendData(buf, 0, read);
                    await dst.WriteAsync(buf.AsMemory(0, read));
                    downloaded += read;
                    double pct = total > 0 ? Math.Round(downloaded * 100.0 / total) : 0;
                    if (pct > lastPct) { lastPct = pct; onProgress?.Invoke(Math.Min(pct, 100)); }
                }
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (actual != update.sha256)
                throw new InvalidOperationException("Suma kontrolna instalatora się nie zgadza. Aktualizacja przerwana, plik usunięty.");
            Log.Info("aktualizacja", $"Instalator {update.latest_version} sprawdzony, SHA-256 zgodne");
            return target;
        }
        catch
        {
            try { Directory.Delete(dir, true); }
            catch (IOException ex) { Log.Warn("aktualizacja", "Nie udało się usunąć pobranego pliku", ex); }
            throw;
        }
    }

    public static void LaunchInstallerAndExit(string installerPath)
    {
        string installDir = AppPaths.RootDir.Trim().Trim('"').TrimEnd('\\', '/');
        Process.Start(new ProcessStartInfo(installerPath)
        {
            UseShellExecute = true,
            Arguments = $"--update \"{installDir}\""
        });
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => (System.Windows.Application.Current as App)?.ExitApp());
    }
}
