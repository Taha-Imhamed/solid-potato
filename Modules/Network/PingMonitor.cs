using System.Net.NetworkInformation;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>A host in the ping monitor (stored in settings).</summary>
public sealed class PingHostSetting
{
    public string Host { get; set; } = "";
    public string Label { get; set; } = "";
}

/// <summary>Live state of one monitored host.</summary>
internal sealed class PingHostState
{
    public const int HistorySize = 60;

    public string Host { get; init; } = "";
    public string Label { get; init; } = "";
    public string Resolved { get; set; } = "";
    /// <summary>Round-trip times in ms, oldest first; null = lost.</summary>
    public List<long?> Samples { get; } = new();
    public int LostInARow { get; set; }
    public int HighInARow { get; set; }
    public DateTime LastHighAlert { get; set; } = DateTime.MinValue;
    public DateTime LastLossAlert { get; set; } = DateTime.MinValue;

    public object ToPayload()
    {
        List<long?> samples;
        lock (Samples) samples = Samples.ToList();
        var ok = samples.Where(s => s.HasValue).Select(s => s!.Value).ToList();
        return new
        {
            host = Host,
            label = Label,
            resolved = Resolved,
            last = samples.Count > 0 ? samples[^1] : null,
            avg = ok.Count > 0 ? Math.Round(ok.Average(), 1) : (double?)null,
            max = ok.Count > 0 ? ok.Max() : (long?)null,
            min = ok.Count > 0 ? ok.Min() : (long?)null,
            loss = samples.Count > 0 ? Math.Round(100.0 * (samples.Count - ok.Count) / samples.Count, 1) : 0,
            samples
        };
    }
}

/// <summary>Pings a list of hosts once a second while active.</summary>
internal sealed class PingMonitor : IDisposable
{
    public const string GatewayToken = "gateway";

    private readonly object _lock = new();
    private readonly Func<string> _gateway;
    private List<PingHostState> _hosts = new();
    private Timer? _timer;
    private int _ticking;
    private bool _disposed;

    public PingMonitor(Func<string> gateway) => _gateway = gateway;

    /// <summary>After each round (thread pool).</summary>
    public event Action<List<PingHostState>>? Ticked;

    public bool Active { get; private set; }

    public void Configure(IEnumerable<PingHostSetting> hosts)
    {
        lock (_lock)
        {
            var old = _hosts.ToDictionary(h => h.Host, StringComparer.OrdinalIgnoreCase);
            _hosts = hosts.Select(h => old.TryGetValue(h.Host, out var existing) && existing.Label == h.Label
                ? existing
                : new PingHostState { Host = h.Host, Label = h.Label }).ToList();
        }
    }

    public List<PingHostState> Snapshot()
    {
        lock (_lock) return _hosts.ToList();
    }

    public void SetActive(bool active)
    {
        lock (_lock)
        {
            if (_disposed || active == Active) return;
            Active = active;
            if (active)
            {
                _timer ??= new Timer(_ => _ = TickAsync(), null, Timeout.Infinite, Timeout.Infinite);
                _timer.Change(0, 1000);
            }
            else
            {
                _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    private async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return; // Previous round still running.
        try
        {
            var hosts = Snapshot();
            string gateway = "";
            try { gateway = _gateway(); } catch { }

            await Task.WhenAll(hosts.Select(async host =>
            {
                string target = host.Host.Equals(GatewayToken, StringComparison.OrdinalIgnoreCase) ? gateway : host.Host;
                host.Resolved = target;
                long? rtt = null;
                if (target.Length > 0)
                {
                    try
                    {
                        using var ping = new Ping();
                        var reply = await ping.SendPingAsync(target, 900);
                        if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
                    }
                    catch
                    {
                        // Name did not resolve or network down: counts as lost.
                    }
                }
                lock (host.Samples)
                {
                    host.Samples.Add(rtt);
                    if (host.Samples.Count > PingHostState.HistorySize) host.Samples.RemoveAt(0);
                }
                host.LostInARow = rtt.HasValue ? 0 : host.LostInARow + 1;
            }));

            if (!_disposed && Active) Ticked?.Invoke(hosts);
        }
        catch
        {
            // Never throw from the timer.
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            Active = false;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
