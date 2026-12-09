using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Per-app volume mixer and per-app output routing. Everything Core Audio runs on one MTA work queue.
/// <list type="bullet">
/// <item>Sessions are listed per active output device and grouped by app (exe), so an app with
/// several streams (browsers, Discord) is one row.</item>
/// <item>New sessions are reported by Windows (IAudioSessionNotification): the list refreshes and
/// routing rules are applied to the new process.</item>
/// <item>While the Audio view is visible, peaks are sent about 11 times a second and the session
/// list is re-read every ~2 s (to drop sessions of apps that closed).</item>
/// </list>
/// </summary>
internal sealed class MixerService : IDisposable
{
    private const int TickMs = 90;
    private const int RefreshEveryTicks = 22;

    private readonly ModuleContext _ctx;
    private readonly WorkQueue _queue = new("AudioPlus mixer");
    private readonly int _selfPid = Environment.ProcessId;

    // ---- Work-queue state ----
    private MMDeviceEnumerator? _enumerator;
    private readonly List<DeviceEntry> _devices = new();
    private readonly Dictionary<string, AppGroup> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ProcessInfo> _processes = new();
    private readonly Dictionary<string, string?> _iconUrls = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _applied = new();
    private AudioPolicyConfig? _policy;
    private string? _policyError;
    private bool _policyTried;
    private string? _error;

    // ---- Shared ----
    private volatile IReadOnlyList<RouteRule> _rules = Array.Empty<RouteRule>();
    private volatile bool _visible;
    private int _refreshQueued;
    private int _peaksQueued;
    private int _tick;
    private readonly System.Threading.Timer _timer;
    private readonly object _delayLock = new();
    private System.Threading.Timer? _delayedRefresh;
    private volatile bool _disposed;

