using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace MultiKeyDashboard.Modules.SystemTools;

/// <summary>
/// Frames per second of the foreground app, the way PresentMon measures it: a real-time ETW session
/// counts DXGI and D3D9 "Present start" events per process. Needs administrator rights.
/// The session name carries this process id; sessions left behind by a crashed instance are stopped at start.
/// </summary>
internal sealed class FpsMonitor : IDisposable
{
    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const int DxgiPresentStart = 42;
    private const int DxgiPresentMpoStart = 55;
    private const int D3D9PresentStart = 1;
    private const string SessionPrefix = "MultiKeyDashboard-FPS-";

    private readonly object _lock = new();
    private ConcurrentDictionary<int, int> _counts = new();
    private readonly Stopwatch _window = Stopwatch.StartNew();
    private TraceEventSession? _session;
    private Thread? _thread;
    private volatile bool _running;

    /// <summary>off, needsAdmin, starting, running or error.</summary>
    public string Status { get; private set; } = "off";
    public string? Error { get; private set; }

    public bool IsRunning => _running;

    public void Start(bool elevated)
    {
        lock (_lock)
        {
            if (_running) return;
            if (!elevated)
            {
                Status = "needsAdmin";
                return;
            }
            _running = true;
            Status = "starting";
            Error = null;
            _thread = new Thread(Run) { IsBackground = true, Name = "SystemTools FPS (ETW)" };
            _thread.Start();
        }
    }

    private void Run()
    {
        TraceEventSession? session = null;
        try
        {
            StopStaleSessions();
            // Creating a session with an existing name stops that session first.
            session = new TraceEventSession(SessionPrefix + Environment.ProcessId) { StopOnDispose = true };
            lock (_lock)
            {
                if (!_running) return;
                _session = session;
            }

            session.EnableProvider(DxgiProvider, TraceEventLevel.Informational, ulong.MaxValue);
            session.EnableProvider(D3D9Provider, TraceEventLevel.Informational, ulong.MaxValue);
            session.Source.AllEvents += OnEvent;
            _counts = new ConcurrentDictionary<int, int>();
            _window.Restart();
            Status = "running";
            session.Source.Process(); // Blocks until the session is disposed.
        }
        catch (Exception ex)
        {
            if (_running)
            {
                Error = ex.Message;
                Status = "error";
            }
        }
        finally
        {
            lock (_lock)
            {
                try { session?.Dispose(); } catch { }
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _running = false;
                    if (Status != "error") Status = "off";
                }
            }
        }
    }

    private void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        bool present = (e.ProviderGuid == DxgiProvider && (id == DxgiPresentStart || id == DxgiPresentMpoStart))
                       || (e.ProviderGuid == D3D9Provider && id == D3D9PresentStart);
        if (!present) return;
        _counts.AddOrUpdate(e.ProcessID, 1, (_, n) => n + 1);
    }

    /// <summary>Presents per second of the foreground window's process since the last call (null if not measured).</summary>
    public (double? Fps, int Pid, string? Process) SampleForeground()
    {
        if (Status != "running") return (null, 0, null);
        double seconds = _window.Elapsed.TotalSeconds;
        var counts = Interlocked.Exchange(ref _counts, new ConcurrentDictionary<int, int>());
        _window.Restart();

        IntPtr hwnd = SysNative.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return (null, 0, null);
        SysNative.GetWindowThreadProcessId(hwnd, out int pid);
        if (pid == 0 || seconds <= 0.2) return (null, pid, null);

        string? processName = null;
        try
        {
            using var process = Process.GetProcessById(pid);
            processName = process.ProcessName;
        }
        catch { }

        if (!counts.TryGetValue(pid, out int frames)) return (0, pid, processName);
        return (Math.Round(frames / seconds), pid, processName);
    }

    private static void StopStaleSessions()
    {
        try
        {
            foreach (string name in TraceEventSession.GetActiveSessionNames())
            {
                if (!name.StartsWith(SessionPrefix, StringComparison.Ordinal)) continue;
                bool stale = true;
                if (int.TryParse(name[SessionPrefix.Length..], out int pid))
                {
                    if (pid == Environment.ProcessId)
                    {
                        stale = true; // Our own leftover from an earlier start: replace it.
                    }
                    else
                    {
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            stale = !p.ProcessName.Equals("MultiKeyDashboard", StringComparison.OrdinalIgnoreCase);
                        }
                        catch
                        {
                            stale = true; // That process is gone.
                        }
                    }
                }
                if (!stale) continue;
                try { TraceEventSession.GetActiveSession(name)?.Stop(true); } catch { }
            }
        }
        catch
        {
            // Listing sessions needs admin; Start() already checked that.
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lock)
        {
            _running = false;
            try { _session?.Dispose(); } catch { }
            _session = null;
            thread = _thread;
            _thread = null;
            if (Status != "needsAdmin") Status = "off";
        }
        thread?.Join(2000);
    }

    public void Dispose() => Stop();
}
