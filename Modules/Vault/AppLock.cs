using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>
/// App lock: watches process starts (WMI Win32_ProcessStartTrace when elevated, otherwise a 1 s Toolhelp snapshot)
/// and, for apps on the list while the vault is locked, suspends the new process (NtSuspendProcess) and asks for the
/// PIN. Correct PIN resumes it and allows that app until the vault locks again; cancel, wrong PIN or timeout kills it.
/// A deterrent only: it can be bypassed (renaming the exe, killing this app, starting the app before the watcher).
/// </summary>
internal sealed class AppLockService : IDisposable
{
    /// <summary>Never locked, whatever the list says: Windows itself, the shell, and this app.</summary>
    public static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "fontdrvhost", "dwm", "explorer", "sihost", "taskhostw", "ctfmon", "conhost", "runtimebroker", "searchhost",
        "searchindexer", "searchapp", "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "userinit",
        "logonui", "lockapp", "taskmgr", "dllhost", "wmiprvse", "audiodg", "spoolsv", "consent", "msedgewebview2",
        "securityhealthservice", "securityhealthsystray", "msmpeng", "nissrv", "smartscreen", "applicationframehost",
        "systemsettings", "werfault", "wudfhost", "dashost", "backgroundtaskhost", "cmd", "powershell", "pwsh",
        "windowsterminal", "openconsole", "rundll32", "mmc", "regedit", "msiexec", "trustedinstaller", "tiworker",
        "multikeydashboard"
    };

    private const uint PROCESS_TERMINATE = 0x0001, PROCESS_SUSPEND_RESUME = 0x0800, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000;

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder name, ref uint size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    /// <summary>A locked app waiting for its PIN: one prompt per exe name, all its new processes suspended together.</summary>
    public sealed class Pending
    {
        public string Name { get; init; } = "";
        public string? Path { get; set; }
        public List<(uint Pid, IntPtr Handle)> Processes { get; } = new();
    }

    private readonly object _lock = new();
    private readonly Func<bool> _isUnlocked;
    private readonly Func<IReadOnlyCollection<string>> _lockedNames;
    private readonly Action<Pending> _ask;
    private readonly Action<string> _notify;
    private readonly bool _elevated;
    private readonly int _selfPid = Environment.ProcessId;
    private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.OrdinalIgnoreCase);
    private ManagementEventWatcher? _wmi;
    private System.Threading.Timer? _poll;
    private HashSet<uint> _known = new();
    private bool _disposed;

    public AppLockService(bool elevated, Func<bool> isUnlocked, Func<IReadOnlyCollection<string>> lockedNames, Action<Pending> ask, Action<string> notify)
    {
        _elevated = elevated;
        _isUnlocked = isUnlocked;
        _lockedNames = lockedNames;
        _ask = ask;
        _notify = notify;
    }

    /// <summary>"wmi", "poll" or "off".</summary>
    public string Mode { get; private set; } = "off";
    public string? Error { get; private set; }

    public static string Normalize(string name)
    {
        name = System.IO.Path.GetFileName((name ?? "").Trim().Trim('"'));
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>Starts or stops watching to match the list (nothing runs while the list is empty).</summary>
    public void Update()
    {
        lock (_lock)
        {
            if (_disposed) return;
            bool want = _lockedNames().Count > 0;
            if (!want) { StopLocked(); return; }
            if (Mode != "off") return;
            Error = null;
            if (_elevated)
            {
                try
                {
                    _wmi = new ManagementEventWatcher(new WqlEventQuery("SELECT ProcessID, ParentProcessID, ProcessName FROM Win32_ProcessStartTrace"));
                    _wmi.EventArrived += OnWmiEvent;
                    _wmi.Start();
                    Mode = "wmi";
                    return;
                }
                catch (Exception ex)
                {
                    Error = "WMI process trace failed (" + ex.Message + "); checking every second instead.";
                    try { _wmi?.Dispose(); } catch { }
                    _wmi = null;
                }
            }
            _known = Snapshot().Select(p => p.Pid).ToHashSet();
            _poll = new System.Threading.Timer(_ => Poll(), null, 1000, 1000);
            Mode = "poll";
        }
    }

    private void StopLocked()
    {
        if (_wmi != null)
        {
            try { _wmi.EventArrived -= OnWmiEvent; _wmi.Stop(); } catch { }
            try { _wmi.Dispose(); } catch { }
            _wmi = null;
        }
        _poll?.Dispose();
        _poll = null;
        Mode = "off";
    }

    /// <summary>Forget the per-session allowances (called when the vault locks or Windows locks).</summary>
    public void ResetAllowed()
    {
        lock (_lock) _allowed.Clear();
    }

    public IReadOnlyCollection<string> Allowed
    {
        get { lock (_lock) return _allowed.ToList(); }
    }

    private void OnWmiEvent(object sender, EventArrivedEventArgs e)
    {
        try
        {
            uint pid = Convert.ToUInt32(e.NewEvent["ProcessID"]);
            uint parent = Convert.ToUInt32(e.NewEvent["ParentProcessID"]);
            string name = Convert.ToString(e.NewEvent["ProcessName"]) ?? "";
            OnStarted(pid, parent, name, null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("App lock WMI: " + ex.Message);
        }
    }

    private void Poll()
    {
        try
        {
            var snap = Snapshot();
            var now = new HashSet<uint>(snap.Count);
            var byPid = new Dictionary<uint, string>(snap.Count);
            foreach (var p in snap) { now.Add(p.Pid); byPid[p.Pid] = p.Name; }
            HashSet<uint> known;
            lock (_lock)
            {
                if (_poll == null) return;
                known = _known;
                _known = now;
            }
            foreach (var p in snap)
            {
                if (!known.Contains(p.Pid)) OnStarted(p.Pid, p.Parent, p.Name, byPid);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("App lock poll: " + ex.Message);
        }
    }

    private static List<(uint Pid, uint Parent, string Name)> Snapshot()
    {
        var list = new List<(uint, uint, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snap, ref entry)) return list;
            do { list.Add((entry.th32ProcessID, entry.th32ParentProcessID, entry.szExeFile)); }
            while (Process32NextW(snap, ref entry));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    private static string? NameOf(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return null; }
    }

    private static string? PathOf(IntPtr handle)
    {
        var sb = new System.Text.StringBuilder(1024);
        uint size = (uint)sb.Capacity;
        return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
    }

    private void OnStarted(uint pid, uint parentPid, string exeName, Dictionary<uint, string>? names)
    {
        string name = Normalize(exeName);
        if (name.Length == 0 || pid == 0 || pid == _selfPid || Protected.Contains(name)) return;
        if (!_lockedNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        if (_isUnlocked()) return;
        if (ProcessIdToSessionId(pid, out uint session) && session == 0) return; // Services are never touched.

        // A child of an already-running copy of the same app (browser tabs, helper processes) passes.
        string? parentName = names != null && names.TryGetValue(parentPid, out var pn) ? Normalize(pn) : NameOf(parentPid);
        Pending? newPrompt = null;
        lock (_lock)
        {
            if (_disposed || _allowed.Contains(name)) return;
            bool hasPending = _pending.TryGetValue(name, out var pending);
            if (!hasPending && parentName != null && parentName.Equals(name, StringComparison.OrdinalIgnoreCase)) return;

            IntPtr handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, pid);
            if (handle == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                _notify(code == 5
                    ? $"{name} is on the app lock list but runs as administrator; the dashboard needs administrator to pause it."
                    : $"Could not pause {name} (error {code}).");
                return;
            }
            NtSuspendProcess(handle);
            if (pending == null)
            {
                pending = new Pending { Name = name, Path = PathOf(handle) };
                _pending[name] = pending;
                newPrompt = pending;
            }
            pending.Processes.Add((pid, handle));
        }
        if (newPrompt != null) _ask(newPrompt);
    }

    /// <summary>The prompt finished: resume (and allow the app until the vault locks) or kill.</summary>
    public void Resolve(Pending pending, bool allow)
    {
        List<(uint Pid, IntPtr Handle)> processes;
        lock (_lock)
        {
            _pending.Remove(pending.Name);
            if (allow) _allowed.Add(pending.Name);
            processes = pending.Processes.ToList();
            pending.Processes.Clear();
        }
        foreach (var (_, handle) in processes)
        {
            try
            {
                if (allow) NtResumeProcess(handle);
                else TerminateProcess(handle, 1);
            }
            finally { CloseHandle(handle); }
        }
    }

    public void Dispose()
    {
        List<Pending> pending;
        lock (_lock)
        {
            _disposed = true;
            StopLocked();
            pending = _pending.Values.ToList();
        }
        // Never leave a process suspended forever when the app closes: kill what was waiting for a PIN.
        foreach (var p in pending) Resolve(p, allow: false);
    }
}
