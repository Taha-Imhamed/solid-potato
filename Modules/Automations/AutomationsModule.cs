using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>
/// Automations: "when X, do Y" rules. The engine and its watchers run from app start, without the page;
/// the page (wwwroot/modules/automations.js) only edits rules and shows the history.
/// </summary>
public sealed class AutomationsModule : IAppModule, IAutoHost
{
    private static readonly string[] CoreActionTypes = { "launch", "open", "media", "shortcut", "sound" };
    private static readonly JsonSerializerOptions FileJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private ModuleContext _ctx = null!;
    private AutoSettings _settings = new();
    private AutoEngine _engine = null!;
    private AutoWatchers _watchers = null!;
    private Timer? _statePost;
    private Timer? _historySave;
    private Timer? _startup;
    private volatile bool _disposed;
    private readonly List<object> _testCalls = new();

    public string Id => "automations";

    private string HistoryFile => Path.Combine(_ctx.DataDirectory, "automations-history.json");

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<AutoSettings>();
        _settings.Rules ??= new List<AutoRule>();
        CleanSettings();

        _engine = new AutoEngine(this);
        ApplyEngineSettings();
        _engine.SetRules(_settings.Rules);
        _watchers = new AutoWatchers(_engine, context.OnUi);
        _statePost = new Timer(_ => PostState(), null, Timeout.Infinite, Timeout.Infinite);
        _historySave = new Timer(_ => SaveHistory(), null, Timeout.Infinite, Timeout.Infinite);

