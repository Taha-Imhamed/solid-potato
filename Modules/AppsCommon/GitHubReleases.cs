using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.AppsCommon;

/// <summary>One downloadable release asset, with the SHA-256 GitHub computed for it (the API's <c>digest</c> field).</summary>
internal sealed record GitHubRelease(string Tag, string Version, bool Prerelease, DateTime? Published, string HtmlUrl,
    string AssetName, long Size, string Sha256, string DownloadUrl);

/// <summary>GitHub release lookup and capped, hashed HTTPS downloads from GitHub hosts only.</summary>
internal static class GitHubReleases
{
    public static HttpClient NewHttp(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.1");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>GitHub's download hosts (release assets redirect to *.githubusercontent.com).</summary>
    public static bool AllowedHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The newest release of <paramref name="repo"/> ("owner/name") that has an asset accepted by <paramref name="assetMatch"/>.
    /// Drafts are skipped, pre-releases unless <paramref name="includeBeta"/>, and tags refused by <paramref name="tagFilter"/>
    /// (for example a rolling "nightly" tag).
    /// </summary>
    public static async Task<GitHubRelease> GetLatestAsync(string repo, Func<string, bool> assetMatch, bool includeBeta,
        Func<string, bool>? tagFilter, CancellationToken ct)
    {
        using var http = NewHttp(TimeSpan.FromSeconds(20));
        string json = await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases?per_page=15", ct);
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            bool pre = rel.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            if (pre && !includeBeta) continue;
            string tag = rel.GetProperty("tag_name").GetString() ?? "";
            if (tagFilter != null && !tagFilter(tag)) continue;
            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (!assetMatch(name)) continue;
                string digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                string sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : "";
                DateTime? published = rel.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String && pa.TryGetDateTime(out var dt) ? dt : null;
                return new GitHubRelease(tag, tag.TrimStart('v', 'V'), pre, published,
                    rel.GetProperty("html_url").GetString() ?? $"https://github.com/{repo}/releases",
                    name, asset.GetProperty("size").GetInt64(), sha, asset.GetProperty("browser_download_url").GetString() ?? "");
            }
        }
        throw new InvalidOperationException("No release with a Windows build for this PC was found.");
    }

    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="destination"/> over HTTPS from a GitHub host, capped at
    /// <paramref name="maxBytes"/>, and returns the SHA-256 (lowercase hex) of what was written.
    /// </summary>
    public static async Task<string> DownloadAsync(string url, string destination, long maxBytes, Action<double> progress, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var start) || start.Scheme != Uri.UriSchemeHttps || !AllowedHost(start.Host))
        {
            throw new InvalidOperationException("Unexpected download address.");
        }
        using var http = NewHttp(TimeSpan.FromMinutes(30));
        using var response = await http.GetAsync(start, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var final = response.RequestMessage?.RequestUri;
        if (final?.Scheme != Uri.UriSchemeHttps || !AllowedHost(final.Host))
        {
            throw new InvalidOperationException("Unexpected download host: " + final?.Host);
        }
        long? total = response.Content.Headers.ContentLength;
        if (total > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            long done = 0;
            var last = DateTime.MinValue;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                hash.AppendData(buffer, 0, read);
                done += read;
                if (done > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(200))
                {
                    last = DateTime.UtcNow;
                    progress(total > 0 ? Math.Min(1, done / (double)total) : 0);
                }
            }
        }
        progress(1);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>SHA-256 of a file (lowercase hex).</summary>
    public static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
