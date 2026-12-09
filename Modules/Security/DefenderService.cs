using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Security;

internal sealed class DefenderStatus
{
    public bool Available { get; set; }
    public string? Error { get; set; }
    public bool AntivirusEnabled { get; set; }
    public bool RealTime { get; set; }
    public bool ServiceEnabled { get; set; }
    public bool? Tamper { get; set; }
    /// <summary>Normal, Passive Mode, SxS Passive Mode, EDR Block Mode...</summary>
    public string? Mode { get; set; }
    public string? SignatureVersion { get; set; }
    public DateTime? SignatureUpdated { get; set; }
    public int? SignatureAgeDays { get; set; }
    public DateTime? QuickScanEnd { get; set; }
    public DateTime? FullScanEnd { get; set; }
    public string? ProductVersion { get; set; }
}

internal sealed class AvProduct
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public bool UpToDate { get; set; }
    public bool IsDefender { get; set; }
}

internal sealed class ThreatInfo
{
    public string Name { get; set; } = "";
    /// <summary>low, moderate, high, severe or unknown.</summary>
    public string Severity { get; set; } = "unknown";
    public DateTime? Time { get; set; }
    public string Status { get; set; } = "";
    public bool Resolved { get; set; }
    public List<string> Resources { get; set; } = new();
    public string? Process { get; set; }
    public string? User { get; set; }
}

/// <summary>Runs MpCmdRun (quick scan / definition update) and tracks the one job that may run at a time.</summary>
internal sealed class DefenderJob
{
    /// <summary>quick or update.</summary>
    public string Kind { get; init; } = "";
    public bool Running { get; set; }
    public DateTime StartedAt { get; init; }
    public DateTime? FinishedAt { get; set; }
    public int? ExitCode { get; set; }
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? Output { get; set; }
}

/// <summary>
/// Microsoft Defender status (WMI root\Microsoft\Windows\Defender), recent detections, other antivirus
/// products registered with Windows Security Center (root\SecurityCenter2), and MpCmdRun jobs.
/// </summary>
internal sealed class DefenderService : IDisposable
{
    private const string DefenderNs = @"root\Microsoft\Windows\Defender";
    private readonly object _lock = new();
    private Process? _process;
    private DefenderJob? _job;

    public DefenderJob? Job
    {
        get { lock (_lock) return _job; }
    }

    public bool IsRunning
    {
        get { lock (_lock) return _job?.Running == true; }
    }

    // ================= Status =================

