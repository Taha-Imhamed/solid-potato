using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class ServiceEntry
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>Running, Stopped, Start Pending, Stop Pending, Paused...</summary>
    public string State { get; init; } = "";
    /// <summary>auto, delayed, manual, disabled, boot or system.</summary>
    public string StartType { get; init; } = "";
    public string Path { get; init; } = "";
    public string Account { get; init; } = "";
    public int ProcessId { get; init; }
    public bool CanStop { get; init; }
    /// <summary>Windows needs it: never stopped or disabled from here.</summary>
    public bool Protected { get; init; }
}

/// <summary>
/// Windows services: listed through WMI (Win32_Service has start type, description and path in one query),
/// changed through the Service Control Manager. Every change needs administrator, and services Windows
/// cannot run without are refused.
/// </summary>
internal static class ServiceManager
{
    /// <summary>
    /// Services the session cannot run without (stopping them hangs, logs off or crashes Windows) plus the
    /// security services. Stopping, restarting, disabling or setting them to manual is refused.
    /// </summary>
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "BrokerInfrastructure", "PlugPlay", "Power",
        "ProfSvc", "Winmgmt", "EventLog", "gpsvc", "Schedule", "SystemEventsBroker", "CoreMessagingRegistrar",
        "StateRepository", "UserManager", "TimeBrokerSvc", "nsi", "Dhcp", "Dnscache", "BFE", "mpssvc",
        "WinDefend", "WdNisSvc", "SecurityHealthService", "wscsvc", "Sense", "SgrmBroker", "KeyIso", "CryptSvc",
        "EventSystem", "SENS", "LanmanWorkstation", "Netman", "netprofm", "NlaSvc", "Wcmsvc"
    };

    public static bool IsProtected(string name) => Critical.Contains(BaseName(name));

    /// <summary>Per-user services are named "CDPUserSvc_1a2b3": match on the template name.</summary>
    private static string BaseName(string name)
    {
        int u = name.LastIndexOf('_');
        return u > 0 && name.Length - u <= 9 && name[(u + 1)..].All(Uri.IsHexDigit) ? name[..u] : name;
    }

    public static List<ServiceEntry> List()
    {
        var list = new List<ServiceEntry>();
        ManagementObjectCollection? results = null;
        ManagementObjectSearcher? searcher = null;
        try
        {
            try
            {
                searcher = new ManagementObjectSearcher(
                    "SELECT Name, DisplayName, Description, State, StartMode, DelayedAutoStart, PathName, StartName, ProcessId, AcceptStop FROM Win32_Service");
                results = searcher.Get();
                _ = results.Count; // Forces the query so an unknown property (older Windows) throws here.
            }
            catch (ManagementException)
            {
                searcher?.Dispose();
                results?.Dispose();
                searcher = new ManagementObjectSearcher(
                    "SELECT Name, DisplayName, Description, State, StartMode, PathName, StartName, ProcessId, AcceptStop FROM Win32_Service");
                results = searcher.Get();
            }

            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    string name = o["Name"] as string ?? "";
                    if (name.Length == 0) continue;
                    string mode = (o["StartMode"] as string ?? "").ToLowerInvariant();
                    bool delayed = false;
                    try { delayed = o["DelayedAutoStart"] is bool b && b; } catch { }
                    string start = mode switch
                    {
                        "auto" => delayed ? "delayed" : "auto",
                        "manual" => "manual",
                        "disabled" => "disabled",
                        "boot" => "boot",
                        "system" => "system",
                        _ => mode
                    };
                    list.Add(new ServiceEntry
                    {
                        Name = name,
                        DisplayName = (o["DisplayName"] as string)?.Trim() is { Length: > 0 } dn ? dn : name,
                        Description = (o["Description"] as string)?.Trim() ?? "",
                        State = o["State"] as string ?? "",
                        StartType = start,
                        Path = (o["PathName"] as string)?.Trim() ?? "",
                        Account = o["StartName"] as string ?? "",
                        ProcessId = o["ProcessId"] is uint pid ? (int)pid : 0,
                        CanStop = o["AcceptStop"] is bool canStop && canStop,
                        Protected = IsProtected(name)
                    });
                }
            }
        }
        finally
        {
            results?.Dispose();
            searcher?.Dispose();
        }
        return list.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Starts, stops or restarts a service ("start", "stop", "restart"). Blocks up to ~30 s while the
    /// service changes state, so call it on a background task. Returns an error or null; <paramref name="plan"/>
    /// describes what would be done (for dry runs).
    /// </summary>
    public static string? Control(string name, string op, bool elevated, bool dryRun, out string? plan)
    {
        plan = null;
        if (string.IsNullOrWhiteSpace(name)) return "No service given.";
        if (op is not ("start" or "stop" or "restart")) return $"Unknown service operation \"{op}\".";
        if (IsProtected(name) && op is "stop" or "restart")
            return $"\"{name}\" is a core Windows service and can't be stopped here.";

        plan = $"{op} service \"{name}\" via the Service Control Manager";
        if (dryRun) return elevated ? null : "Changing services needs administrator.";
        if (!elevated) return "Changing services needs administrator. The installed app runs as administrator.";

        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return "Could not open the Service Control Manager: " + LastError();
        try
        {
            IntPtr svc = OpenService(scm, name, SERVICE_START | SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return $"Could not open \"{name}\": " + LastError();
            try
            {
                if (op is "stop" or "restart")
                {
                    string? error = Stop(svc, name);
                    if (error != null) return error;
                }
                if (op is "start" or "restart")
                {
                    if (!StartService(svc, 0, null))
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (code != ERROR_SERVICE_ALREADY_RUNNING) return $"Could not start \"{name}\": " + new System.ComponentModel.Win32Exception(code).Message;
                    }
                    if (!WaitFor(svc, SERVICE_RUNNING, TimeSpan.FromSeconds(30)))
                        return $"\"{name}\" did not finish starting within 30 seconds.";
                }
                return null;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static string? Stop(IntPtr svc, string name)
    {
        if (QueryServiceStatus(svc, out var status) && status.dwCurrentState == SERVICE_STOPPED) return null;
        if (!ControlService(svc, SERVICE_CONTROL_STOP, out _))
        {
            int code = Marshal.GetLastWin32Error();
            if (code == ERROR_SERVICE_NOT_ACTIVE) return null;
            if (code == ERROR_DEPENDENT_SERVICES_RUNNING)
            {
                var deps = RunningDependents(name);
                return $"Other running services depend on \"{name}\"" + (deps.Count > 0 ? ": " + string.Join(", ", deps.Take(5)) + "." : ".") + " Stop them first.";
            }
            return $"Could not stop \"{name}\": " + new System.ComponentModel.Win32Exception(code).Message;
        }
        return WaitFor(svc, SERVICE_STOPPED, TimeSpan.FromSeconds(30)) ? null : $"\"{name}\" did not stop within 30 seconds.";
    }

    private static bool WaitFor(IntPtr svc, int state, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (!QueryServiceStatus(svc, out var status)) return false;
            if (status.dwCurrentState == state) return true;
            // A service that stops while we wait for it to start failed to start.
            if (state == SERVICE_RUNNING && status.dwCurrentState == SERVICE_STOPPED && clock.Elapsed > TimeSpan.FromSeconds(2)) return false;
            Thread.Sleep(250);
        }
        return false;
    }

    private static List<string> RunningDependents(string name)
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"ASSOCIATORS OF {{Win32_Service.Name='{name.Replace("'", "")}'}} WHERE AssocClass=Win32_DependentService Role=Antecedent");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    if (string.Equals(o["State"] as string, "Running", StringComparison.OrdinalIgnoreCase))
                        list.Add(o["DisplayName"] as string ?? o["Name"] as string ?? "");
                }
            }
        }
        catch
        {
            // Best effort: the error message just gets shorter.
        }
        return list;
    }

    /// <summary>Changes the start type: auto, delayed, manual or disabled. Returns an error or null.</summary>
    public static string? SetStartType(string name, string type, bool elevated, bool dryRun, out string? plan)
    {
        plan = null;
        if (string.IsNullOrWhiteSpace(name)) return "No service given.";
        uint startType = type switch
        {
            "auto" or "delayed" => SERVICE_AUTO_START,
            "manual" => SERVICE_DEMAND_START,
            "disabled" => SERVICE_DISABLED,
            _ => uint.MaxValue
        };
        if (startType == uint.MaxValue) return $"Unknown start type \"{type}\".";
        if (IsProtected(name) && type is "disabled" or "manual")
            return $"\"{name}\" is a core Windows service; its start type can't be lowered here.";

        plan = $"ChangeServiceConfig(\"{name}\", start = {type})" + (type is "auto" or "delayed" ? $", delayed auto-start = {(type == "delayed").ToString().ToLowerInvariant()}" : "");
        if (dryRun) return elevated ? null : "Changing services needs administrator.";
        if (!elevated) return "Changing services needs administrator. The installed app runs as administrator.";

        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return "Could not open the Service Control Manager: " + LastError();
        try
        {
            IntPtr svc = OpenService(scm, name, SERVICE_CHANGE_CONFIG | SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return $"Could not open \"{name}\": " + LastError();
            try
            {
                if (!ChangeServiceConfig(svc, SERVICE_NO_CHANGE, startType, SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                    return $"Could not change \"{name}\": " + LastError();
                if (startType == SERVICE_AUTO_START)
                {
                    var info = new SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = type == "delayed" };
                    if (!ChangeServiceConfig2(svc, SERVICE_CONFIG_DELAYED_AUTO_START_INFO, ref info))
                        return $"Start type set, but delayed start could not be changed: " + LastError();
                }
                return null;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static string LastError() => new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message;

    // ----- Service Control Manager -----

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_NO_CHANGE = 0xFFFFFFFF;
    private const uint SERVICE_AUTO_START = 0x00000002;
    private const uint SERVICE_DEMAND_START = 0x00000003;
    private const uint SERVICE_DISABLED = 0x00000004;
    private const uint SERVICE_CONFIG_DELAYED_AUTO_START_INFO = 3;
    private const int SERVICE_STOPPED = 0x00000001;
    private const int SERVICE_RUNNING = 0x00000004;
    private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_DEPENDENT_SERVICES_RUNNING = 1051;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int dwServiceType;
        public int dwCurrentState;
        public int dwControlsAccepted;
        public int dwWin32ExitCode;
        public int dwServiceSpecificExitCode;
        public int dwCheckPoint;
        public int dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_DELAYED_AUTO_START_INFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fDelayedAutostart;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")]
    private static extern IntPtr OpenService(IntPtr scm, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "StartServiceW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartService(IntPtr service, int argc, string[]? argv);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ChangeServiceConfigW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig(IntPtr service, uint serviceType, uint startType, uint errorControl,
        string? binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies, string? account, string? password, string? displayName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "ChangeServiceConfig2W")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2(IntPtr service, uint infoLevel, ref SERVICE_DELAYED_AUTO_START_INFO info);
}
