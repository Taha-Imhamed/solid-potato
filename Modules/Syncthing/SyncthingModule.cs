using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MultiKeyDashboard.Modules.AppsCommon;

namespace MultiKeyDashboard.Modules.Syncthing;

/// <summary>Settings of the Syncthing tab (config.json, "syncthing").</summary>
public sealed class SyncthingSettings : ManagedAppSettings
{
    /// <summary>Start the managed Syncthing when MultiKey starts (in MultiKey's job: it stops when MultiKey exits).</summary>
    public bool StartWithApp { get; set; }
}

/// <summary>
/// The Syncthing tab: installs the official Windows zip (syncthing/syncthing, MPL-2.0) and runs syncthing.exe unmodified as a
/// separate program, hidden, in a kill-on-close Job Object, unelevated, with its own home folder:
/// <c>syncthing serve --home=&lt;apps&gt;\syncthing\home --no-browser --no-upgrade</c> (flags from cmd/syncthing/main.go, v2).
/// Status comes from its REST API with the API key in its config.xml. The web GUI refuses to be framed
/// (X-Frame-Options: SAMEORIGIN unless gui.insecureAllowFrameLoading, lib/api/api.go), so it opens in the browser.
/// A SyncTrayzor install or a Syncthing started elsewhere is detected and shown read-only from its own config.
/// </summary>
public sealed class SyncthingModule : ManagedAppModule<SyncthingSettings>
{
    private const string Repo = "syncthing/syncthing";
    private readonly AppsJob _job = new();
    private readonly SyncthingApi _api = new();
    private readonly SemaphoreSlim _agentLock = new(1, 1);
    private SyncthingStatus? _status;
    private (double inBytes, double outBytes, DateTime at)? _prevTotals;
    private double _inRate, _outRate;
    private string _statusError = "";
    private string _agentState = "stopped"; // stopped, starting, running, stopping, external
    private string _agentMessage = "";
    private int _statusBusy;

    public override string Id => "syncthing";

    protected override string[] UrlPrefixes => new[] { "https://github.com/syncthing/", "https://syncthing.net", "https://docs.syncthing.net", "https://github.com/canton7/SyncTrayzor", "https://github.com/GermanCoding/SyncTrayzor" };

