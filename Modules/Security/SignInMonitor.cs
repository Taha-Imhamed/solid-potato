using System.Diagnostics.Eventing.Reader;

namespace MultiKeyDashboard.Modules.Security;

internal sealed class FailedSignIn
{
    public DateTime Time { get; init; }
    public string User { get; init; } = "";
    public string? Domain { get; init; }
    public string? Workstation { get; init; }
    public string? Ip { get; init; }
    public string LogonType { get; init; } = "";
    public string Reason { get; init; } = "";
    public string? Process { get; init; }
}

/// <summary>
/// Failed sign-ins (Security log, event 4625). Reading the Security log needs administrator; when elevated
/// an EventLogWatcher reports new failures as they are written, so nothing is polled.
/// </summary>
internal sealed class SignInMonitor : IDisposable
{
    private const string Query = "*[System[(EventID=4625)]]";
    private readonly object _lock = new();
    private readonly List<FailedSignIn> _recent = new();
    private EventLogWatcher? _watcher;
    private bool _loaded;

    public string? Error { get; private set; }

    /// <summary>Raised on a thread-pool thread for each new failure.</summary>
    public event Action<FailedSignIn>? Failed;

    public bool IsWatching
    {
        get { lock (_lock) return _watcher != null; }
    }

    /// <summary>Failures from the last 7 days (at most 50), newest first. Loads once, then the watcher keeps it current.</summary>
    public List<FailedSignIn> Recent(bool elevated)
    {
        if (!elevated) return new List<FailedSignIn>();
        lock (_lock)
        {
            if (!_loaded || _watcher == null) LoadHistory();
            return _recent.ToList();
        }
    }

    private void LoadHistory()
    {
        _recent.Clear();
        try
        {
            var query = new EventLogQuery("Security", PathType.LogName,
                "*[System[(EventID=4625) and TimeCreated[timediff(@SystemTime) <= 604800000]]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 50; i++)
            {
                using var record = reader.ReadEvent();
                if (record == null) break;
                var item = Parse(record);
                if (item != null) _recent.Add(item);
            }
            Error = null;
            _loaded = true;
        }
        catch (UnauthorizedAccessException)
        {
            Error = "Reading the Security log needs administrator.";
        }
        catch (Exception ex)
        {
            Error = "The Security log could not be read: " + ex.Message;
        }
    }

    public void Start(bool elevated)
    {
        if (!elevated) return;
        lock (_lock)
        {
            if (_watcher != null) return;
            try
            {
                LoadHistory();
                var watcher = new EventLogWatcher(new EventLogQuery("Security", PathType.LogName, Query));
                watcher.EventRecordWritten += OnRecord;
                watcher.Enabled = true;
                _watcher = watcher;
            }
            catch (Exception ex)
            {
                Error = "Could not watch the Security log: " + ex.Message;
            }
        }
    }

    public void Stop()
    {
        EventLogWatcher? watcher;
        lock (_lock)
        {
            watcher = _watcher;
            _watcher = null;
        }
        if (watcher == null) return;
        try
        {
            watcher.Enabled = false;
            watcher.EventRecordWritten -= OnRecord;
            watcher.Dispose();
        }
        catch
        {
            // Already gone.
        }
    }

    private void OnRecord(object? sender, EventRecordWrittenEventArgs e)
    {
        try
        {
            using var record = e.EventRecord;
            if (record == null) return;
            var item = Parse(record);
            if (item == null) return;
            lock (_lock)
            {
                _recent.Insert(0, item);
                if (_recent.Count > 50) _recent.RemoveAt(_recent.Count - 1);
            }
            Failed?.Invoke(item);
        }
        catch
        {
            // A malformed record: skip it.
        }
    }

    /// <summary>Event 4625 data: 5 TargetUserName, 6 TargetDomainName, 7 Status, 9 SubStatus, 10 LogonType, 13 WorkstationName, 18 ProcessName, 19 IpAddress.</summary>
    private static FailedSignIn? Parse(EventRecord record)
    {
        var p = record.Properties;
        string Prop(int i) => i < p.Count ? (p[i].Value?.ToString() ?? "").Trim() : "";
        static string? Clean(string s) => s is "" or "-" ? null : s;

        uint status = ParseStatus(7 < p.Count ? p[7].Value : null);
        uint sub = ParseStatus(9 < p.Count ? p[9].Value : null);
        return new FailedSignIn
        {
            Time = (record.TimeCreated ?? DateTime.Now).ToUniversalTime(),
            User = Clean(Prop(5)) ?? "(unknown)",
            Domain = Clean(Prop(6)),
            Workstation = Clean(Prop(13)),
            Ip = Clean(Prop(19)) is { } ip && ip != "::1" && ip != "127.0.0.1" ? ip : null,
            LogonType = LogonTypeName(Prop(10)),
            Reason = Reason(sub != 0 ? sub : status),
            Process = Clean(Prop(18)) is { } proc ? System.IO.Path.GetFileName(proc) : null
        };
    }

    /// <summary>NTSTATUS values arrive as UInt32 (HexInt32 in the manifest); older providers send "0xC000006A".</summary>
    private static uint ParseStatus(object? value)
    {
        switch (value)
        {
            case uint u: return u;
            case int i: return unchecked((uint)i);
            case long l: return unchecked((uint)l);
            case string s:
                s = s.Trim();
                if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && uint.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out uint hex)) return hex;
                return uint.TryParse(s, out uint dec) ? dec : 0;
            default: return 0;
        }
    }

    private static string LogonTypeName(string t) => t switch
    {
        "2" => "At this PC",
        "3" => "Network",
        "4" => "Batch",
        "5" => "Service",
        "7" => "Unlock",
        "8" => "Network (clear text)",
        "9" => "New credentials",
        "10" => "Remote Desktop",
        "11" => "Cached",
        _ => t.Length > 0 ? "Type " + t : "Unknown"
    };

    private static string Reason(uint code) => code switch
    {
        0xC000006A => "Wrong password",
        0xC0000064 => "Unknown user name",
        0xC000006D => "Wrong user name or password",
        0xC000006F => "Outside allowed hours",
        0xC0000070 => "Not allowed from this computer",
        0xC0000071 => "Password expired",
        0xC0000072 => "Account disabled",
        0xC0000193 => "Account expired",
        0xC0000224 => "Password must be changed",
        0xC0000234 => "Account locked out",
        0xC000015B => "Sign-in type not allowed",
        0xC0000133 => "Clock out of sync",
        0xC000005E => "No sign-in servers",
        0xC0000413 => "Authentication firewall",
        _ => code == 0 ? "Failed" : $"Failed (0x{code:X8})"
    };

    public void Dispose() => Stop();
}
