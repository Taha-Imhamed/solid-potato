using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace MultiKeyDashboard.Modules.WindowTools;

/// <summary>
/// Windows view: saved window layouts, pin on top + transparency, keyboard snap zones, the panic button
/// and the privacy screen. Window changes go through user32 directly; the installed app is elevated so it
/// can manage every window (a non-elevated test build can't touch windows of elevated apps).
/// </summary>
public sealed class WindowsModule : IAppModule
{
    private sealed class Settings
    {
        public List<WindowLayout> Layouts { get; set; } = new();
        public bool LaunchMissing { get; set; } = true;
        public List<ZoneLayout> ZoneLayouts { get; set; } = new();
        /// <summary>Monitor device name → zone layout id used by "monitor:&lt;zone&gt;".</summary>
        public Dictionary<string, string> MonitorZones { get; set; } = new();
        public int ZoneGap { get; set; } = 8;
        public PanicSettings Panic { get; set; } = new();
        public PrivacySettings Privacy { get; set; } = new();
    }

    private static readonly int[] OpacityCycle = { 100, 85, 70, 55 };

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private readonly WindowService _windows = new();
    private readonly PrivacyScreen _privacy = new();
    private DispatcherTimer? _listTimer;
    private CancellationTokenSource? _launchWatch;
    private readonly Dictionary<string, string?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private int _panicRunning;

    public string Id => "windows";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        _settings.Layouts ??= new();
        _settings.ZoneLayouts ??= new();
        _settings.MonitorZones ??= new();
        _settings.Panic ??= new();
        _settings.Privacy ??= new();
        _privacy.Closed += () => _ctx.Post("windows.privacy", new { shown = false });

