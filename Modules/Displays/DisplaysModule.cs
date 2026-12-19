using System.Globalization;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Displays;

/// <summary>
/// Displays view: monitor details and arrangement, resolution / refresh rate (with a 15 s "keep these
/// settings?" safety revert), HDR, scaling, profiles and quick modes (Win+P), auto dark mode at sunset and
/// the night light state. Every write has a validate-only path (CDS_TEST / SDC_VALIDATE / range checks).
/// </summary>
public sealed class DisplaysModule : IAppModule
{
    private sealed class ProfileMonitor
    {
        public string Name { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Hz { get; set; }
        public bool Primary { get; set; }
    }

    private sealed class DisplayProfile
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime Saved { get; set; }
        public string Paths { get; set; } = "";
        public string Modes { get; set; } = "";
        /// <summary>Adapter LUID (decimal) → adapter device path, to remap LUIDs after a reboot.</summary>
        public Dictionary<string, string> Adapters { get; set; } = new();
        public List<ProfileMonitor> Monitors { get; set; } = new();
    }

    private sealed class Settings
    {
        public List<DisplayProfile> Profiles { get; set; } = new();
        public AutoThemeSettings AutoTheme { get; set; } = new();
        public int ConfirmSeconds { get; set; } = 15;
    }

    private sealed class PendingChange
    {
        public string Description = "";
        public readonly List<(string Key, Func<string?> Revert)> Reverts = new();
        public readonly List<(string Key, Func<string?> Commit)> Commits = new();
        public DateTime Deadline;
    }

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private AutoTheme? _theme;
    private PendingChange? _pending;
    private DispatcherTimer? _pendingTimer;
    private ConfirmWindow? _confirm;
    private DispatcherTimer? _changeDebounce;
    private bool _watching;
    private List<MonitorState>? _lastMonitors;

    public string Id => "displays";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        _settings.Profiles ??= new List<DisplayProfile>();
        _settings.AutoTheme ??= new AutoThemeSettings();
        if (_settings.ConfirmSeconds is < 5 or > 60) _settings.ConfirmSeconds = 15;