        context.RegisterAction("automations.run", target =>
        {
            string? id = FindRuleId(target);
            if (id == null) return "This automation no longer exists.";
            _ = _engine.RunAsync(id, AutoSource.Manual, "Macro key or button");
            return null;
        });
        context.RegisterAction("automations.enable", target => SetEnabledFromAction(target, true));
        context.RegisterAction("automations.disable", target => SetEnabledFromAction(target, false));
        context.RegisterAction("automations.toggle", target => SetEnabledFromAction(target, null));
        context.RegisterAction("automations.pause", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            bool pause = t switch { "on" => true, "off" => false, _ => !_settings.Paused };
            _ctx.OnUi(() => SetPaused(pause));
            return null;
        });

        if (ModuleHost.IsTestInstance)
        {
            // Test copies only (MKD_DATA_DIR set): a harmless action that records it was called.
            // "fail" returns an error and "slow" outlasts the step timeout, to test those paths.
            context.RegisterAction("automations.test", target =>
            {
                lock (_testCalls) _testCalls.Add(new { time = DateTime.Now, target });
                if (target == "slow") Thread.Sleep(_engine.StepTimeout + TimeSpan.FromSeconds(2));
                return target == "fail" ? "Test failure (asked for)." : null;
            });
        }

        // Disk and device work stays off the UI thread; Start must not block.
        Task.Run(() =>
        {
            LoadHistory();
            if (_disposed) return;
            _watchers.Apply(_engine.NeededWatchers());
        });
        // "When MultiKey starts" rules run once the other modules have registered their actions.
        _startup = new Timer(_ =>
        {
            if (!_disposed) _engine.Publish(new AutoEvent("startup", Reason: "MultiKey Dashboard started"));
        }, null, 5000, Timeout.Infinite);
    }

    private void CleanSettings()
    {
        _settings.MaxRunsPerMinute = Math.Clamp(_settings.MaxRunsPerMinute <= 0 ? 12 : _settings.MaxRunsPerMinute, 2, 120);
        _settings.StepTimeoutSeconds = Math.Clamp(_settings.StepTimeoutSeconds <= 0 ? 30 : _settings.StepTimeoutSeconds, 2, 600);
        if (_settings.Latitude is double lat && (!double.IsFinite(lat) || lat is < -90 or > 90)) _settings.Latitude = null;
        if (_settings.Longitude is double lon && (!double.IsFinite(lon) || lon is < -180 or > 180)) _settings.Longitude = null;
        if (_settings.Latitude == null || _settings.Longitude == null) _settings.Latitude = _settings.Longitude = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in _settings.Rules.ToList())
        {
            if (rule == null) { _settings.Rules.Remove(rule!); continue; }
            rule.Conditions = (rule.Conditions ?? new List<AutoCondition>()).Where(c => c != null).ToList();
            rule.Steps = (rule.Steps ?? new List<AutoStep>()).Where(s => s != null).ToList();
            AutoValidation.Normalize(rule);
            if (rule.Id.Length == 0 || !seen.Add(rule.Id)) { rule.Id = AutoValidation.NewId(); seen.Add(rule.Id); }
        }
    }

    private void ApplyEngineSettings()
    {
        _engine.MaxRunsPerMinute = _settings.MaxRunsPerMinute;
        _engine.StepTimeout = TimeSpan.FromSeconds(_settings.StepTimeoutSeconds);
        _engine.Paused = _settings.Paused;
    }

    // ----- Actions from macro keys -----

    private string? FindRuleId(string? target)
    {
        string t = (target ?? "").Trim();
        if (t.Length == 0) return null;
        var rules = _engine.Rules;
        return (rules.FirstOrDefault(r => r.Id == t) ?? rules.FirstOrDefault(r => string.Equals(r.Name, t, StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    private string? SetEnabledFromAction(string? target, bool? enabled)
    {
        string? id = FindRuleId(target);
        if (id == null) return "This automation no longer exists.";
        bool on = enabled ?? !_engine.Rules.First(r => r.Id == id).Enabled;
        return _engine.SetEnabled(id, on);
    }

    private void SetPaused(bool paused)
    {
        _settings.Paused = paused;
        _engine.Paused = paused;
        _ctx.SaveSettings(_settings);
        _ctx.Toast(paused ? "Automations are paused." : "Automations are running.", "info");
        PostState();
    }

    // ----- IAutoHost -----

    DateTime IAutoHost.Now => DateTime.Now;

    string? IAutoHost.RunAction(string type, string target, string label) => _ctx.RunAction(type, target, label);

    /// <summary>
    /// Action types the host knows, or null when they cannot be read. The registry has no public list,
    /// so its private table is read by reflection; if that changes, every action counts as available.
    /// </summary>
    private static HashSet<string>? RegistryTypes()
    {
        try
        {
            var field = typeof(ActionExecutor).GetField("Handlers", BindingFlags.NonPublic | BindingFlags.Static);
            if (field?.GetValue(null) is not IDictionary table) return null;
            var set = new HashSet<string>(CoreActionTypes, StringComparer.OrdinalIgnoreCase);
            foreach (object key in table.Keys)
            {
                if (key is string type) set.Add(type);
            }
            return set;
        }
        catch
        {
            return null;
        }
    }

    bool IAutoHost.ActionExists(string type) => ActionAvailable(type, RegistryTypes());

    private bool ActionAvailable(string type, HashSet<string>? registry)
    {
        if (type == AutoTypes.SetOutput) return _ctx.Audio != null;
        if (type.StartsWith("auto.", StringComparison.Ordinal)) return AutoTypes.BuiltInSteps.Contains(type);
        return registry == null || registry.Contains(type);
    }

    void IAutoHost.Notify(string title, string message)
    {
        _ctx.Notify(string.IsNullOrWhiteSpace(title) ? "Automation" : title, message);
        _ctx.Toast(message, "info");
    }

    string? IAutoHost.Open(string target)
    {
        target = Environment.ExpandEnvironmentVariables((target ?? "").Trim().Trim('"'));
        return UserLauncher.Open(target);
    }

    string? IAutoHost.SetOutput(string deviceId)
    {
        if (deviceId.StartsWith("audio:", StringComparison.OrdinalIgnoreCase)) deviceId = deviceId[6..];
        if (deviceId.Length == 0 || deviceId.StartsWith("bluetooth:", StringComparison.OrdinalIgnoreCase))
        {
            return "Choose an audio device (a Bluetooth trigger has no audio device; use the headset's audio entry).";
        }
        var audio = _ctx.Audio;
        return audio == null ? "Audio is not available." : audio.SetDefaultDevice(deviceId);
    }

    Task IAutoHost.Delay(TimeSpan time, CancellationToken token) => Task.Delay(time, token);

    bool IAutoHost.IsAppRunning(string exe) => AutoWatchers.IsAppRunning(exe);
    bool IAutoHost.GameModeActive => AutoWatchers.GameModeActive;
    bool IAutoHost.OnBattery => AutoWatchers.OnBattery;
    bool IAutoHost.IsDeviceConnected(string target, string label) => _watchers.IsDeviceConnected(target, label);
    string IAutoHost.WifiName => AutoWatchers.WifiName();
    bool IAutoHost.MediaPlaying => _watchers.MediaPlaying;

    (double Lat, double Lon)? IAutoHost.Location => Location(out _);

    /// <summary>This module's own location, or the one set on the Displays tab (read from its saved settings).</summary>
    private (double Lat, double Lon)? Location(out string source)
    {
        source = "";
        if (_settings.Latitude is double lat && _settings.Longitude is double lon)
        {
            source = "own";
            return (lat, lon);
        }
        try
        {
            if (_ctx.Config.Modules.TryGetValue("displays", out var displays) && displays.ValueKind == JsonValueKind.Object
                && displays.TryGetProperty("autoTheme", out var theme) && theme.ValueKind == JsonValueKind.Object
                && theme.TryGetProperty("latitude", out var la) && la.ValueKind == JsonValueKind.Number
                && theme.TryGetProperty("longitude", out var lo) && lo.ValueKind == JsonValueKind.Number)
            {
                double a = la.GetDouble(), o = lo.GetDouble();
                if (a is >= -90 and <= 90 && o is >= -180 and <= 180)
                {
                    source = "displays";
                    return (a, o);
                }
            }
        }
        catch { /* No usable location there. */ }
        return null;
    }

    void IAutoHost.RulesChanged() => _ctx.OnUi(() =>
    {
        if (_disposed) return;
        PersistRules();
        PostState();
    });

    void IAutoHost.RunRecorded(AutoRunRecord record)
    {
        if (_disposed) return;
        _ctx.Post("automations.ran", record);
        Safe(() => _historySave?.Change(2000, Timeout.Infinite));
        PostStateSoon();
    }

    void IAutoHost.StatusChanged() => PostStateSoon();

    private static void Safe(Action action)
    {
        try { action(); } catch { /* Disposed timer. */ }
    }

    private void PostStateSoon() => Safe(() => _statePost?.Change(150, Timeout.Infinite));

    // ----- Storage -----

    /// <summary>UI thread: copies the engine's rules into the settings, saves, and starts or stops watchers.</summary>
    private void PersistRules()
    {
        _settings.Rules = _engine.Rules;
        _ctx.SaveSettings(_settings);
        var needed = _engine.NeededWatchers();
        Task.Run(() =>
        {
            if (!_disposed) _watchers.Apply(needed);
            PostStateSoon();
        });
    }

    private void LoadHistory()
    {
        try
        {
            if (!File.Exists(HistoryFile)) return;
            var list = JsonSerializer.Deserialize<List<AutoRunRecord>>(File.ReadAllText(HistoryFile), FileJson);
            if (list != null) _engine.LoadHistory(list.Where(r => r != null));
        }
        catch
        {
            // A damaged history file is not worth an error: start empty.
        }
    }

    private void SaveHistory()
    {
        try
        {
            string temp = HistoryFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_engine.History, FileJson));
            File.Move(temp, HistoryFile, true);
        }
        catch
        {
            // The history is a convenience; the next run saves again.
        }
    }

    // ----- Page -----

    public void OnPageReady() => PostState();

    private void PostState()
    {
        if (_disposed) return;
        try
        {
            var registry = RegistryTypes();
            var where = Location(out string source);
            object? sun = null;
            if (where is { } w)
            {
                DateTime now = DateTime.Now;
                sun = new
                {
                    sunrise = AutoScheduler.Next(new AutoTrigger { Type = "time.sunrise" }, now, w),
                    sunset = AutoScheduler.Next(new AutoTrigger { Type = "time.sunset" }, now, w)
                };
            }
            int testCalls;
            lock (_testCalls) testCalls = _testCalls.Count;
            _ctx.Post("automations.state", new
            {
                rules = _engine.Rules,
                status = _engine.Statuses,
                settings = new
                {
                    _settings.MaxRunsPerMinute,
                    _settings.StepTimeoutSeconds,
                    _settings.Paused,
                    _settings.Latitude,
                    _settings.Longitude
                },
                location = new { source, latitude = where?.Lat, longitude = where?.Lon, sun },
                templates = AutoTemplates.All().Where(t => t.Needs.All(n => ActionAvailable(n, registry))).ToList(),
                watchers = _watchers.Active.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                actionTypes = registry?.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                canSetOutput = _ctx.Audio != null,
                gameMode = AutoWatchers.GameModeAvailable,
                test = ModuleHost.IsTestInstance,
                testCalls,
                limits = new { rules = AutoValidation.MaxRules, steps = AutoValidation.MaxSteps, conditions = AutoValidation.MaxConditions, depth = AutoEngine.MaxDepth }
            });
        }
        catch
        {
            // Posting state must never break a timer thread.
        }
    }

    private void PostHistory() => _ctx.Post("automations.history", new { runs = _engine.History });

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                PostHistory();
                break;

            case "save":
                SaveRule(payload);
                break;

            case "delete":
            {
                string id = ModuleContext.GetString(payload, "id");
                var rules = _engine.Rules;
                if (rules.RemoveAll(r => r.Id == id) == 0) break;
                _engine.SetRules(rules);
                PersistRules();
                PostState();
                break;
            }

            case "enable":
            {
                string? error = _engine.SetEnabled(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "enabled"));
                if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "run":
            {
                string id = ModuleContext.GetString(payload, "id");
                _ = _engine.RunAsync(id, AutoSource.Forced, "Run now");
                break;
            }

            case "test":
            {
                // Evaluating conditions can touch devices: keep it off the UI thread.
                string id = ModuleContext.GetString(payload, "id");
                Task.Run(() =>
                {
                    try { _ctx.Post("automations.explain", _engine.Explain(id)); }
                    catch (Exception ex) { _ctx.Toast("Could not test the rule: " + ex.Message, "error"); }
                });
                break;
            }

            case "history":
                PostHistory();
                break;

            case "clearHistory":
                _engine.ClearHistory();
                Safe(() => _historySave?.Change(200, Timeout.Infinite));
                PostHistory();
                break;

            case "settings":
                SaveSettingsFromPage(payload);
                break;

            case "pause":
                SetPaused(ModuleContext.GetBool(payload, "paused"));
                break;

            case "pickers":
                // Each list is sent when it is ready: Bluetooth can take seconds, apps and audio are instant.
                PostPicker("apps", () => Task.FromResult<object>(new { apps = AutoWatchers.WindowedApps(), wifi = AutoWatchers.WifiName() }));
                PostPicker("audio", () => Task.FromResult<object>(new { devices = AutoWatchers.ListAudio() }));
                PostPicker("bluetooth", async () => new { devices = await AutoWatchers.ListBluetoothAsync().ConfigureAwait(false) });
                PostPicker("usb", async () => new { devices = await AutoWatchers.ListUsbAsync().ConfigureAwait(false) });
                break;

            case "browse":
                Browse(ModuleContext.GetString(payload, "for"));
                break;

            case "export":
                _ctx.Post("automations.exported", new { json = AutoValidation.Export(ExportRules(payload)) });
                break;

            case "exportFile":
                ExportToFile(payload);
                break;

            case "import":
                Import(ModuleContext.GetString(payload, "json"));
                break;

            // ----- Test copies only: feed the engine events that cannot be produced safely for real -----
            case "simulate" when ModuleHost.IsTestInstance:
                _engine.Publish(new AutoEvent(ModuleContext.GetString(payload, "type"), ModuleContext.GetString(payload, "target"),
                    "Simulated: " + ModuleContext.GetString(payload, "type"), ModuleContext.GetString(payload, "label"), ModuleContext.GetInt(payload, "value")));
                break;
            case "simulateIdle" when ModuleHost.IsTestInstance:
                _engine.ObserveIdle(ModuleContext.GetDouble(payload, "seconds"));
                break;
            case "testCalls" when ModuleHost.IsTestInstance:
                lock (_testCalls) _ctx.Post("automations.testCalls", new { calls = _testCalls.ToList() });
                break;
        }
    }

    private void PostPicker(string part, Func<Task<object>> read) => Task.Run(async () =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        object? data = null;
        try { data = await read().ConfigureAwait(false); }
        catch { /* An empty list is the answer. */ }
        if (!_disposed) _ctx.Post("automations.pickers", new { part, data, ms = watch.ElapsedMilliseconds });
    });

    private void SaveRule(JsonElement payload)
    {
        AutoRule? rule = null;
        try { rule = ModuleContext.Read<AutoRule>(payload); } catch (JsonException) { }
        if (rule == null)
        {
            _ctx.Post("automations.saved", new { ok = false, error = "The rule could not be read." });
            return;
        }
        rule.Conditions = (rule.Conditions ?? new List<AutoCondition>()).Where(c => c != null).ToList();
        rule.Steps = (rule.Steps ?? new List<AutoStep>()).Where(s => s != null).ToList();
        AutoValidation.Normalize(rule);
        string? problem = AutoValidation.Validate(rule);

        var rules = _engine.Rules;
        int index = rule.Id.Length == 0 ? -1 : rules.FindIndex(r => r.Id == rule.Id);
        if (problem == null && index < 0 && rules.Count >= AutoValidation.MaxRules) problem = $"You can have at most {AutoValidation.MaxRules} rules.";
        if (problem == null && rule.Steps.Any(s => AutoValidation.IsRuleStep(s.Type) && s.Target == rule.Id && s.Type is AutoTypes.RunRule or "automations.run"))
        {
            problem = "A rule cannot run itself.";
        }
        if (problem != null)
        {
            _ctx.Post("automations.saved", new { ok = false, error = problem });
            return;
        }

        if (index >= 0) rules[index] = rule;
        else
        {
            rule.Id = AutoValidation.NewId();
            rules.Add(rule);
        }
        _engine.SetRules(rules);
        PersistRules();
        _ctx.Post("automations.saved", new { ok = true, id = rule.Id });
        PostState();
    }

    private void SaveSettingsFromPage(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        if (payload.TryGetProperty("maxRunsPerMinute", out var max) && max.ValueKind == JsonValueKind.Number) _settings.MaxRunsPerMinute = (int)Math.Clamp(max.GetDouble(), 2, 120);
        if (payload.TryGetProperty("stepTimeoutSeconds", out var timeout) && timeout.ValueKind == JsonValueKind.Number) _settings.StepTimeoutSeconds = (int)Math.Clamp(timeout.GetDouble(), 2, 600);
        if (payload.TryGetProperty("latitude", out var lat) && payload.TryGetProperty("longitude", out var lon))
        {
            bool both = lat.ValueKind == JsonValueKind.Number && lon.ValueKind == JsonValueKind.Number;
            _settings.Latitude = both ? lat.GetDouble() : null;
            _settings.Longitude = both ? lon.GetDouble() : null;
        }
        _settings.Rules = _engine.Rules;
        CleanSettings();
        ApplyEngineSettings();
        // A new location moves sunrise and sunset: plan the time rules again.
        var rules = _engine.Rules;
        _engine.SetRules(Array.Empty<AutoRule>());
        _engine.SetRules(rules);
        _ctx.SaveSettings(_settings);
        PostState();
    }

    private void Browse(string purpose)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = purpose == "open" ? "Choose an app or file to open" : "Choose the app",
            Filter = purpose == "open" ? "All files (*.*)|*.*|Applications (*.exe)|*.exe" : "Applications (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) == true) _ctx.Post("automations.browsed", new { purpose, path = dialog.FileName, exe = AutoTypes.NormalizeExe(dialog.FileName) });
    }

    private List<AutoRule> ExportRules(JsonElement payload)
    {
        var rules = _engine.Rules;
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            var wanted = ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()).ToHashSet();
            if (wanted.Count > 0) rules = rules.Where(r => wanted.Contains(r.Id)).ToList();
        }
        return rules;
    }

    private void ExportToFile(JsonElement payload)
    {
        string json = AutoValidation.Export(ExportRules(payload));
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export automations",
            FileName = "multikey-automations.json",
            Filter = "JSON (*.json)|*.json",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, json);
            _ctx.Toast("Rules exported.", "success");
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not save the file: " + ex.Message, "error");
        }
    }

    private void Import(string json)
    {
        var errors = new List<string>();
        var rules = _engine.Rules;
        var imported = AutoValidation.Import(json, rules.Count, errors);
        if (imported.Count > 0)
        {
            rules.AddRange(imported);
            _engine.SetRules(rules);
            PersistRules();
        }
        _ctx.Post("automations.imported", new { count = imported.Count, ids = imported.Select(r => r.Id).ToList(), errors });
        PostState();
    }

    public void Dispose()
    {
        _disposed = true;
        _startup?.Dispose();
        _statePost?.Dispose();
        _historySave?.Dispose();
        _engine?.Stop();
        _watchers?.Dispose();
        if (_engine != null) SaveHistory();
    }
}
