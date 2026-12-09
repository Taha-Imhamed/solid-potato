using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Core;

/// <summary>
/// App-level settings: start with Windows (as admin, without a UAC prompt, via Task
/// Scheduler) and a desktop shortcut that opens the running app without a prompt.
/// </summary>
public sealed class AppModule : IAppModule
{
    private const string LogonTask = "MultiKeyDashboard";
    private const string OpenTask = "MultiKeyDashboard (open)";
    private const string ShortcutName = "MultiKey Dashboard.lnk";

    private ModuleContext _ctx = null!;
    private Settings _settings = new();

    public string Id => "app";

    private sealed class Settings
    {
        public bool StartWithWindows { get; set; } = true;
        public bool Migrated { get; set; }
        /// <summary>Sidebar tabs the user hid (view ids).</summary>
        public List<string> HiddenViews { get; set; } = new();
    }

    private static string ExePath => Environment.ProcessPath ?? "";

    /// <summary>Where installed copies live: the setup program's folder, and the older per-user folder.</summary>
    private static readonly string[] InstallDirs =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MultiKey Dashboard"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MultiKeyDashboard")
    };

    /// <summary>Only the installed copy manages autostart, so dev builds never hijack it.</summary>
    private static bool IsInstalledCopy =>
        InstallDirs.Any(dir => ExePath.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();

        if (!context.IsElevated || !IsInstalledCopy) return;

        // Keep the scheduled tasks pointing at this exe; first run replaces the old
        // Startup-folder shortcut (Windows silently blocks admin apps started from it).
        _ = Task.Run(() =>
        {
            string? error = _settings.StartWithWindows ? InstallTasks() : null;
            if (!_settings.Migrated)
            {
                RemoveStartupFolderShortcut();
                UpdateDesktopShortcut();
                _ctx.OnUi(() =>
                {
                    _settings.Migrated = true;
                    _ctx.SaveSettings(_settings);
                });
            }
            if (error != null) _ctx.Notify("MultiKey Dashboard", "Could not set up start with Windows: " + error);
        });
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                SendSettings();
                break;
            case "setStartWithWindows":
                SetStartWithWindows(ModuleContext.GetBool(payload, "enabled"));
                break;
            case "setHiddenViews":
                var views = new List<string>();
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("views", out var list)
                    && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in list.EnumerateArray())
                    {
                        string id = item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
                        // The Dashboard and Settings tabs always stay visible.
                        if (id.Length is > 0 and <= 40 && id != "dashboard" && id != "settings" && !views.Contains(id)) views.Add(id);
                    }
                }
                _settings.HiddenViews = views;
                _ctx.SaveSettings(_settings);
                SendSettings();
                break;
            case "openDataFolder":
                UserLauncher.Open(_ctx.DataDirectory);
                break;
        }
    }

    public void OnPageReady() => SendSettings();

    private void SendSettings()
    {
        _ctx.Post("app.settings", new
        {
            startWithWindows = _settings.StartWithWindows && TaskExists(LogonTask),
            wanted = _settings.StartWithWindows,
            installed = IsInstalledCopy,
            elevated = _ctx.IsElevated,
            exePath = ExePath,
            dataDirectory = _ctx.DataDirectory,
            hiddenViews = _settings.HiddenViews ?? new List<string>(),
            version = typeof(AppModule).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"
        });
    }

    private void SetStartWithWindows(bool enabled)
    {
        if (!_ctx.IsElevated)
        {
            _ctx.Toast("Start with Windows needs the app to run as administrator.", "error");
            SendSettings();
            return;
        }

        string? error = enabled ? InstallTasks() : RemoveTask(LogonTask);
        if (error != null)
        {
            _ctx.Toast(error, "error");
        }
        else
        {
            _settings.StartWithWindows = enabled;
            _ctx.SaveSettings(_settings);
            if (enabled) RemoveStartupFolderShortcut();
            _ctx.Toast(enabled ? "MultiKey Dashboard will start with Windows." : "Start with Windows turned off.", "success");
        }
        SendSettings();
    }

    // ---------- Task Scheduler ----------

    /// <summary>
    /// Run by the setup program ("MultiKeyDashboard.exe --register-tasks", elevated): registers the
    /// sign-in task and the "open" task the Start menu and desktop shortcuts use, so the app starts
    /// with admin rights without a UAC prompt. Returns the process exit code.
    /// </summary>
    public static int RegisterForSetup(bool autostart)
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string dir = Path.GetDirectoryName(ExePath) ?? "";

        // The "open" task backs the Start menu and desktop shortcuts: always needed.
        string? error = CreateTask(OpenTask, user, "", dir, logon: false);
        if (error == null) error = autostart ? CreateTask(LogonTask, user, "--minimized", dir, logon: true) : RemoveTask(LogonTask);
        RemoveStartupFolderShortcut();

        // Remember the choice, so the app doesn't turn start-at-sign-in back on.
        try
        {
            var store = new ConfigStore();
            var config = store.Load();
            Settings settings = new();
            if (config.Modules.TryGetValue("app", out var element))
            {
                settings = element.Deserialize<Settings>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new Settings();
            }
            settings.StartWithWindows = autostart;
            config.Modules["app"] = JsonSerializer.SerializeToElement(settings, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            store.Save(config);
        }
        catch
        {
            // The tasks are what matters; the setting follows the next time it is changed.
        }
        return error == null ? 0 : 1;
    }

    private static string? InstallTasks()
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string dir = Path.GetDirectoryName(ExePath) ?? "";
        string? error = CreateTask(LogonTask, user, "--minimized", dir, logon: true);
        return error ?? CreateTask(OpenTask, user, "", dir, logon: false);
    }

    private static string? CreateTask(string name, string user, string arguments, string workingDir, bool logon)
    {
        string triggers = logon
            ? $"<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>"
            : "<Triggers />";

        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>MultiKey Dashboard{(logon ? " (start at sign-in)" : " (open from shortcut)")}</Description></RegistrationInfo>
              {triggers}
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>true</AllowHardTerminate>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(ExePath)}</Command>
                  <Arguments>{SecurityElement.Escape(arguments)}</Arguments>
                  <WorkingDirectory>{SecurityElement.Escape(workingDir)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        string file = Path.Combine(Path.GetTempPath(), $"mkd-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            var (code, output) = RunSchtasks($"/Create /TN \"{name}\" /XML \"{file}\" /F");
            return code == 0 ? null : output.Trim();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    private static string? RemoveTask(string name)
    {
        if (!TaskExists(name)) return null;
        var (code, output) = RunSchtasks($"/Delete /TN \"{name}\" /F");
        return code == 0 ? null : output.Trim();
    }

    private static bool TaskExists(string name) => RunSchtasks($"/Query /TN \"{name}\"").Code == 0;

    private static (int Code, string Output) RunSchtasks(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(10000);
            return (process.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    // ---------- Shortcuts ----------

    private static void RemoveStartupFolderShortcut()
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), ShortcutName);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Not fatal.
        }
    }

    /// <summary>Points the desktop shortcut at the on-demand task, so opening the app needs no UAC prompt.</summary>
    private static void UpdateDesktopShortcut()
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName);
            // Only migrate an existing shortcut: the setup program creates its own.
            if (!File.Exists(path)) return;
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(path);
            shortcut.TargetPath = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
            shortcut.Arguments = $"/Run /TN \"{OpenTask}\"";
            shortcut.WorkingDirectory = Path.GetDirectoryName(ExePath);
            shortcut.IconLocation = ExePath + ",0";
            shortcut.WindowStyle = 7; // Minimized: avoids a console flash.
            shortcut.Description = "Open MultiKey Dashboard";
            shortcut.Save();
        }
        catch
        {
            // The old shortcut still works (with a UAC prompt).
        }
    }

    public void Dispose() { }
}
