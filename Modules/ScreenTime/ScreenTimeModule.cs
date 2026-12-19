using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Windows.Media.Control;

namespace MultiKeyDashboard.Modules.ScreenTime;

/// <summary>
/// Screen time: records the foreground app every second (not while locked or idle for 2+ minutes,
/// unless a video plays fullscreen), browser sites by domain, unlocks, optional daily limits that
/// notify, and the "Usage &amp; power" electricity estimate. Tracking runs in the background on its own
/// thread and is never throttled; only the page refresh slows down when the window is hidden.
/// All data stays in DataDirectory\screentime.
/// </summary>
public sealed class ScreenTimeModule : IAppModule
{
    private const double IdleLimitSeconds = 120;
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "lockapp", "logonui", "screenclippinghost", "" };

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private UsageStore _store = null!;
    private BrowserSites? _sites;
    private PowerEstimator _power = null!;
    private Thread? _tracker;
    private readonly ManualResetEventSlim _stop = new(false);
    private System.Threading.Timer? _uiTimer;
    private volatile bool _locked;
    private volatile bool _visible;
    private volatile bool _userActive;
    private string _viewRange = "day";
    private string _viewDate = "";
    private readonly HashSet<string> _notified = new(StringComparer.OrdinalIgnoreCase);
    private string _notifiedDay = "";

    // Live status (for the page and tests; no titles or URLs).
    private volatile string _state = "starting";
    private long _recordedThisRun;

    // Media sessions (fullscreen video counts as active).
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private DateTime _mediaChecked;
    private bool _mediaPlaying;
    private string _mediaApp = "";

    // Process cache: pid to (exe, path, name).
    private readonly Dictionary<uint, (string Exe, string Path, string Name, DateTime At)> _procs = new();

    public string Id => "screentime";

    private sealed class Settings
    {
        public bool Tracking { get; set; } = true;
        public bool Websites { get; set; } = true;
        /// <summary>exe name to minutes per day.</summary>
        public Dictionary<string, int> Limits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public PowerSettings Power { get; set; } = new();
    }

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        _settings.Limits = new Dictionary<string, int>(_settings.Limits ?? new(), StringComparer.OrdinalIgnoreCase);
        _settings.Power ??= new PowerSettings();
        string dir = Path.Combine(context.DataDirectory, "screentime");
        Directory.CreateDirectory(dir);

        _store = new UsageStore(dir);
        _power = new PowerEstimator(Path.Combine(dir, "power.json"), context.IsElevated, () => _userActive);
        _power.Apply(_settings.Power);
        if (_settings.Websites) _sites = new BrowserSites();

        SystemEvents.SessionSwitch += OnSessionSwitch;
        context.WindowVisibleChanged += _ => RestartUiTimer();

        _tracker = new Thread(TrackLoop) { IsBackground = true, Name = "ScreenTime tracker", Priority = ThreadPriority.BelowNormal };
        _tracker.Start();
        Task.Run(async () =>
        {
            _store.Prune();
            try { _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); } catch { }
        });
    }

    // ================= Tracking =================

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                _locked = true;
                break;
            case SessionSwitchReason.SessionUnlock:
                _locked = false;
                if (_settings.Tracking) _store.AddPickup(DateTime.Now);
                break;
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
            case SessionSwitchReason.SessionLogon:
                _locked = false;
                break;
        }
    }

    private void TrackLoop()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long nextTick = 1000;
        int sinceSave = 0;
        while (!_stop.IsSet)
        {
            long wait = nextTick - clock.ElapsedMilliseconds;
            if (wait > 0 && _stop.Wait((int)wait)) break;
            nextTick += 1000;
            if (clock.ElapsedMilliseconds > nextTick + 5000) nextTick = clock.ElapsedMilliseconds + 1000; // Woke from sleep: don't catch up.

            try { TrackOnce(); }
            catch { _state = "error"; }

            if (++sinceSave >= 60)
            {
                sinceSave = 0;
                _store.Save();
            }
        }
    }

    private void TrackOnce()
    {
        _userActive = false;
        if (_locked) { _state = "locked"; return; }
        if (!_settings.Tracking)
        {
            // Still needed for the power estimate's monitor watts.
            _userActive = ScreenTimeNative.IdleSeconds() < IdleLimitSeconds;
            _state = "off";
            return;
        }

        IntPtr hwnd = ScreenTimeNative.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) { _state = "no window"; return; }
        ScreenTimeNative.GetWindowThreadProcessId(hwnd, out uint pid);
        var proc = Resolve(hwnd, pid);
        if (proc == null || Ignored.Contains(proc.Value.Exe)) { _state = "lock screen"; return; }
        var (exe, path, name) = proc.Value;

        _sites?.SetForeground(hwnd, exe);

        double idle = ScreenTimeNative.IdleSeconds();
        if (idle >= IdleLimitSeconds && !WatchingVideo(hwnd, exe)) { _state = "idle"; return; }

        _userActive = true;
        _state = "active";
        string? site = null;
        bool fromTitle = false;
        if (_sites != null && _settings.Websites && BrowserSites.IsBrowser(exe) && _sites.Current(hwnd, exe) is { } s)
        {
            site = s.Site;
            fromTitle = s.FromTitle;
        }

        var now = DateTime.Now;
        _store.AddSecond(now, exe, name, path, site, fromTitle);
        Interlocked.Increment(ref _recordedThisRun);
        CheckLimit(exe, name, now);
    }

    private (string Exe, string Path, string Name)? Resolve(IntPtr hwnd, uint pid)
    {
        if (pid == 0) return null;
        if (_procs.TryGetValue(pid, out var c) && (DateTime.UtcNow - c.At).TotalSeconds < 60 && c.Exe != "applicationframehost")
            return (c.Exe, c.Path, c.Name);

        string? path = ScreenTimeNative.ProcessPath(pid);
        if (path == null) return null;
        string exe = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (exe == "applicationframehost")
        {
            uint child = ScreenTimeNative.UwpChildProcess(hwnd, pid);
            if (child == 0) return null;
            return Resolve(hwnd, child);
        }

        string name = _store.AppsMeta.TryGetValue(exe, out var meta) && meta.Path == path ? meta.Name : ScreenTimeNative.FriendlyName(path, exe);
        if (_procs.Count > 300) _procs.Clear();
        _procs[pid] = (exe, path, name, DateTime.UtcNow);
        return (exe, path, name);
    }

    /// <summary>A playing media session counts as active when its window is fullscreen or in front.</summary>
    private bool WatchingVideo(IntPtr hwnd, string exe)
    {
        if (_media == null) return false;
        if ((DateTime.UtcNow - _mediaChecked).TotalSeconds >= 5)
        {
            _mediaChecked = DateTime.UtcNow;
            _mediaPlaying = false;
            _mediaApp = "";
            try
            {
                foreach (var session in _media.GetSessions())
                {
                    if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        _mediaPlaying = true;
                        _mediaApp = session.SourceAppUserModelId ?? "";
                        break;
                    }
                }
            }
            catch { }
        }
        if (!_mediaPlaying) return false;
        return ScreenTimeNative.IsFullscreen(hwnd) || _mediaApp.Contains(exe, StringComparison.OrdinalIgnoreCase);
    }

    private void CheckLimit(string exe, string name, DateTime now)
    {
        if (!_settings.Limits.TryGetValue(exe, out int minutes) || minutes <= 0) return;
        string day = UsageStore.Key(now.Date);
        lock (_notified)
        {
            if (_notifiedDay != day) { _notified.Clear(); _notifiedDay = day; }
            if (_notified.Contains(exe)) return;
            if (_store.TodaySeconds(exe) < minutes * 60) return;
            _notified.Add(exe);
        }
        _ctx.Notify("Screen time limit", $"You have used {name} for {FormatMinutes(minutes)} today.");
        _ctx.Toast($"Daily limit reached: {name} ({FormatMinutes(minutes)}).", "info");
    }

    private static string FormatMinutes(int m) => m >= 60 ? $"{m / 60} h{(m % 60 > 0 ? $" {m % 60} min" : "")}" : $"{m} min";

    // ================= Page =================

    public void OnPageReady() => PostSettings();

    public void Handle(string type, JsonElement p)
    {
        p = p.Clone();
        switch (type)
        {
            case "get":
                PostSettings();
                PostData();
                break;
            case "watch":
                _visible = ModuleContext.GetBool(p, "on");
                RestartUiTimer();
                if (_visible) { PostData(); PostPower(); }
                break;
            case "view":
                _viewRange = ModuleContext.GetString(p, "range") is "week" ? "week" : "day";
                _viewDate = ModuleContext.GetString(p, "date");
                PostData();
                break;
            case "settings":
                ApplySettings(p);
                break;
            case "setLimit":
            {
                string exe = ModuleContext.GetString(p, "exe").ToLowerInvariant();
                int minutes = Math.Clamp(ModuleContext.GetInt(p, "minutes"), 0, 24 * 60);
                if (exe.Length == 0) return;
                if (minutes == 0) _settings.Limits.Remove(exe); else _settings.Limits[exe] = minutes;
                lock (_notified) _notified.Remove(exe);
                _ctx.SaveSettings(_settings);
                PostSettings();
                PostData();
                break;
            }
            case "clearHistory":
                _store.Clear();
                _power.ClearHistory();
                _ctx.Toast("Screen time history cleared.", "success");
                PostData();
                PostPower();
                break;
            case "power":
                ApplyPower(p);
                break;
            case "status":
                // Counts only, for diagnostics and tests: never titles or URLs.
                var today = _store.Get(DateTime.Now.Date);
                _ctx.Post("screentime.status", new
                {
                    state = _state,
                    recordedThisRun = Interlocked.Read(ref _recordedThisRun),
                    todaySeconds = today.Total,
                    apps = today.Apps.Count,
                    sites = today.Sites.Count,
                    sitesFromTitle = today.Sites.Values.Count(s => s.FromTitle),
                    pickups = today.Pickups,
                    // Test hook: only says whether one given site was recorded today, never which others were.
                    hasSite = ModuleContext.GetString(p, "site") is { Length: > 0 } q && today.Sites.ContainsKey(q),
                    idleSeconds = Math.Round(ScreenTimeNative.IdleSeconds())
                });
                break;
        }
    }

    private void ApplySettings(JsonElement p)
    {
        if (p.TryGetProperty("tracking", out var t) && t.ValueKind is JsonValueKind.True or JsonValueKind.False) _settings.Tracking = t.GetBoolean();
        if (p.TryGetProperty("websites", out var w) && w.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            _settings.Websites = w.GetBoolean();
            if (_settings.Websites && _sites == null) _sites = new BrowserSites();
            if (!_settings.Websites && _sites != null) { _sites.Dispose(); _sites = null; }
            if (!_settings.Websites && ModuleContext.GetBool(p, "clearSites")) _store.ClearSites();
        }
        _ctx.SaveSettings(_settings);
        PostSettings();
        PostData();
    }

    private void ApplyPower(JsonElement p)
    {
        var s = _settings.Power;
        if (p.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False) s.Enabled = e.GetBoolean();
        if (p.TryGetProperty("pricePerKwh", out var pr) && pr.ValueKind == JsonValueKind.Number) s.PricePerKwh = Math.Clamp(pr.GetDouble(), 0, 100);
        string currency = ModuleContext.GetString(p, "currency").Trim();
        if (currency.Length is > 0 and <= 4) s.Currency = currency;
        if (p.TryGetProperty("baseWatts", out var b) && b.ValueKind == JsonValueKind.Number) s.BaseWatts = Math.Clamp(b.GetDouble(), -1, 2000);
        if (p.TryGetProperty("monitorWatts", out var m) && m.ValueKind == JsonValueKind.Number) s.MonitorWatts = Math.Clamp(m.GetDouble(), -1, 2000);
        if (p.TryGetProperty("cpuTdpWatts", out var c) && c.ValueKind == JsonValueKind.Number) s.CpuTdpWatts = Math.Clamp(c.GetDouble(), 0, 1000);
        if (p.TryGetProperty("gpuWatts", out var g) && g.ValueKind == JsonValueKind.Number) s.GpuWatts = Math.Clamp(g.GetDouble(), 0, 2000);
        _power.Apply(s);
        _ctx.SaveSettings(_settings);
        PostSettings();
        PostPower();
    }

    /// <summary>Refreshes the page while the view is open: 5 s, or 30 s when the window is hidden and throttling is on.</summary>
    private void RestartUiTimer()
    {
        _uiTimer?.Dispose();
        _uiTimer = null;
        if (!_visible) return;
        int period = _ctx.ShouldThrottle ? 30000 : 5000;
        int tick = 0;
        _uiTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                PostPower();
                if (++tick % 3 == 0 && IsTodayInView()) PostData(); // Usage every 15 s.
            }
            catch { }
        }, null, period, period);
    }

    private bool IsTodayInView()
    {
        var date = ViewDate();
        var today = DateTime.Now.Date;
        return _viewRange == "day" ? date == today : WeekStart(date) == WeekStart(today);
    }

    private DateTime ViewDate() =>
        DateTime.TryParseExact(_viewDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.Date : DateTime.Now.Date;

    private static DateTime WeekStart(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)); // Monday.

    private void PostSettings()
    {
        var meta = _store.AppsMeta;
        _ctx.Post("screentime.settings", new
        {
            tracking = _settings.Tracking,
            websites = _settings.Websites,
            limits = _settings.Limits.Select(kv => new
            {
                exe = kv.Key,
                minutes = kv.Value,
                name = meta.TryGetValue(kv.Key, out var m) ? m.Name : kv.Key
            }),
            power = new
            {
                enabled = _settings.Power.Enabled,
                pricePerKwh = _settings.Power.PricePerKwh,
                currency = _settings.Power.Currency,
                baseWatts = _settings.Power.BaseWatts,
                monitorWatts = _settings.Power.MonitorWatts,
                cpuTdpWatts = _settings.Power.CpuTdpWatts,
                gpuWatts = _settings.Power.GpuWatts,
                autoBase = _power.IsLaptop ? 8 : 45,
                autoMonitor = _power.IsLaptop ? 4 : 25,
                autoTdp = _power.AutoTdp,
                cpuName = _power.CpuName,
                laptop = _power.IsLaptop
            },
            elevated = _ctx.IsElevated,
            keepDays = UsageStore.KeepDays
        });
    }

    private sealed class Agg
    {
        public int Total;
        public int Pickups;
        public int[] Hours = new int[24];
        public Dictionary<string, (string Name, int Seconds)> Apps = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (int Seconds, bool FromTitle)> Sites = new(StringComparer.OrdinalIgnoreCase);
        public List<(DateTime Date, int Seconds)> Days = new();
    }

    private Agg Aggregate(DateTime from, int days)
    {
        var agg = new Agg();
        for (int i = 0; i < days; i++)
        {
            var date = from.AddDays(i);
            if (date > DateTime.Now.Date) { agg.Days.Add((date, 0)); continue; }
            var d = _store.Get(date);
            agg.Total += d.Total;
            agg.Pickups += d.Pickups;
            agg.Days.Add((date, d.Total));
            for (int h = 0; h < 24; h++) agg.Hours[h] += d.Hours[h];
            foreach (var (exe, a) in d.Apps)
                agg.Apps[exe] = (a.Name, (agg.Apps.TryGetValue(exe, out var x) ? x.Seconds : 0) + a.Seconds);
            foreach (var (site, s) in d.Sites)
                agg.Sites[site] = ((agg.Sites.TryGetValue(site, out var x) ? x.Seconds : 0) + s.Seconds, s.FromTitle && (!agg.Sites.ContainsKey(site) || x.FromTitle));
        }
        return agg;
    }

    private void PostData()
    {
        var date = ViewDate();
        bool week = _viewRange == "week";
        DateTime from = week ? WeekStart(date) : date;
        int days = week ? 7 : 1;
        var cur = Aggregate(from, days);
        var prev = Aggregate(from.AddDays(-days), days);

        var meta = _store.AppsMeta;
        var apps = cur.Apps.OrderByDescending(a => a.Value.Seconds).Take(30).Select(a =>
        {
            string? icon = meta.TryGetValue(a.Key, out var m) && m.Path.Length > 0 ? _ctx.Icons.GetAutoIconUrl("launch", m.Path) : null;
            int prevSec = prev.Apps.TryGetValue(a.Key, out var pv) ? pv.Seconds : 0;
            return new
            {
                exe = a.Key,
                name = a.Value.Name,
                seconds = a.Value.Seconds,
                prev = prevSec,
                icon,
                limit = _settings.Limits.TryGetValue(a.Key, out int lim) ? lim : 0
            };
        }).ToList();

        var sites = cur.Sites.OrderByDescending(s => s.Value.Seconds).Take(20).Select(s => new
        {
            site = s.Key,
            seconds = s.Value.Seconds,
            fromTitle = s.Value.FromTitle,
            prev = prev.Sites.TryGetValue(s.Key, out var pv) ? pv.Seconds : 0,
            icon = !s.Value.FromTitle && s.Key.Contains('.') ? _ctx.Icons.GetAutoIconUrl("open", "https://" + s.Key) : null
        }).ToList();

        _ctx.Post("screentime.data", new
        {
            range = week ? "week" : "day",
            date = UsageStore.Key(date),
            from = UsageStore.Key(from),
            to = UsageStore.Key(from.AddDays(days - 1)),
            isCurrent = IsTodayInView(),
            total = cur.Total,
            prevTotal = prev.Total,
            pickups = cur.Pickups,
            prevPickups = prev.Pickups,
            hours = cur.Hours,
            prevHours = prev.Hours,
            days = cur.Days.Select(d => new { date = UsageStore.Key(d.Date), seconds = d.Seconds }),
            apps,
            sites,
            websites = _settings.Websites,
            tracking = _settings.Tracking,
            state = _state
        });
    }

    private void PostPower()
    {
        var s = _settings.Power;
        var r = _power.Last;
        var today = DateTime.Now.Date;
        double Cost(double kwh) => Math.Round(kwh * s.PricePerKwh, 2);
        double kToday = _power.Kwh(today, today);
        double kWeek = _power.Kwh(WeekStart(today), today);
        double kMonth = _power.Kwh(new DateTime(today.Year, today.Month, 1), today);
        _ctx.Post("screentime.power", new
        {
            enabled = s.Enabled,
            currency = s.Currency,
            price = s.PricePerKwh,
            now = r == null ? null : new
            {
                watts = Math.Round(r.Watts),
                cpu = Math.Round(r.CpuWatts, 1),
                gpu = Math.Round(r.GpuWatts, 1),
                baseW = Math.Round(r.BaseWatts),
                monitor = Math.Round(r.MonitorWatts),
                cpuSource = r.CpuSource,
                gpuSource = r.GpuSource,
                cpuLoad = Math.Round(r.CpuLoad * 100),
                gpuLoad = r.GpuLoad.HasValue ? Math.Round(r.GpuLoad.Value * 100) : (double?)null
            },
            today = new { kwh = Math.Round(kToday, 3), cost = Cost(kToday) },
            week = new { kwh = Math.Round(kWeek, 3), cost = Cost(kWeek) },
            month = new { kwh = Math.Round(kMonth, 3), cost = Cost(kMonth) },
            days = _power.Days(14).Select(d => new { date = d.Date, kwh = Math.Round(d.Kwh, 3) }),
            elevated = _ctx.IsElevated,
            sensorError = _power.SensorError
        });
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _stop.Set();
        _tracker?.Join(3000);
        _uiTimer?.Dispose();
        _sites?.Dispose();
        _power?.Dispose();
        _store?.Save();
    }
}