    public MixerService(ModuleContext ctx)
    {
        _ctx = ctx;
        _timer = new System.Threading.Timer(_ => OnTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start(IReadOnlyList<RouteRule> rules)
    {
        _rules = rules;
        _queue.Post(() =>
        {
            RebuildDevices();
            EnsurePolicy();
            Refresh(applyRules: true, post: false);
        });
    }

    // ================= Called from any thread =================

    /// <summary>The page shows or hides the Audio view.</summary>
    public void SetVisible(bool visible)
    {
        if (_disposed) return;
        _visible = visible;
        _timer.Change(visible ? 0 : Timeout.Infinite, visible ? TickMs : Timeout.Infinite);
        if (visible) RequestRefresh();
    }

    public void RequestRefresh(bool applyRules = false)
    {
        if (_disposed || Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        _queue.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh(applyRules, post: true);
        });
    }

    /// <summary>Audio devices were plugged in or removed (AudioService event, debounced).</summary>
    public void DevicesChanged()
    {
        if (_disposed) return;
        _queue.Post(() =>
        {
            RebuildDevices();
            Refresh(applyRules: true, post: true);
        });
    }

    public void SetRules(IReadOnlyList<RouteRule> rules)
    {
        _rules = rules;
        _queue.Post(() =>
        {
            if (ApplyRules()) RefreshLater(700);
        });
    }

    public void SetVolume(string key, int volume)
    {
        _queue.Post(() =>
        {
            if (!_groups.TryGetValue(key, out var group)) return;
            float v = Math.Clamp(volume, 0, 100) / 100f;
            foreach (var session in group.Sessions)
            {
                try { if (session.SimpleAudioVolume != null) session.SimpleAudioVolume.Volume = v; } catch { }
            }
        });
    }

    public void SetMute(string key, bool mute)
    {
        _queue.Post(() =>
        {
            if (!_groups.TryGetValue(key, out var group)) return;
            foreach (var session in group.Sessions)
            {
                try { if (session.SimpleAudioVolume != null) session.SimpleAudioVolume.Mute = mute; } catch { }
            }
            PostState();
        });
    }

    /// <summary>Sends every running process of an exe to a device ("" = back to the Windows default).</summary>
    public void Route(string exe, string deviceId)
    {
        _queue.Post(() =>
        {
            if (!EnsurePolicy())
            {
                _ctx.Toast(_policyError ?? "Per-app routing is not available.", "error");
                return;
            }
            string? error = null;
            int count = 0;
            foreach (int pid in PidsForExe(exe))
            {
                error ??= _policy!.SetDefaultEndpoint(pid, deviceId);
                if (string.IsNullOrEmpty(deviceId)) _applied.Remove(pid);
                else _applied[pid] = deviceId;
                count++;
            }
            if (error != null) _ctx.Toast(error, "error");
            RefreshLater(count > 0 ? 700 : 50);
        });
    }

    /// <summary>Process ids with a sound session for an exe (waits briefly for the work queue).</summary>
    public List<int> SessionPids(string exe)
    {
        var result = new List<int>();
        _queue.Invoke(() =>
        {
            if (_enumerator == null) RebuildDevices();
            Refresh(applyRules: false, post: false);
            result = _processes.Where(p => p.Value.ExeName == exe).Select(p => p.Key).ToList();
        }, 2000);
        return result;
    }

    /// <summary>Clears all per-app choices in Windows (ours and those from Windows Settings).</summary>
    public void ResetAll()
    {
        _queue.Post(() =>
        {
            if (!EnsurePolicy())
            {
                _ctx.Toast(_policyError ?? "Per-app routing is not available.", "error");
                return;
            }
            string? error = _policy!.ClearAll();
            _applied.Clear();
            _ctx.Toast(error ?? "Every app now plays on the Windows default output.", error == null ? "success" : "error");
            RefreshLater(700);
        });
    }

    private void OnTick()
    {
        if (!_visible || _disposed) return;
        if (++_tick % RefreshEveryTicks == 0) RequestRefresh();
        if (Interlocked.Exchange(ref _peaksQueued, 1) == 1) return;
        _queue.Post(() =>
        {
            Interlocked.Exchange(ref _peaksQueued, 0);
            PostPeaks();
        });
    }

    /// <summary>One pending delayed refresh at a time; a newer request pushes it back.</summary>
    private void RefreshLater(int delayMs)
    {
        lock (_delayLock)
        {
            if (_disposed) return;
            _delayedRefresh ??= new System.Threading.Timer(_ => RequestRefresh(applyRules: true), null, Timeout.Infinite, Timeout.Infinite);
            _delayedRefresh.Change(delayMs, Timeout.Infinite);
        }
    }

    private void OnSessionCreated(object sender, IAudioSessionControl newSession)
    {
        // Windows thread: just schedule. A short delay lets the app finish setting its stream up.
        RefreshLater(250);
    }

    // ================= Work queue =================

    private bool EnsurePolicy()
    {
        if (!_policyTried)
        {
            _policyTried = true;
            _policy = AudioPolicyConfig.TryCreate(out _policyError);
        }
        return _policy != null;
    }

    private void RebuildDevices()
    {
        DisposeGroups();
        DisposeDevices();
        _error = null;
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                if (_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    using var def = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defaultId = def.ID;
                }
            }
            catch
            {
                // No default output.
            }

            foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    var manager = device.AudioSessionManager; // enumerates and registers for new-session events
                    manager.OnSessionCreated += OnSessionCreated;
                    _devices.Add(new DeviceEntry(device, device.ID, device.FriendlyName, device.ID == defaultId, manager));
                }
                catch
                {
                    device.Dispose();
                }
            }
            _devices.Sort((a, b) => b.IsDefault.CompareTo(a.IsDefault) != 0
                ? b.IsDefault.CompareTo(a.IsDefault)
                : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }
        catch (Exception ex)
        {
            _error = "Windows audio could not be opened: " + ex.Message;
        }
    }

    private void Refresh(bool applyRules, bool post)
    {
        if (_disposed) return;
        if (_enumerator == null) RebuildDevices();
        DisposeGroups();
        var seen = new HashSet<int>();

        foreach (var device in _devices)
        {
            device.Groups.Clear();
            try
            {
                device.Manager.RefreshSessions();
                var sessions = device.Manager.Sessions;
                if (sessions == null) continue;
                for (int i = 0; i < sessions.Count; i++)
                {
                    AudioSessionControl session = sessions[i];
                    if (!AddSession(device, session, seen)) session.Dispose();
                }
            }
            catch
            {
                // Device went away mid-read: the device-change event rebuilds the list.
            }
        }

        foreach (int pid in _processes.Keys.Where(p => !seen.Contains(p)).ToList()) _processes.Remove(pid);
        foreach (int pid in _applied.Keys.Where(p => !seen.Contains(p)).ToList()) _applied.Remove(pid);

        if (applyRules && ApplyRules()) RefreshLater(700);
        if (post) PostState();
    }

    private bool AddSession(DeviceEntry device, AudioSessionControl session, HashSet<int> seen)
    {
        try
        {
            if (session.State == AudioSessionState.AudioSessionStateExpired) return false;
            bool system = session.IsSystemSoundsSession;
            int pid = (int)session.GetProcessID;
            ProcessInfo? info = system ? null : GetProcess(pid);
            if (!system && info == null) return false; // The app has closed.

            string groupId = system ? "system" : info!.ExeName.Length > 0 ? info.ExeName : "pid:" + pid;
            string key = device.Id + "|" + groupId;
            if (!_groups.TryGetValue(key, out var group))
            {
                group = new AppGroup(key, device, groupId, system);
                _groups[key] = group;
                device.Groups.Add(group);
            }
            group.Sessions.Add(session);
            if (!system)
            {
                group.Pids.Add(pid);
                group.Process ??= info;
                seen.Add(pid);
            }
            if (string.IsNullOrEmpty(group.SessionName))
            {
                string name = SessionName(session);
                if (name.Length > 0) group.SessionName = name;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Applies routing rules to processes that play sound. True if anything changed.</summary>
    private bool ApplyRules()
    {
        var rules = _rules;
        if (rules.Count == 0 || _devices.Count == 0) return false;
        if (!EnsurePolicy()) return false;

        bool changed = false;
        foreach (var (pid, info) in _processes)
        {
            var rule = rules.FirstOrDefault(r => r.Exe == info.ExeName);
            if (rule == null) continue;
            if (_applied.TryGetValue(pid, out string? done) && done == rule.DeviceId) continue;
            if (!_devices.Any(d => d.Id == rule.DeviceId)) continue; // Unplugged: Windows falls back to the default anyway.

            string current = _policy!.GetDefaultEndpoint(pid);
            if (!string.Equals(current, rule.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                if (_policy.SetDefaultEndpoint(pid, rule.DeviceId) == null) changed = true;
            }
            _applied[pid] = rule.DeviceId;
        }
        return changed;
    }

    private IEnumerable<int> PidsForExe(string exe)
    {
        var pids = new HashSet<int>(_processes.Where(p => p.Value.ExeName == exe).Select(p => p.Key));
        try
        {
            // Also processes without a session yet (Discord, browsers: audio comes from a helper process).
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (process)
                {
                    if (process.Id != _selfPid) pids.Add(process.Id);
                }
            }
        }
        catch
        {
            // Listing processes is best effort.
        }
        return pids;
    }

    private ProcessInfo? GetProcess(int pid)
    {
        if (_processes.TryGetValue(pid, out var cached)) return cached;

        string path = QueryImagePath(pid);
        string name;
        if (path.Length == 0)
        {
            // Protected or gone: the name still works if the process exists.
            try
            {
                using var process = Process.GetProcessById(pid);
                name = process.ProcessName;
                path = "";
            }
            catch
            {
                return null;
            }
        }
        else
        {
            name = Path.GetFileNameWithoutExtension(path);
            try
            {
                string description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? "";
                if (description.Length is > 1 and < 60) name = description;
            }
            catch
            {
                // Keep the file name.
            }
        }

        if (pid == _selfPid) name = "MultiKey Dashboard";
        string exeName = path.Length > 0 ? Path.GetFileName(path).ToLowerInvariant()
            : name.Length > 0 ? name.ToLowerInvariant() + ".exe" : "";

        string? icon = null;
        if (path.Length > 0 && !_iconUrls.TryGetValue(path, out icon))
        {
            try { icon = _ctx.Icons.GetAutoIconUrl("launch", path); } catch { icon = null; }
            _iconUrls[path] = icon;
        }

        var info = new ProcessInfo(pid, path, exeName, name, icon);
        _processes[pid] = info;
        return info;
    }

    private void PostState()
    {
        var rules = _rules;
        var policy = _policy;
        _ctx.Post("audioplus.mixer", new
        {
            available = _enumerator != null && _error == null,
            error = _error,
            routing = new { supported = policy != null, error = _policyError },
            devices = _devices.Select(device => new
            {
                id = device.Id,
                name = device.Name,
                isDefault = device.IsDefault,
                apps = device.Groups
                    .OrderBy(g => g.System ? 1 : 0)
                    .ThenBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .Select(g => DescribeGroup(g, rules, policy))
                    .ToList()
            }).ToList()
        });
    }

    private object DescribeGroup(AppGroup g, IReadOnlyList<RouteRule> rules, AudioPolicyConfig? policy)
    {
        float volume = 1f;
        bool muted = false;
        bool active = false;
        bool first = true;
        foreach (var session in g.Sessions)
        {
            try
            {
                if (session.State == AudioSessionState.AudioSessionStateActive) active = true;
                var simple = session.SimpleAudioVolume;
                if (simple == null) continue;
                if (first)
                {
                    volume = simple.Volume;
                    muted = simple.Mute;
                    first = false;
                }
                else
                {
                    muted &= simple.Mute;
                }
            }
            catch
            {
                // Session closed while reading.
            }
        }

        string exe = g.Process?.ExeName ?? "";
        var rule = exe.Length > 0 ? rules.FirstOrDefault(r => r.Exe == exe) : null;
        string route = rule?.DeviceId ?? "";
        if (rule == null && policy != null && !g.System && g.Pids.Count > 0) route = policy.GetDefaultEndpoint(g.Pids[0]);

        return new
        {
            key = g.Key,
            name = g.DisplayName,
            exe,
            path = g.Process?.Path ?? "",
            icon = g.Process?.IconUrl,
            system = g.System,
            self = g.Pids.Contains(_selfPid),
            volume = (int)Math.Round(volume * 100),
            muted,
            active,
            streams = g.Sessions.Count,
            route,
            ruled = rule != null,
            canRoute = !g.System && exe.Length > 0 && !g.Pids.Contains(_selfPid)
        };
    }

    private void PostPeaks()
    {
        if (!_visible) return;
        var keys = new List<string>(_groups.Count);
        var values = new List<float>(_groups.Count);
        foreach (var group in _groups.Values)
        {
            float peak = 0f;
            foreach (var session in group.Sessions)
            {
                try
                {
                    var meter = session.AudioMeterInformation;
                    if (meter != null) peak = Math.Max(peak, meter.MasterPeakValue);
                }
                catch
                {
                    // Closed: the next refresh drops it.
                }
            }
            keys.Add(group.Key);
            values.Add(MathF.Round(peak, 3));
        }
        if (keys.Count > 0) _ctx.Post("audioplus.peaks", new { k = keys, v = values });
    }

    private static string SessionName(AudioSessionControl session)
    {
        try
        {
            string name = session.DisplayName ?? "";
            if (name.StartsWith('@')) name = LoadIndirectString(name);
            return name.Trim();
        }
        catch
        {
            return "";
        }
    }

    private static string LoadIndirectString(string source)
    {
        var buffer = new StringBuilder(260);
        return SHLoadIndirectString(source, buffer, (uint)buffer.Capacity, IntPtr.Zero) == 0 ? buffer.ToString() : "";
    }

    internal static string QueryImagePath(int pid)
    {
        IntPtr handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private void DisposeGroups()
    {
        foreach (var group in _groups.Values)
        {
            foreach (var session in group.Sessions)
            {
                try { session.Dispose(); } catch { }
            }
        }
        _groups.Clear();
        foreach (var device in _devices) device.Groups.Clear();
    }

    private void DisposeDevices()
    {
        foreach (var device in _devices)
        {
            try { device.Manager.OnSessionCreated -= OnSessionCreated; } catch { }
            try { device.Manager.Dispose(); } catch { }
            try { device.Device.Dispose(); } catch { }
        }
        _devices.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _visible = false;
        _timer.Dispose();
        lock (_delayLock) _delayedRefresh?.Dispose();
        _queue.Invoke(() =>
        {
            DisposeGroups();
            DisposeDevices();
            _policy?.Dispose();
            _policy = null;
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 1500);
        _queue.Dispose();
    }

    // ================= Types =================

    private sealed record ProcessInfo(int Pid, string Path, string ExeName, string Name, string? IconUrl);

    private sealed class DeviceEntry
    {
        public DeviceEntry(MMDevice device, string id, string name, bool isDefault, AudioSessionManager manager)
        {
            Device = device;
            Id = id;
            Name = name;
            IsDefault = isDefault;
            Manager = manager;
        }

        public MMDevice Device { get; }
        public string Id { get; }
        public string Name { get; }
        public bool IsDefault { get; }
        public AudioSessionManager Manager { get; }
        public List<AppGroup> Groups { get; } = new();
    }

    private sealed class AppGroup
    {
        public AppGroup(string key, DeviceEntry device, string groupId, bool system)
        {
            Key = key;
            Device = device;
            GroupId = groupId;
            System = system;
        }

        public string Key { get; }
        public DeviceEntry Device { get; }
        public string GroupId { get; }
        public bool System { get; }
        public ProcessInfo? Process { get; set; }
        public string SessionName { get; set; } = "";
        public List<AudioSessionControl> Sessions { get; } = new();
        public List<int> Pids { get; } = new();

        public string DisplayName =>
            System ? (SessionName.Length > 0 ? SessionName : "System sounds")
            : Process?.Pid == Environment.ProcessId ? "MultiKey Dashboard"
            : Process?.Name is { Length: > 0 } name ? name
            : SessionName.Length > 0 ? SessionName : GroupId;
    }

    // ================= Native =================

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder exeName, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder outBuffer, uint outBufferSize, IntPtr reserved);
}
