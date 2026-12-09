using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Games;

internal sealed record PowerScheme(string Guid, string Name, bool Active);

/// <summary>
/// Game mode: closes chosen background apps, switches to a high-performance power plan and silences
/// notifications; turning it off restores the previous plan and notification setting. Optionally it
/// follows detected games (WMI process start/stop traces, administrator only).
/// </summary>
internal sealed class GameModeService : IDisposable
{
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string UltimatePerformance = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string NotificationsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string ToastsValue = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";
    private static readonly Regex GuidPattern = new(@"([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\s+\((.+?)\)(\s*\*)?", RegexOptions.IgnoreCase);

    private readonly ModuleContext _ctx;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private readonly object _lock = new();
    private ManagementEventWatcher? _startWatcher;
    private ManagementEventWatcher? _stopWatcher;
    private readonly HashSet<int> _gamePids = new();
    private CancellationTokenSource? _offDelay;

    /// <summary>Raised (any thread) after Game mode turned on or off.</summary>
    public event Action? Changed;

    public GameModeService(ModuleContext ctx, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _settings = settings;
        _save = save;
    }

    public bool Busy { get; private set; }

    public string? WatcherError { get; private set; }

    public bool Watching => _startWatcher != null;

    // ---------- On / off ----------

    /// <summary>Turns Game mode on in the background. Returns immediately.</summary>
    public void TurnOn(string reason, string? gameId = null)
    {
        lock (_lock)
        {
            if (Busy || _settings().GameModeState.Active) return;
            Busy = true;
        }
        _ = Task.Run(() =>
        {
            var summary = new List<string>();
            try
            {
                var options = _settings().GameMode;
                var state = new GameModeState
                {
                    Active = true,
                    Since = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Reason = reason,
                    AutoGameId = gameId
                };

                // 1. Power plan (remember the current one).
                if (options.PowerPlan != "none")
                {
                    var schemes = ListSchemes();
                    string? current = schemes.FirstOrDefault(s => s.Active)?.Guid;
                    string? target = ResolveTargetScheme(options.PowerPlan, schemes);
                    if (target != null && current != null && !target.Equals(current, StringComparison.OrdinalIgnoreCase))
                    {
                        if (RunPowercfg($"/setactive {target}").Code == 0)
                        {
                            state.PreviousScheme = current;
                            state.AppliedScheme = target;
                            summary.Add("power plan: " + (schemes.FirstOrDefault(s => s.Guid == target)?.Name ?? "High performance"));
                        }
                    }
                    else if (target == null)
                    {
                        summary.Add("no high-performance power plan on this PC");
                    }
                }

                // 2. Notifications (remember the previous value, or that there was none).
                if (options.SilenceNotifications)
                {
                    try
                    {
                        using var key = Registry.CurrentUser.CreateSubKey(NotificationsKey, writable: true);
                        object? previous = key.GetValue(ToastsValue);
                        state.PreviousToasts = previous is int i ? i : null;
                        key.SetValue(ToastsValue, 0, RegistryValueKind.DWord);
                        state.ToastsChanged = true;
                        BroadcastSettingChange();
                        summary.Add("notifications off");
                    }
                    catch (Exception ex)
                    {
                        summary.Add("could not silence notifications (" + ex.Message + ")");
                    }
                }

                // Save before closing apps, so a crash in between can still be undone.
                _ctx.OnUi(() =>
                {
                    _settings().GameModeState = state;
                    _save();
                });

                // 3. Close background apps: polite first, kill after 5 s only when allowed.
                var closed = CloseApps(options.CloseApps, options.ForceClose);
                if (closed.Count > 0)
                {
                    summary.Add("closed " + string.Join(", ", closed));
                    _ctx.OnUi(() =>
                    {
                        _settings().GameModeState.ClosedApps = closed;
                        _save();
                    });
                }
            }
            finally
            {
                Busy = false;
            }

            _ctx.Notify("Game mode on", summary.Count > 0 ? Capitalize(string.Join(" · ", summary)) + "." : "Ready to play.");
            Changed?.Invoke();
        });
    }

