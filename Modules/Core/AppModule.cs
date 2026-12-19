using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace MultiKeyDashboard.Modules.Core;

/// <summary>
/// App-level settings: start with Windows (as admin, without a UAC prompt, via Task
/// Scheduler), a desktop shortcut that opens the running app without a prompt, the theme,
/// hidden tabs, the first-run setup wizard, the command palette shortcut and performance
/// (modules turned off, lazy loading, pausing background work while hidden).
/// </summary>
public sealed class AppModule : IAppModule
{
    private const string LogonTask = "MultiKeyDashboard";
    private const string OpenTask = "MultiKeyDashboard (open)";
    private const string ShortcutName = "MultiKey Dashboard.lnk";

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private PaletteHotkey? _hotkey;
    private string? _hotkeyError;
    private bool _paletteWanted;
    private double? _pageReadyMs;
    private readonly Dictionary<string, double> _pageMarks = new();

    public string Id => "app";

    private sealed class Settings
    {
        public bool StartWithWindows { get; set; } = true;
        public bool Migrated { get; set; }
        /// <summary>Sidebar tabs the user hid (view ids).</summary>
        public List<string> HiddenViews { get; set; } = new();
        /// <summary>Colour theme: "light" (default), "dark" or "system" (follows Windows).</summary>
        public string Theme { get; set; } = "light";
        /// <summary>The first-run setup wizard was finished or skipped.</summary>
        public bool WizardDone { get; set; }
        /// <summary>Modules the user turned off: not started at all (Settings > Performance).</summary>
        public List<string> DisabledModules { get; set; } = new();
        /// <summary>Load a tab's page script only when the tab is first opened.</summary>
        public bool LazyLoad { get; set; } = true;
        /// <summary>Ask modules to slow down background polling while the window is hidden.</summary>
        public bool PauseWhenHidden { get; set; }
        /// <summary>Optional system-wide shortcut that opens the window with the command palette.</summary>
        public bool PaletteHotkeyEnabled { get; set; }
        public string PaletteHotkey { get; set; } = "Ctrl+Alt+K";
    }

    private static string NormalizeTheme(string? theme) => theme is "dark" or "system" ? theme : "light";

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
        _settings.Theme = NormalizeTheme(_settings.Theme);
        // The window and its loading screen match the theme before the page has loaded.
        context.OnUi(ApplyNativeTheme);

