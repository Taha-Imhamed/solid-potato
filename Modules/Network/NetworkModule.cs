using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using QRCoder;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>
/// Network view: connection overview with live throughput, a Cloudflare speed test with history,
/// a LAN device scan, a ping monitor with alerts, saved Wi-Fi passwords (admin only) and a "join this
/// Wi-Fi" QR code for the connected network or any saved profile.
/// Page side: wwwroot/modules/network.js.
/// </summary>
public sealed class NetworkModule : IAppModule
{
    private const long DefaultMaxDownBytes = 1_000_000_000;
    private const long DefaultMaxUpBytes = 250_000_000;

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private PingMonitor _ping = null!;
    private Timer? _liveTimer;
    private NetSnapshot _net = new();
    private (long Rx, long Tx, DateTime At)? _lastCounters;
    private volatile bool _visible;
    private CancellationTokenSource? _speedCts;
    private CancellationTokenSource? _scanCts;
    private readonly object _lock = new();
    private bool _disposed;

    public string Id => "network";

    public sealed class Settings
    {
        public List<PingHostSetting> PingHosts { get; set; } = new()
        {
            new() { Host = "1.1.1.1", Label = "Cloudflare DNS" },
            new() { Host = "8.8.8.8", Label = "Google DNS" },
            new() { Host = PingMonitor.GatewayToken, Label = "Router" }
        };
        public bool PingEnabled { get; set; }
        public bool PingWhenHidden { get; set; } = true;
        public bool PingAlerts { get; set; } = true;
        public int PingThresholdMs { get; set; } = 150;
        public int PingLossCount { get; set; } = 3;
        public int AlertCooldownMinutes { get; set; } = 5;
        public List<SpeedResult> SpeedHistory { get; set; } = new();
    }

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        Sanitize(_settings);

        _ping = new PingMonitor(() => _net.Gateway);
        _ping.Configure(_settings.PingHosts);
        _ping.Ticked += OnPingTick;

        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        context.RegisterAction("network.speedtest", _ => StartSpeedTest(DefaultMaxDownBytes, DefaultMaxUpBytes, fromKey: true));
        context.RegisterAction("network.ping", target =>
        {
            bool on = target switch { "on" => true, "off" => false, _ => !_settings.PingEnabled };
            _ctx.OnUi(() =>
            {
                SetPingEnabled(on);
                _ctx.Notify("Ping monitor", on ? "Ping monitor is on." : "Ping monitor is off.");
            });
            return null;
        });
        // network.wifiqr: target is a saved profile name or "current". Opens the dashboard on the QR code.
        context.RegisterAction("network.wifiqr", target =>
        {
            string name = string.IsNullOrWhiteSpace(target) ? "current" : target.Trim();
            _ctx.ShowDashboard("network");
            _ctx.Post("network.showWifiQr", new { name });
            return null;
        });