        _theme = new AutoTheme(_settings.AutoTheme, s => _ctx.OnUi(() =>
        {
            _settings.AutoTheme = s;
            _ctx.SaveSettings(_settings);
        }), () => { if (_watching) _ctx.OnUi(PushTheme); });
        if (_settings.AutoTheme.Mode != "off") _theme.Start();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _ctx.RegisterAction("displays.refresh", RefreshAction);
        _ctx.RegisterAction("displays.profile", ProfileAction);
        _ctx.RegisterAction("displays.topology", TopologyAction);
        _ctx.RegisterAction("displays.hdr", HdrAction);
    }

    public void OnPageReady()
    {
        // The page asks for state when the view is shown; send the profiles so the shortcut editor can list them.
        PostProfiles();
    }

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone(); // the host disposes the original after this call
        switch (type)
        {
            case "watch":
                _watching = ModuleContext.GetBool(payload, "on");
                if (_watching) PushState();
                break;
            case "get":
                PushState();
                break;
            case "testMode":
            case "setMode":
                SetMode(ModuleContext.GetString(payload, "id"), ModuleContext.GetInt(payload, "width"), ModuleContext.GetInt(payload, "height"),
                    ModuleContext.GetInt(payload, "hz"), type == "testMode" || ModuleContext.GetBool(payload, "dryRun"), fromKey: false);
                break;
            case "setScale":
                SetScale(ModuleContext.GetString(payload, "id"), ModuleContext.GetInt(payload, "percent"), ModuleContext.GetBool(payload, "dryRun"));
                break;
            case "setHdr":
                SetHdr(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "on"), ModuleContext.GetBool(payload, "dryRun"));
                break;
            case "topology":
                Topology(ModuleContext.GetString(payload, "mode"), ModuleContext.GetBool(payload, "dryRun"), fromKey: false);
                break;
            case "saveProfile":
                SaveProfile(ModuleContext.GetString(payload, "name"));
                break;
            case "applyProfile":
                ApplyProfile(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "dryRun"), fromKey: false);
                break;
            case "renameProfile":
                RenameProfile(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "name"));
                break;
            case "deleteProfile":
                _settings.Profiles.RemoveAll(p => p.Id == ModuleContext.GetString(payload, "id"));
                _ctx.SaveSettings(_settings);
                PostProfiles();
                break;
            case "confirm":
                FinishPending(ModuleContext.GetBool(payload, "keep"));
                break;
            case "testConfirm":
                // Shows the keep/revert dialog around a change that does nothing (to check the countdown safely).
                BeginChange("Test only: nothing was changed.", "test", () => null, () => null, null);
                break;
            case "setTheme":
                if (ModuleContext.Read<AutoThemeSettings>(payload) is { } s) SetAutoTheme(s);
                break;
            case "themePreview":
                if (ModuleContext.Read<AutoThemeSettings>(payload) is { } draft) _ctx.Post("displays.themePreview", ThemeStatus(draft));
                break;
            case "locate":
                Locate();
                break;
            case "openNightLight":
                Report(UserLauncher.Open("ms-settings:nightlight"));
                break;
            case "openSettings":
                Report(UserLauncher.Open("ms-settings:display"));
                break;
            case "openAdvanced":
                Report(UserLauncher.Open("ms-settings:display-advanced"));
                break;
        }
    }

    // ---------- State ----------

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _ctx.OnUi(() =>
    {
        if (!_watching) return;
        _changeDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Background, (_, _) =>
        {
            _changeDebounce!.Stop();
            PushState();
        }, _ctx.Dispatcher);
        _changeDebounce.Stop();
        _changeDebounce.Start();
    });

    private List<MonitorState> Monitors()
    {
        try
        {
            _lastMonitors = DisplayConfigService.ReadMonitors();
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not read the displays: " + ex.Message, "error");
            _lastMonitors ??= new List<MonitorState>();
        }
        return _lastMonitors;
    }

    private void PushState()
    {
        var monitors = Monitors();
        _ctx.Post("displays.state", new
        {
            monitors,
            topology = DisplayConfigService.TopologyName(DisplayConfigService.CurrentTopology()),
            pending = PendingDto(),
            elevated = _ctx.IsElevated,
            confirmSeconds = _settings.ConfirmSeconds,
            nightLight = AutoTheme.IsNightLightOn(),
            darkMode = AutoTheme.IsDarkMode()
        });
        PostProfiles();
        PushTheme();
    }

    private void PostProfiles() => _ctx.Post("displays.profiles", _settings.Profiles.Select(p => new
    {
        p.Id,
        p.Name,
        saved = p.Saved,
        monitors = p.Monitors
    }));

    private void PushTheme() => _ctx.Post("displays.theme", ThemeStatus(_settings.AutoTheme));

    private static object ThemeStatus(AutoThemeSettings s)
    {
        var now = DateTime.Now;
        var (current, next) = AutoTheme.Evaluate(s, now);
        string? sunrise = null, sunset = null, dayKind = null;
        if (s.Latitude is double lat && s.Longitude is double lon)
        {
            var sun = SunCalc.Compute(DateOnly.FromDateTime(now), lat, lon);
            dayKind = sun.Kind.ToString();
            sunrise = sun.SunriseUtc?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            sunset = sun.SunsetUtc?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        return new
        {
            settings = s,
            dark = AutoTheme.IsDarkMode(),
            sunrise,
            sunset,
            dayKind,
            current = current == null ? null : new { at = current.At.ToString("s", CultureInfo.InvariantCulture), current.Dark, current.Kind },
            next = next == null ? null : new { at = next.At.ToString("s", CultureInfo.InvariantCulture), next.Dark, next.Kind }
        };
    }

    private void Report(string? error, string? success = null, bool notify = false)
    {
        if (error != null)
        {
            _ctx.Toast(error, "error");
            if (notify) _ctx.Notify("Displays", error);
            _ctx.Post("displays.result", new { ok = false, message = error });
        }
        else if (success != null)
        {
            _ctx.Toast(success, "success");
            _ctx.Post("displays.result", new { ok = true, message = success });
        }
    }

    private MonitorState? FindMonitor(string id) => Monitors().FirstOrDefault(m => m.Id == id);

    /// <summary>Monitor from an action spec: empty/primary, the display number, or part of the name.</summary>
    private static MonitorState? ResolveMonitor(List<MonitorState> list, string spec)
    {
        spec = spec.Trim();
        if (spec.Length == 0 || spec.Equals("primary", StringComparison.OrdinalIgnoreCase))
            return list.FirstOrDefault(m => m.Primary && m.CloneOf == null) ?? list.FirstOrDefault();
        if (int.TryParse(spec, out int n))
            return list.FirstOrDefault(m => m.Number == n && m.CloneOf == null) ?? (n >= 1 && n <= list.Count ? list[n - 1] : null);
        return list.FirstOrDefault(m => m.Name.Contains(spec, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(m => m.GdiName.Equals(spec, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- Pending change (keep / revert) ----------

    private object? PendingDto() => _pending == null ? null : new
    {
        description = _pending.Description,
        secondsLeft = Math.Max(0, (int)Math.Ceiling((_pending.Deadline - DateTime.UtcNow).TotalSeconds))
    };

    /// <summary>
    /// Applies a change and starts (or extends) the keep/revert countdown. Changes made while a countdown runs
    /// are combined: Revert undoes all of them, newest first, back to the settings from before the first.
    /// </summary>
    private string? BeginChange(string description, string revertKey, Func<string?> apply, Func<string?> revert, Func<string?>? commit)
    {
        string? error = apply();
        if (error != null) return error == "" ? null : error;

        _pending ??= new PendingChange();
        if (!_pending.Reverts.Any(r => r.Key == revertKey)) _pending.Reverts.Add((revertKey, revert));
        if (commit != null && !_pending.Commits.Any(c => c.Key == revertKey)) _pending.Commits.Add((revertKey, commit));
        _pending.Description = description;
        _pending.Deadline = DateTime.UtcNow.AddSeconds(_settings.ConfirmSeconds);

        if (_confirm == null)
        {
            _confirm = new ConfirmWindow(description);
            _confirm.Answered += FinishPending;
            _confirm.Show();
            _confirm.Activate();
        }
        else
        {
            _confirm.SetDescription(description);
        }

        _pendingTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => PendingTick(), _ctx.Dispatcher);
        _pendingTimer.Start();
        PendingTick();
        return null;
    }

    private int _lastSecondsPosted = -1;

    private void PendingTick()
    {
        if (_pending == null) return;
        int left = Math.Max(0, (int)Math.Ceiling((_pending.Deadline - DateTime.UtcNow).TotalSeconds));
        _confirm?.SetSecondsLeft(left);
        if (left != _lastSecondsPosted)
        {
            _lastSecondsPosted = left;
            _ctx.Post("displays.pending", PendingDto());
        }
        if (left <= 0) FinishPending(false);
    }

    private void FinishPending(bool keep)
    {
        var pending = _pending;
        _pending = null;
        _pendingTimer?.Stop();
        _lastSecondsPosted = -1;
        if (_confirm != null)
        {
            var c = _confirm;
            _confirm = null;
            try { c.Close(); } catch { }
        }
        if (pending == null) return;

        var errors = new List<string>();
        if (keep)
        {
            foreach (var (_, commit) in pending.Commits)
            {
                try { if (commit() is { } e) errors.Add(e); } catch (Exception ex) { errors.Add(ex.Message); }
            }
        }
        else
        {
            for (int i = pending.Reverts.Count - 1; i >= 0; i--)
            {
                try { if (pending.Reverts[i].Revert() is { } e) errors.Add(e); } catch (Exception ex) { errors.Add(ex.Message); }
            }
        }

        _ctx.Post("displays.pending", null);
        if (errors.Count > 0) Report(string.Join(" ", errors), notify: true);
        else _ctx.Toast(keep ? "Display settings kept." : "Display settings reverted.", keep ? "success" : "info");
        if (_watching) PushState();
    }

    // ---------- Resolution / refresh rate ----------

    private void SetMode(string id, int width, int height, int hz, bool dryRun, bool fromKey)
    {
        var monitor = FindMonitor(id);
        if (monitor == null)
        {
            Report("That display is no longer connected.", notify: fromKey);
            return;
        }
        if (width <= 0 || height <= 0 || hz <= 0)
        {
            Report("Choose a resolution and refresh rate.");
            return;
        }

        string? test = DisplayConfigService.TestMode(monitor.GdiName, width, height, hz);
        if (dryRun || test != null)
        {
            Report(test, $"Validated (CDS_TEST, not applied): {monitor.Name} supports {width}×{height} at {hz} Hz.", fromKey);
            return;
        }

        string gdi = monitor.GdiName;
        string description = $"{monitor.Name}: {width}×{height} at {hz} Hz.";
        Report(BeginChange(description, "mode:" + gdi,
            () => DisplayConfigService.ApplyModeDynamic(gdi, width, height, hz),
            () => DisplayConfigService.RevertMode(gdi),
            () => DisplayConfigService.PersistMode(gdi)), notify: fromKey);
        if (_watching) PushState();
    }

    private string? RefreshAction(string target)
    {
        string t = (target ?? "").Trim();
        int at = t.IndexOf('@');
        string rate = (at >= 0 ? t[..at] : t).Trim().ToLowerInvariant();
        string monitorSpec = at >= 0 ? t[(at + 1)..] : "";
        if (rate != "cycle" && !int.TryParse(rate.Replace("hz", ""), out _))
            return "Target must be a refresh rate (e.g. 144) or 'cycle', optionally followed by @<monitor>.";

        _ctx.OnUi(() =>
        {
            var list = Monitors();
            var monitor = ResolveMonitor(list, monitorSpec);
            if (monitor == null)
            {
                Report($"No display matches '{monitorSpec}'.", notify: true);
                return;
            }
            var group = monitor.Modes.FirstOrDefault(g => g.Width == monitor.Width && g.Height == monitor.Height);
            if (group == null || group.Rates.Count == 0)
            {
                Report($"{monitor.Name} reports no refresh rates for {monitor.Width}×{monitor.Height}.", notify: true);
                return;
            }
            int hz;
            if (rate == "cycle")
            {
                var asc = group.Rates.OrderBy(r => r).ToList();
                hz = asc.FirstOrDefault(r => r > monitor.RefreshInt);
                if (hz == 0) hz = asc[0];
                if (hz == monitor.RefreshInt)
                {
                    Report($"{monitor.Name} has only one refresh rate at this resolution.", notify: true);
                    return;
                }
            }
            else
            {
                int wanted = int.Parse(rate.Replace("hz", ""), CultureInfo.InvariantCulture);
                hz = group.Rates.OrderBy(r => Math.Abs(r - wanted)).First();
                if (Math.Abs(hz - wanted) > 1)
                {
                    Report($"{monitor.Name} doesn't offer {wanted} Hz at {monitor.Width}×{monitor.Height} (available: {string.Join(", ", group.Rates)} Hz).", notify: true);
                    return;
                }
            }
            SetMode(monitor.Id, monitor.Width, monitor.Height, hz, dryRun: false, fromKey: true);
        });
        return null;
    }

    // ---------- Scaling ----------

    private void SetScale(string id, int percent, bool dryRun)
    {
        var monitor = FindMonitor(id);
        if (monitor == null)
        {
            Report("That display is no longer connected.");
            return;
        }
        string? error = DisplayConfigService.SetScale(monitor, percent, dryRun: true);
        if (error != null || dryRun)
        {
            Report(error, $"Validated (not applied): {percent}% is in the range Windows allows for {monitor.Name} ({string.Join(", ", monitor.ScaleOptions)}%).");
            return;
        }
        Report(DisplayConfigService.SetScale(monitor, percent, dryRun: false), $"{monitor.Name} scale set to {percent}%.");
        if (_watching) PushState();
    }

    // ---------- HDR ----------

    private void SetHdr(string id, bool on, bool dryRun, bool fromKey = false)
    {
        var monitor = FindMonitor(id);
        if (monitor == null)
        {
            Report("That display is no longer connected.", notify: fromKey);
            return;
        }
        string? error = DisplayConfigService.SetHdr(monitor, on, dryRun: true);
        if (error != null || dryRun)
        {
            Report(error, $"Validated (not applied): HDR can be turned {(on ? "on" : "off")} on {monitor.Name}.", fromKey);
            return;
        }
        Report(DisplayConfigService.SetHdr(monitor, on, dryRun: false), $"HDR {(on ? "on" : "off")} on {monitor.Name}.", fromKey);
        if (_watching) PushState();
    }

    private string? HdrAction(string target)
    {
        string t = (target ?? "").Trim();
        int at = t.IndexOf('@');
        string verb = (at >= 0 ? t[..at] : t).Trim().ToLowerInvariant();
        string spec = at >= 0 ? t[(at + 1)..] : "";
        if (verb is not ("toggle" or "on" or "off" or "")) return "Target must be 'toggle', 'on' or 'off', optionally followed by @<monitor>.";

        _ctx.OnUi(() =>
        {
            var list = Monitors();
            var monitor = spec.Length > 0
                ? ResolveMonitor(list, spec)
                : list.Where(m => m.Hdr.Supported).OrderByDescending(m => m.Primary).FirstOrDefault();
            if (monitor == null)
            {
                Report(spec.Length > 0 ? $"No display matches '{spec}'." : "None of the connected displays supports HDR.", notify: true);
                return;
            }
            bool on = verb switch { "on" => true, "off" => false, _ => !monitor.Hdr.Enabled };
            SetHdr(monitor.Id, on, dryRun: false, fromKey: true);
        });
        return null;
    }

    // ---------- Topology (Win+P modes) ----------

    private void Topology(string mode, bool dryRun, bool fromKey)
    {
        uint flag = DisplayConfigService.TopologyFlag(mode);
        if (flag == 0)
        {
            Report("Unknown display mode.");
            return;
        }
        string label = mode switch
        {
            "internal" => "Only main screen",
            "clone" => "Duplicate",
            "extend" => "Extend",
            _ => "Only second screen"
        };
        string? validate = DisplayConfigService.ValidateTopology(flag);
        if (dryRun || validate != null)
        {
            Report(validate, $"Validated (SDC_VALIDATE, not applied): \"{label}\" is available.", fromKey);
            return;
        }

        var snapshot = DisplayConfigService.Query();
        if (snapshot == null)
        {
            Report("Could not read the current display configuration, so nothing was changed.", notify: fromKey);
            return;
        }
        Report(BeginChange($"Display mode: {label}.", "config",
            () => DisplayConfigService.ApplyTopology(flag),
            () => DisplayConfigService.Apply(snapshot),
            null), notify: fromKey);
    }

    private string? TopologyAction(string target)
    {
        string mode = (target ?? "").Trim().ToLowerInvariant() switch
        {
            "internal" or "pc" or "main" => "internal",
            "extend" => "extend",
            "clone" or "duplicate" => "clone",
            "external" or "second" => "external",
            _ => ""
        };
        if (mode.Length == 0) return "Target must be internal, extend, clone or external.";
        _ctx.OnUi(() => Topology(mode, dryRun: false, fromKey: true));
        return null;
    }

    // ---------- Profiles ----------

    private void SaveProfile(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0)
        {
            Report("Enter a name for the profile.");
            return;
        }
        if (name.Length > 60) name = name[..60];
        var config = DisplayConfigService.Query();
        if (config == null || config.Paths.Length == 0)
        {
            Report("Could not read the current display configuration.");
            return;
        }
        var adapters = DisplayConfigService.AdapterPaths(config);
        var monitors = Monitors().Where(m => m.CloneOf == null).Select(m => new ProfileMonitor
        {
            Name = m.Name, Width = m.Width, Height = m.Height, X = m.X, Y = m.Y, Hz = m.RefreshInt, Primary = m.Primary
        }).ToList();

        var existing = _settings.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var profile = existing ?? new DisplayProfile { Id = Guid.NewGuid().ToString("N")[..10] };
        profile.Name = name;
        profile.Saved = DateTime.Now;
        profile.Paths = config.PathsBase64;
        profile.Modes = config.ModesBase64;
        profile.Adapters = adapters.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value);
        profile.Monitors = monitors;
        if (existing == null) _settings.Profiles.Add(profile);
        _ctx.SaveSettings(_settings);
        PostProfiles();
        Report(null, existing == null ? $"Saved display profile \"{name}\"." : $"Updated display profile \"{name}\".");
    }

    private void RenameProfile(string id, string name)
    {
        var p = _settings.Profiles.FirstOrDefault(x => x.Id == id);
        name = (name ?? "").Trim();
        if (p == null || name.Length == 0) return;
        p.Name = name.Length > 60 ? name[..60] : name;
        _ctx.SaveSettings(_settings);
        PostProfiles();
    }

    private void ApplyProfile(string idOrName, bool dryRun, bool fromKey)
    {
        var profile = _settings.Profiles.FirstOrDefault(p => p.Id == idOrName)
                      ?? _settings.Profiles.FirstOrDefault(p => p.Name.Equals(idOrName, StringComparison.OrdinalIgnoreCase));
        if (profile == null)
        {
            Report("Display profile not found.", notify: fromKey);
            return;
        }

        DisplayConfigBlob config;
        try
        {
            config = DisplayConfigBlob.FromBase64(profile.Paths, profile.Modes);
        }
        catch (Exception ex)
        {
            Report(ex.Message, notify: fromKey);
            return;
        }
        var adapters = profile.Adapters
            .Where(kv => long.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            .ToDictionary(kv => long.Parse(kv.Key, CultureInfo.InvariantCulture), kv => kv.Value);
        string? error = DisplayConfigService.RemapAdapters(config, adapters) ?? DisplayConfigService.Validate(config);
        if (dryRun || error != null)
        {
            Report(error, $"Validated (SDC_VALIDATE, not applied): profile \"{profile.Name}\" can be applied.", fromKey);
            return;
        }

        var snapshot = DisplayConfigService.Query();
        if (snapshot == null)
        {
            Report("Could not read the current display configuration, so nothing was changed.", notify: fromKey);
            return;
        }
        Report(BeginChange($"Display profile \"{profile.Name}\".", "config",
            () => DisplayConfigService.Apply(config),
            () => DisplayConfigService.Apply(snapshot),
            null), notify: fromKey);
    }

    private string? ProfileAction(string target)
    {
        string id = (target ?? "").Trim();
        if (id.Length == 0) return "Choose a display profile.";
        _ctx.OnUi(() => ApplyProfile(id, dryRun: false, fromKey: true));
        return null;
    }

    // ---------- Auto dark mode ----------

    private void SetAutoTheme(AutoThemeSettings s)
    {
        if (s.Mode is not ("off" or "sun" or "fixed")) s.Mode = "off";
        if (s.Latitude is double lat && (lat < -90 || lat > 90)) s.Latitude = null;
        if (s.Longitude is double lon && (lon < -180 || lon > 180)) s.Longitude = null;
        s.OffsetMinutes = Math.Clamp(s.OffsetMinutes, -180, 180);
        s.Place = (s.Place ?? "").Trim();
        if (s.Place.Length > 80) s.Place = s.Place[..80];
        if (!AutoTheme.TryTime(s.LightAt, out _)) s.LightAt = "07:00";
        if (!AutoTheme.TryTime(s.DarkAt, out _)) s.DarkAt = "19:00";
        if (s.Mode == "sun" && (s.Latitude == null || s.Longitude == null))
        {
            Report("Set a location first (Windows location, a city, or latitude and longitude).");
            PushTheme();
            return;
        }
        _theme?.Update(s);
        _settings.AutoTheme = s;
        _ctx.SaveSettings(_settings);
        PushTheme();
        _ctx.Toast(s.Mode == "off" ? "Automatic dark mode is off." : "Automatic dark mode schedule saved.", "success");
    }

    private void Locate()
    {
        _ = Task.Run(async () =>
        {
            var result = await AutoTheme.LocateAsync(msg => _ctx.Post("displays.located", new { ok = false, message = msg }));
            if (result is { } r) _ctx.Post("displays.located", new { ok = true, latitude = r.Lat, longitude = r.Lon });
        });
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _theme?.Dispose();
        _pendingTimer?.Stop();
        _changeDebounce?.Stop();
        // Never leave an unconfirmed display change behind: revert it.
        if (_pending != null)
        {
            try { FinishPending(false); } catch { }
        }
    }
}