        context.Host.LazyLoad = _settings.LazyLoad;
        context.Host.PauseBackgroundWhenHidden = _settings.PauseWhenHidden;
        context.AddTrayMenuItem("Search\u2026", () => OpenPalette());
        // The window handle exists once the constructor has finished: register after it.
        context.Dispatcher.BeginInvoke(ApplyPaletteHotkey, System.Windows.Threading.DispatcherPriority.Background);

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
            case "setTheme":
                string theme = NormalizeTheme(ModuleContext.GetString(payload, "theme"));
                if (theme != _settings.Theme)
                {
                    _settings.Theme = theme;
                    _ctx.SaveSettings(_settings);
                    ApplyNativeTheme();
                }
                SendSettings();
                break;
            case "openDataFolder":
                UserLauncher.Open(_ctx.DataDirectory);
                break;
            case "setWizardDone":
                _settings.WizardDone = ModuleContext.GetBool(payload, "done");
                _ctx.SaveSettings(_settings);
                SendSettings();
                break;
            case "setModuleEnabled":
                SetModulesEnabled(new[] { (ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "enabled")) });
                break;
            case "setModulesEnabled":
                // { modules: { id: true|false, ... } } (the setup wizard's tab presets).
                var changes = new List<(string, bool)>();
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("modules", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var entry in map.EnumerateObject()) changes.Add((entry.Name, entry.Value.ValueKind == JsonValueKind.True));
                }
                SetModulesEnabled(changes);
                break;
            case "getModules":
                SendModules();
                break;
            case "setLazyLoad":
                _settings.LazyLoad = ModuleContext.GetBool(payload, "enabled");
                _ctx.Host.LazyLoad = _settings.LazyLoad;
                _ctx.SaveSettings(_settings);
                SendSettings();
                break;
            case "setPauseWhenHidden":
                _settings.PauseWhenHidden = ModuleContext.GetBool(payload, "enabled");
                _ctx.Host.PauseBackgroundWhenHidden = _settings.PauseWhenHidden;
                _ctx.SaveSettings(_settings);
                SendSettings();
                break;
            case "setPaletteHotkey":
                SetPaletteHotkey(ModuleContext.GetBool(payload, "enabled"), ModuleContext.GetString(payload, "keys"));
                break;
            case "perfMark":
                string mark = ModuleContext.GetString(payload, "name");
                if (mark.Length is > 0 and <= 40) _pageMarks[mark] = Math.Round(ModuleContext.GetDouble(payload, "ms"), 1);
                break;
            case "restart":
                Restart();
                break;
        }
    }

    public void OnPageReady()
    {
        // Time from process start to the page being ready (the first load only).
        _pageReadyMs ??= Math.Round((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds);
        SendSettings();
        if (_paletteWanted)
        {
            _paletteWanted = false;
            _ctx.Post("app.openPalette", new { });
        }
    }

    // ---------- Command palette: tray item and optional global shortcut ----------

    /// <summary>Shows the window with the command palette open (tray "Search…", global shortcut).</summary>
    private void OpenPalette()
    {
        _ctx.ShowDashboard();
        // The page loads on the first Show(): if it is not ready yet, open the palette when it is.
        if (_ctx.Host.PageIsReady) _ctx.Post("app.openPalette", new { });
        else _paletteWanted = true;
    }

    private void ApplyPaletteHotkey()
    {
        _hotkeyError = null;
        if (!_settings.PaletteHotkeyEnabled)
        {
            _hotkey?.Unregister();
            return;
        }
        try
        {
            if (_hotkey == null)
            {
                _hotkey = new PaletteHotkey();
                _hotkey.Pressed += OpenPalette;
            }
            _hotkeyError = _hotkey.Register(_settings.PaletteHotkey);
        }
        catch (Exception ex)
        {
            _hotkeyError = ex.Message;
        }
    }

    private void SetPaletteHotkey(bool enabled, string keys)
    {
        if (!string.IsNullOrWhiteSpace(keys))
        {
            if (!PaletteHotkey.TryParse(keys, out _, out _, out string normalized, out string? parseError))
            {
                _ctx.Toast(parseError ?? "That shortcut can't be used.", "error");
                SendSettings();
                return;
            }
            _settings.PaletteHotkey = normalized;
        }
        _settings.PaletteHotkeyEnabled = enabled;
        ApplyPaletteHotkey();
        if (enabled && _hotkeyError != null) _ctx.Toast(_hotkeyError, "error");
        _ctx.SaveSettings(_settings);
        SendSettings();
    }

    // ---------- Performance: modules on/off, memory ----------

    private void SetModulesEnabled(IEnumerable<(string Id, bool Enabled)> changes)
    {
        var errors = new List<string>();
        foreach (var (id, enabled) in changes)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            string? error = _ctx.Host.SetModuleEnabled(id, enabled);
            if (error != null) errors.Add(error);
        }
        _settings.DisabledModules = _ctx.Host.DisabledModules.OrderBy(x => x, StringComparer.Ordinal).ToList();
        _ctx.SaveSettings(_settings);
        if (errors.Count > 0) _ctx.Toast(string.Join(" ", errors), "error");
        SendSettings();
        SendModules();
    }

    private void SendModules()
    {
        var process = Process.GetCurrentProcess();
        process.Refresh();
        long webViewBytes = 0;
        int webViewProcesses = 0;
        try
        {
            if (_ctx.MainWindow is MultiKeyDashboard.MainWindow window && window.WebView.CoreWebView2 is { } core)
            {
                foreach (var info in core.Environment.GetProcessInfos())
                {
                    try
                    {
                        using var child = Process.GetProcessById(info.ProcessId);
                        webViewBytes += child.WorkingSet64;
                        webViewProcesses++;
                    }
                    catch
                    {
                        // The process ended meanwhile.
                    }
                }
            }
        }
        catch
        {
            // Memory figures are hints only.
        }

        _ctx.Post("app.modules", new
        {
            modules = _ctx.Host.ModuleList.Select(m => new
            {
                id = m.Id,
                state = m.State,
                locked = m.Locked,
                startMs = m.StartMs,
                startAllocBytes = m.StartAllocBytes,
                error = m.Error
            }),
            memory = new
            {
                appWorkingSet = process.WorkingSet64,
                appPrivate = process.PrivateMemorySize64,
                managed = GC.GetTotalMemory(false),
                webView = webViewBytes,
                webViewProcesses
            },
            startup = new
            {
                pageReadyMs = _pageReadyMs,
                marks = _pageMarks
            },
            windowVisible = _ctx.IsWindowVisible,
            throttling = _ctx.ShouldThrottle
        });
    }

    /// <summary>Starts a new copy once this one has exited (it holds the single-instance lock), then exits.</summary>
    private void Restart()
    {
        try
        {
            int pid = Environment.ProcessId;
            string exe = ExePath;
            // PowerShell waits for this process to end, then starts the app again with the same rights
            // and environment (a test copy keeps its MKD_DATA_DIR).
            string command = $"Wait-Process -Id {pid} -Timeout 30 -ErrorAction SilentlyContinue; Start-Process -FilePath '{exe.Replace("'", "''")}'";
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -Command \"" + command + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
            });
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not restart: " + ex.Message, "error");
            return;
        }
        _ctx.OnUi(() =>
        {
            if (_ctx.Host.ExitApp != null) _ctx.Host.ExitApp();
            else System.Windows.Application.Current.Shutdown();
        });
    }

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
            theme = _settings.Theme,
            wizardDone = _settings.WizardDone,
            deviceCount = _ctx.Config.Devices.Count,
            disabledModules = _ctx.Host.DisabledModules,
            lockedModules = ModuleHost.LockedModules,
            lazyLoad = _settings.LazyLoad,
            pauseWhenHidden = _settings.PauseWhenHidden,
            paletteHotkey = new
            {
                enabled = _settings.PaletteHotkeyEnabled,
                keys = _settings.PaletteHotkey,
                registered = _hotkey?.Current != null,
                error = _hotkeyError
            },
            testInstance = ModuleHost.IsTestInstance,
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

    // ---------- Theme ----------

    /// <summary>True when the saved theme shows dark ("system" follows the Windows app theme).</summary>
    private bool IsDarkTheme()
    {
        if (_settings.Theme == "dark") return true;
        if (_settings.Theme != "system") return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Colours the native window, the WebView's blank background and the loading screen.</summary>
    private void ApplyNativeTheme()
    {
        try
        {
            bool dark = IsDarkTheme();
            var background = dark ? MediaColor.FromRgb(0x0A, 0x0A, 0x0A) : MediaColor.FromRgb(0xF9, 0xFA, 0xFB);
            var title = dark ? MediaColor.FromRgb(0xA1, 0xA1, 0xA1) : MediaColor.FromRgb(0x4B, 0x55, 0x63);
            var subtitle = dark ? MediaColor.FromRgb(0x73, 0x73, 0x73) : MediaColor.FromRgb(0x6B, 0x72, 0x80);
            if (_ctx.MainWindow is not MultiKeyDashboard.MainWindow window) return;
            window.Background = new SolidColorBrush(background);
            window.WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.R, background.G, background.B);
            window.LoadingOverlay.Background = new SolidColorBrush(background);
            if (window.LoadingOverlay.Child is System.Windows.Controls.Panel panel)
            {
                int i = 0;
                foreach (var child in panel.Children)
                {
                    if (child is System.Windows.Controls.TextBlock text) text.Foreground = new SolidColorBrush(i++ == 0 ? title : subtitle);
                }
            }
        }
        catch
        {
            // Cosmetic only.
        }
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

    public void Dispose()
    {
        _hotkey?.Dispose();
        _hotkey = null;
    }
}
