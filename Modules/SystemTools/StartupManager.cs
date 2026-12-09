using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class StartupEntry
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string? Path { get; init; }
    public string Source { get; init; } = "";
    public string Scope { get; init; } = "user";
    public bool Enabled { get; init; }
    public bool CanToggle { get; init; }
    public bool NeedsAdmin { get; init; }
    public bool IsSelf { get; init; }
    public string? Publisher { get; init; }
    public string? Note { get; init; }
    public string? IconUrl { get; set; }
}

/// <summary>
/// Startup apps from the Run keys and Startup folders, with the same enable/disable switch as Task Manager:
/// entries are never deleted, their state lives in Explorer\StartupApproved as a 12-byte value
/// (byte 0: 02 enabled, 03 disabled; bytes 4-11: FILETIME of when it was disabled).
/// </summary>
internal static class StartupManager
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string OwnTaskName = "MultiKeyDashboard";

    private sealed record Source(string Key, string Label, bool Machine, string ApprovedSubkey, string? RunKey, string? Folder);

    private static IEnumerable<Source> Sources()
    {
        yield return new Source("hkcu-run", "Registry (user)", false, "Run", RunPath, null);
        yield return new Source("hklm-run", "Registry (all users)", true, "Run", RunPath, null);
        yield return new Source("hklm-run32", "Registry (all users, 32-bit)", true, "Run32", Run32Path, null);
        yield return new Source("user-folder", "Startup folder (user)", false, "StartupFolder", null,
            Environment.GetFolderPath(Environment.SpecialFolder.Startup));
        yield return new Source("common-folder", "Startup folder (all users)", true, "StartupFolder", null,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
    }

    private static RegistryKey Hive(bool machine) =>
        RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);

    public static List<StartupEntry> List(bool elevated)
    {
        var list = new List<StartupEntry>();
        string self = Environment.ProcessPath ?? "";

        foreach (var source in Sources())
        {
            try
            {
                using var hive = Hive(source.Machine);
                using var approved = hive.OpenSubKey(ApprovedRoot + source.ApprovedSubkey);

                if (source.RunKey != null)
                {
                    using var run = hive.OpenSubKey(source.RunKey);
                    if (run == null) continue;
                    foreach (string name in run.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        string command = run.GetValue(name)?.ToString() ?? "";
                        list.Add(MakeEntry(source, name, name, command, ExtractExe(command), approved, elevated, self));
                    }
                }
                else if (!string.IsNullOrEmpty(source.Folder) && Directory.Exists(source.Folder))
                {
                    foreach (string file in Directory.EnumerateFiles(source.Folder))
                    {
                        string fileName = System.IO.Path.GetFileName(file);
                        if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        var attributes = File.GetAttributes(file);
                        if ((attributes & FileAttributes.Hidden) != 0) continue;
                        string target = file;
                        string command = file;
                        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                        {
                            var (t, args) = ResolveShortcut(file);
                            if (!string.IsNullOrEmpty(t))
                            {
                                target = t;
                                command = string.IsNullOrEmpty(args) ? $"\"{t}\"" : $"\"{t}\" {args}";
                            }
                        }
                        list.Add(MakeEntry(source, fileName, System.IO.Path.GetFileNameWithoutExtension(fileName), command, target, approved, elevated, self));
                    }
                }
            }
            catch
            {
                // One unreadable source must not hide the others.
            }
        }

        // The app's own logon task (created by Settings → Start with Windows) is shown but never toggled here.
        if (TaskExists(OwnTaskName))
        {
            list.Add(new StartupEntry
            {
                Id = "task|" + OwnTaskName,
                Name = "MultiKey Dashboard",
                Command = "Scheduled task \"" + OwnTaskName + "\"",
                Path = self,
                Source = "Scheduled task",
                Scope = "user",
                Enabled = true,
                CanToggle = false,
                IsSelf = true,
                Note = "Managed in Settings → Start with Windows"
            });
        }

        return list.OrderBy(e => e.IsSelf ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static StartupEntry MakeEntry(Source source, string valueName, string displayName, string command, string? exe,
        RegistryKey? approved, bool elevated, string self)
    {
        bool enabled = IsEnabled(approved?.GetValue(valueName) as byte[]);
        bool isSelf = false;
        try
        {
            // This exe, or another copy of the app (the installed one's old Startup-folder shortcut).
            isSelf = !string.IsNullOrEmpty(exe)
                     && (string.Equals(System.IO.Path.GetFullPath(exe), self, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(System.IO.Path.GetFileName(exe), "MultiKeyDashboard.exe", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // Not a valid path: not us.
        }
        bool needsAdmin = source.Machine && !elevated;
        string? publisher = null;
        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
        {
            try { publisher = FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim(); } catch { }
        }

        return new StartupEntry
        {
            Id = source.Key + "|" + valueName,
            Name = displayName,
            Command = command,
            Path = exe,
            Source = source.Label,
            Scope = source.Machine ? "machine" : "user",
            Enabled = enabled,
            CanToggle = !isSelf && !needsAdmin,
            NeedsAdmin = needsAdmin,
            IsSelf = isSelf,
            Publisher = string.IsNullOrEmpty(publisher) ? null : publisher,
            Note = isSelf ? "MultiKey Dashboard · managed in Settings → Start with Windows" : null
        };
    }

    /// <summary>Missing value = enabled. Otherwise an even first byte (02, 06) is enabled, odd (03, 07) disabled.</summary>
    private static bool IsEnabled(byte[]? data) => data == null || data.Length == 0 || (data[0] & 1) == 0;

    /// <summary>Enables or disables an entry. Returns an error or null.</summary>
    public static string? SetEnabled(string id, bool enabled, bool elevated, bool dryRun, out string? plan)
    {
        plan = null;
        int bar = id.IndexOf('|');
        if (bar <= 0) return "Unknown startup entry.";
        string sourceKey = id[..bar];
        string valueName = id[(bar + 1)..];
        var source = Sources().FirstOrDefault(s => s.Key == sourceKey);
        if (source == null) return "This startup entry can't be changed here.";
        if (source.Machine && !elevated) return "Changing startup apps for all users needs administrator.";

        // Make sure the entry still exists and isn't the dashboard itself.
        var entry = List(elevated).FirstOrDefault(e => e.Id == id);
        if (entry == null) return "This startup entry no longer exists.";
        if (entry.IsSelf) return "MultiKey Dashboard's own startup is managed in Settings.";

        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);

        string path = (source.Machine ? @"HKLM\" : @"HKCU\") + ApprovedRoot + source.ApprovedSubkey;
        plan = $"{path} \"{valueName}\" = {BitConverter.ToString(data).Replace('-', ' ')}";
        if (dryRun) return null;

        try
        {
            using var hive = Hive(source.Machine);
            using var key = hive.CreateSubKey(ApprovedRoot + source.ApprovedSubkey, true);
            key.SetValue(valueName, data, RegistryValueKind.Binary);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return "Access denied. Run the app as administrator to change this entry.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Gets the program path from a Run command line ("C:\x y\a.exe" -arg, or C:\x\a.exe -arg).</summary>
    public static string? ExtractExe(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : cmd.Trim('"');
        }

        // Unquoted: try growing prefixes until one is an existing file (paths with spaces).
        string[] parts = cmd.Split(' ');
        for (int i = 1; i <= parts.Length; i++)
        {
            string candidate = string.Join(' ', parts, 0, i);
            if (File.Exists(candidate)) return candidate;
            if (!candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate + ".exe")) return candidate + ".exe";
        }

        string first = parts[0];
        if (!first.Contains('\\'))
        {
            // rundll32.exe, ctfmon... resolve against System32.
            string sys = System.IO.Path.Combine(Environment.SystemDirectory, first);
            if (File.Exists(sys)) return sys;
            if (File.Exists(sys + ".exe")) return sys + ".exe";
        }
        return first;
    }

    private static (string? Target, string? Arguments) ResolveShortcut(string lnk)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return (null, null);
            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                dynamic shortcut = shell.CreateShortcut(lnk);
                string target = shortcut.TargetPath ?? "";
                string args = shortcut.Arguments ?? "";
                return (string.IsNullOrEmpty(target) ? null : target, args);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
        catch
        {
            return (null, null);
        }
    }

    private static bool TaskExists(string name)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = System.IO.Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                Arguments = $"/Query /TN \"{name}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit(5000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Opens Explorer with the entry's file selected (or its folder).</summary>
    public static string? OpenLocation(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "The program's location is unknown.";
        string? folder = File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : Directory.Exists(path) ? path : null;
        return folder == null ? "The program file no longer exists." : UserLauncher.Open(folder);
    }
}
