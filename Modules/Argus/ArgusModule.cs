using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Argus;

/// <summary>
/// "Argus" app space: installs ARGUS (Odingard/argus-core, the MIT-licensed autonomous AI red-team CLI from PyPI)
/// into a private Python venv, runs scans of MCP servers and agents the user owns, and shows the findings.
/// Every ARGUS process runs hidden, unelevated and inside a kill-on-close Job Object (ArgusProcess).
/// Parts: ArgusModule.Install.cs (install/update/uninstall), ArgusModule.Scan.cs (scans, profiles, macro action),
/// ArgusResults.cs (report parsing, history, export), ArgusTools.cs (Python/Node detection, PyPI).
/// </summary>
public sealed partial class ArgusModule : IAppModule
{
    private static readonly Regex Ansi = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*\x07|[@-Z\\-_])", RegexOptions.Compiled);
    private const int LogKeep = 600;

    private ModuleContext _ctx = null!;
    private ArgusSettings _settings = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, List<string>> _logs = new() { ["install"] = new(), ["scan"] = new() };
    private readonly List<(string Channel, string Line)> _pending = new();
    private System.Threading.Timer? _flushTimer;
    private bool _visible;
    private bool _disposed;

    private ArgusToolSet? _tools;
    private DateTime _toolsChecked;
    private string _installedVersion = "";
    private string _latestVersion = "";
    private string _latestError = "";
    private DateTime _latestChecked;
    private bool _detecting;

    public string Id => "argus";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<ArgusSettings>();
        _flushTimer = new System.Threading.Timer(_ => FlushLogs(), null, Timeout.Infinite, Timeout.Infinite);
        context.RegisterAction("argus.scan", OnMacroScan);

        // Runs left "running" by a crash or a forced exit.
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var run in ArgusResults.History(500).Where(r => r.Status == "running"))
                {
                    run.Status = "interrupted";
                    run.Ended ??= run.Started;
                    ArgusResults.Save(run);
                }
                _installedVersion = ReadInstalledVersion();
                if (File.Exists(ArgusPaths.InstallLog))
                {
                    var last = File.ReadLines(ArgusPaths.InstallLog).TakeLast(200).ToList();
                    lock (_gate)
                    {
                        if (_logs["install"].Count == 0) _logs["install"].AddRange(last);
                    }
                }
            }
            catch
            {
                // Best effort.
            }
        });
    }

    public void OnPageReady()
    {
        PostState();
        PostProfiles();
        foreach (var channel in _logs.Keys.ToList())
        {
            List<string> lines;
            lock (_gate) lines = _logs[channel].ToList();
            _ctx.Post("argus.log", new { channel, lines, reset = true });
        }
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "hello":
                OnPageReady();
                break;
            case "watch":
                _visible = ModuleContext.GetBool(payload, "on");
                if (_visible) Refresh(force: false);
                break;
            case "refresh":
                Refresh(force: true);
                break;
            case "install":
                StartInstall(update: false);
                break;
            case "update":
                StartInstall(update: true);
                break;
            case "uninstall":
                StartUninstall();
                break;
            case "cancelInstall":
                CancelInstall();
                break;
            case "installPython":
                InstallPython();
                break;
            case "openLink":
                OpenLink(ModuleContext.GetString(payload, "url"));
                break;
            case "listTargets":
                RefreshTargets();
                break;
            case "scan":
                StartScanFromPage(payload);
                break;
            case "cancel":
                CancelScan();
                break;
            case "forgetConsent":
                ForgetConsent(ModuleContext.GetString(payload, "target"));
                break;
            case "saveProfile":
                SaveProfile(payload);
                break;
            case "deleteProfile":
                DeleteProfile(ModuleContext.GetString(payload, "id"));
                break;
            case "runProfile":
                RunProfileFromPage(ModuleContext.GetString(payload, "id"));
                break;
            case "setKey":
                SetKey(ModuleContext.GetString(payload, "name"), ModuleContext.GetString(payload, "value"));
                break;
            case "setJudge":
                _settings.Judge = ModuleContext.GetBool(payload, "on");
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            case "history":
                PostHistory();
                break;
            case "openRun":
                OpenRun(ModuleContext.GetString(payload, "id"));
                break;
            case "deleteRun":
                DeleteRun(ModuleContext.GetString(payload, "id"));
                break;
            case "clearHistory":
                ClearHistory();
                break;
            case "openReport":
                OpenRunFile(ModuleContext.GetString(payload, "id"), "report.html");
                break;
            case "previewReport":
                PreviewReport(ModuleContext.GetString(payload, "id"));
                break;
            case "openFolder":
                OpenRunFile(ModuleContext.GetString(payload, "id"), "");
                break;
            case "export":
                Export(ModuleContext.GetString(payload, "id"));
                break;
            case "browseScript":
                BrowseScript();
                break;
            case "clearLog":
                ClearLog(ModuleContext.GetString(payload, "channel"));
                break;
        }
    }

    // ---------- State ----------

    private void Refresh(bool force)
    {
        bool toolsStale = force || _tools == null || DateTime.UtcNow - _toolsChecked > TimeSpan.FromMinutes(2);
        bool pypiStale = force || DateTime.UtcNow - _latestChecked > TimeSpan.FromMinutes(30);
        if (!toolsStale && !pypiStale)
        {
            PostState();
            return;
        }
        if (_detecting) return;
        _detecting = true;
        PostState();
        _ = Task.Run(async () =>
        {
            try
            {
                if (toolsStale)
                {
                    _tools = ArgusTools.Detect();
                    _toolsChecked = DateTime.UtcNow;
                    _installedVersion = ReadInstalledVersion();
                }
                if (pypiStale)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        _latestVersion = await ArgusTools.LatestVersionAsync(cts.Token).ConfigureAwait(false);
                        _latestError = "";
                    }
                    catch (Exception ex)
                    {
                        _latestError = "Could not reach PyPI: " + ex.Message;
                    }
                    _latestChecked = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                _latestError = ex.Message;
            }
            finally
            {
                _detecting = false;
                PostState();
            }
        });
    }

    private void PostState()
    {
        ArgusRun? running;
        string? busy;
        lock (_gate)
        {
            running = _scan?.Run;
            busy = _busy;
        }
        var keys = ArgusVault.Allowed.ToDictionary(k => k.Name, k => _settings.Keys.ContainsKey(k.Name));
        _ctx.Post("argus.state", new
        {
            installed = File.Exists(ArgusPaths.ArgusExe),
            version = _installedVersion,
            latest = _latestVersion,
            latestError = _latestError,
            updateAvailable = _installedVersion.Length > 0 && _latestVersion.Length > 0 && ArgusTools.CompareVersions(_latestVersion, _installedVersion) > 0,
            detecting = _detecting,
            toolsChecked = _tools != null,
            tools = _tools ?? new ArgusToolSet(),
            minPython = ArgusTools.MinPython.ToString(2),
            busy,
            running,
            elevated = _ctx.IsElevated,
            paths = new { root = ArgusPaths.AppRoot, venv = ArgusPaths.Venv, runs = ArgusPaths.Runs },
            targets = LoadTargets(),
            keyNames = ArgusVault.Allowed.Select(k => new { name = k.Name, label = k.Label }),
            keys,
            judge = _settings.Judge,
            consent = _settings.ConsentTargets,
            pins = CompatPins
        });
    }

    private void PostProfiles() => _ctx.Post("argus.profiles", _settings.Profiles);

    private void PostHistory() => _ = Task.Run(() => _ctx.Post("argus.history", ArgusResults.History()));

    // ---------- Log streaming (batched, ANSI stripped, secrets masked) ----------

    private void Log(string channel, string line)
    {
        line = Ansi.Replace(line, "").Replace("\r", "");
        line = MaskSecrets(line);
        if (line.Length > 2000) line = line[..2000] + "…";
        if (channel == "install")
        {
            try { File.AppendAllText(ArgusPaths.InstallLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } catch { }
        }
        lock (_gate)
        {
            var list = _logs[channel];
            list.Add(line);
            if (list.Count > LogKeep) list.RemoveRange(0, list.Count - LogKeep);
            _pending.Add((channel, line));
            if (_pending.Count == 1) _flushTimer?.Change(150, Timeout.Infinite);
        }
    }

    private void FlushLogs()
    {
        List<(string Channel, string Line)> batch;
        lock (_gate)
        {
            if (_pending.Count == 0) return;
            batch = _pending.ToList();
            _pending.Clear();
        }
        foreach (var group in batch.GroupBy(b => b.Channel))
        {
            _ctx.Post("argus.log", new { channel = group.Key, lines = group.Select(g => g.Line).ToList(), reset = false });
        }
    }

    private void ClearLog(string channel)
    {
        lock (_gate)
        {
            if (_logs.TryGetValue(channel, out var list)) list.Clear();
        }
        _ctx.Post("argus.log", new { channel, lines = Array.Empty<string>(), reset = true });
    }

    private void ResetLog(string channel)
    {
        FlushLogs();
        ClearLog(channel);
    }

    private string MaskSecrets(string line)
    {
        foreach (var stored in _settings.Keys.Values.ToList())
        {
            string? value = ArgusVault.Unprotect(stored);
            if (value is { Length: >= 8 } && line.Contains(value, StringComparison.Ordinal)) line = line.Replace(value, "••••••••");
        }
        return line;
    }

    // ---------- Keys ----------

    private void SetKey(string name, string value)
    {
        if (!ArgusVault.Allowed.Any(k => k.Name == name)) return;
        value = value.Trim();
        if (value.Length == 0) _settings.Keys.Remove(name);
        else _settings.Keys[name] = ArgusVault.Protect(value);
        _ctx.SaveSettings(_settings);
        _ctx.Toast(value.Length == 0 ? "Key removed." : "Key saved (encrypted for your Windows account).", "success");
        PostState();
    }

    // ---------- Links ----------

    private static readonly string[] AllowedLinks =
    {
        "https://github.com/Odingard/argus-core", "https://pypi.org/project/argus-core", ArgusTools.PythonDownloadUrl,
        ArgusTools.NodeDownloadUrl, "https://docs.docker.com/desktop/setup/install/windows-install/", "https://git-scm.com/downloads/win",
        "https://sixsenseenterprise.com"
    };

    private void OpenLink(string url)
    {
        if (!AllowedLinks.Any(a => url.StartsWith(a, StringComparison.OrdinalIgnoreCase))) return;
        if (UserLauncher.Open(url) is { } error) _ctx.Toast(error, "error");
    }

    public void Dispose()
    {
        _disposed = true;
        _flushTimer?.Dispose();
        lock (_gate)
        {
            _installProcess?.Dispose();
            _installProcess = null;
            _scan?.Process?.Dispose();
        }
    }
}