    private static string ArchSuffix => RuntimeInformation.OSArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "386",
        _ => "amd64"
    };

    internal override ManagedAppSpec CreateSpec() => new()
    {
        Id = "syncthing",
        Name = "Syncthing",
        Repo = Repo,
        AssetMatch = name => name.StartsWith($"syncthing-windows-{ArchSuffix}-v", StringComparison.Ordinal) && name.EndsWith(".zip", StringComparison.Ordinal),
        MainExe = "syncthing.exe",
        FlattenSingleFolder = true,
        Keep = new[] { "home" },
        ProcessNames = new[] { "syncthing" },
        MaxBytes = 100L * 1024 * 1024
    };

    private string HomeDir => Path.Combine(App.InstallDir, "home");
    private string ConfigXml => Path.Combine(HomeDir, "config.xml");

    /// <summary>The default Syncthing home on Windows (used by SyncTrayzor and a plain install): %LOCALAPPDATA%\Syncthing.</summary>
    private static string ExternalConfigXml => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Syncthing", "config.xml");

    private static string? SyncTrayzorExe
    {
        get
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string p = Path.Combine(Environment.GetFolderPath(root), "SyncTrayzor", "SyncTrayzor.exe");
                if (File.Exists(p)) return p;
            }
            return null;
        }
    }

    protected override void OnStart()
    {
        Ctx.RegisterAction("syncthing.agent", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            if (t is not ("start" or "stop" or "toggle" or "")) return "Unknown Syncthing command (start, stop or toggle).";
            _ = Task.Run(async () =>
            {
                bool running = OwnRunning();
                string? error = t == "stop" || (t is "toggle" or "" && running) ? await StopAsync() : await StartAsync();
                if (error != null) Ctx.Toast("Syncthing: " + error, "error");
            });
            return null;
        });
        if (Settings.StartWithApp && App.Installed && !ModuleHost.IsTestInstance)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(4000); // Let the app finish starting first.
                string? error = await StartAsync();
                if (error != null) Ctx.Notify("Syncthing", error);
            });
        }
    }

    protected override void HandleMore(string type, JsonElement payload)
    {
        switch (type)
        {
            case "start":
                _ = Task.Run(async () => Report(await StartAsync()));
                break;
            case "stop":
                _ = Task.Run(async () => Report(await StopAsync()));
                break;
            case "openGui":
                var ep = ActiveEndpoint();
                Report(ep == null ? "Syncthing is not running." : UserLauncher.Open(ep.BaseUrl + "/"));
                break;
            case "refresh":
                _ = RefreshStatusAsync();
                break;
            case "addFolder":
                string label = ModuleContext.GetString(payload, "label");
                Ctx.Dispatcher.BeginInvoke(new Action(() => PickFolder(label)));
                break;
            case "copyId":
                string id = _status?.MyId ?? "";
                if (id.Length > 0)
                {
                    try { System.Windows.Clipboard.SetText(id); Ctx.Toast("Device ID copied.", "success"); }
                    catch (Exception ex) { Report(ex.Message); }
                }
                break;
            case "openFolderPath":
                string path = ModuleContext.GetString(payload, "path");
                // Only folders Syncthing itself syncs.
                if (_status?.Folders.Any(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) == true && Directory.Exists(path)) Report(UserLauncher.Open(path));
                break;
            case "setStartWithApp":
                Settings.StartWithApp = ModuleContext.GetBool(payload, "on");
                SaveSettings();
                PostState();
                break;
            case "openSyncTrayzor":
                if (SyncTrayzorExe is { } st) Report(UserLauncher.Open(st));
                break;
        }
    }

    protected override Dictionary<string, object?> Extra()
    {
        var s = _status;
        var ep = ActiveEndpoint();
        return new()
        {
            ["agent"] = new { state = _agentState, message = _agentMessage, own = OwnRunning(), external = _agentState == "external" },
            ["guiUrl"] = ep?.BaseUrl ?? "",
            ["home"] = HomeDir,
            ["startWithApp"] = Settings.StartWithApp,
            ["syncTrayzor"] = SyncTrayzorExe != null,
            ["externalConfig"] = !ModuleHost.IsTestInstance && File.Exists(ExternalConfigXml),
            ["statusError"] = _statusError,
            ["status"] = s == null ? null : new
            {
                myId = s.MyId,
                version = s.Version,
                uptime = s.UptimeSeconds,
                completion = s.Completion,
                inRate = _inRate,
                outRate = _outRate,
                inTotal = s.InBytesTotal,
                outTotal = s.OutBytesTotal,
                folders = s.Folders.Select(f => new { id = f.Id, label = f.Label, path = f.Path, type = f.Type, state = f.State, paused = f.Paused, percent = f.Percent, needBytes = f.NeedBytes, globalBytes = f.GlobalBytes, error = f.Error }),
                devices = s.Devices.Select(d => new { id = d.Id, name = d.Name, connected = d.Connected, paused = d.Paused, address = d.Address, clientVersion = d.ClientVersion })
            }
        };
    }

    protected override void OnVisibleChanged(bool visible)
    {
        if (visible) _ = RefreshStatusAsync();
    }

    protected override void OnVisibleTick() => _ = RefreshStatusAsync();

    protected override void OnClosing()
    {
        StopAsync().GetAwaiter().GetResult();
    }

    protected override string? BeforeInstall() => OwnRunning() ? "Stop Syncthing first, then update." : null;

    // ---------- Which instance ----------

    private bool OwnRunning() => App.Installed && App.IsRunning();

    /// <summary>The managed copy's endpoint when it runs, else a Syncthing from the default home (SyncTrayzor or a plain install).</summary>
    private SyncthingEndpoint? ActiveEndpoint()
    {
        if (OwnRunning()) return SyncthingApi.ReadEndpoint(ConfigXml);
        if (!ModuleHost.IsTestInstance && AppsPaths.RunningImage(new[] { "syncthing" }) != null) return SyncthingApi.ReadEndpoint(ExternalConfigXml);
        return null;
    }

    private async Task RefreshStatusAsync()
    {
        if (Interlocked.Exchange(ref _statusBusy, 1) == 1) return;
        try
        {
            var ep = ActiveEndpoint();
            if (ep == null)
            {
                _status = null;
                _prevTotals = null;
                _inRate = _outRate = 0;
                _statusError = "";
                if (_agentState is "running" or "external") _agentState = "stopped";
            }
            else
            {
                try
                {
                    var s = await _api.StatusAsync(ep);
                    if (_prevTotals is { } prev && (s.At - prev.at).TotalSeconds > 0.5)
                    {
                        double secs = (s.At - prev.at).TotalSeconds;
                        _inRate = Math.Max(0, (s.InBytesTotal - prev.inBytes) / secs);
                        _outRate = Math.Max(0, (s.OutBytesTotal - prev.outBytes) / secs);
                    }
                    _prevTotals = (s.InBytesTotal, s.OutBytesTotal, s.At);
                    _status = s;
                    _statusError = "";
                    if (_agentState is "stopped" or "running" or "external") _agentState = OwnRunning() ? "running" : "external";
                }
                catch (Exception ex)
                {
                    _statusError = OwnRunning() && _agentState == "starting" ? "" : "Could not read Syncthing's status: " + ex.Message;
                }
            }
            PostState();
        }
        finally
        {
            Interlocked.Exchange(ref _statusBusy, 0);
        }
    }

    // ---------- Start / stop ----------

    private void SetAgent(string state, string message)
    {
        _agentState = state;
        _agentMessage = message;
        PostState();
    }

    private async Task<string?> StartAsync()
    {
        if (!App.Installed) return "Install Syncthing first.";
        if (!ModuleHost.IsTestInstance && !OwnRunning() && AppsPaths.RunningImage(new[] { "syncthing" }) != null)
        {
            return "Another Syncthing (SyncTrayzor or your own install) is running. Its status is shown here; close it to run MultiKey's copy.";
        }
        await _agentLock.WaitAsync();
        try
        {
            if (OwnRunning()) return null;
            string? bad = App.CheckIntegrity();
            if (bad != null) return bad;
            SetAgent("starting", "Starting Syncthing");
            AppsPaths.GuardNoLinks(App.InstallDir, HomeDir);
            Directory.CreateDirectory(HomeDir);
            string home = AppsPaths.PathArg(HomeDir);
            if (!File.Exists(ConfigXml))
            {
                // First start: create keys and config.xml (syncthing generate), then adjust them before Syncthing reads them.
                SetAgent("starting", "Creating Syncthing's keys and settings");
                string? genError = await RunToEndAsync($"generate --home={home}", TimeSpan.FromSeconds(60));
                if (genError != null) { SetAgent("stopped", genError); return genError; }
                if (!File.Exists(ConfigXml)) { SetAgent("stopped", "Syncthing did not create its settings."); return "Syncthing did not create its settings."; }
                PrepareConfig(ConfigXml, ModuleHost.IsTestInstance);
            }
            HiddenProcess.StartHidden(App.MainExePath, $"serve --home={home} --no-browser --no-upgrade", App.InstallDir, _job, unelevated: ModuleHost.Elevated);
            var ep = SyncthingApi.ReadEndpoint(ConfigXml);
            var until = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(500);
                if (!OwnRunning()) { SetAgent("stopped", "Syncthing stopped right after it started."); return "Syncthing stopped right after it started. Its log is in " + HomeDir + "."; }
                ep ??= SyncthingApi.ReadEndpoint(ConfigXml);
                if (ep != null && await _api.HealthyAsync(ep))
                {
                    SetAgent("running", "");
                    _ = RefreshStatusAsync();
                    return null;
                }
            }
            SetAgent("running", "Syncthing started but its API does not answer yet.");
            return null;
        }
        catch (Exception ex)
        {
            SetAgent("stopped", ex.Message);
            return ex.Message;
        }
        finally
        {
            _agentLock.Release();
        }
    }

    /// <summary>Asks the managed Syncthing to shut down (REST), then ends what is left of it. Never touches another Syncthing.</summary>
    private async Task<string?> StopAsync()
    {
        await _agentLock.WaitAsync();
        try
        {
            if (!OwnRunning()) { SetAgent("stopped", ""); return null; }
            SetAgent("stopping", "Stopping Syncthing");
            var ep = SyncthingApi.ReadEndpoint(ConfigXml);
            if (ep != null) await _api.PostAsync(ep, "/rest/system/shutdown", null);
            var until = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < until && OwnRunning()) await Task.Delay(300);
            if (OwnRunning()) App.CloseAll(graceful: false);
            _status = null;
            _prevTotals = null;
            SetAgent("stopped", "");
            return null;
        }
        catch (Exception ex)
        {
            SetAgent("stopped", ex.Message);
            return ex.Message;
        }
        finally
        {
            _agentLock.Release();
        }
    }

    /// <summary>Runs syncthing.exe hidden in the job with <paramref name="args"/> and waits for it to exit. Returns an error or null.</summary>
    private async Task<string?> RunToEndAsync(string args, TimeSpan timeout)
    {
        int pid = HiddenProcess.StartHidden(App.MainExePath, args, App.InstallDir, _job, unelevated: ModuleHost.Elevated);
        try
        {
            using var p = Process.GetProcessById(pid);
            using var cts = new CancellationTokenSource(timeout);
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0 ? null : $"syncthing {args.Split(' ')[0]} failed (exit code {p.ExitCode}).";
        }
        catch (ArgumentException)
        {
            return null; // Already exited.
        }
        catch (OperationCanceledException)
        {
            return $"syncthing {args.Split(' ')[0]} did not finish in time.";
        }
    }

    /// <summary>
    /// Adjusts a freshly generated config.xml before the first start: no browser, upgrades off (MultiKey updates the verified
    /// copy). A test copy also stays off the network: loopback listen address, no discovery, relays, NAT or usage reports,
    /// and its own GUI port so it does not meet a real Syncthing on 8384.
    /// </summary>
    internal static void PrepareConfig(string path, bool offline)
    {
        var doc = XDocument.Load(path);
        var options = doc.Root?.Element("options");
        if (options == null) return;
        void Set(string name, string value)
        {
            var el = options.Element(name);
            if (el == null) options.Add(new XElement(name, value));
            else el.Value = value;
        }
        Set("startBrowser", "false");
        Set("autoUpgradeIntervalH", "0");
        if (offline)
        {
            options.Elements("listenAddress").Remove();
            options.Add(new XElement("listenAddress", "tcp://127.0.0.1:22099"));
            Set("globalAnnounceEnabled", "false");
            Set("localAnnounceEnabled", "false");
            Set("relaysEnabled", "false");
            Set("natEnabled", "false");
            Set("urAccepted", "-1");
            Set("crashReportingEnabled", "false");
            var address = doc.Root?.Element("gui")?.Element("address");
            if (address != null) address.Value = "127.0.0.1:8399";
        }
        doc.Save(path);
    }

    // ---------- Add folder ----------

    private void PickFolder(string label)
    {
        try
        {
            var ep = ActiveEndpoint();
            if (ep == null) { Report("Start Syncthing first."); return; }
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to sync with Syncthing" };
            if (dialog.ShowDialog(Ctx.MainWindow) != true) return;
            string folder = dialog.FolderName;
            _ = Task.Run(async () =>
            {
                string id = NewFolderId();
                var body = new JsonObject
                {
                    ["id"] = id,
                    ["label"] = string.IsNullOrWhiteSpace(label) ? Path.GetFileName(folder.TrimEnd('\\')) : label.Trim(),
                    ["path"] = folder,
                    ["type"] = "sendreceive"
                };
                string? error = await _api.PostAsync(ep, "/rest/config/folders", body);
                if (error == null) Ctx.Toast($"Syncthing now syncs {folder}. Share it with a device in Syncthing's web page.", "success");
                else Report(error);
                await RefreshStatusAsync();
            });
        }
        catch (Exception ex)
        {
            Report(ex.Message);
        }
    }

    /// <summary>A folder id in Syncthing's own style: two groups of five lowercase letters and digits.</summary>
    private static string NewFolderId()
    {
        const string chars = "abcdefghijkmnopqrstuvwxyz23456789";
        Span<char> s = stackalloc char[11];
        for (int i = 0; i < 11; i++) s[i] = i == 5 ? '-' : chars[RandomNumberGenerator.GetInt32(chars.Length)];
        return new string(s);
    }

    public override void Dispose()
    {
        base.Dispose();
        _job.Dispose(); // Kill-on-close: the managed Syncthing ends with the module.
        _api.Dispose();
    }
}
