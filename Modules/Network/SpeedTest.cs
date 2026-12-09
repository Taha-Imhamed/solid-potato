using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>One finished speed test, kept in the history.</summary>
public sealed class SpeedResult
{
    public DateTime Time { get; set; }
    public double Down { get; set; }
    public double Up { get; set; }
    public double Ping { get; set; }
    public double Jitter { get; set; }
    public string Server { get; set; } = "";
}

/// <summary>
/// Speed test against Cloudflare (speed.cloudflare.com): latency/jitter from small requests,
/// download with parallel __down streams and upload with parallel __up posts, about 10 s each.
/// </summary>
internal static class SpeedTest
{
    private const string Base = "https://speed.cloudflare.com";
    private static readonly TimeSpan DownloadTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan UploadTime = TimeSpan.FromSeconds(8);

    /// <param name="progress">Receives { phase, mbps, progress, ping, jitter } updates (any thread).</param>
    /// <param name="maxDownBytes">Stop the download after this many bytes even if 10 s have not passed.</param>
    /// <param name="maxUpBytes">Same for the upload.</param>
    public static async Task<SpeedResult> RunAsync(Action<object> progress, long maxDownBytes, long maxUpBytes, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 8,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/1.0");
        client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };

        var result = new SpeedResult { Time = DateTime.Now };

        // ---- latency ----
        progress(new { phase = "ping", progress = 0.0 });
        var samples = new List<double>();
        const int pingCount = 12;
        for (int i = 0; i <= pingCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/__down?bytes=0&r={Guid.NewGuid():N}");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
            double ms = sw.Elapsed.TotalMilliseconds;
            response.EnsureSuccessStatusCode();
            await response.Content.ReadAsByteArrayAsync(ct);
            if (i == 0)
            {
                result.Server = ServerName(response); // First request includes the TLS handshake: not counted.
                continue;
            }
            ms = Math.Max(0.1, ms - ServerTime(response));
            samples.Add(ms);
            result.Ping = Median(samples);
            result.Jitter = Jitter(samples);
            progress(new { phase = "ping", progress = i / (double)pingCount, ping = result.Ping, jitter = result.Jitter, server = result.Server });
        }

