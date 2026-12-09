using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>One timed lyric line. <see cref="T"/> is the start in milliseconds.</summary>
public sealed record LyricLine(double T, string Text);

/// <summary>Lyrics for one track as the page sees them.</summary>
public sealed class LyricsResult
{
    /// <summary>synced, plain, instrumental, none or error.</summary>
    public string Status { get; set; } = "none";
    public List<LyricLine> Lines { get; set; } = new();
    public string Plain { get; set; } = "";
    public string TrackName { get; set; } = "";
    public string ArtistName { get; set; } = "";
    public string AlbumName { get; set; } = "";
    public double DurationSec { get; set; }
    public long SourceId { get; set; }
    public DateTime FetchedUtc { get; set; }
    public string? Error { get; set; }
    public bool FromCache { get; set; }
}

/// <summary>
/// Lyrics from LRCLIB (https://lrclib.net, free, no key), cached on disk under DataDirectory\media\lyrics.
/// Tries an exact match (title, artist, album, duration) first, then a text search.
/// </summary>
public sealed class LyricsService
{
    private const string BaseUrl = "https://lrclib.net/api/";
    private const int KeepCacheFiles = 800;
    private static readonly TimeSpan RetryNotFound = TimeSpan.FromDays(3);
    private static readonly JsonSerializerOptions CacheJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, Task<LyricsResult>> _inFlight = new();
    private int _writes;

    public LyricsService(string dataDirectory)
    {
        _cacheDir = MediaHttp.DataFolder(dataDirectory, "lyrics");
    }

    public string CacheDirectory => _cacheDir;

    /// <summary>Cache key of a track: normalized title and artist.</summary>
    public static string KeyOf(string title, string artist) => Normalize(title) + "|" + Normalize(artist);

    /// <summary>Gets lyrics (cache first). Never throws; failures come back with Status "error".</summary>
    public Task<LyricsResult> GetAsync(string title, string artist, string album, double durationMs, bool refresh = false)
    {
        string key = KeyOf(title, artist);
        if (refresh) return FetchAndStoreAsync(key, title, artist, album, durationMs, refresh: true);
        return _inFlight.GetOrAdd(key, k => RunAsync(k, title, artist, album, durationMs));
    }

