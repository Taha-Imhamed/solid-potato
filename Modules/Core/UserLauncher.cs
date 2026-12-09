using System.Diagnostics;
using System.IO;

namespace MultiKeyDashboard;

/// <summary>
/// Starts programs, files, folders and URLs as the normal (non-admin) user.
/// The dashboard runs elevated; anything it starts directly would inherit admin
/// rights (an elevated browser or game launcher is a security and usability
/// problem). Handing the target to Explorer, which runs unelevated, avoids that.
/// Always use this instead of Process.Start for things the user opens.
/// </summary>
public static class UserLauncher
{
    /// <summary>Opens a file, folder, program, URL or shell: path for the user. Returns an error or null.</summary>
    public static string? Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return "Nothing to open.";
        target = target.Trim().Trim('"');

        try
        {
            if (!Modules.ModuleHost.Elevated || !IsExplorerRunning())
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                return null;
            }

            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = explorer,
                Arguments = "\"" + target.Replace("\"", "") + "\"",
                UseShellExecute = false
            })?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Starts a program with arguments. Explorer cannot pass arguments, so when elevated this
    /// runs the program through a one-off unelevated scheduled task; without elevation it starts directly.
    /// </summary>
    public static string? Start(string exePath, string arguments, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return Open(exePath);
        try
        {
            if (!Modules.ModuleHost.Elevated)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = arguments,
                    WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(exePath) ?? "",
                    UseShellExecute = true
                })?.Dispose();
                return null;
            }

            // runas /trustlevel:0x20000 starts the command with a standard-user token.
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "runas.exe"),
                Arguments = $"/trustlevel:0x20000 \"\\\"{exePath.Replace("\"", "")}\\\" {arguments.Replace("\"", "\\\"")}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            })?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static bool IsExplorerRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("explorer");
            bool running = processes.Length > 0;
            foreach (var p in processes) p.Dispose();
            return running;
        }
        catch
        {
            return false;
        }
    }
}
