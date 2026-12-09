namespace MultiKeyDashboard.Modules.SystemTools;

/// <summary>One user limit: fire when the value stays past <see cref="Limit"/> for <see cref="HoldSeconds"/>.</summary>
internal sealed class AlertRule
{
    public bool Enabled { get; set; }
    public double Limit { get; set; }
    public int HoldSeconds { get; set; } = 30;
}

/// <summary>Low free space on one drive ("C:").</summary>
internal sealed class DiskAlertRule
{
    public string Drive { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Fire when free space drops below this many GB.</summary>
    public double MinFreeGb { get; set; } = 10;
    public int HoldSeconds { get; set; } = 60;
}

internal sealed class AlertSettings
{
    /// <summary>Master switch: turning it off pauses every rule (and background sampling) without losing them.</summary>
    public bool Enabled { get; set; } = true;
    public AlertRule CpuTemp { get; set; } = new() { Limit = 90, HoldSeconds = 30 };
    public AlertRule Cpu { get; set; } = new() { Limit = 95, HoldSeconds = 60 };
    public AlertRule Ram { get; set; } = new() { Limit = 90, HoldSeconds = 60 };
    public List<DiskAlertRule> Disks { get; set; } = new();
    /// <summary>Minutes before the same alert can fire again.</summary>
    public int CooldownMinutes { get; set; } = 15;
    /// <summary>Also show a Windows notification from the tray icon (the page toast is always shown).</summary>
    public bool TrayNotify { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool AnyEnabled => Enabled && (CpuTemp.Enabled || Cpu.Enabled || Ram.Enabled || Disks.Any(d => d.Enabled));

    public void Sanitize()
    {
        CpuTemp ??= new AlertRule { Limit = 90 };
        Cpu ??= new AlertRule { Limit = 95 };
        Ram ??= new AlertRule { Limit = 90 };
        Disks ??= new List<DiskAlertRule>();
        CpuTemp.Limit = Math.Clamp(CpuTemp.Limit, 40, 110);
        Cpu.Limit = Math.Clamp(Cpu.Limit, 10, 100);
        Ram.Limit = Math.Clamp(Ram.Limit, 10, 100);
        foreach (var r in new[] { CpuTemp, Cpu, Ram }) r.HoldSeconds = Math.Clamp(r.HoldSeconds, 5, 3600);
        Disks = Disks
            .Where(d => d != null && NormalizeDrive(d.Drive) != null)
            .GroupBy(d => NormalizeDrive(d.Drive)!, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var d = g.First();
                d.Drive = g.Key;
                d.MinFreeGb = Math.Clamp(d.MinFreeGb, 0.5, 100000);
                d.HoldSeconds = Math.Clamp(d.HoldSeconds, 5, 3600);
                return d;
            })
            .ToList();
        CooldownMinutes = Math.Clamp(CooldownMinutes, 1, 1440);
    }

    /// <summary>"c", "C:", "C:\" → "C:"; anything else → null.</summary>
    public static string? NormalizeDrive(string? drive)
    {
        if (string.IsNullOrWhiteSpace(drive)) return null;
        char c = char.ToUpperInvariant(drive.Trim()[0]);
        return c is >= 'A' and <= 'Z' ? c + ":" : null;
    }
}

/// <summary>The values one evaluation looks at.</summary>
internal sealed class AlertInputs
{
    public double Cpu { get; init; }
    public double RamPercent { get; init; }
    public double? CpuTemp { get; init; }
    /// <summary>Drive ("C:") → free bytes. Null when drives were not read this round.</summary>
    public Dictionary<string, long>? DriveFree { get; init; }
}

internal sealed class FiredAlert
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public DateTime Time { get; init; }
}

/// <summary>
/// Evaluates the user's limits. A limit fires only after the value stayed past it for the rule's hold time,
/// then not again for the cooldown. Not thread-safe: called from the System sampler thread (and the
/// status snapshot is copied out under a lock for the page).
/// </summary>
internal sealed class AlertMonitor
{
    private sealed class RuleState
    {
        public DateTime? Since;
        public DateTime LastFired = DateTime.MinValue;
        public double? Value;
        public bool Over;
        public bool Unavailable;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, RuleState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FiredAlert> _history = new();

