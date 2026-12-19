using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Privacy;

public sealed class PiholeSettings
{
    /// <summary>local (this PC's own DNS blocker) or remote (a real Pi-hole).</summary>
    public string Mode { get; set; } = "local";

    // ---- Local engine ----
    public bool Enabled { get; set; }
    public string Upstream { get; set; } = "cloudflare";
    /// <summary>zero (0.0.0.0 / ::) or nxdomain.</summary>
    public string BlockMode { get; set; } = "zero";
    public List<Adlist>? Adlists { get; set; }
    public List<DomainRule> Rules { get; set; } = new();
    /// <summary>Blocking switched off until turned on again.</summary>
    public bool BlockingOff { get; set; }
    public DateTime? PausedUntilUtc { get; set; }
    public DateTime? GravityUpdatedUtc { get; set; }
    public Dictionary<string, List<SavedRegValue>> BrowserBackups { get; set; } = new();

    // ---- Remote Pi-hole ----
    public string RemoteAddress { get; set; } = "";
    /// <summary>DPAPI-protected (current user), base64.</summary>
    public string RemotePassword { get; set; } = "";
    public string RemoteThumbprint { get; set; } = "";
}

/// <summary>
/// Pi-hole view. Two modes:
/// <list type="bullet">
/// <item>local: a native Windows DNS blocker in the style of Pi-hole (gravity adlists, allow/deny lists with
/// exact, wildcard and regex entries, query log, dashboard). It runs a DNS proxy on 127.0.0.1:53 and points
/// the adapters at it. Written from scratch; Pi-hole's adlist formats are supported, none of its code is used.</item>
/// <item>remote: the same dashboard for a real Pi-hole through its v6 REST API (see <see cref="PiholeApi"/>).</item>
/// </list>
/// SAFETY: DNS is only switched after the port is bound and the upstream answers; the original DNS is saved
/// first and restored on disable, app exit, Windows session end, an unhealthy upstream (more than 30 s) and,
/// after a crash, on the next start.
/// </summary>
public sealed partial class PiholeModule : IAppModule
{
    private static readonly string[] LocalSuffixes =
    {
        "lan", "home", "internal", "localdomain", "home.arpa", "corp", "intranet",
        "10.in-addr.arpa", "168.192.in-addr.arpa", "254.169.in-addr.arpa", "d.f.ip6.arpa"
    };

    private ModuleContext _ctx = null!;
    private PiholeSettings _settings = new();
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private readonly object _settingsLock = new();
    private readonly object _filterLock = new();
    private readonly int _port;
    private Blocklists _lists = null!;
    private DnsStats _stats = null!;
    private DnsProxy? _proxy;
    private FilterSnapshot _filter = FilterSnapshot.Empty;
    private System.Threading.Timer? _timer;
    private volatile bool _applied;
    private volatile bool _autoPaused;
    private volatile bool _gravityRunning;
    private volatile bool _viewVisible;
    private volatile bool _disposed;
    private volatile int _exitRestored;
    private string _status = "off";
    private string? _lastError;
    private int _tick;
    private int _lastStatsVersion = -1;
    private int _probeBusy;
    private int _healthyProbes;
    private DateTime _lastStatsSave = DateTime.UtcNow;
    private CancellationTokenSource? _networkDebounce;
    private readonly CancellationTokenSource _cts = new();

    public PiholeModule()
    {
        _port = int.TryParse(Environment.GetEnvironmentVariable("MKD_PRIVACY_DNS_PORT"), out int p) && p is > 0 and < 65536 ? p : 53;
    }

    public string Id => "pihole";

