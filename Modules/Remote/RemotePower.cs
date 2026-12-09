using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Power actions for the phone and for macro keys: shut down, restart, sleep, hibernate, lock,
/// sign out, and cancel a pending one. Shutdown and restart use shutdown.exe (/s, /r with /t, /a);
/// the others call the Windows API, after an optional delay this class times itself.
/// A dry-run mode (tests only) logs instead of acting.
/// </summary>
internal sealed class RemotePower : IDisposable
{
    public static readonly string[] Actions = { "shutdown", "restart", "sleep", "hibernate", "lock", "logoff" };
    public const int MaxDelaySeconds = 3600;

    /// <summary>
    /// MKD_REMOTE_POWER_DRYRUN=1 makes power actions log instead of act. Honoured only in isolated
    /// test copies (MKD_DATA_DIR set), so the installed app can never be put into a fake mode.
    /// </summary>
    public static readonly bool DryRun = ModuleHost.IsTestInstance
        && Environment.GetEnvironmentVariable("MKD_REMOTE_POWER_DRYRUN") is "1" or "true";

    private readonly object _lock = new();
    private readonly string _logPath;
    private System.Threading.Timer? _timer;
    private string _pendingAction = "";
    private DateTime _pendingDue;
    private bool _disposed;

    public RemotePower(string dataDirectory)
    {
        _logPath = Path.Combine(dataDirectory, "remote-power.log");
    }

    /// <summary>Raised (any thread) when a pending action starts, runs or is cancelled.</summary>
    public event Action? Changed;

    /// <summary>Raised (any thread) for things worth showing on the PC: (title, message).</summary>
    public event Action<string, string>? Notice;

    public static bool HibernateAvailable
    {
        get
        {
            try { return IsPwrHibernateAllowed(); }
            catch { return false; }
        }
    }

    public object PendingPayload()
    {
        lock (_lock)
        {
            if (_pendingAction.Length == 0) return new { action = "", dueIn = 0, due = "" };
            int dueIn = Math.Max(0, (int)Math.Ceiling((_pendingDue - DateTime.UtcNow).TotalSeconds));
            return new { action = _pendingAction, dueIn, due = _pendingDue.ToString("o") };
        }
    }

    public static string Describe(string action) => action switch
    {
        "shutdown" => "Shut down",
        "restart" => "Restart",
        "sleep" => "Sleep",
        "hibernate" => "Hibernate",
        "lock" => "Lock",
        "logoff" => "Sign out",
        "cancel" => "Cancel",
        _ => action
    };

    /// <summary>Runs or schedules a power action. Returns an error or null. Safe from any thread.</summary>
    public string? Run(string action, int delaySeconds, string source)
    {
        if (_disposed) return "Stopped.";
        if (action == "cancel") return Cancel(source);
        if (!Actions.Contains(action)) return "Unknown power action.";
        if (action == "hibernate" && !HibernateAvailable) return "Hibernate is turned off on this PC.";
        delaySeconds = Math.Clamp(delaySeconds, 0, MaxDelaySeconds);

        lock (_lock)
        {
            if (_pendingAction.Length > 0)
            {
                return $"{Describe(_pendingAction)} is already scheduled. Cancel it first.";
            }
        }

        if (action is "shutdown" or "restart")
        {
            // shutdown.exe keeps the countdown itself (it survives this app closing and shows a
            // Windows warning on the PC). Note: Windows force-closes apps when /t is above 0.
            string args = (action == "shutdown" ? "/s" : "/r") + $" /t {delaySeconds} /d p:0:0 /c \"Requested from MultiKey Dashboard (phone remote)\"";
            string? error = Shutdown(args, source);
            if (error != null) return error;
            if (delaySeconds > 0) SetPending(action, delaySeconds, timer: false);
            Notice?.Invoke("MultiKey Dashboard", delaySeconds > 0
                ? $"{Describe(action)} in {FormatDelay(delaySeconds)} (from {source}). Cancel it in the dashboard or on the phone."
                : $"{Describe(action)} now (from {source}).");
            return null;
        }

        if (delaySeconds == 0) return Execute(action, source);
        SetPending(action, delaySeconds, timer: true);
        Notice?.Invoke("MultiKey Dashboard", $"{Describe(action)} in {FormatDelay(delaySeconds)} (from {source}).");
        return null;
    }

