using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class AppUsage
{
    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; init; } = "";
    public string? Path { get; set; }
    public string? IconUrl { get; set; }
    public int Count { get; set; }
    public double Cpu { get; set; }
    public long Memory { get; set; }
    public bool Protected { get; set; }
    public bool Self { get; set; }
}

/// <summary>
/// Per-app CPU and memory, like Task Manager's Processes tab. One NtQuerySystemInformation call returns
/// every process with its CPU times and private working set, without opening each process
/// (so it also sees elevated and system processes when the app is not elevated).
/// Processes are grouped by image name ("chrome.exe" x 24 is one app).
/// </summary>
internal sealed class ProcessMonitor : IDisposable
{
    /// <summary>Never ended from the dashboard: ending them crashes or logs off Windows.</summary>
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss", "wininit", "winlogon", "lsass", "lsaiso", "smss", "services", "system", "idle",
        "system idle process", "registry", "memory compression", "secure system", "dwm", "svchost",
        "fontdrvhost", "sihost", "ntoskrnl", "wudfhost",
        // Protected anti-malware processes: Windows refuses to end them anyway.
        "msmpeng", "mpdefendercoreservice", "nissrv", "securityhealthservice", "sgrmbroker"
    };

    private readonly Func<string, string?> _iconFor;
    private Dictionary<int, (long Time, long Created)> _previous = new();
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<int, string?> _paths = new();
    private readonly Dictionary<string, (string Name, string? Icon)> _info = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _buffer = IntPtr.Zero;
    private int _bufferSize = 512 * 1024;
    private readonly int _selfPid = Environment.ProcessId;
    private readonly string _selfName = System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "MultiKeyDashboard";

    public ProcessMonitor(Func<string, string?> iconFor) => _iconFor = iconFor;

    public static bool IsCritical(string name) => Critical.Contains(StripExe(name));

    private static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>Returns apps sorted by CPU and by memory (top <paramref name="top"/> each).</summary>
    public (List<AppUsage> ByCpu, List<AppUsage> ByMemory, int Total) Sample(int top)
    {
        var raw = Query();
        double elapsed100ns = _clock.Elapsed.Ticks; // Stopwatch.Elapsed ticks are 100 ns.
        bool hasBaseline = _previous.Count > 0 && elapsed100ns > 0;
        _clock.Restart();

        var current = new Dictionary<int, (long, long)>(raw.Count);
        var groups = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
        int cores = Environment.ProcessorCount;

        foreach (var p in raw)
        {
            current[p.Pid] = (p.CpuTime, p.Created);
            if (p.Pid == 0) continue; // Idle

            double cpu = 0;
            if (hasBaseline && _previous.TryGetValue(p.Pid, out var prev) && prev.Created == p.Created)
            {
                cpu = Math.Max(0, (p.CpuTime - prev.Time) / elapsed100ns / cores * 100.0);
            }

            string key = StripExe(p.Name);
            if (!groups.TryGetValue(key, out var app))
            {
                app = new AppUsage { Key = key, Exe = p.Name, Name = key };
                groups[key] = app;
            }
            app.Count++;
            app.Cpu += cpu;
            app.Memory += p.PrivateWorkingSet;
            if (p.Pid == _selfPid) app.Self = true;
            if (app.Path == null) app.Path = PathOf(p.Pid);
        }
        _previous = current;

        // Forget paths of processes that exited.
        foreach (int pid in _paths.Keys.Where(pid => !current.ContainsKey(pid)).ToList()) _paths.Remove(pid);

        foreach (var app in groups.Values)
        {
            app.Cpu = Math.Round(Math.Min(100, app.Cpu), 1);
            app.Protected = Critical.Contains(app.Key) || app.Self || app.Key.Equals(_selfName, StringComparison.OrdinalIgnoreCase);
        }

        var byCpu = groups.Values.OrderByDescending(a => a.Cpu).ThenByDescending(a => a.Memory).Take(top).ToList();
        var byMem = groups.Values.OrderByDescending(a => a.Memory).Take(top).ToList();
        foreach (var app in byCpu.Concat(byMem).Distinct()) Describe(app);
        return (byCpu, byMem, raw.Count);
    }

    private string? PathOf(int pid)
    {
        if (pid <= 4) return null;
        if (_paths.TryGetValue(pid, out var path)) return path;
        path = SysNative.GetProcessPath(pid);
        _paths[pid] = path;
        return path;
    }

    /// <summary>Friendly name (file description) and icon, cached per exe.</summary>
    private void Describe(AppUsage app)
    {
        string cacheKey = app.Path ?? app.Key;
        if (!_info.TryGetValue(cacheKey, out var info))
        {
            string name = app.Key;
            string? icon = null;
            if (app.Path != null)
            {
                try
                {
                    string? description = FileVersionInfo.GetVersionInfo(app.Path).FileDescription?.Trim();
                    if (!string.IsNullOrEmpty(description) && description.Length <= 48) name = description;
                }
                catch { }
                icon = _iconFor(app.Path);
            }
            info = (name, icon);
            _info[cacheKey] = info;
        }
        app.Name = info.Name;
        app.IconUrl = info.Icon;
    }

    private readonly record struct RawProcess(int Pid, string Name, long CpuTime, long Created, long PrivateWorkingSet);

    private List<RawProcess> Query()
    {
        var list = new List<RawProcess>(400);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (_buffer == IntPtr.Zero) _buffer = Marshal.AllocHGlobal(_bufferSize);
            int status = SysNative.NtQuerySystemInformation(SysNative.SystemProcessInformation, _buffer, _bufferSize, out int needed);
            if (status == SysNative.STATUS_INFO_LENGTH_MISMATCH)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = Math.Max(_bufferSize * 2, needed + 64 * 1024);
                continue;
            }
            if (status != 0) return list;

            // SYSTEM_PROCESS_INFORMATION (x64 offsets).
            int offset = 0;
            while (true)
            {
                IntPtr entry = _buffer + offset;
                int next = Marshal.ReadInt32(entry, 0);
                long privateWs = Marshal.ReadInt64(entry, 8);
                long created = Marshal.ReadInt64(entry, 32);
                long user = Marshal.ReadInt64(entry, 40);
                long kernel = Marshal.ReadInt64(entry, 48);
                ushort nameBytes = (ushort)Marshal.ReadInt16(entry, 56);
                IntPtr namePtr = Marshal.ReadIntPtr(entry, 64);
                int pid = (int)Marshal.ReadIntPtr(entry, 80);
                string name = pid == 0 ? "Idle" : namePtr != IntPtr.Zero && nameBytes > 0
                    ? Marshal.PtrToStringUni(namePtr, nameBytes / 2) : "System";
                list.Add(new RawProcess(pid, name, user + kernel, created, privateWs));
                if (next == 0) break;
                offset += next;
            }
            return list;
        }
        return list;
    }

    /// <summary>Ends every process of an app. Returns (ended, failed, error).</summary>
    public (int Ended, int Failed, string? Error) EndApp(string key)
    {
        key = StripExe(key.Trim());
        if (key.Length == 0) return (0, 0, "No app given.");
        if (Critical.Contains(key)) return (0, 0, $"{key} is a critical Windows process and can't be ended.");
        if (key.Equals(_selfName, StringComparison.OrdinalIgnoreCase)) return (0, 0, "MultiKey Dashboard can't end itself here. Use Exit in the tray menu.");

        int ended = 0, failed = 0;
        string? lastError = null;
        Process[] processes;
        try { processes = Process.GetProcessesByName(key); }
        catch (Exception ex) { return (0, 0, ex.Message); }

        foreach (var process in processes)
        {
            try
            {
                if (process.Id == _selfPid || process.Id <= 4) continue;
                process.Kill();
                ended++;
            }
            catch (Exception ex)
            {
                failed++;
                lastError = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 5 }
                    ? "Access denied (it may run as administrator)."
                    : ex.Message;
            }
            finally
            {
                process.Dispose();
            }
        }
        if (ended == 0 && failed == 0) return (0, 0, "The app is no longer running.");
        return (ended, failed, lastError);
    }

    public void Dispose()
    {
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }
}