        // ---- download ----
        result.Down = await MeasureAsync("download", progress, DownloadTime, maxDownBytes, streams: 6, ct,
            async (counter, remaining, token) =>
            {
                long chunk = DownloadChunk(remaining / 6);
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{Base}/__down?bytes={chunk}&r={Guid.NewGuid():N}");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (!counter(read)) return;
                }
            });

        progress(new { phase = "download", mbps = result.Down, progress = 1.0, final = result.Down });

        // ---- upload ----
        result.Up = await MeasureAsync("upload", progress, UploadTime, maxUpBytes, streams: 4, ct,
            async (counter, remaining, token) =>
            {
                long chunk = Math.Clamp(Math.Min(maxUpBytes / 4, remaining), 256_000, 8_000_000);
                using var content = new CountingContent(chunk, counter);
                using var response = await client.PostAsync($"{Base}/__up?r={Guid.NewGuid():N}", content, token);
                response.EnsureSuccessStatusCode();
            });

        progress(new { phase = "upload", mbps = result.Up, progress = 1.0, final = result.Up });
        result.Time = DateTime.Now;
        return result;
    }

    /// <summary>
    /// Runs <paramref name="streams"/> parallel workers that repeat <paramref name="worker"/> until the time or
    /// byte budget is used up, reporting live Mbps. Returns the average Mbps after a short warm-up.
    /// </summary>
    private static async Task<double> MeasureAsync(string phase, Action<object> progress, TimeSpan duration, long maxBytes,
        int streams, CancellationToken ct, Func<Func<int, bool>, long, CancellationToken, Task> worker)
    {
        string? lastError = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long total = 0;
        var clock = Stopwatch.StartNew();
        var history = new List<(double T, long Bytes)> { (0, 0) };
        object historyLock = new();
        int failures = 0;

        // Returns false when the budget is used up (the worker should stop).
        bool Count(int bytes)
        {
            long now = Interlocked.Add(ref total, bytes);
            if (now >= maxBytes || clock.Elapsed >= duration)
            {
                try { stop.Cancel(); } catch { }
                return false;
            }
            return true;
        }

        async Task Loop()
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await worker(Count, Math.Max(0, maxBytes - Interlocked.Read(ref total)), stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception) when (stop.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    lastError = ex.Message;
                    if (Interlocked.Increment(ref failures) >= 6) return;
                    await Task.Delay(200, stop.Token).ContinueWith(_ => { });
                }
            }
        }

        var workers = Enumerable.Range(0, streams).Select(_ => Task.Run(Loop)).ToList();
        var all = Task.WhenAll(workers);
        stop.CancelAfter(duration + TimeSpan.FromSeconds(2));

        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(200));
            double t = clock.Elapsed.TotalSeconds;
            long bytes = Interlocked.Read(ref total);
            double mbps;
            lock (historyLock)
            {
                history.Add((t, bytes));
                var window = history.LastOrDefault(h => t - h.T >= 1.0);
                if (window == default) window = history[0];
                mbps = t - window.T > 0 ? (bytes - window.Bytes) * 8 / (t - window.T) / 1_000_000 : 0;
            }
            double fraction = Math.Min(1, Math.Max(t / duration.TotalSeconds, bytes / (double)maxBytes));
            progress(new { phase, mbps = Math.Round(mbps, 1), progress = fraction });
        }

        try { await all; } catch { }
        ct.ThrowIfCancellationRequested();

        double elapsed = clock.Elapsed.TotalSeconds;
        long finalBytes = Interlocked.Read(ref total);
        if (finalBytes == 0)
            throw new HttpRequestException($"The {phase} test did not get any data through" + (lastError != null ? $" ({lastError})." : "."));

        // Skip the first second (TCP slow start) when the run was long enough.
        (double T, long Bytes) start = (0, 0);
        if (elapsed > 3)
        {
            lock (historyLock) start = history.FirstOrDefault(h => h.T >= 1.0);
        }
        double span = Math.Max(0.05, elapsed - start.T);
        return Math.Round((finalBytes - start.Bytes) * 8 / span / 1_000_000, 1);
    }

    /// <summary>Request body of N bytes that counts what is written and stops early when told to.</summary>
    private sealed class CountingContent : HttpContent
    {
        private static readonly byte[] Block = CreateBlock();
        private readonly long _length;
        private readonly Func<int, bool> _counter;

        public CountingContent(long length, Func<int, bool> counter)
        {
            _length = length;
            _counter = counter;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        private static byte[] CreateBlock()
        {
            var block = new byte[64 * 1024];
            new Random(42).NextBytes(block); // Incompressible.
            return block;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            long written = 0;
            while (written < _length)
            {
                int n = (int)Math.Min(Block.Length, _length - written);
                await stream.WriteAsync(Block.AsMemory(0, n), cancellationToken);
                written += n;
                if (!_counter(n)) throw new OperationCanceledException();
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }

    // ---------- helpers ----------

    /// <summary>
    /// speed.cloudflare.com only serves certain sizes (others get 403), so use the ones its own test uses,
    /// the biggest that fits the per-stream share of the remaining budget.
    /// </summary>
    private static long DownloadChunk(long share)
    {
        long[] sizes = { 25_000_000, 10_000_000, 1_000_000, 100_000 };
        foreach (long size in sizes)
        {
            if (size <= share) return size;
        }
        return sizes[^1];
    }

    private static string ServerName(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("cf-meta-colo", out var colo)) return colo.FirstOrDefault() ?? "";
        if (response.Headers.TryGetValues("cf-ray", out var ray))
        {
            string value = ray.FirstOrDefault() ?? "";
            int dash = value.LastIndexOf('-');
            if (dash > 0) return value[(dash + 1)..];
        }
        return "";
    }

    /// <summary>Cloudflare reports its own processing time in Server-Timing (cfRequestDuration;dur=ms).</summary>
    private static double ServerTime(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Server-Timing", out var values)) return 0;
        foreach (string value in values)
        {
            int at = value.IndexOf("dur=", StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            string number = new(value[(at + 4)..].TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) && ms < 1000) return ms;
        }
        return 0;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        double median = sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        return Math.Round(median, 1);
    }

    private static double Jitter(List<double> values)
    {
        if (values.Count < 2) return 0;
        double sum = 0;
        for (int i = 1; i < values.Count; i++) sum += Math.Abs(values[i] - values[i - 1]);
        return Math.Round(sum / (values.Count - 1), 1);
    }
}
