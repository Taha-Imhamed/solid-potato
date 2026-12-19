using System.Management;
using System.Text.Json;
using System.Windows;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class OverlaySettings
{
    public bool Enabled { get; set; }
    /// <summary>top-left, top-right, bottom-left or bottom-right.</summary>
    public string Position { get; set; } = "top-right";
    public int Opacity { get; set; } = 90;
    public int Scale { get; set; } = 100;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;
    public bool ShowFps { get; set; } = true;
}

internal sealed class SystemSettings
{
    public bool TrayTooltip { get; set; }
    public bool SidebarWidget { get; set; } = true;
    public bool PerCore { get; set; } = true;
    public OverlaySettings Overlay { get; set; } = new();
    public List<string> CleanTargets { get; set; } = new() { "user-temp", "windows-temp", "recycle-bin" };
    public AlertSettings Alerts { get; set; } = new();
}

/// <summary>
/// System view: live stats, temperatures, top apps, quick toggles, monitor brightness, startup apps,
/// temp cleaner, an in-game overlay with FPS, the tray tooltip, usage alerts, a services manager,
/// battery health and an uninstaller.
///
/// Polling: one background thread samples every second while the System view is visible or the overlay
/// is on, every 2 s while only the sidebar widget is visible, every 5 s when only the tray tooltip or
/// enabled alerts need data, and not at all otherwise.
/// </summary>
public sealed class SystemModule : IAppModule
{
    private static readonly string[] Positions = { "top-left", "top-right", "bottom-left", "bottom-right" };
    private static readonly string[] CleanIds = { "user-temp", "windows-temp", "recycle-bin", "thumbnails" };
    private const int TopApps = 8;

    private ModuleContext _ctx = null!;
    private SystemSettings _settings = new();
    private SensorService _sensors = null!;
    private ProcessMonitor _processes = null!;
    private DisplayService? _displays;
    private readonly FpsMonitor _fps = new();
    private OverlayWindow? _overlay;

    private Thread? _sampler;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _stopping;
    private volatile bool _viewWatch;
    private volatile bool _widgetWatch;
    private volatile bool _windowShown = true;
    private volatile bool _trayWasSet;
    private int _tick;
    private string? _gpuName;
    private List<StartupEntry> _startup = new();
    private readonly AlertMonitor _alerts = new();
    private DateTime _alertDrivesAt = DateTime.MinValue;
    private Uninstaller _uninstaller = null!;
    private List<InstalledApp> _apps = new();
    private int _appsLoading;

    public string Id => "system";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = Sanitize(context.GetSettings<SystemSettings>());
        _sensors = new SensorService(context.IsElevated);
        _processes = new ProcessMonitor(path => _ctx.Icons.GetAutoIconUrl("launch", path));
        _uninstaller = new Uninstaller(context.IconsDirectory, path => _ctx.Icons.GetAutoIconUrl("launch", path));

        var window = context.MainWindow;
        window.IsVisibleChanged += (_, _) => UpdateWindowShown();
        window.StateChanged += (_, _) => UpdateWindowShown();
        UpdateWindowShown();

        RegisterActions();

        if (_settings.Overlay.Enabled) ApplyOverlay();