    public static DefenderStatus ReadStatus()
    {
        var status = new DefenderStatus();
        try
        {
            using var searcher = new ManagementObjectSearcher(DefenderNs, "SELECT * FROM MSFT_MpComputerStatus");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    status.Available = true;
                    status.AntivirusEnabled = o["AntivirusEnabled"] is true;
                    status.RealTime = o["RealTimeProtectionEnabled"] is true;
                    status.ServiceEnabled = o["AMServiceEnabled"] is true;
                    status.Tamper = TryGet(o, "IsTamperProtected") as bool?;
                    status.Mode = TryGet(o, "AMRunningMode") as string;
                    status.SignatureVersion = o["AntivirusSignatureVersion"] as string;
                    status.SignatureUpdated = ToDate(o["AntivirusSignatureLastUpdated"]);
                    status.SignatureAgeDays = ToAge(o["AntivirusSignatureAge"]);
                    status.QuickScanEnd = ToDate(o["QuickScanEndTime"]);
                    status.FullScanEnd = ToDate(o["FullScanEndTime"]);
                    status.ProductVersion = o["AMProductVersion"] as string;
                }
                break;
            }
            if (!status.Available) status.Error = "Microsoft Defender did not report a status.";
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace || ex.ErrorCode == ManagementStatus.InvalidClass)
        {
            status.Error = "Microsoft Defender is not installed or was removed.";
        }
        catch (Exception ex)
        {
            status.Error = "Defender status could not be read: " + ex.Message;
        }
        return status;
    }

    private static object? TryGet(ManagementBaseObject o, string name)
    {
        try { return o[name]; }
        catch { return null; }
    }

    /// <summary>WMI CIM_DATETIME ("20261209155520.000000+000") or DateTime → UTC.</summary>
    private static DateTime? ToDate(object? value)
    {
        try
        {
            if (value is string s && s.Length >= 14) return ManagementDateTimeConverter.ToDateTime(s).ToUniversalTime();
            if (value is DateTime d) return d.ToUniversalTime();
        }
        catch { }
        return null;
    }

    private static int? ToAge(object? value)
    {
        try
        {
            if (value == null) return null;
            long age = Convert.ToInt64(value);
            return age is < 0 or >= 65535 ? null : (int)age;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Antivirus products registered with Windows Security Center (empty on Windows Server).</summary>
    public static List<AvProduct> ReadAvProducts()
    {
        var list = new List<AvProduct>();
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState, pathToSignedProductExe FROM AntiVirusProduct");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    uint state = o["productState"] is uint u ? u : 0;
                    string name = (o["displayName"] as string ?? "").Trim();
                    string path = o["pathToSignedProductExe"] as string ?? "";
                    list.Add(new AvProduct
                    {
                        Name = name,
                        // productState: 0x1000 = scanner on; 0x10 = definitions out of date.
                        Enabled = (state & 0x1000) != 0,
                        UpToDate = (state & 0x10) == 0,
                        IsDefender = path.StartsWith("windowsdefender:", StringComparison.OrdinalIgnoreCase)
                                     || name.Contains("Defender", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
        }
        catch
        {
            // Security Center is not available (Server SKUs): leave the list empty.
        }
        return list;
    }

    /// <summary>Detections from the last <paramref name="days"/> days, newest first.</summary>
    public static List<ThreatInfo> ReadThreats(int days)
    {
        var names = new Dictionary<long, (string Name, int Severity)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(DefenderNs, "SELECT ThreatID, ThreatName, SeverityID FROM MSFT_MpThreat");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    long id = Convert.ToInt64(o["ThreatID"] ?? 0);
                    names[id] = (o["ThreatName"] as string ?? "", Convert.ToInt32(o["SeverityID"] ?? 0));
                }
            }
        }
        catch
        {
            // Names are optional.
        }

        var list = new List<ThreatInfo>();
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-days);
            using var searcher = new ManagementObjectSearcher(DefenderNs, "SELECT * FROM MSFT_MpThreatDetection");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    var time = ToDate(o["InitialDetectionTime"]) ?? ToDate(o["LastThreatStatusChangeTime"]);
                    if (time.HasValue && time.Value < cutoff) continue;
                    long id = Convert.ToInt64(o["ThreatID"] ?? 0);
                    int statusId = Convert.ToInt32(o["ThreatStatusID"] ?? 0);
                    names.TryGetValue(id, out var info);
                    list.Add(new ThreatInfo
                    {
                        Name = string.IsNullOrEmpty(info.Name) ? $"Threat {id}" : info.Name,
                        Severity = info.Severity switch { 1 => "low", 2 => "moderate", 4 => "high", 5 => "severe", _ => "unknown" },
                        Time = time,
                        Status = StatusName(statusId),
                        Resolved = statusId is 2 or 3 or 4 or 6,
                        Resources = (o["Resources"] as string[] ?? Array.Empty<string>()).Select(CleanResource).Take(3).ToList(),
                        Process = o["ProcessName"] as string,
                        User = o["DomainUser"] as string
                    });
                }
            }
        }
        catch
        {
            // No detections class (Defender off): an empty list.
        }
        return list.OrderByDescending(t => t.Time ?? DateTime.MinValue).Take(20).ToList();
    }

    private static string StatusName(int id) => id switch
    {
        1 => "Detected",
        2 => "Cleaned",
        3 => "Quarantined",
        4 => "Removed",
        5 => "Allowed",
        6 => "Blocked",
        102 => "Quarantine failed",
        103 => "Remove failed",
        104 => "Allow failed",
        105 => "Abandoned",
        107 => "Block failed",
        _ => "Active"
    };

    /// <summary>"file:_C:\x\y.exe" → "C:\x\y.exe".</summary>
    private static string CleanResource(string r)
    {
        int i = r.IndexOf(":_", StringComparison.Ordinal);
        return i > 0 && i < 12 ? r[(i + 2)..] : r;
    }

    // ================= MpCmdRun =================

    /// <summary>MpCmdRun.exe from the current Defender platform folder, or the inbox copy.</summary>
    public static string? MpCmdRunPath()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender");
            if (key?.GetValue("InstallLocation") is string dir && dir.Length > 0)
            {
                string path = Path.Combine(dir, "MpCmdRun.exe");
                if (File.Exists(path)) return path;
            }
        }
        catch { }

        try
        {
            string platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platform))
            {
                string? newest = Directory.EnumerateDirectories(platform)
                    .Select(d => Path.Combine(d, "MpCmdRun.exe"))
                    .Where(File.Exists)
                    .OrderByDescending(p => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(p))!.Split('-')[0], out var v) ? v : new Version(0, 0))
                    .FirstOrDefault();
                if (newest != null) return newest;
            }
        }
        catch { }

        string inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(inbox) ? inbox : null;
    }

    public static string Arguments(string kind) => kind switch
    {
        "quick" => "-Scan -ScanType 1",
        "update" => "-SignatureUpdate",
        "cancel" => "-Cancel",
        _ => ""
    };

    /// <summary>
    /// Starts a quick scan or definition update. Returns an error or null; <paramref name="plan"/> is the command
    /// line. <paramref name="finished"/> runs on a background thread when the job ends.
    /// </summary>
    public string? Start(string kind, bool elevated, bool dryRun, Action<DefenderJob> finished, out string? plan)
    {
        plan = null;
        if (kind is not ("quick" or "update")) return $"Unknown Defender job \"{kind}\".";
        string? exe = MpCmdRunPath();
        if (exe == null) return "MpCmdRun.exe was not found. Is Microsoft Defender installed?";
        plan = $"\"{exe}\" {Arguments(kind)}";
        if (!elevated) return kind == "quick" ? "Starting a scan needs administrator." : "Updating definitions needs administrator.";
        if (dryRun) return null;

        lock (_lock)
        {
            if (_job?.Running == true) return _job.Kind == "quick" ? "A quick scan is already running." : "A definition update is already running.";
            var job = new DefenderJob { Kind = kind, Running = true, StartedAt = DateTime.UtcNow };
            var output = new StringBuilder();
            try
            {
                var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = Arguments(kind),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
                    },
                    EnableRaisingEvents = true
                };
                process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Exited += (_, _) =>
                {
                    int code = -1;
                    try
                    {
                        process.WaitForExit(); // Flush the redirected output.
                        code = process.ExitCode;
                    }
                    catch { }
                    string text;
                    lock (output) text = output.ToString();
                    lock (_lock)
                    {
                        job.Running = false;
                        job.FinishedAt = DateTime.UtcNow;
                        job.ExitCode = code;
                        (job.Ok, job.Message) = Describe(kind, code, text);
                        job.Output = Tail(text, 12);
                        _process = null;
                    }
                    try { process.Dispose(); } catch { }
                    try { finished(job); } catch { }
                };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                _process = process;
                _job = job;
                return null;
            }
            catch (Exception ex)
            {
                return "MpCmdRun could not start: " + ex.Message;
            }
        }
    }

    /// <summary>Asks Defender to cancel the running scan (MpCmdRun -Cancel).</summary>
    public string? Cancel(bool elevated)
    {
        if (!IsRunning) return "Nothing is running.";
        if (!elevated) return "Needs administrator.";
        string? exe = MpCmdRunPath();
        if (exe == null) return "MpCmdRun.exe was not found.";
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = Arguments("cancel"),
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(10000);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static (bool Ok, string Message) Describe(string kind, int code, string output)
    {
        string lower = output.ToLowerInvariant();
        if (kind == "update")
        {
            if (code == 0) return (true, lower.Contains("already") ? "Definitions are already up to date." : "Definitions updated.");
            return (false, $"The update failed (code 0x{code:X8}). " + LastLine(output));
        }

        if (code == 0) return (true, "Scan finished. No threats found.");
        if (code == 2 || lower.Contains("threat") && lower.Contains("found") && !lower.Contains("no threats")) return (false, "Scan finished. Threats were found: see Recent detections.");
        if (lower.Contains("cancel")) return (false, "The scan was cancelled.");
        return (false, $"The scan did not complete (code 0x{code:X8}). " + LastLine(output));
    }

    private static string LastLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("---", StringComparison.Ordinal)) ?? "";

    private static string Tail(string text, int lines) =>
        string.Join('\n', text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(lines));

    public void Dispose()
    {
        // A running scan continues inside Defender; only drop our handle to the client process.
        lock (_lock)
        {
            try { _process?.Dispose(); } catch { }
            _process = null;
        }
    }
}
