using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Drawing = System.Drawing;

namespace MultiKeyDashboard;

/// <summary>
/// Provides real icons for shortcuts: the website's own favicon for URL shortcuts,
/// the program's icon for app shortcuts, and pictures the user uploads.
/// Files live in %APPDATA%\MultiKeyDashboard\icons and are served to the page at
/// https://icons.local/ (see MainWindow).
/// </summary>
public sealed class IconService
{
    public const string HostName = "icons.local";
    private const string BaseUrl = "https://" + HostName + "/";
    private const int MaxIconBytes = 2 * 1024 * 1024;
    private const int MaxUploadBytes = 5 * 1024 * 1024;

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly string[] UploadExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".svg", ".bmp" };

    private readonly string _faviconDir;
    private readonly string _appIconDir;
    private readonly string _customDir;
    private readonly ConcurrentDictionary<string, string> _faviconFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _inFlightOrFailed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on a background thread when a favicon finished downloading: (host, iconUrl).</summary>
    public event Action<string, string>? FaviconReady;

    public IconService()
    {
        RootDirectory = Path.Combine(Modules.ModuleHost.DataDirectory, "icons");
        _faviconDir = Path.Combine(RootDirectory, "favicons");
        _appIconDir = Path.Combine(RootDirectory, "apps");
        _customDir = Path.Combine(RootDirectory, "custom");
        Directory.CreateDirectory(_faviconDir);
        Directory.CreateDirectory(_appIconDir);
        Directory.CreateDirectory(_customDir);

        foreach (string file in Directory.EnumerateFiles(_faviconDir))
        {
            _faviconFiles[Path.GetFileNameWithoutExtension(file)] = Path.GetFileName(file);
        }
    }

    public string RootDirectory { get; }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,image/*;q=0.9,*/*;q=0.8");
        return client;
    }

    // ---------- Resolving an icon for a shortcut ----------

    /// <summary>The automatic image icon for an action, or null to use a built-in icon.</summary>
    public string? GetAutoIconUrl(string actionType, string target, bool fetchIfMissing = true) =>
        actionType switch
        {
            "open" => GetFaviconUrl(target, fetchIfMissing),
            "launch" => GetAppIconUrl(target),
            _ => null
        };

    /// <summary>URL of an uploaded picture for an "img:&lt;file&gt;" icon value.</summary>
    public string? GetCustomIconUrl(string? iconValue)
    {
        if (string.IsNullOrEmpty(iconValue) || !iconValue.StartsWith("img:", StringComparison.Ordinal)) return null;
        string file = iconValue[4..];
        if (!IsSafeFileName(file) || !File.Exists(Path.Combine(_customDir, file))) return null;
        return BaseUrl + "custom/" + Uri.EscapeDataString(file);
    }

    public static bool IsSafeFileName(string file) =>
        !string.IsNullOrWhiteSpace(file)
        && file == Path.GetFileName(file)
        && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    // ---------- Uploaded pictures ----------

    /// <summary>Copies a picture into the icon folder and returns the "img:&lt;file&gt;" value.</summary>
    public string? ImportCustomIcon(string sourcePath, out string? error)
    {
        error = null;
        try
        {
            string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (!UploadExtensions.Contains(ext))
            {
                error = "Use a PNG, JPG, GIF, WEBP, BMP, ICO or SVG picture.";
                return null;
            }

            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                error = "File not found.";
                return null;
            }
            if (info.Length > MaxUploadBytes)
            {
                error = "The picture is larger than 5 MB.";
                return null;
            }

            string file = Guid.NewGuid().ToString("N")[..12] + ext;
            File.Copy(sourcePath, Path.Combine(_customDir, file));
            return "img:" + file;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    // ---------- Program icons ----------

    private string? GetAppIconUrl(string exePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(exePath)) return null;
            string path = Environment.ExpandEnvironmentVariables(exePath.Trim().Trim('"'));
            if (!File.Exists(path)) return null;

            string file = Hash(path.ToLowerInvariant()) + ".png";
            string fullPath = Path.Combine(_appIconDir, file);
            if (!File.Exists(fullPath))
            {
                using Drawing.Icon? icon = Drawing.Icon.ExtractIcon(path, 0, 64)
                                          ?? Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon == null) return null;
                using var bitmap = icon.ToBitmap();
                bitmap.Save(fullPath, Drawing.Imaging.ImageFormat.Png);
            }
            return BaseUrl + "apps/" + file;
        }
        catch
        {
            return null;
        }
    }

    // ---------- Website favicons ----------

    /// <summary>Normalises a shortcut target into a web URL, or null if it isn't one.</summary>
    public static Uri? ToWebUri(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        string value = target.Trim();
        if (value.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) ? uri : null;
    }

    private static string CacheKey(Uri uri) => Regex.Replace(uri.Host.ToLowerInvariant(), "[^a-z0-9.-]", "_");

    private string? GetFaviconUrl(string target, bool fetchIfMissing)
    {
        var uri = ToWebUri(target);
        if (uri == null) return null;

        string key = CacheKey(uri);
        if (_faviconFiles.TryGetValue(key, out string? file))
        {
            return BaseUrl + "favicons/" + Uri.EscapeDataString(file);
        }

        if (fetchIfMissing && _inFlightOrFailed.TryAdd(key, 0))
        {
            _ = Task.Run(() => FetchAndStoreAsync(uri, key));
        }
        return null;
    }

    private async Task FetchAndStoreAsync(Uri pageUri, string key)
    {
        try
        {
            var result = await FetchFaviconAsync(pageUri).ConfigureAwait(false);
            if (result == null) return; // Stays in _inFlightOrFailed so it isn't retried every refresh.

            string file = key + result.Value.Extension;
            await File.WriteAllBytesAsync(Path.Combine(_faviconDir, file), result.Value.Data).ConfigureAwait(false);
            _faviconFiles[key] = file;
            _inFlightOrFailed.TryRemove(key, out _);
            FaviconReady?.Invoke(key, BaseUrl + "favicons/" + Uri.EscapeDataString(file));
        }
        catch
        {
            // Leave the failure marker: a generic link icon is shown instead.
        }
    }

    private static async Task<(byte[] Data, string Extension)?> FetchFaviconAsync(Uri pageUri)
    {
        var candidates = new List<(Uri Url, int Score)>();
        Uri baseUri = new(pageUri.GetLeftPart(UriPartial.Authority) + "/");

        try
        {
            using var response = await Http.GetAsync(pageUri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            baseUri = response.RequestMessage?.RequestUri ?? pageUri;
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (response.IsSuccessStatusCode && (mediaType == null || mediaType.Contains("html")))
            {
                string html = await ReadLimitedStringAsync(response, 768 * 1024).ConfigureAwait(false);
                candidates.AddRange(ParseIconLinks(html, baseUri));
            }
        }
        catch
        {
            // Fall through to /favicon.ico.
        }

        foreach (var candidate in candidates.OrderByDescending(c => c.Score))
        {
            var image = await TryDownloadImageAsync(candidate.Url).ConfigureAwait(false);
            if (image != null) return image;
        }

        foreach (Uri root in new[] { baseUri, pageUri }.Select(u => new Uri(u.GetLeftPart(UriPartial.Authority) + "/favicon.ico")).Distinct())
        {
            var image = await TryDownloadImageAsync(root).ConfigureAwait(false);
            if (image != null) return image;
        }
        return null;
    }

    private static IEnumerable<(Uri Url, int Score)> ParseIconLinks(string html, Uri baseUri)
    {
        // A <base href> changes how relative icon links resolve.
        var baseMatch = Regex.Match(html, @"<base\s[^>]*href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
        if (baseMatch.Success && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(baseMatch.Groups[1].Value), out var declaredBase))
        {
            baseUri = declaredBase;
        }

        foreach (Match link in Regex.Matches(html, @"<link\s[^>]*>", RegexOptions.IgnoreCase))
        {
            string tag = link.Value;
            string rel = Attribute(tag, "rel").ToLowerInvariant();
            if (!rel.Contains("icon") || rel.Contains("mask-icon")) continue;

            string href = WebUtility.HtmlDecode(Attribute(tag, "href")).Trim();
            if (href.Length == 0) continue;

            // Prefer apple-touch icons: full-colour tiles that stay visible on a dark key.
            // SVG favicons are often a single dark shape, so they rank below large PNGs.
            int score = 16;
            var size = Regex.Match(Attribute(tag, "sizes"), @"(\d+)x(\d+)");
            if (size.Success && int.TryParse(size.Groups[1].Value, out int px)) score = Math.Min(px, 256);
            if (Attribute(tag, "type").Contains("svg") || href.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) score = Math.Max(score, 120);
            if (rel.Contains("apple-touch-icon")) score = 1000 + Math.Min(score, 256);

            if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(href, UriKind.Absolute, out var dataUri)) yield return (dataUri, score);
                continue;
            }
            if (Uri.TryCreate(baseUri, href, out var url) && (url.Scheme == "http" || url.Scheme == "https"))
            {
                yield return (url, score);
            }
        }
    }

    private static string Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $@"\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        if (!match.Success) return "";
        return match.Groups[1].Success ? match.Groups[1].Value
             : match.Groups[2].Success ? match.Groups[2].Value
             : match.Groups[3].Value;
    }

    private static async Task<(byte[] Data, string Extension)?> TryDownloadImageAsync(Uri url)
    {
        try
        {
            byte[] data;
            if (url.Scheme == "data")
            {
                string raw = url.OriginalString;
                int comma = raw.IndexOf(',');
                if (comma < 0) return null;
                string meta = raw[..comma];
                string body = raw[(comma + 1)..];
                data = meta.Contains(";base64", StringComparison.OrdinalIgnoreCase)
                    ? Convert.FromBase64String(Uri.UnescapeDataString(body))
                    : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            }
            else
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                data = await ReadLimitedBytesAsync(response, MaxIconBytes).ConfigureAwait(false);
            }

            string? ext = DetectImageExtension(data);
            return ext == null ? null : (data, ext);
        }
        catch
        {
            return null;
        }
    }

    private static string? DetectImageExtension(byte[] data)
    {
        if (data.Length < 8) return null;
        if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return ".png";
        if (data[0] == 0x00 && data[1] == 0x00 && (data[2] == 0x01 || data[2] == 0x02) && data[3] == 0x00) return ".ico";
        if (data[0] == 0xFF && data[1] == 0xD8) return ".jpg";
        if (data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F') return ".gif";
        if (data.Length > 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[8] == (byte)'W' && data[9] == (byte)'E') return ".webp";
        if (data[0] == (byte)'B' && data[1] == (byte)'M') return ".bmp";

        string head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 1024)).TrimStart('﻿', ' ', '\r', '\n', '\t');
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
        {
            return ".svg";
        }
        return null;
    }

    private static async Task<byte[]> ReadLimitedBytesAsync(HttpResponseMessage response, int limit)
    {
        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit) throw new InvalidDataException("Too large.");
        }
        return buffer.ToArray();
    }

    private static async Task<string> ReadLimitedStringAsync(HttpResponseMessage response, int limit)
    {
        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var chunk = new byte[16 * 1024];
        using var buffer = new MemoryStream();
        int read;
        while (buffer.Length < limit && (read = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(value)))[..16].ToLowerInvariant();
}