        _sampler = new Thread(SamplerLoop) { IsBackground = true, Name = "SystemTools sampler", Priority = ThreadPriority.BelowNormal };
        _sampler.Start();
    }

    private void UpdateWindowShown()
    {
        var w = _ctx.MainWindow;
        _windowShown = w.IsVisible && w.WindowState != WindowState.Minimized;
        if (!_stopping) _wake.Set();
    }

    private static SystemSettings Sanitize(SystemSettings s)
    {
        s.Overlay ??= new OverlaySettings();
        if (!Positions.Contains(s.Overlay.Position)) s.Overlay.Position = "top-right";
        s.Overlay.Opacity = Math.Clamp(s.Overlay.Opacity, 20, 100);
        s.Overlay.Scale = Math.Clamp(s.Overlay.Scale, 80, 160);
        s.CleanTargets = (s.CleanTargets ?? new List<string>()).Where(CleanIds.Contains).Distinct().ToList();
        s.Alerts ??= new AlertSettings();
        s.Alerts.Sanitize();
        return s;
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "watch":
                _viewWatch = ModuleContext.GetBool(payload, "view");
                _widgetWatch = ModuleContext.GetBool(payload, "widget");
                _wake.Set();
                break;

            case "get":
                PostSettings();
                break;

            case "saveSettings":
                SaveSettingsFromPage(payload);
                break;

            case "controls":
                RefreshControls();
                break;

            case "toggle":
            {
                string target = ModuleContext.GetString(payload, "target");
                string? error = RunToggle(target);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "powerPlan":
            {
                string guid = ModuleContext.GetString(payload, "guid");
                Task.Run(() =>
                {
                    string? resolved = SystemControls.ResolvePlan(guid);
                    string? error = resolved == null ? "Unknown power plan." : SystemControls.SetPowerPlan(resolved);
                    if (error != null) _ctx.Toast(error, "error");
                    RefreshControls();
                });
                break;
            }

            case "monitors":
                Displays.Refresh(list => _ctx.Post("system.monitors", new { monitors = list }));
                break;

            case "setMonitor":
            {
                string id = ModuleContext.GetString(payload, "id");
                string what = ModuleContext.GetString(payload, "what") == "contrast" ? "contrast" : "brightness";
                Displays.Set(id, what, ModuleContext.GetInt(payload, "value"));
                break;
            }

            case "startup":
                Task.Run(LoadStartup);
                break;

            case "setStartup":
            {
                string id = ModuleContext.GetString(payload, "id");
                bool enabled = ModuleContext.GetBool(payload, "enabled");
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                Task.Run(() =>
                {
                    string? error = StartupManager.SetEnabled(id, enabled, _ctx.IsElevated, dryRun, out string? plan);
                    if (dryRun) _ctx.Post("system.dryRun", new { kind = "startup", id, enabled, error, plan });
                    else if (error != null) _ctx.Toast(error, "error");
                    if (!dryRun) LoadStartup();
                });
                break;
            }

            case "openStartupLocation":
            {
                string id = ModuleContext.GetString(payload, "id");
                var entry = _startup.FirstOrDefault(e => e.Id == id);
                string? error = StartupManager.OpenLocation(entry?.Path);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "scan":
                Task.Run(() =>
                {
                    var targets = TempCleaner.Scan(_ctx.IsElevated);
                    _ctx.Post("system.scan", new { targets, minAgeHours = TempCleaner.MinAge.TotalHours, elevated = _ctx.IsElevated });
                });
                break;

            case "clean":
            {
                var ids = payload.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(CleanIds.Contains).ToList()
                    : new List<string>();
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                Task.Run(() =>
                {
                    var results = TempCleaner.Clean(ids, _ctx.IsElevated, dryRun);
                    _ctx.Post("system.cleaned", new { results, dryRun, freed = results.Sum(r => r.FreedBytes) });
                });
                break;
            }

            case "endTask":
            {
                string key = ModuleContext.GetString(payload, "key");
                Task.Run(() =>
                {
                    var (ended, failed, error) = _processes.EndApp(key);
                    if (ended > 0 && failed == 0) _ctx.Toast($"Ended {key} ({ended} process{(ended == 1 ? "" : "es")}).", "success");
                    else if (ended > 0) _ctx.Toast($"Ended {ended} of {ended + failed} {key} processes. {error}", "error");
                    else _ctx.Toast(error ?? $"Could not end {key}.", "error");
                    _wake.Set();
                });
                break;
            }

            case "openLink":
                // Only links the page is meant to open.
                if (ModuleContext.GetString(payload, "link") == "pawnio")
                {
                    string? error = UserLauncher.Open("https://pawnio.eu");
                    if (error != null) _ctx.Toast(error, "error");
                }
                break;

            case "recheckSensors":
                _sensors.Recheck();
                _wake.Set();
                break;

            case "overlay":
                SetOverlay(ModuleContext.GetBool(payload, "on"));
                break;

            // ----- Alerts -----
            case "drives":
                Task.Run(() => _ctx.Post("system.drives", new { drives = PerfSampler.ReadDrives() }));
                break;

            case "alertStatus":
                _ctx.Post("system.alertStatus", _alerts.Snapshot(DateTime.UtcNow));
                break;

            case "alertsClear":
                _alerts.ClearHistory();
                _ctx.Post("system.alertStatus", _alerts.Snapshot(DateTime.UtcNow));
                break;

            case "alertTest":
                DeliverAlert("Test alert", "Alerts from MultiKey Dashboard look like this.", "test", _settings.Alerts.TrayNotify);
                break;

            // ----- Services -----
            case "services":
                Task.Run(LoadServices);
                break;

            case "service":
            {
                string name = ModuleContext.GetString(payload, "name");
                string op = ModuleContext.GetString(payload, "op");
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                Task.Run(() => RunServiceOp(name, op, dryRun));
                break;
            }

            case "serviceStartType":
            {
                string name = ModuleContext.GetString(payload, "name");
                string startType = ModuleContext.GetString(payload, "type");
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                Task.Run(() =>
                {
                    string? error = ServiceManager.SetStartType(name, startType, _ctx.IsElevated, dryRun, out string? plan);
                    _ctx.Post("system.serviceResult", new { name, op = "startType", type = startType, error, plan, dryRun });
                    if (!dryRun) LoadServices();
                });
                break;
            }

            // ----- Battery -----
            case "battery":
                Task.Run(() =>
                {
                    try { _ctx.Post("system.battery", BatteryInfo.Read()); }
                    catch (Exception ex) { _ctx.Post("system.battery", new { present = false, error = ex.Message }); }
                });
                break;

            // ----- Uninstaller -----
            case "apps":
                Task.Run(LoadApps);
                break;

            case "uninstall":
            {
                string id = ModuleContext.GetString(payload, "id");
                bool quiet = ModuleContext.GetBool(payload, "quiet");
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                Task.Run(async () =>
                {
                    var (error, plan) = await _uninstaller.UninstallAsync(id, quiet, _ctx.IsElevated, dryRun, name =>
                    {
                        _ctx.Toast($"{name} was uninstalled.", "success");
                        LoadApps();
                    });
                    _ctx.Post("system.uninstallResult", new { id, quiet, error, plan, dryRun });
                    if (error != null && !dryRun) _ctx.Toast(error, "error");
                });
                break;
            }

            case "openAppLocation":
            {
                string id = ModuleContext.GetString(payload, "id");
                var app = _apps.FirstOrDefault(a => a.Id == id);
                string? error = app?.InstallLocation is { Length: > 0 } location ? UserLauncher.Open(location) : "The install folder is unknown.";
                if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "openSettings":
            {
                // Only the Windows pages this view links to.
                string target = ModuleContext.GetString(payload, "page") switch
                {
                    "apps" => "ms-settings:appsfeatures",
                    "battery" => "ms-settings:batterysaver",
                    "services" => "services.msc",
                    _ => ""
                };
                if (target.Length > 0)
                {
                    string? error = UserLauncher.Open(target);
                    if (error != null) _ctx.Toast(error, "error");
                }
                break;
            }
        }
    }

    // ================= Services =================

    private void LoadServices()
    {
        try
        {
            var list = ServiceManager.List();
            _ctx.Post("system.services", new { services = list, elevated = _ctx.IsElevated });
        }
        catch (Exception ex)
        {
            _ctx.Post("system.services", new { services = Array.Empty<object>(), elevated = _ctx.IsElevated, error = ex.Message });
        }
    }

    /// <summary>Starts, stops or restarts a service and reports the result (background thread).</summary>
    private string? RunServiceOp(string name, string op, bool dryRun, bool fromKey = false)
    {
        string? error = ServiceManager.Control(name, op, _ctx.IsElevated, dryRun, out string? plan);
        _ctx.Post("system.serviceResult", new { name, op, error, plan, dryRun });
        if (dryRun) return error;
        if (error != null && fromKey) _ctx.Toast(error, "error");
        else if (error == null && fromKey)
            _ctx.Toast($"{name}: {(op == "stop" ? "stopped" : op == "start" ? "started" : "restarted")}.", "success");
        LoadServices();
        return error;
    }

    // ================= Uninstaller =================

    private void LoadApps()
    {
        if (Interlocked.Exchange(ref _appsLoading, 1) == 1) return;
        try
        {
            var apps = _uninstaller.List(includeStore: true, out string? storeError);
            _apps = apps;
            _ctx.Post("system.apps", new { apps, elevated = _ctx.IsElevated, storeError });
            _uninstaller.MeasureSizes(apps, sizes =>
            {
                foreach (var (id, size) in sizes)
                {
                    var app = apps.FirstOrDefault(a => a.Id == id);
                    if (app == null) continue;
                    app.SizePending = false;
                    if (size.HasValue)
                    {
                        app.Size = size;
                        app.SizeSource = "measured";
                    }
                }
                _ctx.Post("system.appSizes", new { sizes });
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("system.apps", new { apps = Array.Empty<object>(), elevated = _ctx.IsElevated, error = ex.Message });
        }
        finally
        {
            Interlocked.Exchange(ref _appsLoading, 0);
        }
    }

    public void OnPageReady() => PostSettings();

    private void PostSettings()
    {
        _ctx.Post("system.settings", new
        {
            settings = _settings,
            elevated = _ctx.IsElevated,
            fps = new { status = _fps.Status, error = _fps.Error }
        });
    }

    private void SaveSettingsFromPage(JsonElement payload)
    {
        var incoming = ModuleContext.Read<SystemSettings>(payload);
        if (incoming == null) return;
        bool trayWas = _settings.TrayTooltip;
        _settings = Sanitize(incoming);
        _ctx.SaveSettings(_settings);
        if (trayWas && !_settings.TrayTooltip) ClearTrayText();
        ApplyOverlay();
        PostSettings();
        if (!_stopping) _wake.Set();
    }

    private void SetOverlay(bool on)
    {
        _settings.Overlay.Enabled = on;
        _ctx.SaveSettings(_settings);
        ApplyOverlay();
        PostSettings();
        if (!_stopping) _wake.Set();
    }

    // ================= Overlay =================

    /// <summary>Shows, updates or closes the overlay window to match settings (UI thread).</summary>
    private void ApplyOverlay()
    {
        var o = _settings.Overlay;
        if (o.Enabled)
        {
            if (_overlay == null)
            {
                _overlay = new OverlayWindow();
                _overlay.ApplySettings(o);
                _overlay.Show();
            }
            else
            {
                _overlay.ApplySettings(o);
            }
        }
        else if (_overlay != null)
        {
            _overlay.Close();
            _overlay = null;
        }

        if (o.Enabled && o.ShowFps) _fps.Start(_ctx.IsElevated);
        else if (_fps.IsRunning) Task.Run(_fps.Stop);
    }

    // ================= Sampling =================

    private int CurrentInterval()
    {
        bool view = _viewWatch && _windowShown;
        if (view || _settings.Overlay.Enabled) return 1000;
        if (_widgetWatch && _windowShown && _settings.SidebarWidget) return 2000;
        if (_settings.TrayTooltip || _settings.Alerts.AnyEnabled) return 5000;
        return -1;
    }

    private void SamplerLoop()
    {
        PerfSampler? perf = null;
        try
        {
            while (!_stopping)
            {
                int interval = CurrentInterval();
                if (interval < 0)
                {
                    _wake.WaitOne();
                    continue;
                }

                try
                {
                    perf ??= new PerfSampler();
                    SampleOnce(perf);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("SystemTools sample failed: " + ex);
                }

                _wake.WaitOne(interval);
            }
        }
        finally
        {
            perf?.Dispose();
        }
    }

    private void SampleOnce(PerfSampler perf)
    {
        var s = _settings;
        bool view = _viewWatch && _windowShown;
        bool widget = _widgetWatch && _windowShown && s.SidebarWidget;
        bool overlay = s.Overlay.Enabled;
        bool tray = s.TrayTooltip;
        bool alerts = s.Alerts.AnyEnabled;
        _tick++;

        var p = perf.Sample();
        _gpuName ??= ReadGpuName();

        TempSnapshot? temps = null;
        if (view || tray || (overlay && (s.Overlay.ShowCpu || s.Overlay.ShowGpu)) || (alerts && s.Alerts.CpuTemp.Enabled))
        {
            _sensors.EnsureOpen();
            temps = _sensors.Read();
        }

        object? apps = null;
        if (view)
        {
            var (byCpu, byMem, total) = _processes.Sample(TopApps);
            apps = new { cpu = byCpu, mem = byMem, total };
        }

        object? drives = view && (_tick % 5 == 1 || _tick < 3) ? PerfSampler.ReadDrives() : null;

        double? fps = null;
        string? fpsProcess = null;
        if (overlay && s.Overlay.ShowFps)
        {
            var sample = _fps.SampleForeground();
            fps = sample.Fps;
            fpsProcess = sample.Process;
        }

        if (view || widget)
        {
            _ctx.Post("system.stats", new
            {
                full = view,
                cpu = new { total = Math.Round(p.Cpu, 1), cores = s.PerCore && view ? p.Cores : null, name = perf.CpuName, ghz = p.CpuGhz, logical = perf.LogicalCores },
                gpu = new { total = Math.Round(p.Gpu, 1), name = temps?.GpuName ?? _gpuName, dedicated = p.GpuDedicatedBytes },
                ram = new { used = p.RamUsed, total = p.RamTotal },
                net = new { down = p.NetDown, up = p.NetUp, name = p.NetName },
                disk = new { read = p.DiskRead, write = p.DiskWrite, active = Math.Round(p.DiskActive, 1) },
                drives,
                temps = temps == null ? null : new
                {
                    status = temps.CpuStatus,
                    cpu = temps.Cpu,
                    gpu = temps.Gpu,
                    pawnIo = temps.PawnIoInstalled,
                    elevated = temps.Elevated,
                    error = temps.Error,
                    groups = temps.Groups
                },
                apps,
                fps = overlay && s.Overlay.ShowFps ? new { value = fps, process = fpsProcess, status = _fps.Status, error = _fps.Error } : null
            });
        }

        if (overlay)
        {
            var data = new OverlayData
            {
                Cpu = p.Cpu,
                CpuTemp = temps?.Cpu,
                Gpu = p.Gpu,
                GpuTemp = temps?.Gpu,
                RamUsed = p.RamUsed,
                RamTotal = p.RamTotal,
                Fps = fps,
                FpsNote = _fps.Status switch
                {
                    "needsAdmin" => "needs admin",
                    "error" => "unavailable",
                    "starting" => "starting",
                    _ => null
                }
            };
            _ctx.OnUi(() => _overlay?.Update(data));
        }

        if (tray)
        {
            _ctx.SetTrayText(TrayText(p, temps));
            _trayWasSet = true;
        }

        if (alerts) EvaluateAlerts(p, temps);
        if (view) _ctx.Post("system.alertStatus", _alerts.Snapshot(DateTime.UtcNow));
    }

    // ================= Alerts =================

    private void EvaluateAlerts(PerfSnapshot p, TempSnapshot? temps)
    {
        var a = _settings.Alerts;
        var now = DateTime.UtcNow;
        Dictionary<string, long>? drives = null;
        // Free space changes slowly: read drives every 15 s at most.
        if (a.Disks.Any(d => d.Enabled) && (now - _alertDrivesAt).TotalSeconds >= 15)
        {
            _alertDrivesAt = now;
            drives = ReadDriveFree();
        }

        var fired = _alerts.Evaluate(a, new AlertInputs
        {
            Cpu = p.Cpu,
            RamPercent = p.RamTotal > 0 ? p.RamUsed * 100.0 / p.RamTotal : 0,
            CpuTemp = temps?.Cpu,
            DriveFree = drives
        }, now);

        foreach (var f in fired) DeliverAlert(f.Title, f.Message, f.Key, a.TrayNotify);
    }

    private void DeliverAlert(string title, string message, string key, bool tray)
    {
        if (tray) _ctx.Notify(title, message);
        _ctx.Toast($"{title}: {message}", "error");
        _ctx.Post("system.alertFired", new { key, title, message, time = DateTime.UtcNow });
    }

    private static Dictionary<string, long> ReadDriveFree()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in System.IO.DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (System.IO.DriveType.Fixed or System.IO.DriveType.Removable) || !drive.IsReady) continue;
                map[drive.Name.TrimEnd('\\')] = drive.AvailableFreeSpace;
            }
            catch
            {
                // Drive vanished or is locked.
            }
        }
        return map;
    }

    private static string TrayText(PerfSnapshot p, TempSnapshot? t)
    {
        string cpu = $"CPU {p.Cpu:0}%" + (t?.Cpu is double ct ? $" {ct:0}°C" : "");
        string gpu = $"GPU {p.Gpu:0}%" + (t?.Gpu is double gt ? $" {gt:0}°C" : "");
        string ram = $"RAM {p.RamUsed / 1073741824.0:0.0}/{Math.Round(p.RamTotal / 1073741824.0):0} GB";
        return $"{cpu} · {gpu} · {ram}";
    }

    private void ClearTrayText()
    {
        if (!_trayWasSet) return;
        _trayWasSet = false;
        _ctx.SetTrayText("");
    }

    private static string? ReadGpuName()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            using var results = searcher.Get();
            var names = new List<string>();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    if (o["Name"] is string name && !string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
                }
            }
            return names.FirstOrDefault(n => !n.Contains("Basic", StringComparison.OrdinalIgnoreCase)
                                             && !n.Contains("Remote", StringComparison.OrdinalIgnoreCase)
                                             && !n.Contains("Virtual", StringComparison.OrdinalIgnoreCase))
                   ?? names.FirstOrDefault() ?? "";
        }
        catch
        {
            return "";
        }
    }

    // ================= Controls =================

    private DisplayService Displays => _displays ??= new DisplayService();

    /// <summary>Reads theme, night light, power plans and radios and posts them (background).</summary>
    private void RefreshControls()
    {
        Task.Run(async () =>
        {
            try
            {
                var (plans, planError) = SystemControls.ListPowerPlans();
                var radios = await SystemControls.GetRadiosAsync();
                _ctx.Post("system.controls", new
                {
                    darkMode = SystemControls.IsDarkMode(),
                    nightLight = SystemControls.IsNightLightOn(),
                    plans,
                    planError,
                    radios
                });
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not read system settings: " + ex.Message, "error");
            }
        });
    }

    /// <summary>
    /// Runs a quick toggle. Safe to call from the keyboard thread: returns at once, slow work runs in the
    /// background. Returns an error for an unknown target.
    /// </summary>
    private string? RunToggle(string target)
    {
        switch (target.Trim().ToLowerInvariant())
        {
            case "darkmode":
            case "darkmode:on":
            case "darkmode:off":
                Task.Run(() =>
                {
                    string wanted = target.Trim().ToLowerInvariant();
                    bool dark = wanted == "darkmode:on" || (wanted != "darkmode:off" && !SystemControls.IsDarkMode());
                    string? error = SystemControls.SetDarkMode(dark);
                    if (error != null) _ctx.Toast(error, "error");
                    RefreshControls();
                });
                return null;

            case "nightlight":
                Task.Run(() =>
                {
                    string? error = SystemControls.OpenNightLightSettings();
                    if (error != null) _ctx.Toast(error, "error");
                });
                return null;

            case "wifi":
            case "bluetooth":
                string kind = target.Trim().ToLowerInvariant();
                Task.Run(async () =>
                {
                    string? error = await SystemControls.SetRadioAsync(kind, null);
                    if (error != null) _ctx.Toast(error, "error");
                    RefreshControls();
                });
                return null;

            case "lock":
                return SystemControls.Lock();

            case "sleep":
                Task.Run(async () =>
                {
                    await Task.Delay(500); // Let the key release reach Windows first.
                    string? error = SystemControls.Sleep();
                    if (error != null) _ctx.Toast(error, "error");
                });
                return null;

            case "showdesktop":
                _ctx.OnUi(() =>
                {
                    string? error = SystemControls.ToggleDesktop();
                    if (error != null) _ctx.Toast(error, "error");
                });
                return null;

            default:
                return $"Unknown system toggle \"{target}\".";
        }
    }

    private void RegisterActions()
    {
        _ctx.RegisterAction("system.toggle", RunToggle);

        _ctx.RegisterAction("system.powerplan", target =>
        {
            string t = target.Trim().ToLowerInvariant();
            string? guid = t == "cycle" ? "cycle" : SystemControls.ResolvePlan(t);
            if (guid == null) return $"Unknown power plan \"{target}\".";
            Task.Run(() =>
            {
                string? error = guid == "cycle" ? SystemControls.CyclePowerPlan() : SystemControls.SetPowerPlan(guid);
                if (error != null) _ctx.Toast(error, "error");
                else
                {
                    var active = SystemControls.ListPowerPlans().Plans.FirstOrDefault(p => p.Active);
                    if (active != null) _ctx.Toast("Power plan: " + active.Name, "success");
                }
                RefreshControls();
            });
            return null;
        });

        _ctx.RegisterAction("system.brightness", target =>
        {
            string t = target.Trim().ToLowerInvariant();
            int delta;
            bool absolute = false;
            if (t == "up") delta = 10;
            else if (t == "down") delta = -10;
            else if (int.TryParse(t.TrimEnd('%'), out int value) && value is >= 0 and <= 100) { delta = value; absolute = true; }
            else return $"Unknown brightness target \"{target}\" (use up, down or 0-100).";

            Displays.Step(delta, absolute, (error, list) =>
            {
                if (error != null) _ctx.Toast(error, "error");
                _ctx.Post("system.monitors", new { monitors = list });
            });
            return null;
        });

        _ctx.RegisterAction("system.alerts", target =>
        {
            string t = target.Trim().ToLowerInvariant();
            if (t is not ("toggle" or "on" or "off")) return $"Unknown alerts target \"{target}\" (use toggle, on or off).";
            _ctx.OnUi(() =>
            {
                _settings.Alerts.Enabled = t == "toggle" ? !_settings.Alerts.Enabled : t == "on";
                _ctx.SaveSettings(_settings);
                PostSettings();
                _ctx.Toast(_settings.Alerts.Enabled ? "System alerts on." : "System alerts paused.", "info");
                if (!_stopping) _wake.Set();
            });
            return null;
        });

        // Target "restart:Audiosrv", "start:Spooler" or "stop:Spooler".
        _ctx.RegisterAction("system.service", target =>
        {
            int colon = target.IndexOf(':');
            string op = colon > 0 ? target[..colon].Trim().ToLowerInvariant() : "";
            string name = colon > 0 ? target[(colon + 1)..].Trim() : "";
            if (op is not ("start" or "stop" or "restart") || name.Length == 0)
                return $"Unknown service target \"{target}\" (use start:Name, stop:Name or restart:Name).";
            if (!_ctx.IsElevated) return "Changing services needs administrator.";
            if (op != "start" && ServiceManager.IsProtected(name)) return $"\"{name}\" is a core Windows service and can't be stopped.";
            Task.Run(() => RunServiceOp(name, op, dryRun: false, fromKey: true));
            return null;
        });

        // Opens the System view on a tab: overview, controls, startup, apps, services, cleanup, alerts, battery, overlay.
        _ctx.RegisterAction("system.show", target =>
        {
            string tab = target.Trim().ToLowerInvariant();
            _ctx.OnUi(() =>
            {
                _ctx.ShowDashboard("system");
                _ctx.Post("system.showTab", new { tab });
            });
            return null;
        });

        _ctx.RegisterAction("system.overlay", target =>
        {
            string t = target.Trim().ToLowerInvariant();
            if (t is not ("toggle" or "on" or "off")) return $"Unknown overlay target \"{target}\" (use toggle, on or off).";
            _ctx.OnUi(() => SetOverlay(t == "toggle" ? !_settings.Overlay.Enabled : t == "on"));
            return null;
        });
    }

    // ================= Startup apps =================

    private void LoadStartup()
    {
        try
        {
            var list = StartupManager.List(_ctx.IsElevated);
            foreach (var entry in list)
            {
                if (!string.IsNullOrEmpty(entry.Path)) entry.IconUrl = _ctx.Icons.GetAutoIconUrl("launch", entry.Path);
            }
            _startup = list;
            _ctx.Post("system.startup", new { entries = list, elevated = _ctx.IsElevated });
        }
        catch (Exception ex)
        {
            _ctx.Post("system.startup", new { entries = Array.Empty<object>(), elevated = _ctx.IsElevated, error = ex.Message });
        }
    }

    // ================= Lifetime =================

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _sampler?.Join(3000);
        _fps.Dispose();
        try { _overlay?.Close(); } catch { }
        _overlay = null;
        _displays?.Dispose();
        _uninstaller?.CancelSizes();
        _sensors?.Dispose();
        _processes?.Dispose();
        if (_trayWasSet) _ctx.SetTrayText("");

    }
}