    /// <summary>Turns Game mode off and restores what it changed.</summary>
    public void TurnOff(bool notify = true)
    {
        lock (_lock)
        {
            if (Busy || !_settings().GameModeState.Active) return;
            Busy = true;
        }
        _offDelay?.Cancel();
        var state = _settings().GameModeState;
        _ = Task.Run(() =>
        {
            var summary = new List<string>();
            try
            {
                if (state.PreviousScheme != null)
                {
                    // Only switch back if the user didn't pick another plan meanwhile.
                    string? current = ListSchemes().FirstOrDefault(s => s.Active)?.Guid;
                    if (current == null || state.AppliedScheme == null || current.Equals(state.AppliedScheme, StringComparison.OrdinalIgnoreCase))
                    {
                        if (RunPowercfg($"/setactive {state.PreviousScheme}").Code == 0) summary.Add("power plan restored");
                    }
                }

                if (state.ToastsChanged)
                {
                    try
                    {
                        using var key = Registry.CurrentUser.CreateSubKey(NotificationsKey, writable: true);
                        if (state.PreviousToasts is int previous) key.SetValue(ToastsValue, previous, RegistryValueKind.DWord);
                        else key.DeleteValue(ToastsValue, throwOnMissingValue: false);
                        BroadcastSettingChange();
                        summary.Add("notifications restored");
                    }
                    catch (Exception ex)
                    {
                        summary.Add("could not restore notifications (" + ex.Message + ")");
                    }
                }
            }
            finally
            {
                _ctx.OnUi(() =>
                {
                    _settings().GameModeState = new GameModeState();
                    _save();
                    Busy = false;
                    Changed?.Invoke();
                });
            }
            if (notify) _ctx.Notify("Game mode off", summary.Count > 0 ? Capitalize(string.Join(" · ", summary)) + "." : "Back to normal.");
        });
    }

    /// <summary>Keeps Game mode on after an app restart without re-applying anything.</summary>
    public void KeepAfterRestart()
    {
        _settings().GameModeState.Reason = "manual";
        _save();
    }

    private static List<string> CloseApps(List<string> names, bool force)
    {
        var closed = new List<string>();
        if (names.Count == 0) return closed;
        int session = Process.GetCurrentProcess().SessionId;
        var waiting = new List<Process>();

        foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { continue; }
            bool any = false;
            foreach (var p in processes)
            {
                try
                {
                    if (p.SessionId != session || p.Id == Environment.ProcessId) { p.Dispose(); continue; }
                    any = true;
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    waiting.Add(p);
                }
                catch
                {
                    p.Dispose();
                }
            }
            if (any) closed.Add(name);
        }

