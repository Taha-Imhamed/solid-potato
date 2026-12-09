using System.Management;

namespace MultiKeyDashboard.Modules.Devices;

internal sealed class PrinterInfo
{
    public string Name { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool Offline { get; init; }
    public bool Paused { get; init; }
    public bool Network { get; init; }
    public bool Shared { get; init; }
    public bool Virtual { get; init; }
    /// <summary>ok, printing, offline, paused, error, warning or unknown.</summary>
    public string Level { get; init; } = "unknown";
    public string Status { get; init; } = "";
    /// <summary>Paper or toner problems the driver reports (low paper, no toner, ...).</summary>
    public List<string> Alerts { get; init; } = new();
    public string Port { get; init; } = "";
    public string Driver { get; init; } = "";
    public string Location { get; init; } = "";
    public int Jobs { get; set; }
}

internal sealed class PrintJobInfo
{
    public uint Id { get; init; }
    public string Printer { get; init; } = "";
    public string Document { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Status { get; init; } = "";
    public bool Paused { get; init; }
    public bool Error { get; init; }
    public int Pages { get; init; }
    public int PagesPrinted { get; init; }
    public long Size { get; init; }
    public DateTime? Submitted { get; init; }
}

/// <summary>
/// Printers and their queues through WMI (Win32_Printer, Win32_PrintJob). Changes (pause, resume, cancel,
/// set default, test page) are only made when the user asks from the page. Jobs owned by other users need
/// administrator rights to change; the error message says so.
/// </summary>
internal static class PrinterService
{
    private static readonly object Gate = new();