    public string? Cancel(string source)
    {
        string had;
        lock (_lock)
        {
            had = _pendingAction;
            _pendingAction = "";
            _timer?.Dispose();
            _timer = null;
        }
        // Always try to abort a Windows shutdown countdown too (it may come from somewhere else).
        string? error = Shutdown("/a", source, quietFailure: true);
        Changed?.Invoke();
        if (had.Length > 0)
        {
            Notice?.Invoke("MultiKey Dashboard", $"{Describe(had)} cancelled (from {source}).");
            return null;
        }
        return error == null ? null : "Nothing to cancel.";
    }

    private void SetPending(string action, int delaySeconds, bool timer)
    {
        lock (_lock)
        {
            _pendingAction = action;
            _pendingDue = DateTime.UtcNow.AddSeconds(delaySeconds);
            _timer?.Dispose();
            _timer = new System.Threading.Timer(_ => Due(action, timer), null, delaySeconds * 1000L, Timeout.Infinite);
        }
        Changed?.Invoke();
    }

    private void Due(string action, bool execute)
    {
        lock (_lock)
        {
            if (_pendingAction != action) return;
            _pendingAction = "";
            _timer?.Dispose();
            _timer = null;
        }
        Changed?.Invoke();
        if (execute && !_disposed) Execute(action, "timer");
    }

    private static string FormatDelay(int seconds) =>
        seconds < 60 ? $"{seconds} s" : seconds % 60 == 0 ? $"{seconds / 60} min" : $"{seconds / 60} min {seconds % 60} s";

    private string? Execute(string action, string source)
    {
        if (DryRun)
        {
            Log($"DRY RUN {action} (from {source})");
            Notice?.Invoke("MultiKey Dashboard (test)", $"Dry run: would {Describe(action).ToLowerInvariant()} now.");
            return null;
        }
        Log($"{action} (from {source})");
        try
        {
            switch (action)
            {
                case "sleep":
                case "hibernate":
                    EnableShutdownPrivilege();
                    // SetSuspendState blocks until the PC wakes up again: run it off the caller's thread.
                    bool hibernate = action == "hibernate";
                    _ = Task.Run(() => SetSuspendState(hibernate, false, false));
                    return null;
                case "lock":
                    return LockWorkStation() ? null : "Windows refused to lock (error " + Marshal.GetLastWin32Error() + ").";
                case "logoff":
                    return ExitWindowsEx(EWX_LOGOFF, SHTDN_REASON_FLAG_PLANNED) ? null : "Windows refused to sign out (error " + Marshal.GetLastWin32Error() + ").";
                default:
                    return "Unknown power action.";
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private string? Shutdown(string arguments, string source, bool quietFailure = false)
    {
        if (DryRun)
        {
            Log($"DRY RUN shutdown.exe {arguments} (from {source})");
            return null;
        }
        Log($"shutdown.exe {arguments} (from {source})");
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process == null) return "Could not start shutdown.exe.";
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000)) return "shutdown.exe did not answer.";
            if (process.ExitCode == 0) return null;
            string message = stderr.Result.Trim();
            return quietFailure ? "failed" : message.Length > 0 ? message.Split('\n')[0].Trim() : $"shutdown.exe failed ({process.ExitCode}).";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void Log(string line)
    {
        try
        {
            File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch
        {
            // Logging is best effort.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            // A sleep/lock countdown dies with the app; a shutdown.exe countdown is Windows' own and stays.
            if (_pendingAction is not ("shutdown" or "restart")) _pendingAction = "";
        }
    }

    // ---------- Native ----------

    private const uint EWX_LOGOFF = 0x00000000;
    private const uint SHTDN_REASON_FLAG_PLANNED = 0x80000000;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint PrivilegeCount; public Luid Luid; public uint Attributes; }

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool forceCritical, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrHibernateAllowed();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint flags, uint reason);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TokenPrivileges state, uint length, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>SetSuspendState needs SeShutdownPrivilege enabled in the process token.</summary>
    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token)) return;
        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return;
            var state = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }
}
