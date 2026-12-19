using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Developer;

/// <summary>
/// Developer tools: ports in use, environment variable editor, local dev server manager (unelevated,
/// in job objects) and git status of the user's projects. The small text tools (JSON, Base64, JWT,
/// regex ...) run in the page; only file hashing comes here. Page side: wwwroot/modules/developer.js.
/// </summary>
public sealed class DeveloperModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private readonly ServerManager _servers = new();
    private readonly ConcurrentDictionary<string, string?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<string>> _pendingLogs = new();
    private System.Threading.Timer? _portTimer;
    private System.Threading.Timer? _logTimer;
    private System.Threading.Timer? _detectTimer;
    private bool _visible;
    private string _tab = "ports";
    private string _lastPortsSig = "";
    private int _portBusy;
    private int _gitBusy;
    private string? _gitPath;
    private bool _disposed;

    public string Id => "developer";

    private string BackupDir => Path.Combine(_ctx.DataDirectory, "developer", "env-backups");

    public sealed class Settings
    {
        public List<ServerDef> Servers { get; set; } = new();
        public List<string> GitRoots { get; set; } = new();
        public int GitDepth { get; set; } = 3;
    }

    // ---------- Lifecycle ----------

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        _settings.GitDepth = Math.Clamp(_settings.GitDepth, 1, 6);
        _servers.Output += OnServerOutput;
        _servers.Changed += id => PostServers();
        _logTimer = new System.Threading.Timer(_ => FlushLogs(), null, 300, 300);
        _ = Task.Run(() => _gitPath = GitScanner.FindGit());
    }

    public void OnPageReady() => PostState();

    public void Dispose()
    {
        _disposed = true;
        try { _portTimer?.Dispose(); } catch { }
        try { _logTimer?.Dispose(); } catch { }
        try { _detectTimer?.Dispose(); } catch { }
        _servers.Dispose(); // Kills every server tree (their jobs also die with the app).
    }

    // ---------- Page messages ----------

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone(); // Several handlers read it on background threads.
        switch (type)
        {
            case "get":
                PostState();
                break;
            case "watch":
                _visible = ModuleContext.GetBool(payload, "on");
                string tab = ModuleContext.GetString(payload, "tab");
                if (tab.Length > 0) _tab = tab;
                UpdatePortTimer();
                if (_visible) PostServers();
                break;

            // Ports
            case "portsRefresh":
                _lastPortsSig = "";
                _ = Task.Run(ScanPorts);
                break;
            case "killProcess":
                KillProcess(ModuleContext.GetInt(payload, "pid", -1), ModuleContext.GetBool(payload, "force"));
                break;

            // Environment
            case "envGet":
                _ = Task.Run(() => PostEnv(Scope(payload)));
                break;
            case "envSave":
                _ = Task.Run(() => SaveEnv(payload));
                break;
            case "envCheckPaths":
                {
                    var entries = payload.TryGetProperty("entries", out var e) && e.ValueKind == JsonValueKind.Array
                        ? e.EnumerateArray().Select(x => x.GetString() ?? "").Take(500).ToList() : new List<string>();
                    string token = ModuleContext.GetString(payload, "token");
                    _ = Task.Run(() => _ctx.Post("developer.envPaths", new { token, exists = EnvEditor.CheckPaths(entries) }));
                    break;
                }
            case "envRestore":
                _ = Task.Run(() => RestoreEnv(ModuleContext.GetString(payload, "file"), ModuleContext.GetBool(payload, "dryRun")));
                break;

            // Tools
            case "hashFile":
                HashFile();
                break;

            // Servers
            case "serverSave":
                SaveServer(payload);
                break;
            case "serverDelete":
                {
                    string id = ModuleContext.GetString(payload, "id");
                    _servers.Stop(id);
                    _servers.Forget(id);
                    _settings.Servers.RemoveAll(s => s.Id == id);
                    _ctx.SaveSettings(_settings);
                    PostServers();
                    break;
                }
            case "serverStart":
            case "serverRestart":
                {
                    var def = _settings.Servers.FirstOrDefault(s => s.Id == ModuleContext.GetString(payload, "id"));
                    if (def == null) break;
                    bool restart = type == "serverRestart";
                    _ = Task.Run(async () =>
                    {
                        if (restart && _servers.IsRunning(def.Id))
                        {
                            _servers.Stop(def.Id);
                            for (int i = 0; i < 50 && _servers.IsRunning(def.Id); i++) await Task.Delay(100);
                        }
                        string? error = _servers.Start(def);
                        if (error != null) _ctx.Toast($"{def.Name}: {error}", "error");
                        UpdateDetectTimer();
                        PostServers();
                    });
                    break;
                }
            case "serverStop":
                _servers.Stop(ModuleContext.GetString(payload, "id"));
                break;
            case "serverLog":
                {
                    string id = ModuleContext.GetString(payload, "id");
                    _ctx.Post("developer.serverLog", new { id, lines = _servers.Log(id), replace = true });
                    break;
                }
            case "serverOpen":
                {
                    string id = ModuleContext.GetString(payload, "id");
                    var def = _settings.Servers.FirstOrDefault(s => s.Id == id);
                    string url = def?.Url is { Length: > 0 } u ? u : StatusUrl(id);
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                    {
                        _ctx.Toast("No URL detected yet.", "error");
                        break;
                    }
                    string? err = UserLauncher.Open(uri.AbsoluteUri);
                    if (err != null) _ctx.Toast(err, "error");
                    break;
                }
            case "pickFolder":
                PickFolder(ModuleContext.GetString(payload, "purpose"), ModuleContext.GetString(payload, "start"));
                break;

            // Git
            case "gitAddRoot":
                AddGitRoot(ModuleContext.GetString(payload, "path"));
                break;
            case "gitRemoveRoot":
                _settings.GitRoots.RemoveAll(r => r.Equals(ModuleContext.GetString(payload, "path"), StringComparison.OrdinalIgnoreCase));
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            case "gitDepth":
                _settings.GitDepth = Math.Clamp(ModuleContext.GetInt(payload, "depth", 3), 1, 6);
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            case "gitScan":
                _ = Task.Run(GitScanAsync);
                break;
            case "gitRefresh":
                _ = Task.Run(() => GitRefreshOneAsync(ModuleContext.GetString(payload, "path"), false));
                break;
            case "gitFetch":
                _ = Task.Run(() => GitRefreshOneAsync(ModuleContext.GetString(payload, "path"), true));
                break;
            case "gitOpen":
                OpenRepo(ModuleContext.GetString(payload, "path"), ModuleContext.GetString(payload, "how"));
                break;
        }
    }

    private static string Scope(JsonElement payload) => ModuleContext.GetString(payload, "scope") == "system" ? "system" : "user";

    private void PostState()
    {
        _ctx.Post("developer.state", new
        {
            elevated = _ctx.IsElevated,
            git = _gitPath ?? GitScanner.FindGit(),
            vscode = FindVsCode(),
            gitRoots = _settings.GitRoots,
            gitDepth = _settings.GitDepth
        });
        PostServers();
    }

    // ---------- Ports ----------

    private void UpdatePortTimer()
    {
        bool want = _visible && _tab == "ports";
        if (want && _portTimer == null)
        {
            _lastPortsSig = "";
            _portTimer = new System.Threading.Timer(_ => ScanPorts(), null, 0, _ctx.ShouldThrottle ? 15000 : 3000);
        }
        else if (!want && _portTimer != null)
        {
            _portTimer.Dispose();
            _portTimer = null;
        }
    }

    private void ScanPorts()
    {
        if (Interlocked.Exchange(ref _portBusy, 1) == 1) return;
        try
        {
            var ports = PortScanner.Scan();
            _servers.DetectFromPorts(ports);
            var info = new Dictionary<int, (string Name, string Path, string? Icon)>();
            var rows = new List<object>(ports.Count);
            foreach (var p in ports.OrderBy(p => p.LocalPort).ThenBy(p => p.Proto))
            {
                if (!info.TryGetValue(p.Pid, out var pi))
                {
                    var (name, path) = PortScanner.ProcessInfo(p.Pid);
                    string? icon = path.Length > 0 ? _iconCache.GetOrAdd(path, x => SafeIcon(x)) : null;
                    pi = (name, path, icon);
                    info[p.Pid] = pi;
                }
                rows.Add(new
                {
                    proto = p.Proto,
                    local = p.LocalAddress,
                    lport = p.LocalPort,
                    remote = p.RemoteAddress,
                    rport = p.RemotePort,
                    state = p.State,
                    pid = p.Pid,
                    name = pi.Name,
                    path = pi.Path,
                    icon = pi.Icon
                });
            }
            string json = JsonSerializer.Serialize(rows);
            if (json == _lastPortsSig) return;
            _lastPortsSig = json;
            _ctx.Post("developer.ports", new { rows, self = Environment.ProcessId, time = DateTime.Now.ToString("HH:mm:ss") });
        }
        catch (Exception ex)
        {
            _ctx.Post("developer.ports", new { rows = Array.Empty<object>(), error = ex.Message });
        }
        finally
        {
            Interlocked.Exchange(ref _portBusy, 0);
        }
    }

    private string? SafeIcon(string path)
    {
        try { return _ctx.Icons.GetAutoIconUrl("launch", path); }
        catch { return null; }
    }

    private void KillProcess(int pid, bool force)
    {
        if (pid <= 4)
        {
            _ctx.Toast("That is a core Windows process and can't be stopped.", "error");
            return;
        }
        if (pid == Environment.ProcessId)
        {
            _ctx.Toast("That is MultiKey Dashboard itself.", "error");
            return;
        }
        var (name, _) = PortScanner.ProcessInfo(pid);
        if (name.Length == 0)
        {
            _ctx.Toast("That process has already exited.", "info");
            _ = Task.Run(ScanPorts);
            return;
        }
        if (PortScanner.Critical.Contains(name))
        {
            _ctx.Toast($"{name} is a critical Windows process; stopping it would crash or sign out Windows.", "error");
            return;
        }
        if (name.Equals("svchost", StringComparison.OrdinalIgnoreCase) && !force)
        {
            _ctx.Toast("svchost hosts Windows services; confirm the warning to stop it.", "error");
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                p.Kill();
                p.WaitForExit(3000);
                _ctx.Toast($"Stopped {name} (PID {pid}).", "success");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                _ctx.Toast(_ctx.IsElevated
                    ? $"Windows refused to stop {name} (it is protected)."
                    : $"Stopping {name} needs administrator rights (run the installed app).", "error");
            }
            catch (Exception ex)
            {
                _ctx.Toast($"Could not stop {name}: {ex.Message}", "error");
            }
            _lastPortsSig = "";
            ScanPorts();
        });
    }

    // ---------- Environment ----------

    private void PostEnv(string scope)
    {
        try
        {
            _ctx.Post("developer.env", new
            {
                scope,
                canWrite = scope == "user" || _ctx.IsElevated,
                vars = EnvEditor.Read(scope),
                backups = EnvEditor.ListBackups(BackupDir)
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("developer.env", new { scope, canWrite = false, vars = Array.Empty<object>(), backups = Array.Empty<object>(), error = ex.Message });
        }
    }

    private void SaveEnv(JsonElement payload)
    {
        string scope = Scope(payload);
        bool dryRun = ModuleContext.GetBool(payload, "dryRun");
        try
        {
            var set = payload.TryGetProperty("set", out var s) ? s.Deserialize<List<EnvVar>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new() : new();
            var remove = payload.TryGetProperty("remove", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
            string? invalid = EnvEditor.Validate(set, remove);
            if (invalid != null)
            {
                _ctx.Toast(invalid, "error");
                return;
            }
            var changes = EnvEditor.Diff(scope, set, remove);
            if (dryRun || changes.Count == 0)
            {
                _ctx.Post("developer.envDiff", new { scope, changes, dryRun = true });
                return;
            }
            if (scope == "system" && !_ctx.IsElevated)
            {
                _ctx.Toast("System variables need administrator rights (run the installed app).", "error");
                return;
            }
            string backup = EnvEditor.Apply(scope, changes, BackupDir);
            _ctx.Post("developer.envDiff", new { scope, changes, dryRun = false, backup });
            _ctx.Toast($"Saved {changes.Count} change{(changes.Count == 1 ? "" : "s")}. New terminals and apps see them; running ones keep their old environment.", "success");
            PostEnv(scope);
        }
        catch (UnauthorizedAccessException)
        {
            _ctx.Toast("Windows refused the write (needs administrator rights).", "error");
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not save: " + ex.Message, "error");
        }
    }

    private void RestoreEnv(string file, bool dryRun)
    {
        try
        {
            var (scope, changes) = EnvEditor.RestorePlan(BackupDir, file);
            if (dryRun || changes.Count == 0)
            {
                _ctx.Post("developer.envDiff", new { scope, changes, dryRun = true, restore = file });
                return;
            }
            if (scope == "system" && !_ctx.IsElevated)
            {
                _ctx.Toast("Restoring system variables needs administrator rights.", "error");
                return;
            }
            string backup = EnvEditor.Apply(scope, changes, BackupDir);
            _ctx.Post("developer.envDiff", new { scope, changes, dryRun = false, backup, restore = file });
            _ctx.Toast($"Restored {file} ({changes.Count} change{(changes.Count == 1 ? "" : "s")}). The previous values were backed up too.", "success");
            PostEnv(scope);
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not restore: " + ex.Message, "error");
        }
    }

    // ---------- File hashing ----------

    private void HashFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a file to hash", CheckFileExists = true };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string path = dialog.FileName;
        _ctx.Post("developer.hash", new { path, busy = true });
        _ = Task.Run(() =>
        {
            try
            {
                using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
                var buffer = new byte[1 << 20];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var span = buffer.AsSpan(0, n);
                    md5.AppendData(span);
                    sha1.AppendData(span);
                    sha256.AppendData(span);
                    sha512.AppendData(span);
                }
                _ctx.Post("developer.hash", new
                {
                    path,
                    size = stream.Length,
                    md5 = Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant(),
                    sha1 = Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant(),
                    sha256 = Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(),
                    sha512 = Convert.ToHexString(sha512.GetHashAndReset()).ToLowerInvariant()
                });
            }
            catch (Exception ex)
            {
                _ctx.Post("developer.hash", new { path, error = ex.Message });
            }
        });
    }

    // ---------- Servers ----------

    private void SaveServer(JsonElement payload)
    {
        var def = ModuleContext.Read<ServerDef>(payload.TryGetProperty("server", out var s) ? s : payload);
        if (def == null) return;
        def.Name = (def.Name ?? "").Trim();
        def.Command = (def.Command ?? "").Trim();
        def.Cwd = (def.Cwd ?? "").Trim();
        def.Url = (def.Url ?? "").Trim();
        def.Env ??= "";
        if (def.Name.Length == 0 || def.Command.Length == 0)
        {
            _ctx.Toast("A server needs a name and a command.", "error");
            return;
        }
        if (def.Command.Contains('\n') || def.Command.Length > 2000)
        {
            _ctx.Toast("The command must be one line.", "error");
            return;
        }
        if (def.Cwd.Length > 0 && !Directory.Exists(Environment.ExpandEnvironmentVariables(def.Cwd)))
        {
            _ctx.Toast("The working folder does not exist.", "error");
            return;
        }
        if (def.Url.Length > 0 && !(Uri.TryCreate(def.Url, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")))
        {
            _ctx.Toast("The URL must start with http:// or https://.", "error");
            return;
        }
        if (string.IsNullOrEmpty(def.Id) || !_settings.Servers.Any(x => x.Id == def.Id)) def.Id = Guid.NewGuid().ToString("N")[..10];
        int index = _settings.Servers.FindIndex(x => x.Id == def.Id);
        if (index >= 0) _settings.Servers[index] = def;
        else _settings.Servers.Add(def);
        _ctx.SaveSettings(_settings);
        PostServers();
    }

    private string StatusUrl(string id)
    {
        var json = JsonSerializer.SerializeToElement(_servers.Status(id));
        return json.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
    }

    private void PostServers()
    {
        _ctx.Post("developer.servers", new
        {
            servers = _settings.Servers.Select(s => new
            {
                s.Id,
                s.Name,
                s.Cwd,
                s.Command,
                s.Env,
                s.Url,
                status = _servers.Status(s.Id)
            }).ToList()
        });
    }

    private void OnServerOutput(string id, IReadOnlyList<string> lines)
    {
        var list = _pendingLogs.GetOrAdd(id, _ => new List<string>());
        lock (list)
        {
            list.AddRange(lines);
            if (list.Count > ServerManager.MaxLines) list.RemoveRange(0, list.Count - ServerManager.MaxLines);
        }
    }

    private void FlushLogs()
    {
        foreach (var id in _pendingLogs.Keys)
        {
            if (!_pendingLogs.TryGetValue(id, out var list)) continue;
            string[] lines;
            lock (list)
            {
                if (list.Count == 0) continue;
                lines = list.ToArray();
                list.Clear();
            }
            // The page asks for the full log when it opens one, so nothing is lost while hidden.
            if (_visible) _ctx.Post("developer.serverLog", new { id, lines, replace = false });
        }
    }

    private void UpdateDetectTimer()
    {
        // Watch the job's listening ports for servers that never print their URL.
        if (_servers.AnyRunning && _detectTimer == null)
        {
            _detectTimer = new System.Threading.Timer(_ =>
            {
                try
                {
                    if (!_servers.AnyRunning)
                    {
                        _detectTimer?.Dispose();
                        _detectTimer = null;
                        return;
                    }
                    _servers.DetectFromPorts(PortScanner.Scan());
                }
                catch { }
            }, null, 1500, 3000);
        }
    }

    private void PickFolder(string purpose, string start)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = purpose == "git" ? "Choose a folder to scan for git repositories" : "Choose the working folder",
            UseDescriptionForTitle = true,
            InitialDirectory = Directory.Exists(start) ? start : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        if (purpose == "git") AddGitRoot(dialog.SelectedPath);
        else _ctx.Post("developer.folderPicked", new { purpose, path = dialog.SelectedPath });
    }

    // ---------- Git ----------

    private void AddGitRoot(string path)
    {
        path = (path ?? "").Trim().Trim('"');
        if (path.Length == 0) return;
        try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)); }
        catch { _ctx.Toast("That is not a valid folder path.", "error"); return; }
        if (!Directory.Exists(path))
        {
            _ctx.Toast("That folder does not exist.", "error");
            return;
        }
        if (!_settings.GitRoots.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _settings.GitRoots.Add(path);
            _ctx.SaveSettings(_settings);
        }
        PostState();
        _ = Task.Run(GitScanAsync);
    }

    private async Task GitScanAsync()
    {
        string? git = _gitPath ??= GitScanner.FindGit();
        if (git == null)
        {
            _ctx.Post("developer.git", new { error = "git was not found on PATH. Install Git for Windows (git-scm.com) and restart the app.", repos = Array.Empty<object>(), done = true });
            return;
        }
        if (Interlocked.Exchange(ref _gitBusy, 1) == 1) return;
        try
        {
            var repos = GitScanner.FindRepos(_settings.GitRoots.ToList(), _settings.GitDepth);
            _ctx.Post("developer.git", new { repos = repos.Select(r => new { path = r, name = Path.GetFileName(r), loading = true }), done = false, replace = true });
            using var gate = new SemaphoreSlim(4);
            var tasks = repos.Select(async repo =>
            {
                await gate.WaitAsync();
                try
                {
                    if (_disposed) return;
                    var status = await GitScanner.StatusAsync(git, repo);
                    _ctx.Post("developer.gitRepo", status);
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks);
            _ctx.Post("developer.git", new { done = true, count = repos.Count });
        }
        catch (Exception ex)
        {
            _ctx.Post("developer.git", new { error = ex.Message, done = true });
        }
        finally
        {
            Interlocked.Exchange(ref _gitBusy, 0);
        }
    }

    private bool IsKnownRepo(string path) =>
        Directory.Exists(path) && _settings.GitRoots.Any(r => path.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || path.Equals(r, StringComparison.OrdinalIgnoreCase));

    private async Task GitRefreshOneAsync(string path, bool fetch)
    {
        string? git = _gitPath ??= GitScanner.FindGit();
        if (git == null || !IsKnownRepo(path)) return;
        if (fetch)
        {
            _ctx.Post("developer.gitRepo", new { path, name = Path.GetFileName(path), loading = true, fetching = true });
            string? error = await GitScanner.FetchAsync(git, path);
            if (error != null) _ctx.Toast($"Fetch failed for {Path.GetFileName(path)}: {error}", "error");
        }
        _ctx.Post("developer.gitRepo", await GitScanner.StatusAsync(git, path));
    }

    private static string? FindVsCode()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft VS Code", "Code.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private void OpenRepo(string path, string how)
    {
        if (!IsKnownRepo(path))
        {
            _ctx.Toast("That folder is not in your scanned folders.", "error");
            return;
        }
        string? error;
        switch (how)
        {
            case "code":
                string? code = FindVsCode();
                error = code == null ? "VS Code is not installed." : UserLauncher.Start(code, "\"" + path + "\"");
                break;
            case "terminal":
                string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
                error = File.Exists(wt)
                    ? UserLauncher.Start(wt, "-d \"" + path + "\"")
                    : UserLauncher.Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/K cd /d \"" + path + "\"", path);
                break;
            default:
                error = UserLauncher.Open(path);
                break;
        }
        if (error != null) _ctx.Toast(error, "error");
    }
}
