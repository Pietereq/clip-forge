using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace ClipForge.Core;

/// <summary>A request made by the app's own page. It never travels over a network socket.</summary>
public sealed class BridgeRequest
{
    public string Method { get; }
    public string Path { get; }
    public IReadOnlyDictionary<string, string> Query { get; }
    public string? Range { get; }
    private readonly byte[] _body;

    public BridgeRequest(string method, Uri url, string? range = null, byte[]? body = null)
    {
        Method = method.ToUpperInvariant();
        Path = url.AbsolutePath;
        Query = ParseQuery(url.Query);
        Range = range;
        _body = body ?? Array.Empty<byte>();
    }

    public JsonDocument ReadJson()
    {
        string text = Encoding.UTF8.GetString(_body);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq < 0 ? part : part[..eq];
            string v = eq < 0 ? "" : part[(eq + 1)..];
            map[Uri.UnescapeDataString(k)] = Uri.UnescapeDataString(v.Replace('+', ' '));
        }
        return map;
    }
}

public sealed class BridgeResponse
{
    public int StatusCode { get; set; } = 200;
    public string ContentType { get; set; } = "";
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; private set; } = Array.Empty<byte>();

    public string ReasonPhrase => ((HttpStatusCode)StatusCode).ToString();

    public string HeaderText()
    {
        var sb = new StringBuilder();
        if (ContentType.Length > 0) sb.Append("Content-Type: ").Append(ContentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(Body.Length).Append("\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        foreach (var kv in Headers) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        return sb.ToString().TrimEnd();
    }

    public void NotFound() { StatusCode = 404; Body = Array.Empty<byte>(); }

    public void Json(object obj)
    {
        ContentType = "application/json; charset=utf-8";
        Headers["Cache-Control"] = "no-store";
        Body = JsonSerializer.SerializeToUtf8Bytes(obj);
    }

    public void Fail(int status, string detail)
    {
        StatusCode = status;
        Json(new { detail });
    }

    public async Task FileAsync(string path, string contentType)
    {
        Body = await File.ReadAllBytesAsync(path);
        ContentType = contentType;
    }

    /// <summary>Largest piece of a media file handed over at once; the player asks for the next one itself.</summary>
    public const int MaxRangeBytes = 4 * 1024 * 1024;

    public async Task FileRangeAsync(string path, string contentType, string? range)
    {
        if (!File.Exists(path)) { NotFound(); return; }
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, useAsync: true);
        long len = fs.Length;
        Headers["Accept-Ranges"] = "bytes";

        // Without a Range header a small file goes out whole; a large one is answered as a first part.
        if (string.IsNullOrEmpty(range) && len <= MaxRangeBytes)
        {
            Body = await ReadPart(fs, 0, (int)len);
            ContentType = contentType;
            return;
        }

        if (!TryParseRange(range, len, out long start, out long end))
        {
            StatusCode = 416;
            Headers["Content-Range"] = $"bytes */{len}";
            return;
        }
        Body = await ReadPart(fs, start, (int)(end - start + 1));
        ContentType = contentType;
        StatusCode = 206;
        Headers["Content-Range"] = $"bytes {start}-{start + Body.Length - 1}/{len}";
    }

    public static bool TryParseRange(string? range, long len, out long start, out long end)
    {
        start = 0;
        end = Math.Min(MaxRangeBytes, len) - 1;
        if (len <= 0) return false;
        if (string.IsNullOrEmpty(range)) return true;
        if (!range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

        var parts = range[6..].Split(',')[0].Trim().Split('-');
        if (parts.Length != 2) return false;
        if (parts[0].Length == 0)
        {
            // "bytes=-500" means the last 500 bytes
            if (!long.TryParse(parts[1], out long suffix) || suffix <= 0) return false;
            start = Math.Max(0, len - suffix);
            end = len - 1;
        }
        else
        {
            if (!long.TryParse(parts[0], out start)) return false;
            end = len - 1;
            if (parts[1].Length > 0 && !long.TryParse(parts[1], out end)) return false;
        }
        end = Math.Min(Math.Min(end, len - 1), start + MaxRangeBytes - 1);
        return start < len && start <= end;
    }

    private static async Task<byte[]> ReadPart(FileStream fs, long start, int length)
    {
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[length];
        int got = await fs.ReadAtLeastAsync(buf, length, throwOnEndOfStream: false);
        return got == length ? buf : buf[..got];
    }
}