        _ = Task.Run(() =>
        {
            RefreshInfo(post: false);
            UpdatePingActivity();
        });
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "watch":
                _visible = ModuleContext.GetBool(payload, "on");
                SetLive(_visible);
                UpdatePingActivity();
                if (_visible)
                {
                    PostSettings();
                    _ = Task.Run(() => RefreshInfo(post: true));
                    PostPings(_ping.Snapshot());
                }
                break;
            case "info":
                _ = Task.Run(() => RefreshInfo(post: true));
                break;
            case "publicIp":
                _ = Task.Run(FetchPublicIpAsync);
                break;
            case "speedtest":
            {
                // Optional caps (MB) let a quick test stay small.
                double downMb = ModuleContext.GetDouble(payload, "maxDownMb");
                double upMb = ModuleContext.GetDouble(payload, "maxUpMb");
                string? error = StartSpeedTest(downMb > 0 ? (long)(downMb * 1_000_000) : DefaultMaxDownBytes,
                    upMb > 0 ? (long)(upMb * 1_000_000) : DefaultMaxUpBytes, fromKey: false);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "speedtestCancel":
                lock (_lock) _speedCts?.Cancel();
                break;
            case "clearHistory":
                _settings.SpeedHistory.Clear();
                _ctx.SaveSettings(_settings);
                PostSettings();
                break;
            case "scan":
                StartScan();
                break;
            case "scanCancel":
                lock (_lock) _scanCts?.Cancel();
                break;
            case "setPing":
                ApplyPingSettings(payload);
                break;
            case "addHost":
                AddHost(ModuleContext.GetString(payload, "host"), ModuleContext.GetString(payload, "label"));
                break;
            case "removeHost":
                RemoveHost(ModuleContext.GetString(payload, "host"));
                break;
            case "wifiList":
                _ = Task.Run(PostWifiProfiles);
                break;
            case "wifiKey":
                RevealKey(ModuleContext.GetString(payload, "name"));
                break;
            case "wifiQr":
            {
                string name = ModuleContext.GetString(payload, "name");
                _ = Task.Run(() => PostWifiQr(name));
                break;
            }
        }
    }

    public void OnPageReady()
    {
        PostSettings();
        if (_net.Connected) _ctx.Post("network.info", _net);
    }

    // ---------- settings ----------

    private static void Sanitize(Settings s)
    {
        s.PingHosts ??= new List<PingHostSetting>();
        s.PingHosts = s.PingHosts.Where(h => !string.IsNullOrWhiteSpace(h.Host))
            .DistinctBy(h => h.Host.Trim().ToLowerInvariant()).Take(12).ToList();
        s.PingThresholdMs = Math.Clamp(s.PingThresholdMs, 10, 5000);
        s.PingLossCount = Math.Clamp(s.PingLossCount, 1, 60);
        s.AlertCooldownMinutes = Math.Clamp(s.AlertCooldownMinutes, 1, 240);
        s.SpeedHistory ??= new List<SpeedResult>();
        if (s.SpeedHistory.Count > 10) s.SpeedHistory = s.SpeedHistory.TakeLast(10).ToList();
    }

    private void PostSettings() => _ctx.Post("network.settings", new
    {
        _settings.PingHosts,
        _settings.PingEnabled,
        _settings.PingWhenHidden,
        _settings.PingAlerts,
        _settings.PingThresholdMs,
        _settings.PingLossCount,
        _settings.AlertCooldownMinutes,
        speedHistory = _settings.SpeedHistory.AsEnumerable().Reverse().ToList(),
        speedRunning = IsSpeedRunning,
        elevated = _ctx.IsElevated
    });

    private void ApplyPingSettings(JsonElement payload)
    {
        if (payload.TryGetProperty("pingEnabled", out _)) _settings.PingEnabled = ModuleContext.GetBool(payload, "pingEnabled");
        if (payload.TryGetProperty("pingWhenHidden", out _)) _settings.PingWhenHidden = ModuleContext.GetBool(payload, "pingWhenHidden");
        if (payload.TryGetProperty("pingAlerts", out _)) _settings.PingAlerts = ModuleContext.GetBool(payload, "pingAlerts");
        _settings.PingThresholdMs = ModuleContext.GetInt(payload, "pingThresholdMs", _settings.PingThresholdMs);
        _settings.PingLossCount = ModuleContext.GetInt(payload, "pingLossCount", _settings.PingLossCount);
        _settings.AlertCooldownMinutes = ModuleContext.GetInt(payload, "alertCooldownMinutes", _settings.AlertCooldownMinutes);
        Sanitize(_settings);
        _ctx.SaveSettings(_settings);
        UpdatePingActivity();
        PostSettings();
    }

    private void SetPingEnabled(bool on)
    {
        _settings.PingEnabled = on;
        _ctx.SaveSettings(_settings);
        UpdatePingActivity();
        PostSettings();
    }

    private void AddHost(string host, string label)
    {
        host = host.Trim();
        if (host.Length == 0 || host.Length > 253 || host.Any(char.IsWhiteSpace))
        {
            _ctx.Toast("Enter a host name or IP address.", "error");
            return;
        }
        if (_settings.PingHosts.Any(h => h.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
        {
            _ctx.Toast("That host is already monitored.", "info");
            return;
        }
        if (_settings.PingHosts.Count >= 12)
        {
            _ctx.Toast("Up to 12 hosts can be monitored.", "error");
            return;
        }
        _settings.PingHosts.Add(new PingHostSetting { Host = host, Label = label.Trim() });
        _ctx.SaveSettings(_settings);
        _ping.Configure(_settings.PingHosts);
        PostSettings();
        PostPings(_ping.Snapshot());
    }

    private void RemoveHost(string host)
    {
        _settings.PingHosts.RemoveAll(h => h.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
        _ctx.SaveSettings(_settings);
        _ping.Configure(_settings.PingHosts);
        PostSettings();
        PostPings(_ping.Snapshot());
    }

    // ---------- overview + live throughput ----------

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _ = Task.Run(() => RefreshInfo(post: _visible));
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => OnNetworkChanged(sender, e);

    private void RefreshInfo(bool post)
    {
        try
        {
            var snap = NetInfo.Read();
            if (snap.InterfaceId != _net.InterfaceId) _lastCounters = null;
            _net = snap;
            if (post) _ctx.Post("network.info", snap);
        }
        catch
        {
            // Keep the previous snapshot.
        }
    }

    private void SetLive(bool on)
    {
        lock (_lock)
        {
            if (on)
            {
                _lastCounters = null;
                _liveTimer ??= new Timer(_ => LiveTick(), null, Timeout.Infinite, Timeout.Infinite);
                _liveTimer.Change(0, 1000);
            }
            else
            {
                _liveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
        }
    }

    private void LiveTick()
    {
        try
        {
            if (_disposed || !_visible || string.IsNullOrEmpty(_net.InterfaceId)) return;
            var counters = NetInfo.Counters(_net.InterfaceId);
            if (counters == null) return;
            var now = DateTime.UtcNow;
            var last = _lastCounters;
            _lastCounters = (counters.Value.Received, counters.Value.Sent, now);
            if (last == null) return;
            double seconds = (now - last.Value.At).TotalSeconds;
            if (seconds <= 0) return;
            double down = Math.Max(0, (counters.Value.Received - last.Value.Rx) * 8 / seconds);
            double up = Math.Max(0, (counters.Value.Sent - last.Value.Tx) * 8 / seconds);
            _ctx.Post("network.live", new { down = Math.Round(down), up = Math.Round(up) });
        }
        catch
        {
            // Never throw from the timer.
        }
    }

    private async Task FetchPublicIpAsync()
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/1.0");
            string ip = (await client.GetStringAsync("https://api.ipify.org")).Trim();
            if (ip.Length > 45 || !System.Net.IPAddress.TryParse(ip, out _)) throw new InvalidOperationException("Unexpected answer.");
            _ctx.Post("network.publicIp", new { ip });
        }
        catch (Exception ex)
        {
            _ctx.Post("network.publicIp", new { error = "Could not get the public IP: " + ex.Message });
        }
    }

    // ---------- speed test ----------

    private bool IsSpeedRunning
    {
        get { lock (_lock) return _speedCts != null; }
    }

    /// <summary>Starts a speed test in the background. Returns an error if one is already running.</summary>
    private string? StartSpeedTest(long maxDown, long maxUp, bool fromKey)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_speedCts != null) return "A speed test is already running.";
            cts = _speedCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        }
        _ctx.Post("network.speed", new { phase = "start", progress = 0.0 });
        if (fromKey) _ctx.Toast("Speed test started.", "info");

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await SpeedTest.RunAsync(p => _ctx.Post("network.speed", p), maxDown, maxUp, cts.Token);
                _ctx.OnUi(() =>
                {
                    _settings.SpeedHistory.Add(result);
                    if (_settings.SpeedHistory.Count > 10) _settings.SpeedHistory.RemoveAt(0);
                    _ctx.SaveSettings(_settings);
                    PostSettings();
                });
                _ctx.Post("network.speed", new { phase = "done", result });
                string summary = $"Download {result.Down:0.#} Mbps · Upload {result.Up:0.#} Mbps · Ping {result.Ping:0} ms";
                if (fromKey || !_visible) _ctx.Notify("Speed test", summary);
            }
            catch (OperationCanceledException)
            {
                _ctx.Post("network.speed", new { phase = "cancelled" });
            }
            catch (Exception ex)
            {
                string message = "Speed test failed: " + (ex.InnerException?.Message ?? ex.Message);
                _ctx.Post("network.speed", new { phase = "error", message });
                if (fromKey) _ctx.Notify("Speed test", message);
            }
            finally
            {
                lock (_lock)
                {
                    _speedCts = null;
                    cts.Dispose();
                }
                _ctx.OnUi(PostSettings);
            }
        });
        return null;
    }

    // ---------- LAN scan ----------

    private void StartScan()
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_scanCts != null) return;
            cts = _scanCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        }
        _ = Task.Run(async () =>
        {
            try
            {
                RefreshInfo(post: true);
                var snap = _net;
                if (!snap.Connected || snap.Ip.Length == 0) throw new InvalidOperationException("Not connected to a network.");
                _ctx.Post("network.scan", new { phase = "ping", done = 0, total = 0 });
                long lastPost = 0;
                var hosts = await LanScanner.ScanAsync(snap, (phase, done, total) =>
                {
                    long now = Environment.TickCount64;
                    if (done != total && now - Interlocked.Read(ref lastPost) < 150) return;
                    Interlocked.Exchange(ref lastPost, now);
                    _ctx.Post("network.scan", new { phase, done, total });
                }, cts.Token);
                _ctx.Post("network.scan", new { phase = "done", hosts, subnet = $"{snap.Ip}/{snap.PrefixLength}", time = DateTime.Now });
            }
            catch (OperationCanceledException)
            {
                _ctx.Post("network.scan", new { phase = "cancelled" });
            }
            catch (Exception ex)
            {
                _ctx.Post("network.scan", new { phase = "error", message = ex.Message });
            }
            finally
            {
                lock (_lock)
                {
                    _scanCts = null;
                    cts.Dispose();
                }
            }
        });
    }

    // ---------- ping monitor ----------

    private void UpdatePingActivity()
    {
        bool active = _settings.PingEnabled && (_visible || _settings.PingWhenHidden);
        _ping.SetActive(active);
    }

    private void OnPingTick(List<PingHostState> hosts)
    {
        if (_visible) PostPings(hosts);
        if (!_settings.PingAlerts) return;

        int threshold = _settings.PingThresholdMs;
        int count = _settings.PingLossCount;
        var cooldown = TimeSpan.FromMinutes(_settings.AlertCooldownMinutes);
        foreach (var host in hosts)
        {
            long? last;
            lock (host.Samples) last = host.Samples.Count > 0 ? host.Samples[^1] : null;
            host.HighInARow = last.HasValue && last.Value > threshold ? host.HighInARow + 1 : 0;
            string name = host.Label.Length > 0 ? $"{host.Label} ({host.Resolved})" : host.Resolved;
            var now = DateTime.UtcNow;

            if (host.LostInARow >= count && now - host.LastLossAlert > cooldown)
            {
                host.LastLossAlert = now;
                _ctx.Notify("Ping monitor", $"{name} is not answering ({host.LostInARow} pings lost in a row).");
            }
            else if (host.HighInARow >= count && now - host.LastHighAlert > cooldown)
            {
                host.LastHighAlert = now;
                _ctx.Notify("Ping monitor", $"High ping to {name}: {last} ms (limit {threshold} ms).");
            }
        }
    }

    private void PostPings(List<PingHostState> hosts) =>
        _ctx.Post("network.pings", new
        {
            active = _ping.Active,
            hosts = hosts.Select(h => h.ToPayload()).ToList()
        });

    // ---------- Wi-Fi profiles ----------

    private void PostWifiProfiles()
    {
        var (profiles, error) = WifiProfiles.List();
        string? current = CurrentWifiProfile(profiles);
        _ctx.Post("network.wifi", new { profiles, error, current, elevated = _ctx.IsElevated });
    }

    /// <summary>
    /// The saved profile of the connected Wi-Fi. WlanQueryInterface can be refused on Windows 11 without
    /// location access, so fall back to the SSID from the connection profile when a profile has that name.
    /// </summary>
    private string? CurrentWifiProfile(List<WifiProfile> profiles)
    {
        string? current = WifiProfiles.CurrentProfileName();
        if (current != null) return current;
        var net = _net;
        if (net.Kind == "wifi" && !string.IsNullOrEmpty(net.Ssid) && profiles.Any(p => p.Name == net.Ssid)) return net.Ssid;
        return null;
    }

    /// <summary>
    /// Sends a "join this network" QR code (PNG data URL) for a saved profile or "current". The payload holds
    /// the key, so it is only turned into the image here and never logged, stored or sent as text.
    /// </summary>
    private void PostWifiQr(string name)
    {
        string requested = name;
        try
        {
            if (name.Length == 0 || name == "current")
            {
                name = CurrentWifiProfile(WifiProfiles.List().Profiles) ?? "";
                if (name.Length == 0)
                {
                    _ctx.Post("network.wifiQr", new { requested, error = "Not connected to a Wi-Fi network." });
                    return;
                }
            }
            var (payload, info, error) = WifiProfiles.GetSharePayload(name, _ctx.IsElevated);
            if (payload == null || info == null)
            {
                _ctx.Post("network.wifiQr", new
                {
                    requested,
                    name,
                    ssid = info?.Ssid,
                    security = info?.Security,
                    error = error ?? "Could not read this Wi-Fi profile.",
                    needsAdmin = error == "needs administrator"
                });
                return;
            }

            string qr;
            using (var generator = new QRCodeGenerator())
            using (var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M))
            using (var png = new PngByteQRCode(data))
            {
                qr = "data:image/png;base64," + Convert.ToBase64String(png.GetGraphic(12));
            }
            _ctx.Post("network.wifiQr", new
            {
                requested,
                name,
                ssid = info.Ssid,
                type = info.Type,
                hidden = info.Hidden,
                security = info.Security,
                qr
            });
        }
        catch (Exception ex)
        {
            // ex.Message never contains the key: QRCoder only fails on size, the WLAN calls never see it.
            _ctx.Post("network.wifiQr", new { requested, name, error = "Could not make the QR code: " + ex.Message });
        }
    }

    private void RevealKey(string name)
    {
        if (!_ctx.IsElevated)
        {
            _ctx.Post("network.wifiKey", new { name, error = "needs administrator" });
            return;
        }
        _ = Task.Run(() =>
        {
            var (key, error) = WifiProfiles.GetKey(name, _ctx.IsElevated);
            // The key goes to the page only; it is never logged or stored.
            _ctx.Post("network.wifiKey", error == null ? new { name, key, open = key?.Length == 0 } : (object)new { name, error });
        });
    }

    public void Dispose()
    {
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        lock (_lock)
        {
            _liveTimer?.Dispose();
            _speedCts?.Cancel();
            _scanCts?.Cancel();
        }
        _ping?.Dispose();
    }
}
