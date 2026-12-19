using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>
/// Collects what a change does. In dry-run mode nothing runs and the steps are only listed, so every write
/// path can be tested (and previewed in the UI) without touching the system.
/// </summary>
internal sealed class ChangePlan
{
    public ChangePlan(bool dryRun) { DryRun = dryRun; }

    public bool DryRun { get; }
    public List<string> Steps { get; } = new();
    public List<string> Errors { get; } = new();

    public void Add(string step) => Steps.Add(step);
    public string? Error => Errors.Count == 0 ? null : string.Join(" ", Errors.Distinct());
}

/// <summary>Runs Windows tools we control (netsh) without a window, or just records them in dry-run mode.</summary>
internal static class SysCommand
{
    public static string NetshPath => Path.Combine(Environment.SystemDirectory, "netsh.exe");

    /// <summary>Runs netsh with the arguments. Returns null on success or the error text.</summary>
    public static string? Netsh(string arguments, ChangePlan plan, int timeoutMs = 15000)
    {
        plan.Add("netsh " + arguments);
        if (plan.DryRun) return null;
        var (code, output) = Run(NetshPath, arguments, timeoutMs);
        if (code == 0) return null;
        string error = FirstLine(output) ?? $"netsh failed (exit code {code}).";
        plan.Errors.Add(error);
        return error;
    }

    public static (int Code, string Output) Run(string exe, string arguments, int timeoutMs = 15000)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            var output = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return (-1, "Timed out.");
            }
            p.WaitForExit();
            lock (output) return (p.ExitCode, output.ToString());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    /// <summary>Quotes a netsh value (netsh has no escape for quotes, so they are removed).</summary>
    public static string Q(string value) => "\"" + value.Replace("\"", "") + "\"";

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCacheNative();

    /// <summary>Clears the Windows DNS client cache so changes apply at once.</summary>
    public static void FlushDnsCache(ChangePlan plan)
    {
        plan.Add("Flush the Windows DNS cache (ipconfig /flushdns)");
        if (plan.DryRun) return;
        try { DnsFlushResolverCacheNative(); } catch { }
    }
}