        _ctx.RegisterAction("windows.layout", LayoutAction);
        _ctx.RegisterAction("windows.pin", PinAction);
        _ctx.RegisterAction("windows.opacity", OpacityAction);
        _ctx.RegisterAction("windows.zone", ZoneAction);
        _ctx.RegisterAction("windows.move", MoveAction);
        _ctx.RegisterAction("windows.panic", _ => { RunPanic(dryRun: false); return null; });
        _ctx.RegisterAction("windows.privacy", PrivacyAction);
    }

    public void OnPageReady() => PushState();

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone();
        switch (type)
        {
            case "watch":
                Watch(ModuleContext.GetBool(payload, "on"));
                break;
            case "get":
                PushState();
                break;
            case "list":
                PushList();
                break;
            case "pin":
                Report(WindowService.Pin(Hwnd(payload), ModuleContext.GetBool(payload, "on")));
                PushList();
                break;
            case "opacity":
                Report(_windows.SetOpacity(Hwnd(payload), ModuleContext.GetInt(payload, "percent", 100)));
                break;
            case "saveLayout":
                SaveLayout(ModuleContext.GetString(payload, "name"), ModuleContext.GetString(payload, "titleFilter"));
                break;
            case "applyLayout":
                ApplyLayout(ModuleContext.GetString(payload, "id"), payload.TryGetProperty("launch", out _) ? ModuleContext.GetBool(payload, "launch") : _settings.LaunchMissing);
                break;
            case "deleteLayout":
                _settings.Layouts.RemoveAll(l => l.Id == ModuleContext.GetString(payload, "id"));
                Save();
                break;
            case "renameLayout":
                if (_settings.Layouts.FirstOrDefault(l => l.Id == ModuleContext.GetString(payload, "id")) is { } lay
                    && ModuleContext.GetString(payload, "name").Trim() is { Length: > 0 } nn)
                {
                    lay.Name = nn.Length > 60 ? nn[..60] : nn;
                    Save();
                }
                break;
            case "setLaunchMissing":
                _settings.LaunchMissing = ModuleContext.GetBool(payload, "on");
                Save();
                break;
            case "saveZoneLayout":
                SaveZoneLayout(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "name"),
                    ModuleContext.GetString(payload, "columns"), ModuleContext.GetString(payload, "rows"));
                break;
            case "deleteZoneLayout":
                string zid = ModuleContext.GetString(payload, "id");
                _settings.ZoneLayouts.RemoveAll(z => z.Id == zid);
                foreach (var key in _settings.MonitorZones.Where(kv => kv.Value == zid).Select(kv => kv.Key).ToList()) _settings.MonitorZones.Remove(key);
                Save();
                break;
            case "setMonitorZone":
                _settings.MonitorZones[ModuleContext.GetString(payload, "monitor")] = ModuleContext.GetString(payload, "layout");
                Save();
                break;
            case "setGap":
                _settings.ZoneGap = Math.Clamp(ModuleContext.GetInt(payload, "gap", 8), 0, 40);
                Save();
                break;
            case "zoneTry":
                Report(MoveToZone(new IntPtr((long)ModuleContext.GetDouble(payload, "hwnd")), ModuleContext.GetString(payload, "layout"),
                    ModuleContext.GetInt(payload, "zone", 1)));
                break;
            case "moveMonitor":
                Report(WindowService.MoveToMonitor(Hwnd(payload), ModuleContext.GetInt(payload, "dir", 1) >= 0 ? 1 : -1));
                break;
            case "panic":
                RunPanic(ModuleContext.GetBool(payload, "dryRun"));
                break;
            case "setPanic":
                if (ModuleContext.Read<PanicSettings>(payload) is { } p) { _settings.Panic = p; Save(); }
                break;
            case "privacy":
                _privacy.Toggle(_settings.Privacy);
                _ctx.Post("windows.privacy", new { shown = _privacy.IsShown });
                break;
            case "privacyTest":
                // Shows the privacy screen briefly (at most 2 s) to check it, then closes it.
                int ms = Math.Clamp(ModuleContext.GetInt(payload, "ms", 1500), 300, 2000);
                _privacy.Show(_settings.Privacy);
                _ctx.Post("windows.privacy", new { shown = true });
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (_, _) => { t.Stop(); _privacy.Hide(); };
                t.Start();
                break;
            case "setPrivacy":
                if (ModuleContext.Read<PrivacySettings>(payload) is { } ps)
                {
                    ps.Style = ps.Style == "black" ? "black" : "blur";
                    ps.Blur = Math.Clamp(ps.Blur, 1, 10);
                    _settings.Privacy = ps;
                    Save();
                }
                break;
        }
    }

    private static IntPtr Hwnd(JsonElement payload) => new((long)ModuleContext.GetDouble(payload, "hwnd"));

    private void Save()
    {
        _ctx.SaveSettings(_settings);
        PushState();
    }

    private void Report(string? error, string? success = null, bool notify = false)
    {
        if (error != null)
        {
            _ctx.Toast(error, "error");
            if (notify) _ctx.Notify("Windows", error);
        }
        else if (success != null) _ctx.Toast(success, "success");
    }

    // ---------- State ----------

    private void Watch(bool on)
    {
        if (on)
        {
            _listTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => PushList(), _ctx.Dispatcher);
            _listTimer.Start();
            PushState();
            PushList();
        }
        else _listTimer?.Stop();
    }

    private void PushState()
    {
        var monitors = WinNative.Monitors();
        _ctx.Post("windows.state", new
        {
            elevated = _ctx.IsElevated,
            layouts = _settings.Layouts.Select(l => new
            {
                l.Id, l.Name, saved = l.Saved,
                windows = l.Windows.Select(w => new { w.ProcessName, w.Title, w.State, w.Monitor, w.Rect })
            }),
            launchMissing = _settings.LaunchMissing,
            zoneLayouts = AllZoneLayouts(),
            monitorZones = _settings.MonitorZones,
            zoneGap = _settings.ZoneGap,
            monitors = monitors.Select((m, i) => new
            {
                device = m.Device, number = i + 1, primary = m.Primary, dpi = m.Dpi,
                bounds = new[] { m.Bounds.Left, m.Bounds.Top, m.Bounds.Right, m.Bounds.Bottom },
                work = new[] { m.Work.Left, m.Work.Top, m.Work.Right, m.Work.Bottom },
                layout = ZoneLayoutForMonitor(m.Device).Id
            }),
            panic = _settings.Panic,
            privacy = _settings.Privacy,
            privacyShown = _privacy.IsShown
        });
    }

    private void PushList()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var list = _windows.List();
                foreach (var w in list)
                {
                    if (w.ProcessPath.Length == 0) continue;
                    lock (_iconCache)
                    {
                        if (!_iconCache.TryGetValue(w.ProcessPath, out var icon))
                        {
                            try { icon = _ctx.Icons.GetAutoIconUrl("launch", w.ProcessPath); } catch { icon = null; }
                            _iconCache[w.ProcessPath] = icon;
                        }
                        w.Icon = icon;
                    }
                }
                _ctx.Post("windows.list", list);
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not list windows: " + ex.Message, "error");
            }
        });
    }

    // ---------- Layouts ----------

    private void SaveLayout(string name, string titleFilter = "")
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
        {
            Report("Enter a name for the layout.");
            return;
        }
        if (name.Length > 60) name = name[..60];
        var layout = _windows.Capture(name, titleFilter);
        if (layout.Windows.Count == 0)
        {
            Report("No windows to save.");
            return;
        }
        var existing = _settings.Layouts.FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.Windows = layout.Windows;
            existing.Saved = layout.Saved;
        }
        else _settings.Layouts.Add(layout);
        Save();
        Report(null, $"Saved \"{name}\" with {layout.Windows.Count} window{(layout.Windows.Count == 1 ? "" : "s")}.");
    }

    private void ApplyLayout(string idOrName, bool launchMissing, bool fromKey = false)
    {
        var layout = _settings.Layouts.FirstOrDefault(l => l.Id == idOrName)
                     ?? _settings.Layouts.FirstOrDefault(l => l.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
        if (layout == null)
        {
            Report("Window layout not found.", notify: fromKey);
            return;
        }

        _ = Task.Run(async () =>
        {
            var open = _windows.List();
            var pairs = WindowService.Match(layout, open);
            int moved = 0, failed = 0;
            string? firstError = null;
            foreach (var (saved, window) in pairs.Where(p => p.Window != null))
            {
                string? err = WindowService.Place(new IntPtr(window!.Hwnd), saved);
                if (err == null) moved++;
                else { failed++; firstError ??= err; }
            }

            var missing = pairs.Where(p => p.Window == null).Select(p => p.Saved).ToList();
            var launchable = missing.Where(m => CanLaunch(m.ProcessPath)).ToList();
            string summary = $"Layout \"{layout.Name}\": moved {moved} window{(moved == 1 ? "" : "s")}";
            if (failed > 0) summary += $", {failed} failed ({firstError})";
            if (missing.Count > 0) summary += launchMissing && launchable.Count > 0
                ? $", starting {launchable.Count} missing app{(launchable.Count == 1 ? "" : "s")}"
                : $", {missing.Count} not open";
            _ctx.Toast(summary + ".", failed > 0 ? "error" : "success");

            if (launchMissing && launchable.Count > 0) await LaunchAndPlace(launchable, open.Select(w => w.Hwnd).ToHashSet());
            if (_listTimer?.IsEnabled == true) PushList();
        });
    }

    private static bool CanLaunch(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        string name = Path.GetFileName(path).ToLowerInvariant();
        // Hosts and system processes that can't be started on their own to recreate a window.
        return name is not ("applicationframehost.exe" or "explorer.exe" or "dwm.exe" or "svchost.exe" or "runtimebroker.exe"
            or "searchhost.exe" or "startmenuexperiencehost.exe" or "shellexperiencehost.exe" or "textinputhost.exe")
            && !string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Starts missing apps as the normal user, then places each new window as it appears (up to 25 s).</summary>
    private async Task LaunchAndPlace(List<LayoutWindow> missing, HashSet<long> known)
    {
        _launchWatch?.Cancel();
        var cts = new CancellationTokenSource();
        _launchWatch = cts;

        // At most 3 starts per program, one per missing window.
        foreach (var group in missing.GroupBy(m => m.ProcessPath, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var _ in group.Take(3))
            {
                if (UserLauncher.Open(group.Key) is { } err) _ctx.Toast($"Could not start {Path.GetFileName(group.Key)}: {err}", "error");
            }
        }

        var waiting = missing.ToList();
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (waiting.Count > 0 && DateTime.UtcNow < deadline && !cts.IsCancellationRequested)
        {
            await Task.Delay(500);
            var fresh = _windows.List().Where(w => !known.Contains(w.Hwnd)).ToList();
            if (fresh.Count == 0) continue;
            var pseudo = new WindowLayout { Windows = waiting };
            foreach (var (saved, window) in WindowService.Match(pseudo, fresh).Where(p => p.Window != null))
            {
                // Give the app a moment to finish its own first placement before moving it.
                await Task.Delay(400);
                WindowService.Place(new IntPtr(window!.Hwnd), saved);
                known.Add(window.Hwnd);
                waiting.Remove(saved);
            }
        }
        if (waiting.Count > 0 && !cts.IsCancellationRequested)
            _ctx.Toast($"{waiting.Count} window{(waiting.Count == 1 ? "" : "s")} did not appear in time.", "info");
    }

    private string? LayoutAction(string target)
    {
        string id = (target ?? "").Trim();
        if (id.Length == 0) return "Choose a window layout.";
        _ctx.OnUi(() => ApplyLayout(id, _settings.LaunchMissing, fromKey: true));
        return null;
    }

    // ---------- Pin / opacity actions ----------

    private string? PinAction(string target)
    {
        var h = _windows.Resolve(string.IsNullOrWhiteSpace(target) ? "active" : target, out string? error);
        if (error != null) return error;
        return WindowService.Pin(h, !WindowService.IsPinned(h));
    }

    private string? OpacityAction(string target)
    {
        // active:<percent> | active:cycle | hwnd:<n>:<percent>
        string t = (target ?? "").Trim();
        int colon = t.LastIndexOf(':');
        string who = colon > 0 ? t[..colon] : "active";
        string what = colon > 0 ? t[(colon + 1)..] : t;
        if (!who.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase)) who = "active";
        var h = _windows.Resolve(who, out string? error);
        if (error != null) return error;
        int percent;
        if (what.Equals("cycle", StringComparison.OrdinalIgnoreCase))
        {
            int now = _windows.GetOpacity(h);
            int i = Array.FindIndex(OpacityCycle, v => v < now - 2);
            percent = i < 0 ? OpacityCycle[0] : OpacityCycle[i];
        }
        else if (!int.TryParse(what.TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out percent))
        {
            return "Target must be active:<percent> (10-100) or active:cycle.";
        }
        return _windows.SetOpacity(h, percent);
    }

    // ---------- Zones ----------

    private static readonly ZoneLayout[] Presets =
    {
        BuildZones("halves", "Halves", "50,50", "1,1", true),
        BuildZones("thirds", "Thirds", "33.34,33.33,33.33", "1,1,1", true),
        BuildZones("grid", "2 × 2 grid", "50,50", "2,2", true),
        BuildZones("main-side", "Main + side (70/30)", "70,30", "1,1", true)
    };

    private List<ZoneLayout> AllZoneLayouts() => Presets.Concat(_settings.ZoneLayouts).ToList();

    private ZoneLayout ZoneLayoutForMonitor(string device) =>
        _settings.MonitorZones.TryGetValue(device, out var id) && AllZoneLayouts().FirstOrDefault(z => z.Id == id) is { } z ? z : Presets[0];

    /// <summary>Zones from column widths (percent) and rows per column; numbered top to bottom, then left to right.</summary>
    private static ZoneLayout BuildZones(string id, string name, string columns, string rows, bool builtin = false)
    {
        var widths = columns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => double.TryParse(s.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0)
            .Where(v => v > 0).Take(6).ToList();
        if (widths.Count == 0) widths.Add(100);
        double total = widths.Sum();
        var rowCounts = rows.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out int v) ? Math.Clamp(v, 1, 4) : 1).ToList();
        var zones = new List<ZoneRect>();
        double x = 0;
        for (int c = 0; c < widths.Count; c++)
        {
            double w = widths[c] * 100 / total;
            int n = c < rowCounts.Count ? rowCounts[c] : 1;
            for (int r = 0; r < n; r++) zones.Add(new ZoneRect { X = Math.Round(x, 3), Y = Math.Round(100.0 * r / n, 3), W = Math.Round(w, 3), H = Math.Round(100.0 / n, 3) });
            x += w;
        }
        zones = zones.OrderBy(z => z.Y).ThenBy(z => z.X).ToList();
        return new ZoneLayout
        {
            Id = id, Name = name, Builtin = builtin,
            Columns = string.Join(",", widths.Select(v => v.ToString("0.##", CultureInfo.InvariantCulture))),
            Rows = string.Join(",", Enumerable.Range(0, widths.Count).Select(i => i < rowCounts.Count ? rowCounts[i] : 1)),
            Zones = zones
        };
    }

    private void SaveZoneLayout(string id, string name, string columns, string rows)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) { Report("Enter a name for the zone layout."); return; }
        if (Presets.Any(p => p.Id == id)) id = "";
        if (id.Length == 0) id = "z" + Guid.NewGuid().ToString("N")[..7];
        var layout = BuildZones(id, name.Length > 40 ? name[..40] : name, columns ?? "", rows ?? "");
        int i = _settings.ZoneLayouts.FindIndex(z => z.Id == id);
        if (i >= 0) _settings.ZoneLayouts[i] = layout; else _settings.ZoneLayouts.Add(layout);
        Save();
        Report(null, $"Zone layout \"{layout.Name}\" saved ({layout.Zones.Count} zones).");
    }

    private string? MoveToZone(IntPtr h, string layoutId, int zone)
    {
        if (h == IntPtr.Zero || !WinNative.IsWindow(h)) return "That window is closed.";
        ZoneLayout? layout = layoutId.Equals("monitor", StringComparison.OrdinalIgnoreCase)
            ? ZoneLayoutForMonitor(WinNative.MonitorOf(h)?.Device ?? "")
            : AllZoneLayouts().FirstOrDefault(z => z.Id.Equals(layoutId, StringComparison.OrdinalIgnoreCase))
              ?? AllZoneLayouts().FirstOrDefault(z => z.Name.Equals(layoutId, StringComparison.OrdinalIgnoreCase));
        if (layout == null) return $"No zone layout '{layoutId}'.";
        return WindowService.MoveToZone(h, layout, zone, _settings.ZoneGap);
    }

    private string? ZoneAction(string target)
    {
        // <layout>:<zone>, optionally prefixed with hwnd:<n>: (tests)
        string t = (target ?? "").Trim();
        string who = "active";
        if (t.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase))
        {
            int second = t.IndexOf(':', 5);
            if (second < 0) return "Target must be <layout>:<zone>.";
            who = t[..second];
            t = t[(second + 1)..];
        }
        int colon = t.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(t[(colon + 1)..], out int zone)) return "Target must be <layout>:<zone>, e.g. halves:1 or monitor:2.";
        var h = _windows.Resolve(who, out string? error);
        return error ?? MoveToZone(h, t[..colon], zone);
    }

    private string? MoveAction(string target)
    {
        string t = (target ?? "").Trim();
        string who = "active";
        if (t.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase))
        {
            int second = t.IndexOf(':', 5);
            if (second > 0) { who = t[..second]; t = t[(second + 1)..]; }
        }
        int dir = t.ToLowerInvariant() switch { "next-monitor" or "next" => 1, "prev-monitor" or "previous-monitor" or "prev" => -1, _ => 0 };
        if (dir == 0) return "Target must be next-monitor or prev-monitor.";
        var h = _windows.Resolve(who, out string? error);
        return error ?? WindowService.MoveToMonitor(h, dir);
    }

    // ---------- Panic / privacy ----------

    private void RunPanic(bool dryRun)
    {
        if (Interlocked.Exchange(ref _panicRunning, 1) == 1) return;
        var settings = _settings.Panic;
        _ = Task.Run(async () =>
        {
            try
            {
                var steps = await PanicService.RunAsync(settings, dryRun, _ctx);
                _ctx.Post("windows.panicResult", new { dryRun, steps });
                var failed = steps.Where(s => s.Enabled && !s.Ok).ToList();
                if (failed.Count > 0) _ctx.Notify("Panic button", string.Join(" ", failed.Select(f => f.Detail)));
            }
            catch (Exception ex)
            {
                _ctx.Notify("Panic button", ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _panicRunning, 0);
            }
        });
    }

    private string? PrivacyAction(string target)
    {
        string t = (target ?? "").Trim().ToLowerInvariant();
        _ctx.OnUi(() =>
        {
            if (t == "on") _privacy.Show(_settings.Privacy);
            else if (t == "off") _privacy.Hide();
            else _privacy.Toggle(_settings.Privacy);
            _ctx.Post("windows.privacy", new { shown = _privacy.IsShown });
        });
        return null;
    }

    public void Dispose()
    {
        _listTimer?.Stop();
        _launchWatch?.Cancel();
        try { _privacy.Hide(); } catch { }
        _windows.RestoreAll();
    }
}