        if (waiting.Count == 0) return closed;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        foreach (var p in waiting)
        {
            try
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!p.WaitForExit(left) && force) p.Kill(entireProcessTree: false);
            }
            catch
            {
                // Access denied or already gone.
            }
            finally
            {
                p.Dispose();
            }
        }
        return closed;
    }

    // ---------- Power plans ----------

    public static List<PowerScheme> ListSchemes()
    {
        var list = new List<PowerScheme>();
        var (code, output) = RunPowercfg("/list");
        if (code != 0) return list;
        foreach (Match m in GuidPattern.Matches(output))
        {
            list.Add(new PowerScheme(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim(), m.Groups[3].Success && m.Groups[3].Value.Contains('*')));
        }
        return list;
    }

    /// <summary>"auto" picks Ultimate Performance if present, else High performance; or an explicit GUID.</summary>
    private static string? ResolveTargetScheme(string choice, List<PowerScheme> schemes)
    {
        if (!string.IsNullOrEmpty(choice) && choice != "auto")
        {
            return schemes.Any(s => s.Guid.Equals(choice, StringComparison.OrdinalIgnoreCase)) ? choice.ToLowerInvariant() : null;
        }
        var ultimate = schemes.FirstOrDefault(s => s.Guid == UltimatePerformance
            || s.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
        if (ultimate != null) return ultimate.Guid;
        var high = schemes.FirstOrDefault(s => s.Guid == HighPerformance
            || s.Name.Contains("High performance", StringComparison.OrdinalIgnoreCase));
        return high?.Guid;
    }

    private static (int Code, string Output) RunPowercfg(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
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

    // ---------- Notifications ----------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    /// <summary>Tells running apps (and the shell) that settings changed; harmless if ignored.</summary>
    private static void BroadcastSettingChange()
    {
        try
        {
            SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "Notifications", 0x0002, 1000, out _);
        }
        catch
        {
            // Not important.
        }
    }

    // ---------- Running apps (for the picker) ----------

    public static List<object> RunningApps(IconService icons)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "dwm", "csrss", "winlogon", "svchost", "sihost", "ctfmon", "conhost", "taskhostw", "RuntimeBroker",
            "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "ApplicationFrameHost",
            "SystemSettings", "LockApp", "fontdrvhost", "smss", "lsass", "services", "wininit", "MultiKeyDashboard",
            "msedgewebview2", "dllhost", "backgroundTaskHost", "smartscreen", "SecurityHealthSystray", "Widgets", "WidgetService",
            "PhoneExperienceHost", "CrossDeviceResume", "audiodg", "SearchIndexer", "WmiPrvSE", "Idle", "System", "Registry",
            "powershell", "pwsh", "cmd", "WindowsTerminal", "OpenConsole", "node", "dotnet", "git", "bash"
        };
        int session = Process.GetCurrentProcess().SessionId;
        var apps = new Dictionary<string, (string Title, string? Path, bool Window, long Memory)>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.SessionId != session || skip.Contains(p.ProcessName) || p.Id == Environment.ProcessId) continue;
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }
                if (path != null && path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) continue;
                bool window = p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle);
                string title = "";
                try
                {
                    if (path != null) title = FileVersionInfo.GetVersionInfo(path).FileDescription ?? "";
                }
                catch { }
                if (string.IsNullOrWhiteSpace(title)) title = p.ProcessName;
                long memory = 0;
                try { memory = p.WorkingSet64; } catch { }

                if (apps.TryGetValue(p.ProcessName, out var existing))
                {
                    apps[p.ProcessName] = (existing.Title, existing.Path ?? path, existing.Window || window, existing.Memory + memory);
                }
                else
                {
                    apps[p.ProcessName] = (title.Trim(), path, window, memory);
                }
            }
            catch
            {
                // Process exited.
            }
            finally
            {
                p.Dispose();
            }
        }

        return apps
            .Where(a => a.Value.Path != null)
            .OrderByDescending(a => a.Value.Window)
            .ThenByDescending(a => a.Value.Memory)
            .Select(a => (object)new
            {
                name = a.Key,
                title = a.Value.Title,
                window = a.Value.Window,
                memory = a.Value.Memory,
                iconUrl = a.Value.Path != null ? icons.GetAutoIconUrl("launch", a.Value.Path) : null
            })
            .ToList();
    }

    // ---------- Auto: follow game processes (administrator only) ----------

    /// <summary>Starts or stops watching for game processes. Returns an error, or null.</summary>
    public string? SetWatching(bool on)
    {
        StopWatching();
        WatcherError = null;
        if (!on) return null;
        if (!_ctx.IsElevated)
        {
            WatcherError = "Needs the app to run as administrator.";
            return WatcherError;
        }

        try
        {
            _startWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT ProcessID, ProcessName FROM Win32_ProcessStartTrace"));
            _startWatcher.EventArrived += OnProcessStarted;
            _startWatcher.Start();
            _stopWatcher = new ManagementEventWatcher(new WqlEventQuery("SELECT ProcessID FROM Win32_ProcessStopTrace"));
            _stopWatcher.EventArrived += OnProcessStopped;
            _stopWatcher.Start();
            return null;
        }
        catch (Exception ex)
        {
            StopWatching();
            WatcherError = "Could not watch for games: " + ex.Message;
            return WatcherError;
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in new[] { _startWatcher, _stopWatcher })
        {
            if (watcher == null) continue;
            try { watcher.Stop(); } catch { }
            watcher.Dispose();
        }
        _startWatcher = null;
        _stopWatcher = null;
        lock (_gamePids) _gamePids.Clear();
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        try
        {
            int pid = Convert.ToInt32(e.NewEvent["ProcessID"]);
            string name = Path.GetFileNameWithoutExtension(Convert.ToString(e.NewEvent["ProcessName"]) ?? "");
            var game = MatchGame(pid, name);
            if (game == null) return;

            lock (_gamePids) _gamePids.Add(pid);
            _offDelay?.Cancel();
            var state = _settings().GameModeState;
            if (!state.Active) TurnOn("auto", game.Id);
        }
        catch
        {
            // Never throw from WMI callbacks.
        }
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        try
        {
            int pid = Convert.ToInt32(e.NewEvent["ProcessID"]);
            bool empty;
            lock (_gamePids)
            {
                if (!_gamePids.Remove(pid)) return;
                empty = _gamePids.Count == 0;
            }
            if (!empty) return;

            // Launchers often hand over to the real game exe: wait, then check nothing from the game still runs.
            _offDelay?.Cancel();
            var cts = new CancellationTokenSource();
            _offDelay = cts;
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(15), cts.Token).ConfigureAwait(false);
                var state = _settings().GameModeState;
                if (!state.Active || state.Reason != "auto") return;
                var game = GameCatalog.Games.FirstOrDefault(g => g.Id == state.AutoGameId);
                if (game != null && IsGameRunning(game)) return;
                TurnOff();
            }, cts.Token);
        }
        catch
        {
            // Never throw from WMI callbacks.
        }
    }

    private static GameEntry? MatchGame(int pid, string processName)
    {
        var games = GameCatalog.Games;
        if (games.Count == 0) return null;
        string? path = null;
        try
        {
            using var p = Process.GetProcessById(pid);
            path = p.MainModule?.FileName;
        }
        catch
        {
            // Exited already or protected.
        }

        foreach (var game in games)
        {
            if (path != null && game.InstallDir.Length > 3
                && path.StartsWith(game.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return game;
            if (path != null && game.ExePath != null && path.Equals(game.ExePath, StringComparison.OrdinalIgnoreCase)) return game;
            if (path == null && game.ExeNames.Contains(processName, StringComparer.OrdinalIgnoreCase)) return game;
        }
        return null;
    }

    private static bool IsGameRunning(GameEntry game)
    {
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                string? path = p.MainModule?.FileName;
                if (path != null && game.InstallDir.Length > 3
                    && path.StartsWith(game.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch
            {
                // Inaccessible process.
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public void Dispose()
    {
        _offDelay?.Cancel();
        StopWatching();
    }
}