    /// <summary>Runs one evaluation and returns the alerts that fire now.</summary>
    public List<FiredAlert> Evaluate(AlertSettings s, AlertInputs input, DateTime now)
    {
        var fired = new List<FiredAlert>();
        lock (_lock)
        {
            if (!s.Enabled)
            {
                foreach (var st in _states.Values) { st.Since = null; st.Over = false; }
                return fired;
            }

            Check("cpuTemp", s.CpuTemp.Enabled, input.CpuTemp, v => v >= s.CpuTemp.Limit, s.CpuTemp.HoldSeconds, s, now, fired,
                v => ("CPU temperature high", $"CPU is at {v:0}°C (limit {s.CpuTemp.Limit:0}°C) for over {Hold(s.CpuTemp.HoldSeconds)}."));
            Check("cpu", s.Cpu.Enabled, input.Cpu, v => v >= s.Cpu.Limit, s.Cpu.HoldSeconds, s, now, fired,
                v => ("CPU usage high", $"CPU usage is {v:0}% (limit {s.Cpu.Limit:0}%) for over {Hold(s.Cpu.HoldSeconds)}."));
            Check("ram", s.Ram.Enabled, input.RamPercent, v => v >= s.Ram.Limit, s.Ram.HoldSeconds, s, now, fired,
                v => ("Memory almost full", $"Memory use is {v:0}% (limit {s.Ram.Limit:0}%) for over {Hold(s.Ram.HoldSeconds)}."));

            foreach (var d in s.Disks)
            {
                string key = "disk:" + d.Drive;
                if (input.DriveFree == null)
                {
                    // Drives are read every few samples; keep the previous state in between.
                    continue;
                }
                double? freeGb = input.DriveFree.TryGetValue(d.Drive, out long free) ? free / 1073741824.0 : null;
                Check(key, d.Enabled, freeGb, v => v < d.MinFreeGb, d.HoldSeconds, s, now, fired,
                    v => ($"Low disk space on {d.Drive}", $"Only {FormatGb(v)} free on {d.Drive} (limit {FormatGb(d.MinFreeGb)})."));
            }

            // Forget state of rules that no longer exist.
            var live = new HashSet<string>(new[] { "cpuTemp", "cpu", "ram" }.Concat(s.Disks.Select(d => "disk:" + d.Drive)), StringComparer.OrdinalIgnoreCase);
            foreach (var key in _states.Keys.Where(k => !live.Contains(k)).ToList()) _states.Remove(key);

            foreach (var f in fired)
            {
                _history.Insert(0, f);
                if (_history.Count > 25) _history.RemoveAt(_history.Count - 1);
            }
        }
        return fired;
    }

    private void Check(string key, bool enabled, double? value, Func<double, bool> over, int holdSeconds, AlertSettings s,
        DateTime now, List<FiredAlert> fired, Func<double, (string Title, string Message)> text)
    {
        if (!_states.TryGetValue(key, out var st)) _states[key] = st = new RuleState();
        st.Value = value.HasValue ? Math.Round(value.Value, 1) : null;
        st.Unavailable = !value.HasValue;
        if (!enabled || !value.HasValue)
        {
            st.Since = null;
            st.Over = false;
            return;
        }

        st.Over = over(value.Value);
        if (!st.Over)
        {
            st.Since = null;
            return;
        }

        st.Since ??= now;
        bool held = (now - st.Since.Value).TotalSeconds >= holdSeconds;
        bool cooled = (now - st.LastFired).TotalMinutes >= s.CooldownMinutes;
        if (held && cooled)
        {
            st.LastFired = now;
            var (title, message) = text(value.Value);
            fired.Add(new FiredAlert { Key = key, Title = title, Message = message, Time = now });
        }
    }

    /// <summary>Per-rule state for the page: current value, whether it is past the limit and for how long.</summary>
    public object Snapshot(DateTime now)
    {
        lock (_lock)
        {
            return new
            {
                rules = _states.ToDictionary(kv => kv.Key, kv => new
                {
                    value = kv.Value.Value,
                    over = kv.Value.Over,
                    unavailable = kv.Value.Unavailable,
                    heldSeconds = kv.Value.Since.HasValue ? (int)(now - kv.Value.Since.Value).TotalSeconds : 0,
                    lastFired = kv.Value.LastFired == DateTime.MinValue ? (DateTime?)null : kv.Value.LastFired.ToUniversalTime()
                }),
                history = _history.Select(h => new { h.Key, h.Title, h.Message, time = h.Time.ToUniversalTime() }).ToList()
            };
        }
    }

    public void ClearHistory()
    {
        lock (_lock) _history.Clear();
    }

    private static string Hold(int seconds) => seconds >= 120 && seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds} s";

    private static string FormatGb(double gb) => gb >= 100 ? $"{gb:0} GB" : $"{gb:0.#} GB";
}
