using System.Diagnostics;
using System.Globalization;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>What the engine needs from the outside world. The module implements it; tests fake it.</summary>
internal interface IAutoHost
{
    /// <summary>Local time.</summary>
    DateTime Now { get; }
    /// <summary>Runs an action of the host registry. Null on success or an error.</summary>
    string? RunAction(string type, string target, string label);
    /// <summary>False only when the action type is known to be missing.</summary>
    bool ActionExists(string type);
    void Notify(string title, string message);
    string? Open(string target);
    string? SetOutput(string deviceId);
    Task Delay(TimeSpan time, CancellationToken token);

    bool IsAppRunning(string exe);
    bool GameModeActive { get; }
    bool OnBattery { get; }
    bool IsDeviceConnected(string target, string label);
    string WifiName { get; }
    bool MediaPlaying { get; }
    (double Lat, double Lon)? Location { get; }

    /// <summary>The engine changed a rule (turned it on or off): save the rules.</summary>
    void RulesChanged();
    /// <summary>A run finished and is in the history.</summary>
    void RunRecorded(AutoRunRecord record);
    /// <summary>A rule's status changed (started, skipped, next time).</summary>
    void StatusChanged();
}

internal sealed class AutoExplainItem
{
    public string Text { get; set; } = "";
    public bool Ok { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>The answer to "Test": what would happen now, without running anything.</summary>
internal sealed class AutoExplain
{
    public string RuleId { get; set; } = "";
    public string RuleName { get; set; } = "";
    public bool Enabled { get; set; }
    public bool ConditionsPass { get; set; }
    public string Match { get; set; } = "all";
    public string Cooldown { get; set; } = "";
    public List<AutoExplainItem> Conditions { get; set; } = new();
    public List<AutoExplainItem> Steps { get; set; } = new();
}

/// <summary>
/// The rule engine: matches events to rules, checks conditions, runs the steps off the caller's thread
/// and keeps the history. It has no Windows or UI dependency, so it can be tested with a fake host.
/// </summary>
internal sealed class AutoEngine
{
    public const int MaxDepth = 5;
    public const int MaxHistory = 200;

    private readonly IAutoHost _host;
    private readonly object _gate = new();
    private List<AutoRule> _rules = new();
    private readonly Dictionary<string, AutoRuleStatus> _status = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _signatures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _edges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _lastEvent = new(StringComparer.Ordinal);
    private readonly List<AutoRunRecord> _history = new();
    private readonly CancellationTokenSource _stop = new();
    /// <summary>Depth of the rule chain that is running on this logical call path (for automations.run from a step).</summary>
    private readonly AsyncLocal<int> _ambientDepth = new();
    private long _seq;
    private DateTime _lastTick = DateTime.MinValue;

    public AutoEngine(IAutoHost host) => _host = host;

    /// <summary>A rule that runs more often than this in a minute is turned off.</summary>
    public int MaxRunsPerMinute { get; set; } = 12;
    public TimeSpan StepTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>The same event (type and target) inside this time is ignored.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(800);
    /// <summary>The same device (kind and name) connecting or disconnecting again inside this time is ignored.</summary>
    public TimeSpan DeviceDebounce { get; set; } = TimeSpan.FromSeconds(3);
    /// <summary>A time trigger that is later than this (the PC slept) is skipped, not run late.</summary>
    public TimeSpan TimeGrace { get; set; } = TimeSpan.FromMinutes(2);
    /// <summary>Triggers do nothing while true. Manual runs still work.</summary>
    public bool Paused { get; set; }

    // ----- Rules -----

    public List<AutoRule> Rules
    {
        get { lock (_gate) return _rules.Select(AutoValidation.Clone).ToList(); }
    }

    private static string Signature(AutoRule r) =>
        string.Join("|", r.Enabled, r.Trigger.Type, r.Trigger.Target, r.Trigger.Time, string.Join(",", r.Trigger.Days),
            r.Trigger.Minutes, r.Trigger.Percent, r.Trigger.Offset);

    /// <summary>Replaces the rules. Schedules and edge memory are kept for rules whose trigger did not change.</summary>
    public void SetRules(IEnumerable<AutoRule> rules)
    {
        lock (_gate)
        {
            _rules = rules.Select(AutoValidation.Clone).ToList();
            var ids = new HashSet<string>(_rules.Select(r => r.Id), StringComparer.Ordinal);
            foreach (string gone in _status.Keys.Where(k => !ids.Contains(k)).ToList())
            {
                _status.Remove(gone);
                _signatures.Remove(gone);
                ForgetEdges(gone);
            }
            foreach (var rule in _rules)
            {
                string signature = Signature(rule);
                if (_signatures.TryGetValue(rule.Id, out string? old) && old == signature) continue;
                _signatures[rule.Id] = signature;
                StatusOf(rule.Id).NextDue = null;
                ForgetEdges(rule.Id);
            }
        }
    }

    private void ForgetEdges(string ruleId)
    {
        string suffix = "#" + ruleId;
        foreach (string key in _edges.Keys.Where(k => k.EndsWith(suffix, StringComparison.Ordinal)).ToList()) _edges.Remove(key);
    }

    private AutoRuleStatus StatusOf(string id)
    {
        if (!_status.TryGetValue(id, out var status)) _status[id] = status = new AutoRuleStatus();
        return status;
    }

    public Dictionary<string, AutoRuleStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return _status.ToDictionary(p => p.Key, p => new AutoRuleStatus
                {
                    LastRun = p.Value.LastRun, LastStatus = p.Value.LastStatus, LastReason = p.Value.LastReason,
                    LastMessage = p.Value.LastMessage, Runs = p.Value.Runs, Running = p.Value.Running, NextDue = p.Value.NextDue
                });
            }
        }
    }

    /// <summary>Watchers that enabled rules need ("app", "device", "time", ...).</summary>
    public HashSet<string> NeededWatchers()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var rule in _rules.Where(r => r.Enabled))
            {
                string watcher = AutoTypes.WatcherOf(rule.Trigger.Type);
                if (watcher.Length > 0) set.Add(watcher);
                foreach (var c in rule.Conditions)
                {
                    // Only these conditions need a running watcher; the others are read when asked.
                    if (c.Type == "device.connected") set.Add("device");
                    else if (c.Type == "media.playing") set.Add("media");
                }
            }
        }
        return set;
    }

    // ----- History -----

    public List<AutoRunRecord> History
    {
        get { lock (_gate) return _history.ToList(); }
    }

    public void LoadHistory(IEnumerable<AutoRunRecord> records)
    {
        lock (_gate)
        {
            _history.Clear();
            _history.AddRange(records.TakeLast(MaxHistory));
            _seq = _history.Count == 0 ? 0 : _history.Max(r => r.Seq);
            // The rules list shows each rule's last run from before the restart.
            foreach (var record in _history)
            {
                var status = StatusOf(record.RuleId);
                status.LastRun = record.Time;
                status.LastStatus = record.Status;
                status.LastReason = record.Reason;
                status.LastMessage = record.Message ?? "";
                if (record.Status is "ok" or "error") status.Runs++;
            }
        }
    }

    public void ClearHistory()
    {
        lock (_gate) _history.Clear();
    }

    private void Record(AutoRunRecord record, bool countRun)
    {
        lock (_gate)
        {
            record.Seq = ++_seq;
            _history.Add(record);
            if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            var status = StatusOf(record.RuleId);
            status.LastRun = record.Time;
            status.LastStatus = record.Status;
            status.LastReason = record.Reason;
            status.LastMessage = record.Message ?? "";
            if (countRun) status.Runs++;
        }
        try { _host.RunRecorded(record); } catch { /* The page may be gone. */ }
    }

    // ----- Events -----

    private static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static bool Matches(AutoTrigger t, AutoEvent e)
    {
        if (t.Type != e.Type) return false;
        switch (t.Type)
        {
            case "app.start":
            case "app.close":
            case "app.focus":
                return t.Target.Length > 0 && SameText(AutoTypes.NormalizeExe(t.Target), AutoTypes.NormalizeExe(e.Target));
            case "device.connect":
            case "device.disconnect":
                // The id is exact. The name is a fallback: Windows gives a re-paired device a new id.
                return (t.Target.Length > 0 && SameText(t.Target, e.Target))
                    || (t.Label.Length > 0 && e.Label.Length > 0 && SameText(t.Label, e.Label)
                        && e.Target.StartsWith(t.Kind + ":", StringComparison.OrdinalIgnoreCase));
            case "usb.plug":
            case "usb.unplug":
                return t.Target.Length == 0 || e.Target.Contains(t.Target, StringComparison.OrdinalIgnoreCase);
            case "audio.default":
                // No device chosen: any headphones or headset (the watcher sets Value to 1 for those).
                return t.Target.Length == 0 ? e.Value == 1 : SameText(t.Target, e.Target) || (t.Label.Length > 0 && SameText(t.Label, e.Label));
            case "net.wifi.connect":
            case "net.wifi.leave":
                return SameText(t.Target, e.Target);
            default:
                return true;
        }
    }

    /// <summary>
    /// Reports that something happened. Starts every enabled rule whose trigger matches and returns their runs
    /// (the caller may ignore them; tests await them).
    /// </summary>
    public List<Task<AutoRunRecord?>> Publish(AutoEvent e)
    {
        var tasks = new List<Task<AutoRunRecord?>>();
        if (Paused) return tasks;
        List<AutoRule> matches;
        lock (_gate)
        {
            // Debounce: Windows often reports one change two or three times.
            // A Bluetooth device can be listed twice (classic and low energy) and report twice, seconds apart:
            // device events are told apart by kind and name, and get a longer window.
            bool device = e.Type is "device.connect" or "device.disconnect" && e.Label.Length > 0;
            int colon = e.Target.IndexOf(':');
            string key = e.Type + "|" + (device ? (colon > 0 ? e.Target[..colon] : "") + ":" + e.Label.ToLowerInvariant() : e.Target);
            TimeSpan window = device && DeviceDebounce > Debounce ? DeviceDebounce : Debounce;
            DateTime now = _host.Now;
            if (_lastEvent.TryGetValue(key, out DateTime last) && now >= last && now - last < window) return tasks;
            _lastEvent[key] = now;
            if (_lastEvent.Count > 500)
            {
                foreach (string old in _lastEvent.Where(p => now - p.Value > TimeSpan.FromMinutes(1)).Select(p => p.Key).ToList()) _lastEvent.Remove(old);
            }
            matches = _rules.Where(r => r.Enabled && Matches(r.Trigger, e)).ToList();
        }
        foreach (var rule in matches) tasks.Add(RunCore(rule.Id, AutoSource.Trigger, e.Reason.Length > 0 ? e.Reason : e.Type, 0));
        return tasks;
    }

    /// <summary>
    /// Edge detection for a yes/no state. The first value is only remembered; after that a change publishes
    /// <paramref name="whenTrue"/> or <paramref name="whenFalse"/>. The same value again does nothing.
    /// </summary>
    public List<Task<AutoRunRecord?>> Observe(string key, bool value, AutoEvent? whenTrue, AutoEvent? whenFalse)
    {
        lock (_gate)
        {
            bool known = _edges.TryGetValue(key, out bool old);
            _edges[key] = value;
            if (!known || old == value) return new List<Task<AutoRunRecord?>>();
        }
        var e = value ? whenTrue : whenFalse;
        return e == null ? new List<Task<AutoRunRecord?>>() : Publish(e);
    }

    /// <summary>Edge detection per rule: true when the rule's own state went from false to true (or true to false).</summary>
    private bool RuleEdge(string name, string ruleId, bool value, bool fireOn)
    {
        string key = name + "#" + ruleId;
        bool known = _edges.TryGetValue(key, out bool old);
        _edges[key] = value;
        return known && old != value && value == fireOn;
    }

    /// <summary>Battery state from the watcher: fires "on battery", "plugged in" and "battery below N%" on changes.</summary>
    public List<Task<AutoRunRecord?>> ObserveBattery(int percent, bool onBattery, bool hasBattery = true)
    {
        var tasks = new List<Task<AutoRunRecord?>>();
        if (!hasBattery) return tasks;
        tasks.AddRange(Observe("power.onbattery", onBattery,
            new AutoEvent("power.battery", Reason: "Running on battery"),
            new AutoEvent("power.plugged", Reason: "Plugged in")));
        if (Paused) return tasks;

        var due = new List<(string Id, int Percent)>();
        lock (_gate)
        {
            foreach (var rule in _rules.Where(r => r.Enabled && r.Trigger.Type == "power.batterybelow"))
            {
                if (RuleEdge("battlow", rule.Id, onBattery && percent < rule.Trigger.Percent, true)) due.Add((rule.Id, rule.Trigger.Percent));
            }
        }
        foreach (var (id, limit) in due) tasks.Add(RunCore(id, AutoSource.Trigger, $"Battery at {percent}% (below {limit}%)", 0));
        return tasks;
    }

    /// <summary>Seconds since the last keyboard or mouse input: fires "idle for N minutes" and "back from idle".</summary>
    public List<Task<AutoRunRecord?>> ObserveIdle(double idleSeconds)
    {
        var tasks = new List<Task<AutoRunRecord?>>();
        if (Paused) return tasks;
        var due = new List<(string Id, string Reason)>();
        lock (_gate)
        {
            foreach (var rule in _rules.Where(r => r.Enabled))
            {
                int minutes = Math.Max(1, rule.Trigger.Minutes);
                bool idle = idleSeconds >= minutes * 60;
                if (rule.Trigger.Type == "idle.start")
                {
                    if (RuleEdge("idle", rule.Id, idle, true)) due.Add((rule.Id, $"Idle for {minutes} min"));
                }
                else if (rule.Trigger.Type == "idle.end")
                {
                    if (RuleEdge("idle", rule.Id, idle, false)) due.Add((rule.Id, $"Back after {minutes} min or more away"));
                }
            }
        }
        foreach (var (id, reason) in due) tasks.Add(RunCore(id, AutoSource.Trigger, reason, 0));
        return tasks;
    }

    /// <summary>Runs time triggers that are due. Call about once a second while time rules exist.</summary>
    public List<Task<AutoRunRecord?>> Tick()
    {
        var tasks = new List<Task<AutoRunRecord?>>();
        DateTime now = _host.Now;
        var due = new List<(string Id, string Reason)>();
        bool changed = false;
        lock (_gate)
        {
            // The clock went back (time zone, manual change): plan again from the new time.
            bool reset = _lastTick != DateTime.MinValue && now < _lastTick.AddMinutes(-1);
            _lastTick = now;
            var where = _host.Location;
            foreach (var rule in _rules)
            {
                if (!rule.Enabled || AutoTypes.WatcherOf(rule.Trigger.Type) != "time") continue;
                var status = StatusOf(rule.Id);
                if (reset) status.NextDue = null;
                if (status.NextDue == null)
                {
                    status.NextDue = AutoScheduler.Next(rule.Trigger, now, where);
                    changed |= status.NextDue != null;
                    continue;
                }
                if (now < status.NextDue.Value) continue;

                DateTime was = status.NextDue.Value;
                DateTime? next = AutoScheduler.Next(rule.Trigger, rule.Trigger.Type == "time.every" && now - was < TimeSpan.FromSeconds(30) ? was : now, where);
                if (next != null && next <= now) next = AutoScheduler.Next(rule.Trigger, now, where);
                status.NextDue = next;
                changed = true;
                if (now - was <= TimeGrace && !Paused) due.Add((rule.Id, Describe(rule.Trigger, was)));
            }
        }
        foreach (var (id, reason) in due) tasks.Add(RunCore(id, AutoSource.Trigger, reason, 0));
        if (changed)
        {
            try { _host.StatusChanged(); } catch { }
        }
        return tasks;
    }

    private static string Describe(AutoTrigger t, DateTime due) => t.Type switch
    {
        "time.every" => $"Every {Math.Clamp(t.Minutes, 1, 1440)} min ({due:HH:mm})",
        "time.sunrise" => $"Sunrise ({due:HH:mm})",
        "time.sunset" => $"Sunset ({due:HH:mm})",
        _ => $"Time {due:HH:mm}"
    };

    // ----- Conditions -----

    private static bool InWindow(TimeSpan now, TimeSpan from, TimeSpan to)
    {
        if (from == to) return true;
        return from < to ? now >= from && now < to : now >= from || now < to;
    }

    internal bool Check(AutoCondition c)
    {
        try
        {
            DateTime now = _host.Now;
            return c.Type switch
            {
                "time.window" => AutoScheduler.TryParseTime(c.From, out var from) && AutoScheduler.TryParseTime(c.To, out var to)
                                 && InWindow(now.TimeOfDay, from, to),
                "weekday" => c.Days.Contains((int)now.DayOfWeek),
                "app.running" => _host.IsAppRunning(AutoTypes.NormalizeExe(c.Target)),
                "app.notrunning" => !_host.IsAppRunning(AutoTypes.NormalizeExe(c.Target)),
                "game.on" => _host.GameModeActive,
                "game.off" => !_host.GameModeActive,
                "battery" => _host.OnBattery,
                "plugged" => !_host.OnBattery,
                "device.connected" => _host.IsDeviceConnected(c.Target, c.Label),
                "net.wifi" => SameText(_host.WifiName, c.Target),
                "media.playing" => _host.MediaPlaying,
                _ => false
            };
        }
        catch
        {
            // A condition that cannot be read does not pass.
            return false;
        }
    }

    internal bool ConditionsPass(AutoRule rule)
    {
        if (rule.Conditions.Count == 0) return true;
        return rule.Match == "any" ? rule.Conditions.Any(Check) : rule.Conditions.All(Check);
    }

    public static string DescribeCondition(AutoCondition c) => c.Type switch
    {
        "time.window" => $"between {c.From} and {c.To}",
        "weekday" => "on " + string.Join(", ", c.Days.Select(d => CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[d % 7])),
        "app.running" => $"{Name(c.Label, c.Target)} is running",
        "app.notrunning" => $"{Name(c.Label, c.Target)} is not running",
        "game.on" => "Game mode is on",
        "game.off" => "Game mode is off",
        "battery" => "on battery",
        "plugged" => "plugged in",
        "device.connected" => $"{Name(c.Label, c.Target)} is connected",
        "net.wifi" => $"on Wi-Fi \"{c.Target}\"",
        "media.playing" => "media is playing",
        _ => c.Type
    };

    private static string Name(string label, string target) => label.Length > 0 ? label : target;

    public string DescribeStep(AutoStep s)
    {
        if (s.Label.Length > 0) return s.Label;
        switch (s.Type)
        {
            case AutoTypes.Notify: return "Show notification";
            case AutoTypes.Wait: return $"Wait {s.Target} s";
            case AutoTypes.Open: return "Open " + s.Target;
            case AutoTypes.SetOutput: return "Make the device the sound output";
            case AutoTypes.RunRule:
            case "automations.run":
                return "Run rule \"" + RuleName(s.Target) + "\"";
            case AutoTypes.EnableRule:
            case "automations.enable":
                return "Turn on rule \"" + RuleName(s.Target) + "\"";
            case AutoTypes.DisableRule:
            case "automations.disable":
                return "Turn off rule \"" + RuleName(s.Target) + "\"";
            default: return s.Target.Length > 0 ? $"{s.Type} ({s.Target})" : s.Type;
        }
    }

    private string RuleName(string id)
    {
        lock (_gate) return _rules.FirstOrDefault(r => r.Id == id)?.Name ?? "(deleted rule)";
    }

    /// <summary>"Test": what the rule would do now. Runs nothing.</summary>
    public AutoExplain? Explain(string ruleId)
    {
        AutoRule? rule;
        AutoRuleStatus status;
        lock (_gate)
        {
            rule = _rules.FirstOrDefault(r => r.Id == ruleId);
            if (rule == null) return null;
            rule = AutoValidation.Clone(rule);
            status = StatusOf(ruleId);
        }

        var result = new AutoExplain { RuleId = rule.Id, RuleName = rule.Name, Enabled = rule.Enabled, Match = rule.Match };
        foreach (var c in rule.Conditions) result.Conditions.Add(new AutoExplainItem { Text = DescribeCondition(c), Ok = Check(c) });
        result.ConditionsPass = rule.Conditions.Count == 0
            || (rule.Match == "any" ? result.Conditions.Any(c => c.Ok) : result.Conditions.All(c => c.Ok));

        double left = rule.CooldownSeconds - (_host.Now - status.LastFired).TotalSeconds;
        if (rule.CooldownSeconds > 0 && left > 0) result.Cooldown = $"Cooling down for {Math.Ceiling(left)} more s";

        foreach (var s in rule.Steps)
        {
            var item = new AutoExplainItem { Text = DescribeStep(s), Ok = true };
            if (AutoValidation.IsRuleStep(s.Type))
            {
                bool exists;
                lock (_gate) exists = _rules.Any(r => r.Id == s.Target);
                if (!exists) { item.Ok = false; item.Note = "This rule no longer exists."; }
            }
            else if (!s.Type.StartsWith("auto.", StringComparison.Ordinal) && !_host.ActionExists(s.Type))
            {
                item.Ok = false;
                item.Note = "This action is not available now (its feature may be turned off).";
            }
            result.Steps.Add(item);
        }
        return result;
    }

    // ----- Running -----

    /// <summary>Runs a rule by id. Null when it did not run and nothing needs recording (off, cooling down).</summary>
    public Task<AutoRunRecord?> RunAsync(string ruleId, AutoSource source, string reason) =>
        RunCore(ruleId, source, reason, source == AutoSource.Forced ? 0 : _ambientDepth.Value);

    private Task<AutoRunRecord?> RunCore(string ruleId, AutoSource source, string reason, int depth)
    {
        // Always off the caller's thread: callers are the UI thread, the keyboard thread and watcher callbacks.
        return Task.Run(() => RunInner(ruleId, source, reason, depth));
    }

    private async Task<AutoRunRecord?> RunInner(string ruleId, AutoSource source, string reason, int depth)
    {
        AutoRule? rule;
        DateTime now = _host.Now;
        lock (_gate)
        {
            rule = _rules.FirstOrDefault(r => r.Id == ruleId);
            if (rule == null) return Failed(ruleId, "(deleted rule)", reason, "error", "This rule no longer exists.", now, record: false);
            rule = AutoValidation.Clone(rule);
        }

        if (depth >= MaxDepth)
        {
            return Failed(rule.Id, rule.Name, reason, "error", $"Stopped: rules are calling each other ({MaxDepth} levels deep).", now, record: true);
        }

        bool statusChanged = false;
        lock (_gate)
        {
            var status = StatusOf(rule.Id);
            if (source != AutoSource.Forced)
            {
                if (!rule.Enabled) return Failed(rule.Id, rule.Name, reason, "blocked", "The rule is turned off.", now, record: false);
                if (source is AutoSource.Trigger or AutoSource.Manual)
                {
                    if (rule.CooldownSeconds > 0 && now >= status.LastFired && (now - status.LastFired).TotalSeconds < rule.CooldownSeconds)
                    {
                        return Failed(rule.Id, rule.Name, reason, "blocked", "Cooling down.", now, record: false);
                    }
                    if (source == AutoSource.Trigger && status.Running)
                    {
                        return Failed(rule.Id, rule.Name, reason, "blocked", "Still running from the last time.", now, record: false);
                    }
                }
            }
        }

        if (source != AutoSource.Forced && !ConditionsPass(rule))
        {
            lock (_gate)
            {
                var status = StatusOf(rule.Id);
                status.LastMessage = $"Conditions not met at {now:HH:mm}";
            }
            try { _host.StatusChanged(); } catch { }
            return Failed(rule.Id, rule.Name, reason, "blocked", "Conditions not met.", now, record: false);
        }

        bool tooOften = false;
        lock (_gate)
        {
            var status = StatusOf(rule.Id);
            while (status.Recent.Count > 0 && (now - status.Recent.Peek() > TimeSpan.FromMinutes(1) || status.Recent.Peek() > now)) status.Recent.Dequeue();
            status.Recent.Enqueue(now);
            if (source != AutoSource.Forced && status.Recent.Count > Math.Max(1, MaxRunsPerMinute))
            {
                // Loop protection: something makes this rule fire again and again.
                tooOften = true;
                status.Recent.Clear();
                var live = _rules.FirstOrDefault(r => r.Id == rule.Id);
                if (live != null) live.Enabled = false;
                _signatures.Remove(rule.Id);
            }
            else
            {
                status.LastFired = now;
                status.Running = true;
                statusChanged = true;
            }
        }

        if (tooOften)
        {
            string message = $"Turned off: it ran more than {MaxRunsPerMinute} times in a minute.";
            var record = Failed(rule.Id, rule.Name, reason, "disabled", message, now, record: true);
            try { _host.RulesChanged(); } catch { }
            try { _host.Notify("Automation turned off", $"\"{rule.Name}\" ran more than {MaxRunsPerMinute} times in a minute, so it was turned off."); } catch { }
            return record;
        }

        if (statusChanged)
        {
            try { _host.StatusChanged(); } catch { }
        }

        var run = new AutoRunRecord { Time = now, RuleId = rule.Id, RuleName = rule.Name, Reason = reason, Status = "ok" };
        var total = Stopwatch.StartNew();
        try
        {
            bool stopped = false;
            for (int i = 0; i < rule.Steps.Count; i++)
            {
                var step = rule.Steps[i];
                var result = new AutoStepResult { Label = DescribeStep(step) };
                run.Steps.Add(result);
                if (stopped || _stop.IsCancellationRequested)
                {
                    result.Status = "skipped";
                    continue;
                }

                var watch = Stopwatch.StartNew();
                try
                {
                    if (i > 0 && rule.StepDelaySeconds > 0) await _host.Delay(TimeSpan.FromSeconds(rule.StepDelaySeconds), _stop.Token).ConfigureAwait(false);
                    watch.Restart();
                    string? error = await RunStep(rule, step, depth).ConfigureAwait(false);
                    if (error != null)
                    {
                        result.Status = "error";
                        result.Message = error;
                    }
                }
                catch (TimeoutException)
                {
                    result.Status = "timeout";
                    result.Message = $"No answer after {StepTimeout.TotalSeconds:0.#} s.";
                }
                catch (OperationCanceledException)
                {
                    result.Status = "skipped";
                    result.Message = "Stopped.";
                }
                catch (Exception ex)
                {
                    result.Status = "error";
                    result.Message = ex.Message;
                }
                result.Ms = watch.ElapsedMilliseconds;

                if (result.Status is "error" or "timeout")
                {
                    run.Status = "error";
                    run.Message ??= $"{result.Label}: {result.Message}";
                    if (rule.StopOnError) stopped = true;
                }
            }
        }
        finally
        {
            lock (_gate) StatusOf(rule.Id).Running = false;
        }
        run.Ms = total.ElapsedMilliseconds;
        Record(run, countRun: true);
        return run;
    }

    private AutoRunRecord Failed(string id, string name, string reason, string status, string message, DateTime now, bool record)
    {
        var run = new AutoRunRecord { Time = now, RuleId = id, RuleName = name, Reason = reason, Status = status, Message = message };
        if (record) Record(run, countRun: false);
        return run;
    }

    /// <summary>Runs one step with the timeout. Returns null or the error. Throws TimeoutException when it takes too long.</summary>
    private async Task<string?> RunStep(AutoRule rule, AutoStep step, int depth)
    {
        switch (step.Type)
        {
            case AutoTypes.Wait:
            {
                double seconds = double.TryParse(step.Target, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) ? Math.Clamp(s, 0, 3600) : 0;
                await _host.Delay(TimeSpan.FromSeconds(seconds), _stop.Token).ConfigureAwait(false);
                return null;
            }

            case AutoTypes.RunRule:
            case "automations.run":
            {
                // Inline, so the chain depth is known and this step ends when the other rule ends.
                var other = await RunInner(step.Target, AutoSource.Chain, $"Rule \"{rule.Name}\"", depth + 1).ConfigureAwait(false);
                if (other == null || other.Status == "ok") return null;
                // The failing step's own message: a chain of rules would otherwise repeat every rule name.
                return other.Steps.FirstOrDefault(s => s.Status is "error" or "timeout")?.Message ?? other.Message ?? other.Status;
            }

            case AutoTypes.EnableRule:
            case AutoTypes.DisableRule:
            case "automations.enable":
            case "automations.disable":
                return SetEnabled(step.Target, step.Type is AutoTypes.EnableRule or "automations.enable");
        }

        Func<string?> work = step.Type switch
        {
            AutoTypes.Notify => () => { _host.Notify(rule.Name, step.Target); return null; },
            AutoTypes.Open => () => _host.Open(step.Target),
            AutoTypes.SetOutput => () => _host.SetOutput(step.Target.Length > 0 ? step.Target : rule.Trigger.Target),
            _ => () => _host.RunAction(step.Type, step.Target, step.Label)
        };

        var task = Task.Run(() =>
        {
            // Seen by automations.* handlers if this action leads back to the engine.
            _ambientDepth.Value = depth + 1;
            return work();
        });
        return await task.WaitAsync(StepTimeout, _stop.Token).ConfigureAwait(false);
    }

    /// <summary>Turns a rule on or off. Null or an error.</summary>
    public string? SetEnabled(string ruleId, bool enabled)
    {
        lock (_gate)
        {
            var rule = _rules.FirstOrDefault(r => r.Id == ruleId);
            if (rule == null) return "This rule no longer exists.";
            if (rule.Enabled == enabled) return null;
            rule.Enabled = enabled;
            _signatures[rule.Id] = Signature(rule);
            var status = StatusOf(rule.Id);
            status.NextDue = null;
            status.Recent.Clear();
            ForgetEdges(rule.Id);
        }
        try { _host.RulesChanged(); } catch { }
        return null;
    }

    /// <summary>Stops waiting steps and skips what is left of running rules.</summary>
    public void Stop()
    {
        try { _stop.Cancel(); } catch { }
    }
}
