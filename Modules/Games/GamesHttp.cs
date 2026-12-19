using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// HTTP for the Games extras: one client with a descriptive User-Agent (CheapShark rejects generic ones),
/// JSON helpers, and a small image cache in IconsDirectory\games\deals served as https://icons.local/games/deals/.
/// </summary>
internal sealed class GamesHttp : IDisposable
{
    public const string UserAgent = "MultiKeyDashboard/2.0 (Windows desktop app)";
    private const long MaxImageBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan ImageMaxAge = TimeSpan.FromDays(30);

    private readonly HttpClient _http;
    private readonly string _imageDir;
    private readonly SemaphoreSlim _imageGate = new(4);
    private readonly ConcurrentDictionary<string, Task<string?>> _imageTasks = new();

    public GamesHttp(string iconsRoot)
    {
        _imageDir = Path.Combine(iconsRoot, "games", "deals");
        try { Directory.CreateDirectory(_imageDir); } catch { }
        _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, MaxAutomaticRedirections = 5 })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json, */*;q=0.5");
    }

    public HttpClient Client => _http;

    /// <summary>GETs a URL and parses JSON. Throws on HTTP errors with a short message.</summary>
    public async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if ((int)response.StatusCode == 429) throw new HttpRequestException("The service is rate limiting requests; try again later.");
        if (!response.IsSuccessStatusCode && (int)response.StatusCode != 201)
            throw new HttpRequestException($"{new Uri(url).Host} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, default, ct).ConfigureAwait(false);
    }

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"{new Uri(url).Host} answered {(int)response.StatusCode}.");
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns a https://icons.local/games/deals/... URL for a remote image, downloading it once.
    /// Falls back to null when the download fails (the page then shows a placeholder).
    /// </summary>
    public Task<string?> CacheImageAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return Task.FromResult<string?>(null);
        return _imageTasks.GetOrAdd(url, u => DownloadImageAsync(u, ct));
    }

    private async Task<string?> DownloadImageAsync(string url, CancellationToken ct)
    {
        string name = Hash(url);
        try
        {
            var existing = Directory.EnumerateFiles(_imageDir, name + ".*").FirstOrDefault(f => !f.EndsWith(".tmp", StringComparison.Ordinal));
            if (existing != null)
            {
                try { File.SetLastWriteTimeUtc(existing, DateTime.UtcNow); } catch { }
                return Served(existing);
            }

            await _imageGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                if (response.Content.Headers.ContentLength > MaxImageBytes) return null;
                byte[] data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                string? ext = SniffImage(data);
                if (ext == null || data.Length > MaxImageBytes) return null;
                string path = Path.Combine(_imageDir, name + ext);
                await File.WriteAllBytesAsync(path + ".tmp", data, ct).ConfigureAwait(false);
                File.Move(path + ".tmp", path, overwrite: true);
                return Served(path);
            }
            finally
            {
                _imageGate.Release();
            }
        }
        catch
        {
            _imageTasks.TryRemove(url, out _); // Try again next time.
            return null;
        }
    }

    /// <summary>Deletes cached images that were not used for a month.</summary>
    public void PruneImages()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_imageDir))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > ImageMaxAge) File.Delete(file);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private static string Served(string path) =>
        "https://" + IconService.HostName + "/games/deals/" + Uri.EscapeDataString(Path.GetFileName(path));

    /// <summary>Only real JPEG, PNG or WebP files are kept.</summary>
    internal static string? SniffImage(byte[] d)
    {
        if (d.Length < 64) return null;
        if (d[0] == 0xFF && d[1] == 0xD8) return ".jpg";
        if (d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return ".png";
        if (d[0] == (byte)'R' && d[1] == (byte)'I' && d[2] == (byte)'F' && d[3] == (byte)'F' && d[8] == (byte)'W' && d[9] == (byte)'E' && d[10] == (byte)'B' && d[11] == (byte)'P') return ".webp";
        return null;
    }

    internal static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..20].ToLowerInvariant();

    public void Dispose()
    {
        _http.Dispose();
        _imageGate.Dispose();
    }
}
