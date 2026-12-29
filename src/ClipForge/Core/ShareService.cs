using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace ClipForge.Core;

public static class ShareService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(4) };

    static ShareService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"ClipForge/{UpdateService.CurrentVersion}");
    }

    /// <summary>Uploads a video/audio file (up to 200 MB, no account needed) to Catbox.moe and returns the direct embeddable URL.</summary>
    public static async Task<string> UploadToCatboxAsync(string filePath, string? userHash = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Plik nie istnieje", filePath);
        var fi = new FileInfo(filePath);
        if (fi.Length > 200L * 1024 * 1024)
            throw new InvalidOperationException("Limit Catbox.moe to 200 MB. Skompresuj najpierw klip lub użyj AV1.");

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("fileupload"), "reqtype");
        if (!string.IsNullOrWhiteSpace(userHash))
            form.Add(new StringContent(userHash.Trim()), "userhash");

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "fileToUpload", fi.Name);

        using var resp = await Http.PostAsync("https://catbox.moe/user/api.php", form);
        string body = (await resp.Content.ReadAsStringAsync()).Trim();
        if (!resp.IsSuccessStatusCode || !body.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Błąd uploadu Catbox.moe: " + (string.IsNullOrEmpty(body) ? $"HTTP {(int)resp.StatusCode}" : body));

        return body;
    }

    /// <summary>Posts a clip file directly to a user-configured Discord Webhook URL. Returns Catbox URL if auto-uploaded via fallback, else null.</summary>
    public static async Task<string?> SendToDiscordWebhookAsync(string filePath, string webhookUrl, string gameName, string title, string? catboxUserHash = null)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl) || (!webhookUrl.StartsWith("https://discord.com/api/webhooks/", StringComparison.OrdinalIgnoreCase) && !webhookUrl.StartsWith("https://discordapp.com/api/webhooks/", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Nieprawidłowy adres Discord Webhooka. Ustaw poprawny URL w Ustawieniach.");

        if (!File.Exists(filePath)) throw new FileNotFoundException("Plik nie istnieje", filePath);
        var fi = new FileInfo(filePath);

        // If > 10 MB, automatically upload to Catbox first and post the embeddable link to Discord Webhook!
        if (fi.Length > 9_950_000)
        {
            string link = await UploadToCatboxAsync(filePath, catboxUserHash);
            string payloadJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                content = $"**{gameName}** — {title}\n{link}"
            });
            using var content = new StringContent(payloadJson, System.Text.Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(webhookUrl.Trim(), content);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Discord Webhook zwrócił błąd HTTP {(int)resp.StatusCode}");
            return link;
        }

        using var form = new MultipartFormDataContent();
        string metaJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            content = $"**{gameName}** — {title}"
        });
        form.Add(new StringContent(metaJson, System.Text.Encoding.UTF8, "application/json"), "payload_json");

        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var fileContent = new StreamContent(fs);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "files[0]", fi.Name);

        using var res = await Http.PostAsync(webhookUrl.Trim(), form);
        if (!res.IsSuccessStatusCode)
        {
            string err = await res.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Discord Webhook błąd HTTP {(int)res.StatusCode}: {err}");
        }
        return null;
    }
}