    private async Task<LyricsResult> RunAsync(string key, string title, string artist, string album, double durationMs)
    {
        try
        {
            return await FetchAndStoreAsync(key, title, artist, album, durationMs, refresh: false).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    private async Task<LyricsResult> FetchAndStoreAsync(string key, string title, string artist, string album, double durationMs, bool refresh)
    {
        if (string.IsNullOrWhiteSpace(title)) return new LyricsResult { Status = "none" };

        string file = Path.Combine(_cacheDir, Hash(key) + ".json");
        if (!refresh)
        {
            var cached = ReadCache(file);
            if (cached != null && (cached.Status != "none" || DateTime.UtcNow - cached.FetchedUtc < RetryNotFound))
            {
                cached.FromCache = true;
                return cached;
            }
        }

        LyricsResult result;
        try
        {
            result = await LookupAsync(title, artist, album, durationMs).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new LyricsResult { Status = "error", Error = FriendlyError(ex), FetchedUtc = DateTime.UtcNow };
        }

        result.FetchedUtc = DateTime.UtcNow;
        try
        {
            MediaHttp.WriteAtomic(file, JsonSerializer.SerializeToUtf8Bytes(result, CacheJson));
            if (Interlocked.Increment(ref _writes) % 25 == 0) _ = Task.Run(TrimCache);
        }
        catch
        {
            // The cache is an optimisation only.
        }
        return result;
    }

    private static string FriendlyError(Exception ex) => ex switch
    {
        TaskCanceledException => "LRCLIB did not answer in time.",
        HttpRequestException h when h.StatusCode is { } code => $"LRCLIB returned {(int)code}.",
        HttpRequestException => "Could not reach LRCLIB. Check the internet connection.",
        _ => ex.Message
    };

    private LyricsResult? ReadCache(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var result = JsonSerializer.Deserialize<LyricsResult>(File.ReadAllBytes(file), CacheJson);
            if (result == null) return null;
            try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch { }
            return result;
        }
        catch
        {
            return null;
        }
    }

    private void TrimCache()
    {
        try
        {
            if (!Directory.Exists(_cacheDir)) return;
            var dir = new DirectoryInfo(_cacheDir);
            foreach (var f in dir.GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepCacheFiles))
            {
                try { f.Delete(); } catch { }
            }
            foreach (var t in dir.GetFiles("*.tmp").Where(t => t.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-5)))
            {
                try { t.Delete(); } catch { }
            }
        }
        catch
        {
            // Not important.
        }
    }

    // ---------- Lookup ----------

    private async Task<LyricsResult> LookupAsync(string title, string artist, string album, double durationMs)
    {
        double durationSec = durationMs > 0 ? durationMs / 1000.0 : 0;
        var candidates = Candidates(title, artist);
        Record? plainOnly = null;

        // 1. Exact match. LRCLIB needs the duration within about 2 s, so only when it is known.
        if (durationSec >= 1 && durationSec <= 3600)
        {
            foreach (var (t, a) in candidates)
            {
                var exact = await GetExactAsync(t, a, album, durationSec).ConfigureAwait(false)
                    ?? (album.Length > 0 ? await GetExactAsync(t, a, "", durationSec).ConfigureAwait(false) : null);
                if (exact == null) continue;
                if (exact.HasSynced || exact.Instrumental) return exact.ToResult();
                plainOnly ??= exact;
                break;
            }
        }

        // 2. Search, preferring synced lyrics with a matching length.
        Record? best = null;
        double bestScore = double.MinValue;
        foreach (var (t, a) in candidates)
        {
            var found = await SearchAsync((t + " " + a).Trim()).ConfigureAwait(false);
            foreach (var r in found)
            {
                double score = Score(r, t, a, durationSec);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = r;
                }
            }
            if (best != null && best.HasSynced && bestScore >= 60) break;
        }

        if (best != null && bestScore >= 40)
        {
            if (best.HasSynced || plainOnly == null) return best.ToResult();
        }
        if (plainOnly != null) return plainOnly.ToResult();
        return new LyricsResult { Status = "none", TrackName = title, ArtistName = artist };
    }

    /// <summary>Title/artist pairs to try: as reported, then cleaned up (browsers report "Artist - Title (Official Video)").</summary>
    private static List<(string Title, string Artist)> Candidates(string title, string artist)
    {
        var list = new List<(string, string)>();
        void Add(string t, string a)
        {
            t = t.Trim();
            a = a.Trim();
            if (t.Length == 0) return;
            if (!list.Any(x => string.Equals(x.Item1, t, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Item2, a, StringComparison.OrdinalIgnoreCase)))
                list.Add((t, a));
        }

        string cleanArtist = Regex.Replace(artist, @"\s*-\s*Topic$|VEVO$|\s*\(Official\)$", "", RegexOptions.IgnoreCase).Trim();
        string primaryArtist = Regex.Split(cleanArtist, @"\s*(?:,|&|\bfeat\.?|\bft\.?|\bx\b)\s*", RegexOptions.IgnoreCase)[0].Trim();
        string cleanTitle = CleanTitle(title);

        Add(title, artist);
        Add(cleanTitle, cleanArtist);
        if (primaryArtist.Length > 0) Add(cleanTitle, primaryArtist);

        // "Artist - Title" in the title (YouTube and friends).
        int dash = cleanTitle.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            string left = cleanTitle[..dash].Trim();
            string right = CleanTitle(cleanTitle[(dash + 3)..]);
            // When the left part is the channel/artist ("Adele - Lovesong" by "AdeleVEVO"), the split is the best guess: try it first.
            string nl = Normalize(left), na = Normalize(cleanArtist);
            bool artistInTitle = na.Length == 0 || nl == na || nl.Contains(na) || na.Contains(nl);
            if (artistInTitle && right.Length > 0)
            {
                list.RemoveAll(x => string.Equals(x.Item1, right, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Item2, left, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, (right, left));
            }
            else
            {
                Add(right, left);
            }
        }
        return list;
    }

    private static string CleanTitle(string title)
    {
        string t = title;
        t = Regex.Replace(t, @"\s*[\(\[][^\)\]]*(official|video|audio|lyric|lyrics|visuali[sz]er|remaster|live|hd|hq|4k|explicit|clean|mv|m/v)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s*[\(\[]\s*(feat|ft|with)\.?\s[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+-\s+(\d{4}\s+)?remaster(ed)?(\s+\d{4})?.*$", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+-\s+(single|radio|album) (version|edit).*$", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+(feat|ft)\.?\s.*$", "", RegexOptions.IgnoreCase);
        return t.Trim().Trim('-', '|').Trim();
    }

    private static double Score(Record r, string title, string artist, double durationSec)
    {
        string nt = Normalize(title), na = Normalize(artist);
        string rt = Normalize(r.TrackName), ra = Normalize(r.ArtistName);
        double score = 0;
        if (rt == nt) score += 50;
        else if (rt.Length > 0 && nt.Length > 0 && (rt.Contains(nt) || nt.Contains(rt))) score += 30;
        else return -100;

        if (na.Length == 0) score += 5;
        else if (ra == na) score += 30;
        else if (ra.Length > 0 && (ra.Contains(na) || na.Contains(ra))) score += 20;
        else score -= 30;

        if (durationSec > 0 && r.Duration > 0)
        {
            double diff = Math.Abs(r.Duration - durationSec);
            if (diff <= 2) score += 25;
            else if (diff <= 5) score += 10;
            else if (diff > 15) score -= 40;
        }
        if (r.HasSynced) score += 15;
        else if (r.HasPlain) score += 5;
        else if (!r.Instrumental) score -= 50;
        return score;
    }

    private static async Task<Record?> GetExactAsync(string title, string artist, string album, double durationSec)
    {
        var query = new StringBuilder("get?track_name=").Append(Uri.EscapeDataString(title))
            .Append("&artist_name=").Append(Uri.EscapeDataString(artist));
        if (album.Length > 0) query.Append("&album_name=").Append(Uri.EscapeDataString(album));
        query.Append("&duration=").Append(Math.Round(durationSec).ToString(CultureInfo.InvariantCulture));

        using var response = await MediaHttp.Client.GetAsync(BaseUrl + query).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync().ConfigureAwait(false));
        return doc.RootElement.ValueKind == JsonValueKind.Object ? Record.From(doc.RootElement) : null;
    }

    private static async Task<List<Record>> SearchAsync(string q)
    {
        var list = new List<Record>();
        if (q.Length == 0) return list;
        using var response = await MediaHttp.Client.GetAsync(BaseUrl + "search?q=" + Uri.EscapeDataString(q)).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return list;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync().ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object) list.Add(Record.From(item));
        }
        return list;
    }

    private sealed class Record
    {
        public long Id;
        public string TrackName = "", ArtistName = "", AlbumName = "";
        public double Duration;
        public bool Instrumental;
        public string? Plain, Synced;
        public bool HasSynced => !string.IsNullOrWhiteSpace(Synced);
        public bool HasPlain => !string.IsNullOrWhiteSpace(Plain);

        public static Record From(JsonElement e) => new()
        {
            Id = e.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : 0,
            TrackName = Str(e, "trackName") ?? Str(e, "name") ?? "",
            ArtistName = Str(e, "artistName") ?? "",
            AlbumName = Str(e, "albumName") ?? "",
            Duration = e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
            Instrumental = e.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True,
            Plain = Str(e, "plainLyrics"),
            Synced = Str(e, "syncedLyrics")
        };

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public LyricsResult ToResult()
        {
            var result = new LyricsResult
            {
                TrackName = TrackName,
                ArtistName = ArtistName,
                AlbumName = AlbumName,
                DurationSec = Duration,
                SourceId = Id,
                Plain = (Plain ?? "").Replace("\r\n", "\n").Trim()
            };
            if (HasSynced)
            {
                result.Lines = ParseLrc(Synced!);
                if (result.Lines.Count > 0)
                {
                    result.Status = "synced";
                    if (result.Plain.Length == 0) result.Plain = string.Join("\n", result.Lines.Select(l => l.Text));
                    return result;
                }
            }
            if (result.Plain.Length > 0) result.Status = "plain";
            else result.Status = Instrumental ? "instrumental" : "none";
            return result;
        }
    }

    // ---------- LRC ----------

    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]", RegexOptions.Compiled);
    private static readonly Regex WordTag = new(@"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", RegexOptions.Compiled);
    private static readonly Regex OffsetTag = new(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Parses LRC text ("[01:02.34]line", several stamps per line allowed, [offset:ms]).</summary>
    public static List<LyricLine> ParseLrc(string lrc)
    {
        var lines = new List<LyricLine>();
        double offset = 0;
        foreach (string raw in lrc.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var off = OffsetTag.Match(line);
            if (off.Success)
            {
                offset = double.Parse(off.Groups[1].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var stamps = new List<double>();
            int pos = 0;
            Match m;
            while ((m = TimeTag.Match(line, pos)).Success && m.Index == pos)
            {
                double min = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                double sec = double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                stamps.Add((min * 60 + sec) * 1000);
                pos = m.Index + m.Length;
            }
            if (stamps.Count == 0) continue; // [ar:], [ti:] and other metadata
            string text = WordTag.Replace(line[pos..], "").Trim();
            foreach (double t in stamps) lines.Add(new LyricLine(Math.Max(0, Math.Round(t - offset)), text));
        }
        lines.Sort((a, b) => a.T.CompareTo(b.T));
        // A trailing empty stamp only marks the end of the song.
        while (lines.Count > 0 && lines[^1].Text.Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    // ---------- helpers ----------

    private static string Normalize(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string formD = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (char c in formD)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24].ToLowerInvariant();
}
