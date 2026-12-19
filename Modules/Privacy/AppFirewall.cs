using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiKeyDashboard.Modules.Privacy;

internal sealed class BlockedApp
{
    public string Rule { get; init; } = "";
    public string Program { get; init; } = "";
    public string Name { get; init; } = "";
    public bool Enabled { get; init; }
    public bool Exists { get; init; }
}

internal sealed class RunningApp
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public int Count { get; init; }
}

/// <summary>
/// Blocks programs from the internet with outbound Windows Firewall rules named "MultiKey Block: &lt;name&gt;".
/// Rules are read through the firewall COM API (works without admin) and changed with netsh (admin).
/// </summary>
internal static class AppFirewall
{
    public const string Prefix = "MultiKey Block: ";

    public static List<BlockedApp> List(out string? error)
    {
        error = null;
        var list = new List<BlockedApp>();
        object? policy = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) { error = "Windows Firewall is not available."; return list; }
            policy = Activator.CreateInstance(type);
            dynamic rules = ((dynamic)policy!).Rules;
            foreach (dynamic rule in rules)
            {
                try
                {
                    string name = rule.Name ?? "";
                    if (!name.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                    string program = rule.ApplicationName ?? "";
                    list.Add(new BlockedApp
                    {
                        Rule = name,
                        Program = program,
                        Name = name[Prefix.Length..],
                        Enabled = rule.Enabled,
                        Exists = program.Length > 0 && File.Exists(program)
                    });
                }
                finally
                {
                    Marshal.FinalReleaseComObject(rule);
                }
            }
            Marshal.FinalReleaseComObject(rules);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            if (policy != null) try { Marshal.FinalReleaseComObject(policy); } catch { }
        }
        // One rule per program (several identical rules would show twice).
        return list.GroupBy(r => r.Program.ToLowerInvariant() + "|" + r.Rule).Select(g => g.First()).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string DisplayName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string? desc = info.FileDescription?.Trim();
            if (!string.IsNullOrEmpty(desc) && desc.Length <= 48) return desc;
        }
        catch { }
        return Path.GetFileNameWithoutExtension(path);
    }

    public static void Block(string path, ChangePlan plan)
    {
        path = (path ?? "").Trim().Trim('"');
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path)) { plan.Errors.Add("Choose a program (.exe)."); return; }
        if (!File.Exists(path)) { plan.Errors.Add("That program does not exist."); return; }
        if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) { plan.Errors.Add("MultiKey Dashboard cannot block itself."); return; }
        var existing = List(out _);
        if (existing.Any(r => string.Equals(r.Program, path, StringComparison.OrdinalIgnoreCase))) { plan.Errors.Add("That program is already blocked."); return; }

        string baseName = Path.GetFileNameWithoutExtension(path).Replace("\"", "");
        string rule = Prefix + baseName;
        for (int i = 2; existing.Any(r => r.Rule == rule); i++) rule = $"{Prefix}{baseName} ({i})";
        SysCommand.Netsh($"advfirewall firewall add rule name={SysCommand.Q(rule)} dir=out action=block program={SysCommand.Q(path)} enable=yes profile=any", plan);
    }

    public static void Unblock(string rule, string program, ChangePlan plan)
    {
        if (!rule.StartsWith(Prefix, StringComparison.Ordinal)) { plan.Errors.Add("Only MultiKey rules can be removed here."); return; }
        string args = $"advfirewall firewall delete rule name={SysCommand.Q(rule)}";
        if (!string.IsNullOrEmpty(program)) args += $" program={SysCommand.Q(program)}";
        SysCommand.Netsh(args, plan);
    }

    // ================= Running programs =================

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint ProcessQueryLimitedInformation = 0x1000;

    /// <summary>Programs running now, one entry per executable, excluding Windows' own system processes.</summary>
    public static List<RunningApp> Running()
    {
        var byPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        int self = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.Id == self) continue;
                var h = OpenProcess(ProcessQueryLimitedInformation, false, p.Id);
                if (h == IntPtr.Zero) continue;
                try
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (!QueryFullProcessImageName(h, 0, sb, ref size)) continue;
                    string path = sb.ToString();
                    if (path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    byPath[path] = byPath.TryGetValue(path, out int c) ? c + 1 : 1;
                }
                finally
                {
                    CloseHandle(h);
                }
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }
        return byPath.Select(kv => new RunningApp { Path = kv.Key, Name = DisplayName(kv.Key), Count = kv.Value })
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
