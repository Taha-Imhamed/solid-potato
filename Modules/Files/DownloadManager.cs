using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Files;

internal sealed class DownloadSegment
{
    public long Start { get; set; }
    /// <summary>Inclusive end, or -1 when the size is unknown.</summary>
    public long End { get; set; } = -1;
    public long Done { get; set; }
    [JsonIgnore] public long Length => End < 0 ? -1 : End - Start + 1;
    [JsonIgnore] public bool Finished => End >= 0 && Done >= Length;
}

internal sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Url { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Total size, or -1 when the server does not say.</summary>
    public long Total { get; set; } = -1;
    public bool Ranges { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public List<DownloadSegment> Segments { get; set; } = new();
    /// <summary>queued, scheduled, downloading, paused, verifying, done, error.</summary>
    public string Status { get; set; } = "queued";
    public string? Error { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>null = not checked, true = matches, false = mismatch.</summary>
    public bool? HashOk { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartAtUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }

    [JsonIgnore] public CancellationTokenSource? Cts;
    [JsonIgnore] public double Speed;
    [JsonIgnore] public long LastBytes;
    [JsonIgnore] public int Connections;

    [JsonIgnore] public long Downloaded => Segments.Sum(s => s.Done);
    [JsonIgnore] public string FinalPath => Path.Combine(Folder, FileName);
    [JsonIgnore] public string PartPath => FinalPath + ".mkdpart";
}

/// <summary>Shared token bucket for the optional speed limit (bytes per second, 0 = unlimited).</summary>
internal sealed class RateLimiter
{
    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _tokens;
    private double _last;
    public long Limit { get; set; }

    public async Task WaitAsync(int bytes, CancellationToken token)
    {
        while (true)
        {
            long limit = Limit;
            if (limit <= 0) return;
            double wait;
            lock (_lock)
            {
                double now = _clock.Elapsed.TotalSeconds;
                double bucket = Math.Max(limit, 64 * 1024);
                _tokens = Math.Min(bucket, _tokens + (now - _last) * limit);
                _last = now;
                if (_tokens >= bytes) { _tokens -= bytes; return; }
                wait = (bytes - _tokens) / limit;
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait, 0.01, 1)), token).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Segmented HTTP downloads. When the server supports Range requests a file is split into
/// segments fetched in parallel into one pre-sized ".mkdpart" file; segment progress is saved,
/// so a download continues where it stopped, also after the app restarts (If-Range guards
/// against the file having changed on the server). Without Range support it is one stream that
/// restarts from zero when resumed.
/// </summary>
internal sealed class DownloadManager : IDisposable
{
    private const int MaxActive = 3;
    private const long MinSegmentBytes = 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };

    private readonly object _lock = new();
    private readonly List<DownloadItem> _items = new();
    private readonly string _stateFile;
    private readonly System.Threading.Timer _ticker;
    private readonly RateLimiter _limiter = new();
    private bool _disposed;
    private DateTime _lastSave;
    private bool _anyFinishedThisRun;

    /// <summary>Raised (any thread) when the list or progress changed.</summary>
    public event Action? Changed;
    /// <summary>Raised (any thread) when a download finished or failed: (item, ok).</summary>
    public event Action<DownloadItem, bool>? Finished;
    /// <summary>Raised (any thread) when nothing is left to download after at least one finished.</summary>
    public event Action? AllFinished;

    public int Segments { get; set; } = 6;
    public long SpeedLimit { get => _limiter.Limit; set => _limiter.Limit = Math.Max(0, value); }

    public DownloadManager(string stateFile)
    {
        _stateFile = stateFile;
        Load();
        _ticker = new System.Threading.Timer(_ => Tick(), null, 1000, 1000);
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None, // Ranges are byte offsets of the raw body.
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            MaxConnectionsPerServer = 24,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0 (Windows; download manager)");
        return client;
    }

    // ---------- Persistence ----------

    private void Load()
    {
        try
        {
            if (!File.Exists(_stateFile)) return;
            var items = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(_stateFile), Json) ?? new();
            foreach (var item in items)
            {
                // Interrupted by an app exit: continue automatically.
                if (item.Status is "downloading" or "verifying") item.Status = "queued";
                _items.Add(item);
            }
        }
        catch
        {
            // A damaged state file: start with an empty list.
        }
    }

    private void Save()
    {
        try
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(_items, Json);
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
            string temp = _stateFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _stateFile, overwrite: true);
            _lastSave = DateTime.UtcNow;
        }
        catch { }
    }

    // ---------- Public operations (thread-safe) ----------

    public List<DownloadItem> Snapshot()
    {
        lock (_lock) return _items.ToList();
    }

    public bool AnyActive()
    {
        lock (_lock) return _items.Any(i => i.Status is "downloading" or "verifying");
    }

    public DownloadItem Add(string url, string folder, string? sha256, DateTime? startAtUtc)
    {
        var item = new DownloadItem
        {
            Url = url,
            Folder = folder,
            FileName = NameFromUrl(url),
            Sha256 = string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim().ToUpperInvariant(),
            StartAtUtc = startAtUtc,
            Status = startAtUtc.HasValue && startAtUtc > DateTime.UtcNow ? "scheduled" : "queued"
        };
        lock (_lock) _items.Insert(0, item);
        Save();
        Pump();
        Changed?.Invoke();
        return item;
    }

    public void Pause(string id)
    {
        lock (_lock)
        {
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null || item.Status is "done" or "verifying") return;
            item.Status = "paused";
            item.Cts?.Cancel();
        }
        Save();
        Changed?.Invoke();
    }

    public void Resume(string id)
    {
        lock (_lock)
        {
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null || item.Status is not ("paused" or "error" or "scheduled")) return;
            ResetIfSpent(item);
            item.Status = "queued";
            item.Error = null;
            item.StartAtUtc = null;
        }
        Save();
        Pump();
        Changed?.Invoke();
    }

    /// <summary>A retry after a hash mismatch (or with the partial file gone) downloads again from the start, to a new name.</summary>
    private static void ResetIfSpent(DownloadItem item)
    {
        bool allDone = item.Segments.Count > 0 && item.Segments.All(s => s.Finished);
        if (item.HashOk == false || (item.Segments.Count > 0 && !File.Exists(item.PartPath) && (allDone || item.Ranges)))
        {
            item.Segments.Clear();
            item.HashOk = null;
            item.Total = -1;
            item.FileName = NameFromUrl(item.Url);
        }
    }

    public void PauseAll()
    {
        lock (_lock)
        {
            foreach (var item in _items.Where(i => i.Status is "downloading" or "queued"))
            {
                item.Status = "paused";
                item.Cts?.Cancel();
            }
        }
        Save();
        Changed?.Invoke();
    }

    public void ResumeAll()
    {
        lock (_lock)
        {
            foreach (var item in _items.Where(i => i.Status is "paused" or "error"))
            {
                ResetIfSpent(item);
                item.Status = "queued";
                item.Error = null;
            }
        }
        Save();
        Pump();
        Changed?.Invoke();
    }

    /// <summary>Removes an entry. Deletes only its unfinished ".mkdpart" file, never a finished download.</summary>
    public void Remove(string id)
    {
        DownloadItem? item;
        lock (_lock)
        {
            item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null) return;
            _items.Remove(item);
            item.Status = "removed";
            item.Cts?.Cancel();
        }
        var removed = item;
        _ = Task.Run(async () =>
        {
            await Task.Delay(500).ConfigureAwait(false); // Let the segment tasks close the file.
            try { if (File.Exists(removed.PartPath)) File.Delete(removed.PartPath); } catch { }
        });
        Save();
        Changed?.Invoke();
    }

    public void ClearFinished()
    {
        lock (_lock) _items.RemoveAll(i => i.Status == "done");
        Save();
        Changed?.Invoke();
    }

    // ---------- Scheduler ----------

    private void Tick()
    {
        if (_disposed) return;
        bool changed = false;
        lock (_lock)
        {
            foreach (var item in _items)
            {
                if (item.Status == "scheduled" && item.StartAtUtc <= DateTime.UtcNow)
                {
                    item.Status = "queued";
                    changed = true;
                }
                if (item.Status == "downloading")
                {
                    long now = item.Downloaded;
                    double instant = Math.Max(0, now - item.LastBytes);
                    item.Speed = item.Speed <= 0 ? instant : item.Speed * 0.6 + instant * 0.4;
                    item.LastBytes = now;
                    changed = true;
                }
                else
                {
                    item.Speed = 0;
                }
            }
        }
        if (changed)
        {
            Pump();
            if ((DateTime.UtcNow - _lastSave).TotalSeconds >= 2) Save();
            Changed?.Invoke();
        }
    }

    private void Pump()
    {
        var start = new List<DownloadItem>();
        lock (_lock)
        {
            if (_disposed) return;
            int active = _items.Count(i => i.Status is "downloading" or "verifying");
            foreach (var item in _items.AsEnumerable().Reverse()) // Oldest first.
            {
                if (active >= MaxActive) break;
                if (item.Status != "queued") continue;
                item.Status = "downloading";
                item.Error = null;
                item.Cts = new CancellationTokenSource();
                item.LastBytes = item.Downloaded;
                item.Speed = 0;
                start.Add(item);
                active++;
            }
        }
        foreach (var item in start) _ = Task.Run(() => RunAsync(item));
    }

    // ---------- Download ----------

    private async Task RunAsync(DownloadItem item)
    {
        var token = item.Cts!.Token;
        try
        {
            if (item.Segments.Count == 0) await ProbeAsync(item, token).ConfigureAwait(false);
            Directory.CreateDirectory(item.Folder);

            bool restart;
            do
            {
                restart = false;
                if (!item.Ranges)
                {
                    // No resume without ranges: start over.
                    foreach (var s in item.Segments) s.Done = 0;
                }

                using (var handle = File.OpenHandle(item.PartPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete))
                {
                    if (!item.Ranges) RandomAccess.SetLength(handle, Math.Max(0, item.Total)); // Drops leftovers of an earlier try.
                    else if (RandomAccess.GetLength(handle) != item.Total) RandomAccess.SetLength(handle, item.Total);
                    var tasks = item.Segments.Where(s => !s.Finished).Select(s => SegmentAsync(item, s, handle, token)).ToList();
                    var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                    if (results.Any(r => r == SegmentResult.Restart))
                    {
                        // The server ignored the range or the file changed: download it again as one stream.
                        item.Ranges = false;
                        item.Segments = new List<DownloadSegment> { new() { Start = 0, End = item.Total > 0 ? item.Total - 1 : -1 } };
                        restart = true;
                    }
                }
            }
            while (restart && !token.IsCancellationRequested);

            token.ThrowIfCancellationRequested();
            await CompleteAsync(item).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Paused or removed: progress is kept in the segments.
            // At app exit the status stays "downloading", so it continues at the next start.
            lock (_lock) { if (item.Status == "downloading" && !_disposed) item.Status = "paused"; }
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                if (item.Status != "removed")
                {
                    item.Status = "error";
                    item.Error = Short(ex);
                }
            }
            Finished?.Invoke(item, false);
        }
        finally
        {
            item.Connections = 0;
            item.Cts?.Dispose();
            item.Cts = null;
            if (!_disposed) Save();
            Changed?.Invoke();
            Pump();
            CheckAllFinished();
        }
    }

    private static string Short(Exception ex)
    {
        var e = ex is AggregateException agg ? agg.InnerException ?? ex : ex;
        if (e is HttpRequestException h && h.StatusCode is { } code) return $"Server answered {(int)code} {code}.";
        return e.Message.Length > 160 ? e.Message[..160] : e.Message;
    }

    private async Task ProbeAsync(DownloadItem item, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
        request.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long total = -1;
        bool ranges = false;
        if (response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.Length is long len)
        {
            total = len;
            ranges = true;
        }
        else if (response.Content.Headers.ContentLength is long cl)
        {
            total = cl;
        }

        string? name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName;
        name = string.IsNullOrWhiteSpace(name) ? NameFromUrl(response.RequestMessage?.RequestUri?.ToString() ?? item.Url) : Sanitize(name.Trim('"'));

        lock (_lock)
        {
            item.Total = total;
            item.Ranges = ranges && total > 0;
            item.ETag = response.Headers.ETag?.ToString();
            item.LastModified = response.Content.Headers.LastModified?.ToString("R");
            item.FileName = UniqueName(item.Folder, name);

            int count = item.Ranges ? (int)Math.Clamp(total / MinSegmentBytes, 1, Math.Clamp(Segments, 1, 16)) : 1;
            item.Segments = new List<DownloadSegment>();
            if (total <= 0)
            {
                item.Segments.Add(new DownloadSegment { Start = 0, End = -1 });
            }
            else
            {
                long size = total / count;
                for (int i = 0; i < count; i++)
                {
                    long start = i * size;
                    long end = i == count - 1 ? total - 1 : start + size - 1;
                    item.Segments.Add(new DownloadSegment { Start = start, End = end });
                }
            }
        }
        Save();
    }

    private enum SegmentResult { Done, Restart }

    private async Task<SegmentResult> SegmentAsync(DownloadItem item, DownloadSegment seg, SafeFileHandle handle, CancellationToken token)
    {
        int attempt = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Interlocked.Increment(ref item.Connections);
                using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
                long from = seg.Start + seg.Done;
                bool ranged = item.Ranges;
                if (ranged)
                {
                    request.Headers.Range = new RangeHeaderValue(from, seg.End);
                    if (item.ETag != null && EntityTagHeaderValue.TryParse(item.ETag, out var etag) && !etag.IsWeak)
                        request.Headers.IfRange = new RangeConditionHeaderValue(etag);
                    else if (item.LastModified != null && DateTimeOffset.TryParse(item.LastModified, out var lm))
                        request.Headers.IfRange = new RangeConditionHeaderValue(lm);
                }

                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (ranged && response.StatusCode != HttpStatusCode.PartialContent) return SegmentResult.Restart;

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                byte[] buffer = new byte[64 * 1024];
                while (true)
                {
                    int want = buffer.Length;
                    if (seg.End >= 0) want = (int)Math.Min(want, seg.Length - seg.Done);
                    if (want <= 0) break;
                    if (_limiter.Limit > 0) want = (int)Math.Min(want, Math.Max(4096, _limiter.Limit / 8));

                    int n = await stream.ReadAsync(buffer.AsMemory(0, want), token).ConfigureAwait(false);
                    if (n <= 0) break;
                    await _limiter.WaitAsync(n, token).ConfigureAwait(false);
                    RandomAccess.Write(handle, buffer.AsSpan(0, n), seg.Start + seg.Done);
                    seg.Done += n;
                    attempt = 0;
                }

                if (seg.End < 0)
                {
                    // Unknown length: the stream ending is the end of the file.
                    lock (_lock) { seg.End = seg.Done - 1; item.Total = seg.Done; }
                    return SegmentResult.Done;
                }
                if (seg.Finished) return SegmentResult.Done;
                throw new IOException("The connection closed early.");
            }
            catch (OperationCanceledException) { throw; }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.Unauthorized)
            {
                throw;
            }
            catch when (++attempt <= 5)
            {
                if (!item.Ranges) seg.Done = 0;
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * attempt)), token).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref item.Connections);
            }
        }
    }

    private async Task CompleteAsync(DownloadItem item)
    {
        lock (_lock) item.Status = "verifying";
        Changed?.Invoke();

        long size = new FileInfo(item.PartPath).Length;
        if (item.Total > 0 && size != item.Total) throw new IOException($"Size mismatch: got {size} of {item.Total} bytes.");

        string final = item.FinalPath;
        if (File.Exists(final))
        {
            item.FileName = UniqueName(item.Folder, item.FileName);
            final = item.FinalPath;
        }
        File.Move(item.PartPath, final);
        MarkOfTheWeb(final, item.Url);

        if (item.Sha256 != null)
        {
            await using var fs = new FileStream(final, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(fs).ConfigureAwait(false));
            item.HashOk = hash.Equals(item.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        lock (_lock)
        {
            item.Status = item.HashOk == false ? "error" : "done";
            item.Error = item.HashOk == false ? "SHA-256 does not match. The file may be damaged or tampered with." : null;
            item.FinishedUtc = DateTime.UtcNow;
            if (item.Status == "done") _anyFinishedThisRun = true;
        }
        Finished?.Invoke(item, item.Status == "done");
    }

    private void CheckAllFinished()
    {
        bool fire;
        lock (_lock)
        {
            // Paused items block it too: the user means to finish them, so the PC must not shut down under them.
            fire = _anyFinishedThisRun && !_disposed && !_items.Any(i => i.Status is "downloading" or "queued" or "scheduled" or "verifying" or "paused");
            if (fire) _anyFinishedThisRun = false;
        }
        if (fire) AllFinished?.Invoke();
    }

    /// <summary>Downloads by an elevated app get no Mark of the Web from Windows; add it like a browser does.</summary>
    private static void MarkOfTheWeb(string path, string url)
    {
        try
        {
            File.WriteAllText(path + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n");
        }
        catch { }
    }

    // ---------- Names ----------

    public static string NameFromUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            string last = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "").Trim('/');
            if (last.Length > 0) return Sanitize(last);
            return Sanitize(uri.Host) + ".download";
        }
        catch
        {
            return "download";
        }
    }

    private static string Sanitize(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        if (name.Length > 150) name = name[..150];
        return name.Length == 0 ? "download" : name;
    }

    private string UniqueName(string folder, string name)
    {
        string baseName = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        string candidate = name;
        for (int i = 1; i < 1000; i++)
        {
            string full = Path.Combine(folder, candidate);
            bool taken;
            lock (_lock) taken = _items.Any(x => x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) && x.FileName.Equals(candidate, StringComparison.OrdinalIgnoreCase) && x.Status != "done" && x.Segments.Count > 0);
            if (!File.Exists(full) && !File.Exists(full + ".mkdpart") && !taken) return candidate;
            candidate = $"{baseName} ({i}){ext}";
        }
        return Guid.NewGuid().ToString("N")[..8] + ext;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var item in _items) item.Cts?.Cancel();
        }
        _ticker.Dispose();
        // Keep "downloading" in the saved state so they continue at the next start.
        Save();
    }
}