    /// <summary>Not 53 only in test builds: the engine then never touches the adapters.</summary>
    private bool TestPort => _port != 53;
    private static bool ForceDryRun => PrivacyModule.ForceDryRun;

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<PiholeSettings>();
        if (_settings.Adlists == null)
        {
            _settings.Adlists = Blocklists.DefaultAdlists();
            context.SaveSettings(_settings);
        }
        string folder = Path.Combine(context.DataDirectory, "privacy");
        _lists = new Blocklists(Path.Combine(folder, "lists"));
        _stats = new DnsStats(Path.Combine(folder, "stats.json"));
        RegisterActions();
        HookShutdown();
        _timer = new System.Threading.Timer(_ => OnTimer(), null, 1500, 1500);
        // Crash recovery and autostart happen in the background: never block startup on netsh or downloads.
        Task.Run(StartupAsync);
    }

    public void OnPageReady() => PostState();

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        // Several routes read the payload inside Task.Run; the host disposes the JSON document after Handle returns.
        payload = payload.ValueKind == JsonValueKind.Undefined ? payload : payload.Clone();
        bool dry = ForceDryRun || ModuleContext.GetBool(payload, "dryRun");
        bool remote = _settings.Mode == "remote";
        switch (type)
        {
            case "get":
                PostState();
                _lastStatsVersion = -1;
                if (remote) Task.Run(RemoteRefreshAll);
                else PostStats(force: true);
                break;
            case "watch":
                _viewVisible = ModuleContext.GetBool(payload, "on");
                if (_viewVisible) { _lastStatsVersion = -1; if (remote) Task.Run(RemoteRefreshAll); }
                break;
            case "mode":
                _settings.Mode = ModuleContext.GetString(payload, "mode") == "remote" ? "remote" : "local";
                Save();
                PostState();
                if (_settings.Mode == "remote") Task.Run(RemoteRefreshAll); else PostStats(force: true);
                break;
            case "enable":
                Task.Run(() => EnableAsync(dry, "Turn on"));
                break;
            case "disable":
                Task.Run(() => DisableAsync(dry));
                break;
            case "blocking":
            {
                bool on = ModuleContext.GetBool(payload, "on");
                int seconds = Math.Clamp(ModuleContext.GetInt(payload, "seconds"), 0, 7 * 86400);
                if (remote) Task.Run(() => RemoteBlocking(on, seconds));
                else SetBlocking(on, seconds);
                break;
            }
            case "setUpstream":
            {
                string id = ModuleContext.GetString(payload, "upstream");
                if (Upstreams.Choices.All(c => c.Id != id)) break;
                _settings.Upstream = id;
                Save();
                Task.Run(ApplyUpstream);
                break;
            }
            case "setBlockMode":
                _settings.BlockMode = ModuleContext.GetString(payload, "mode") == "nxdomain" ? "nxdomain" : "zero";
                Save();
                if (_proxy != null) _proxy.NxDomain = _settings.BlockMode == "nxdomain";
                PostState();
                break;
            case "adlistAdd":
                if (remote) Task.Run(() => RemoteListAdd(ModuleContext.GetString(payload, "url"), ModuleContext.GetString(payload, "comment")));
                else AdlistAdd(ModuleContext.GetString(payload, "url"), ModuleContext.GetString(payload, "comment"));
                break;
            case "adlistRemove":
                if (remote) Task.Run(() => RemoteListRemove(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "listType")));
                else AdlistRemove(ModuleContext.GetString(payload, "id"));
                break;
            case "adlistToggle":
                if (remote) Task.Run(() => RemoteListToggle(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "listType"), ModuleContext.GetBool(payload, "on")));
                else AdlistToggle(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "on"));
                break;
            case "gravity":
                if (remote) Task.Run(RemoteGravity);
                else Task.Run(() => UpdateGravityAsync(force: true, announce: true));
                break;
            case "ruleAdd":
            {
                string rtype = ModuleContext.GetString(payload, "type") == "allow" ? "allow" : "deny";
                string kind = ModuleContext.GetString(payload, "kind") switch { "regex" => "regex", "wildcard" => "wildcard", _ => "exact" };
                string value = ModuleContext.GetString(payload, "value");
                string comment = ModuleContext.GetString(payload, "comment");
                if (remote) Task.Run(() => RemoteDomainAdd(rtype, kind, value, comment));
                else RuleAdd(rtype, kind, value, comment);
                break;
            }
            case "ruleRemove":
                if (remote) Task.Run(() => RemoteDomainRemove(ModuleContext.GetString(payload, "id")));
                else RuleRemove(ModuleContext.GetString(payload, "id"));
                break;
            case "ruleToggle":
                if (remote) Task.Run(() => RemoteDomainToggle(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "on")));
                else RuleToggle(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "on"));
                break;
            case "clearStats":
                _stats.Clear();
                PostStats(force: true);
                break;
            case "test":
                Task.Run(() => TestDomain(ModuleContext.GetString(payload, "domain")));
                break;
            case "browserPolicy":
                BrowserPolicy(ModuleContext.GetBool(payload, "on"), dry);
                break;
            case "openUrl":
            {
                string? url = ModuleContext.GetString(payload, "id") switch
                {
                    "ubo-firefox" => "https://addons.mozilla.org/firefox/addon/ublock-origin/",
                    "ubol-chrome" => "https://chromewebstore.google.com/detail/ublock-origin-lite/ddkjiahejlhfcafbddmgiahcphecmpfh",
                    "ubo-edge" => "https://microsoftedge.microsoft.com/addons/search/ublock%20origin",
                    "ubo-site" => "https://ublockorigin.com/",
                    "pihole" => "https://pi-hole.net/",
                    "pihole-docs" => "https://docs.pi-hole.net/api/",
                    "remote-admin" => RemoteAdminUrl(),
                    _ => null
                };
                if (url != null)
                {
                    string? error = UserLauncher.Open(url);
                    if (error != null) _ctx.Toast(error, "error");
                }
                break;
            }
            case "remoteConnect":
                Task.Run(() => RemoteConnect(ModuleContext.GetString(payload, "address"), ModuleContext.GetString(payload, "password"), ModuleContext.GetBool(payload, "trust")));
                break;
            case "remoteDisconnect":
                Task.Run(RemoteDisconnect);
                break;
            case "remotePoint":
                RemotePoint(dry);
                break;
            case "remoteRestore":
                RemoteRestore(dry);
                break;
            case "lists":
                if (remote) Task.Run(RemoteListsAndDomains);
                break;
        }
    }

    private void Save()
    {
        PiholeSettings copy;
        lock (_settingsLock) copy = _settings;
        _ctx.OnUi(() => _ctx.SaveSettings(copy));
    }

    // ================= State to the page =================

    private string StatusText()
    {
        if (TestPort && _proxy?.Running == true) return $"Running on test port {_port} (adapters are not changed)";
        return _status switch
        {
            "on" => "Blocking ads and trackers for every app on this PC",
            "paused" => _settings.PausedUntilUtc is { } until ? $"Blocking paused until {until.ToLocalTime():HH:mm:ss}" : "Blocking is off: queries are forwarded unfiltered",
            "autopaused" => "Paused: the upstream DNS stopped answering, original DNS restored",
            "starting" => "Starting…",
            "error" => _lastError ?? "Could not start",
            "admin" => "Needs administrator to change DNS settings",
            _ => "Off: this PC uses its normal DNS"
        };
    }

    private void UpdateStatus()
    {
        if (_proxy?.Running != true) _status = _status is "starting" or "error" or "admin" ? _status : "off";
        else if (_autoPaused) _status = "autopaused";
        else if (!_proxy.Blocking) _status = "paused";
        else _status = "on";
    }

    private void PostState()
    {
        try
        {
            UpdateStatus();
            var proxy = _proxy;
            var browser = PrivacySwitches.BrowserDoh;
            var backup = AdapterDns.LoadBackup();
            _ctx.Post("pihole.state", new
            {
                mode = _settings.Mode,
                elevated = _ctx.IsElevated,
                dryRunForced = ForceDryRun,
                testPort = TestPort,
                port = _port,
                dnsMode = backup?.Mode ?? "",
                engine = new
                {
                    enabled = _settings.Enabled,
                    running = proxy?.Running == true,
                    applied = _applied,
                    autoPaused = _autoPaused,
                    blocking = proxy?.Blocking ?? !_settings.BlockingOff,
                    pausedUntil = _settings.PausedUntilUtc,
                    status = _status,
                    statusText = StatusText(),
                    error = _lastError,
                    upstream = _settings.Upstream,
                    upstreamName = proxy?.Upstream.Name,
                    blockMode = _settings.BlockMode,
                    ipv6 = proxy?.IPv6Bound == true,
                    lastSuccess = proxy?.LastSuccess,
                    failingSince = proxy?.FailingSince,
                    upstreamError = proxy?.LastError,
                    cacheSize = proxy?.CacheCount ?? 0,
                    cacheHitRate = Math.Round(proxy?.CacheHitRate ?? 0, 1)
                },
                upstreams = Upstreams.Choices.Select(c => new { id = c.Id, label = c.Label, detail = c.Detail }),
                adlists = (_settings.Adlists ?? new()).Select(a => new { a.Id, a.Url, a.Comment, a.Enabled, a.Count, updated = a.UpdatedUtc, a.Error }),
                rules = _settings.Rules.OrderByDescending(r => r.AddedUtc),
                gravity = new { domains = _filter.Count, updated = _settings.GravityUpdatedUtc, running = _gravityRunning },
                browser = new
                {
                    state = PrivacySwitches.State(browser),
                    canUndo = _settings.BrowserBackups.ContainsKey(browser.Id),
                    items = browser.Values.Select(v => new { name = v.Path.Split('\\')[^1] == "DNSOverHTTPS" ? "Firefox" : v.Path.Split('\\')[^1], on = PrivacySwitches.ValueOn(v) })
                },
                remote = RemoteStatePayload()
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("pihole.state", new { error = ex.Message, mode = _settings.Mode });
        }
    }

    private void PostStats(bool force = false)
    {
        if (_settings.Mode == "remote") return;
        int v = _stats.Version;
        if (!force && v == _lastStatsVersion) return;
        _lastStatsVersion = v;
        _ctx.Post("pihole.stats", new { source = "local", domains = _filter.Count, stats = _stats.Snapshot() });
    }

    private void PostPlan(string action, ChangePlan plan)
    {
        _ctx.Post("pihole.plan", new { action, dryRun = plan.DryRun, steps = plan.Steps, error = plan.Error });
    }

    // ================= Timer: health, pause expiry, stats =================

    private void OnTimer()
    {
        if (_disposed) return;
        try
        {
            _tick++;
            var proxy = _proxy;

            // Pause ended.
            if (proxy != null && !proxy.Blocking && _settings.PausedUntilUtc is { } until && DateTime.UtcNow >= until)
            {
                SetBlocking(true, 0);
                _ctx.Toast("Pi-hole: blocking is back on.", "info");
            }

            if (_viewVisible)
            {
                if (_settings.Mode == "remote") { if (_tick % 4 == 0) Task.Run(RemoteRefreshDashboard); }
                else PostStats();
                if (_tick % 4 == 0) PostState();
            }

            if (proxy?.Running == true && _tick % 3 == 0) Task.Run(HealthCheckAsync);

            if ((DateTime.UtcNow - _lastStatsSave).TotalMinutes >= 2)
            {
                _lastStatsSave = DateTime.UtcNow;
                _stats.Save();
            }

            // Weekly gravity refresh (checked hourly).
            if (proxy?.Running == true && _tick % 2400 == 0 && !_gravityRunning
                && (_settings.Adlists ?? new()).Any(a => a.Enabled && _lists.NeedsRefresh(a)))
                Task.Run(() => UpdateGravityAsync(force: false, announce: false));
        }
        catch
        {
            // Never throw from the timer.
        }
    }

    /// <summary>
    /// Probes the upstream when there was no recent success. If it has been failing for more than 30 s while
    /// the adapters point here, the original DNS is restored ("auto-pause") so the PC keeps working; once the
    /// upstream answers again twice in a row, the adapters are pointed back.
    /// </summary>
    private async Task HealthCheckAsync()
    {
        var proxy = _proxy;
        if (proxy == null || Interlocked.Exchange(ref _probeBusy, 1) == 1) return;
        try
        {
            bool recent = proxy.LastSuccess is { } last && (DateTime.UtcNow - last).TotalSeconds < 15;
            if (!recent || _autoPaused)
            {
                try
                {
                    await Upstreams.ProbeAsync(proxy.Upstream, "www.msftconnecttest.com", _cts.Token).ConfigureAwait(false);
                    proxy.ReportSuccess();
                    _healthyProbes++;
                }
                catch (Exception ex) when (!_cts.IsCancellationRequested)
                {
                    proxy.ReportFailure(ex.Message);
                    _healthyProbes = 0;
                }
            }

            if (_applied && proxy.FailingSince is { } since && (DateTime.UtcNow - since).TotalSeconds > 30)
            {
                await _engineLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_applied && _proxy == proxy)
                    {
                        RestoreDns("health check");
                        _autoPaused = true;
                        _healthyProbes = 0;
                        _ctx.Notify("Pi-hole paused", "The upstream DNS stopped answering for 30 seconds. Your original DNS is back; blocking resumes when the upstream recovers.");
                    }
                }
                finally { _engineLock.Release(); }
                PostState();
            }
            else if (_autoPaused && _healthyProbes >= 2 && _settings.Enabled)
            {
                await _engineLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_autoPaused && _proxy == proxy)
                    {
                        var plan = new ChangePlan(false);
                        PointAdaptersHere(plan);
                        if (plan.Error == null)
                        {
                            _autoPaused = false;
                            _ctx.Notify("Pi-hole resumed", "The upstream DNS answers again; ad blocking is back on.");
                        }
                        else
                        {
                            RestoreDns("resume failed");
                        }
                    }
                }
                finally { _engineLock.Release(); }
                PostState();
            }
        }
        finally
        {
            Interlocked.Exchange(ref _probeBusy, 0);
        }
    }

    // ================= Lifetime =================

    private void HookShutdown()
    {
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        try { Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding; } catch { }
        _ctx.OnUi(() =>
        {
            var app = System.Windows.Application.Current;
            if (app != null)
            {
                app.SessionEnding += OnWpfSessionEnding;
                app.Exit += OnWpfExit;
            }
        });
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    private void UnhookShutdown()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        try { Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding; } catch { }
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        try
        {
            var app = System.Windows.Application.Current;
            if (app != null && app.Dispatcher.CheckAccess())
            {
                app.SessionEnding -= OnWpfSessionEnding;
                app.Exit -= OnWpfExit;
            }
        }
        catch { }
    }

    private void OnProcessExit(object? sender, EventArgs e) => RestoreForExit("process exit");
    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e) => RestoreForExit("crash");
    private void OnWpfExit(object? sender, System.Windows.ExitEventArgs e) => RestoreForExit("app exit");
    private void OnWpfSessionEnding(object? sender, System.Windows.SessionEndingCancelEventArgs e) => OnSessionEnd();
    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => OnSessionEnd();

    /// <summary>Windows is signing out or shutting down: restore now (the process may be killed any moment).</summary>
    private void OnSessionEnd()
    {
        if (!_applied) return;
        RestoreForExit("session end");
        // If the shutdown is cancelled the app keeps running: point the adapters back after a while.
        Task.Delay(TimeSpan.FromSeconds(90)).ContinueWith(_ =>
        {
            if (_disposed || !_settings.Enabled || _proxy?.Running != true) return;
            Interlocked.Exchange(ref _exitRestored, 0);
            Task.Run(() => EnableAsync(false, "Resume after cancelled shutdown"));
        });
    }

    /// <summary>Synchronous and idempotent: puts the original DNS back before the process goes away.</summary>
    private void RestoreForExit(string reason)
    {
        if (!_applied || Interlocked.Exchange(ref _exitRestored, 1) == 1) return;
        try { RestoreDns(reason); } catch { }
    }

    /// <summary>Restores the saved originals of mode "proxy" (only). Caller holds the engine lock or is exiting.</summary>
    private ChangePlan RestoreDns(string reason)
    {
        var plan = new ChangePlan(false);
        lock (AdapterDns.ChangeLock)
        {
            AdapterDns.Restore(plan, "proxy");
        }
        _applied = false;
        System.Diagnostics.Debug.WriteLine($"Pi-hole: DNS restored ({reason}) {plan.Error}");
        return plan;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _timer?.Dispose(); } catch { }
        RestoreForExit("dispose");
        try { _cts.Cancel(); } catch { }
        try { _proxy?.Dispose(); } catch { }
        _proxy = null;
        try { _stats.Save(); } catch { }
        UnhookShutdown();
        DisposeRemote();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        if (!_applied || _disposed) return;
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _networkDebounce, cts)?.Cancel();
        Task.Delay(4000, cts.Token).ContinueWith(async t =>
        {
            if (t.IsCanceled || !_applied || _disposed) return;
            await _engineLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!_applied) return;
                // New adapters (Wi-Fi joined, cable plugged in) get pointed here too; LAN forwarding follows the network.
                var fresh = AdapterDns.ReadAdapters().Where(a => a.Switchable && !a.Dns4.Any(AdapterInfo.IsLoopback)).ToList();
                if (fresh.Count > 0)
                {
                    var plan = new ChangePlan(false);
                    lock (AdapterDns.ChangeLock) AdapterDns.Apply(fresh, new[] { "127.0.0.1" }, _proxy?.IPv6Bound == true ? new[] { "::1" } : Array.Empty<string>(), "proxy", plan);
                }
                ConfigureForwarding();
            }
            catch { }
            finally { _engineLock.Release(); }
        }, TaskScheduler.Default);
    }

    // ================= Macro actions =================

    private void RegisterActions()
    {
        Func<string, string?> handler = target =>
        {
            string t = target.Trim().ToLowerInvariant();
            if (t is not ("toggle" or "on" or "off" or "pause5")) return $"Unknown target \"{target}\" (toggle, on, off, pause5).";
            Task.Run(() => RunMacro(t));
            return null;
        };
        _ctx.RegisterAction("pihole.blocking", handler);
        _ctx.RegisterAction("privacy.adblock", handler);   // older name, kept as an alias
    }

    private async Task RunMacro(string target)
    {
        try
        {
            if (_settings.Mode == "remote")
            {
                bool on = target switch { "on" => true, "off" or "pause5" => false, _ => !(_remoteBlocking ?? true) };
                await RemoteBlocking(on, target == "pause5" ? 300 : 0).ConfigureAwait(false);
                return;
            }
            bool running = _proxy?.Running == true;
            switch (target)
            {
                case "on":
                    if (!running) await EnableAsync(false, "Turn on").ConfigureAwait(false);
                    else SetBlocking(true, 0);
                    break;
                case "off":
                    if (running) SetBlocking(false, 0);
                    break;
                case "pause5":
                    if (running) SetBlocking(false, 300);
                    else _ctx.Toast("Pi-hole is not running.", "error");
                    break;
                default:
                    if (!running) await EnableAsync(false, "Turn on").ConfigureAwait(false);
                    else SetBlocking(!_proxy!.Blocking, 0);
                    break;
            }
        }
        catch (Exception ex)
        {
            _ctx.Toast("Pi-hole: " + ex.Message, "error");
        }
    }
}