    public static (List<PrinterInfo> Printers, List<PrintJobInfo> Jobs, string? Error) Read()
    {
        lock (Gate)
        {
            var printers = new List<PrinterInfo>();
            var jobs = new List<PrintJobInfo>();
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, Default, WorkOffline, PrinterStatus, ExtendedPrinterStatus, DetectedErrorState, " +
                    "ExtendedDetectedErrorState, Network, Shared, PortName, DriverName, Location, Attributes FROM Win32_Printer"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo) printers.Add(ToPrinter(mo));
                    }
                }

                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, JobId, Document, Owner, Status, JobStatus, StatusMask, TotalPages, PagesPrinted, Size, TimeSubmitted FROM Win32_PrintJob"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo) jobs.Add(ToJob(mo));
                    }
                }
            }
            catch (Exception ex)
            {
                return (printers, jobs, "Could not read the printers: " + ex.Message);
            }

            foreach (var p in printers) p.Jobs = jobs.Count(j => j.Printer == p.Name);
            printers = printers.OrderByDescending(p => p.IsDefault).ThenBy(p => p.Virtual).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return (printers, jobs, null);
        }
    }

    // ---------- actions (UI only) ----------

    public static string? SetDefault(string printer) => InvokePrinter(printer, "SetDefaultPrinter", "make it the default");

    public static string? PrintTestPage(string printer) => InvokePrinter(printer, "PrintTestPage", "print a test page");

    public static string? PausePrinter(string printer) => InvokePrinter(printer, "Pause", "pause the printer");

    public static string? ResumePrinter(string printer) => InvokePrinter(printer, "Resume", "resume the printer");

    public static string? PauseJob(string printer, uint jobId) => InvokeJob(printer, jobId, "Pause", "pause");

    public static string? ResumeJob(string printer, uint jobId) => InvokeJob(printer, jobId, "Resume", "resume");

    /// <summary>Cancels a job (Win32_PrintJob has no Cancel method; deleting the instance cancels it).</summary>
    public static string? CancelJob(string printer, uint jobId)
    {
        lock (Gate)
        {
            try
            {
                using var job = FindJob(printer, jobId);
                if (job == null) return "That print job is no longer in the queue.";
                job.Delete();
                return null;
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
            {
                return "Access denied: the job belongs to another user (needs administrator).";
            }
            catch (Exception ex)
            {
                return "Could not cancel the job: " + ex.Message;
            }
        }
    }

    private static string? InvokePrinter(string printer, string method, string what)
    {
        lock (Gate)
        {
            try
            {
                using var mo = FindPrinter(printer);
                if (mo == null) return "That printer is not installed any more.";
                var result = mo.InvokeMethod(method, null);
                uint code = result is uint u ? u : result is int i ? (uint)i : 0;
                return code == 0 ? null : $"Could not {what} ({Win32Error(code)}).";
            }
            catch (Exception ex)
            {
                return $"Could not {what}: {ex.Message}";
            }
        }
    }

    private static string? InvokeJob(string printer, uint jobId, string method, string what)
    {
        lock (Gate)
        {
            try
            {
                using var job = FindJob(printer, jobId);
                if (job == null) return "That print job is no longer in the queue.";
                var result = job.InvokeMethod(method, null);
                uint code = result is uint u ? u : result is int i ? (uint)i : 0;
                return code == 0 ? null : $"Could not {what} the job ({Win32Error(code)}).";
            }
            catch (Exception ex)
            {
                return $"Could not {what} the job: {ex.Message}";
            }
        }
    }

    private static ManagementObject? FindPrinter(string printer)
    {
        using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_Printer WHERE Name = '{Wql(printer)}'");
        using var results = searcher.Get();
        return results.Cast<ManagementObject>().FirstOrDefault();
    }

    private static ManagementObject? FindJob(string printer, uint jobId)
    {
        // Win32_PrintJob.Name is "<printer>, <job id>".
        using var searcher = new ManagementObjectSearcher($"SELECT * FROM Win32_PrintJob WHERE JobId = {jobId}");
        using var results = searcher.Get();
        ManagementObject? match = null;
        foreach (ManagementObject mo in results)
        {
            if (match == null && PrinterOfJob(mo["Name"] as string) == printer) match = mo;
            else mo.Dispose();
        }
        return match;
    }

    private static string Wql(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");

    private static string Win32Error(uint code) => code switch
    {
        5 => "access denied, needs administrator",
        1801 => "invalid printer name",
        1722 => "the print server is unavailable",
        _ => "error " + code
    };

    // ---------- mapping ----------

    private static PrinterInfo ToPrinter(ManagementObject mo)
    {
        string name = mo["Name"] as string ?? "";
        bool offline = mo["WorkOffline"] as bool? == true;
        ushort status = ToUShort(mo["PrinterStatus"]);
        ushort ext = ToUShort(mo["ExtendedPrinterStatus"]);
        ushort error = ToUShort(mo["DetectedErrorState"]);
        ushort extError = ToUShort(mo["ExtendedDetectedErrorState"]);
        uint attributes = mo["Attributes"] is uint a ? a : 0;
        string port = mo["PortName"] as string ?? "";
        string driver = mo["DriverName"] as string ?? "";

        var alerts = new List<string>();
        string? errorText = error switch
        {
            3 => "Low paper",
            4 => "Out of paper",
            5 => "Low toner",
            6 => "Out of toner",
            7 => "Door open",
            8 => "Paper jam",
            10 => "Service requested",
            11 => "Output bin full",
            _ => null
        };
        if (errorText != null) alerts.Add(errorText);
        string? extErrorText = extError switch
        {
            9 => "Service requested",
            11 => "Paper problem",
            12 => "Cannot print page",
            13 => "Needs attention",
            14 => "Out of memory",
            _ => null
        };
        if (extErrorText != null && !alerts.Contains(extErrorText)) alerts.Add(extErrorText);

        bool paused = ext == 8;
        bool isOffline = offline || status == 7 || ext == 7 || error == 9;
        bool hasError = error is 4 or 6 or 7 or 8 or 10 || extError is 4 or 6 or 7 or 8 or 11 or 12 or 13 || ext == 9;

        string level;
        string text;
        if (isOffline) { level = "offline"; text = "Offline"; }
        else if (paused) { level = "paused"; text = "Paused"; }
        else if (hasError) { level = "error"; text = alerts.FirstOrDefault() ?? "Error"; }
        else if (status == 4 || ext == 4) { level = "printing"; text = "Printing"; }
        else if (status == 5 || ext == 5) { level = "printing"; text = "Warming up"; }
        else if (alerts.Count > 0) { level = "warning"; text = alerts[0]; }
        else if (ext == 15) { level = "ok"; text = "Power save"; }
        else { level = "ok"; text = "Ready"; }

        bool isVirtual = port.StartsWith("PORTPROMPT", StringComparison.OrdinalIgnoreCase)
            || port.Equals("nul:", StringComparison.OrdinalIgnoreCase)
            || port.StartsWith("SHRFAX", StringComparison.OrdinalIgnoreCase)
            || driver.Contains("PDF", StringComparison.OrdinalIgnoreCase)
            || driver.Contains("XPS", StringComparison.OrdinalIgnoreCase)
            || driver.Contains("OneNote", StringComparison.OrdinalIgnoreCase)
            || driver.Contains("Fax", StringComparison.OrdinalIgnoreCase);

        return new PrinterInfo
        {
            Name = name,
            IsDefault = mo["Default"] as bool? == true,
            Offline = isOffline,
            Paused = paused,
            Network = mo["Network"] as bool? == true || (attributes & 0x10) != 0,
            Shared = mo["Shared"] as bool? == true,
            Virtual = isVirtual,
            Level = level,
            Status = text,
            Alerts = alerts,
            Port = port,
            Driver = driver,
            Location = mo["Location"] as string ?? ""
        };
    }

    private static PrintJobInfo ToJob(ManagementObject mo)
    {
        uint statusMask = mo["StatusMask"] is uint m ? m : 0;
        string jobStatus = (mo["JobStatus"] as string ?? "").Trim();
        // JOB_STATUS_* bits: 1 paused, 2 error, 4 deleting, 8 spooling, 16 printing, 32 offline, 64 paper out,
        // 128 printed, 256 deleted, 512 blocked, 1024 user intervention, 2048 restart.
        string status = statusMask switch
        {
            _ when (statusMask & 4) != 0 => "Cancelling",
            _ when (statusMask & 1) != 0 => "Paused",
            _ when (statusMask & 64) != 0 => "Out of paper",
            _ when (statusMask & 32) != 0 => "Printer offline",
            _ when (statusMask & 1024) != 0 => "Needs attention",
            _ when (statusMask & 2) != 0 => "Error",
            _ when (statusMask & 16) != 0 => "Printing",
            _ when (statusMask & 8) != 0 => "Spooling",
            _ when (statusMask & 128) != 0 => "Printed",
            _ => jobStatus.Length > 0 ? jobStatus : "Waiting"
        };

        return new PrintJobInfo
        {
            Id = mo["JobId"] is uint id ? id : 0,
            Printer = PrinterOfJob(mo["Name"] as string),
            Document = mo["Document"] as string ?? "",
            Owner = mo["Owner"] as string ?? "",
            Status = status,
            Paused = (statusMask & 1) != 0,
            Error = (statusMask & (2 | 32 | 64 | 1024)) != 0,
            Pages = mo["TotalPages"] is uint pages ? (int)pages : 0,
            PagesPrinted = mo["PagesPrinted"] is uint printed ? (int)printed : 0,
            Size = mo["Size"] is uint size ? size : 0,
            Submitted = mo["TimeSubmitted"] is string time && time.Length >= 14 ? SafeDate(time) : null
        };
    }

    private static DateTime? SafeDate(string dmtf)
    {
        try { return ManagementDateTimeConverter.ToDateTime(dmtf); }
        catch { return null; }
    }

    private static string PrinterOfJob(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        int comma = name.LastIndexOf(',');
        return comma > 0 ? name[..comma].Trim() : name;
    }

    private static ushort ToUShort(object? value) => value switch
    {
        ushort u => u,
        uint u => (ushort)u,
        int i => (ushort)i,
        _ => 0
    };
}
