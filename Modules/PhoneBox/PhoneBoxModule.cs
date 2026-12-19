using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using QRCoder;

namespace MultiKeyDashboard.Modules.PhoneBox;

/// <summary>
/// PhoneBox (https://github.com/ersinkoc/phonebox, MIT, by Ersin Koç): turns an old Android phone into a desk
/// panel and touch deck. This tab installs and updates the real PhoneBox agent from GitHub releases into
/// MultiKey's own folder, starts and stops it, opens its browser editor, shows Wi-Fi pairing and phone setup,
/// and can publish MultiKey data to the panel through PhoneBox's push API.
/// </summary>
public sealed class PhoneBoxModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private PhoneBoxSettings _settings = new();
    private PhoneBoxAgent _agent = null!;
    private PhoneBoxBridge _bridge = null!;
    private PhoneBoxInstallInfo? _installed;
    private PhoneBoxRelease? _latest;
    private DateTime _latestAt = DateTime.MinValue;
    private string _latestError = "";
    private PhoneBoxLiveInfo? _live;
    private string _busy = "";          // installing, uninstalling, starting, stopping
    private string _phase = "";
    private double _progress;
    private string _error = "";
    private string _apkQr = "";
    private string _apkQrFor = "";
    private long _pairAttempt;
    private System.Threading.Timer? _poll;
    private volatile bool _visible;
    private bool _disposed;
    private readonly CancellationTokenSource _cts = new();

    public string Id => "phonebox";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = _ctx.GetSettings<PhoneBoxSettings>();
        _agent = new PhoneBoxAgent();
        _agent.Exited += () => { _live = null; _bridge.Update(false); PostState(); };
        _bridge = new PhoneBoxBridge(_ctx, _agent, () => _settings);
        _installed = PhoneBoxInstallInfo.Load();

        _ctx.RegisterAction("phonebox.agent", target =>
        {
            string t = target.Trim().ToLowerInvariant();
            if (t is not ("start" or "stop" or "toggle")) return "Unknown target: use start, stop or toggle.";
            if (PhoneBoxInstallInfo.Load() == null) return "PhoneBox is not installed.";
            _ = Task.Run(async () =>
            {
                bool up = _agent.OwnRunning || _agent.AnyOwnFolderProcess();
                if (t == "start" || (t == "toggle" && !up)) await StartAgentAsync(fromKey: true);
                else await StopAgentAsync();
            });
            return null;
        });

        // A slow background check: is the agent up (for the bridge and the macro toggle)? Faster while the tab is visible.
        _poll = new System.Threading.Timer(_ => _ = PollAsync(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));

        if (_settings.StartWithMultiKey && _installed != null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
                if (!_disposed) await StartAgentAsync(fromKey: true);
            });
        }
    }

    public void OnPageReady() => PostState();

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "watch":
                _visible = ModuleContext.GetBool(payload, "on");
                _poll?.Change(TimeSpan.Zero, _visible ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15));
                if (_visible)
                {
                    PostState();
                    if (DateTime.UtcNow - _latestAt > TimeSpan.FromHours(6)) _ = CheckLatestAsync();
                }
                else
                {
                    _ = CancelPairingAsync();
                }
                break;
            case "check":
                _ = CheckLatestAsync();
                break;
            case "install":
                _ = InstallAsync();
                break;
            case "uninstall":
                _ = UninstallAsync();
                break;
            case "start":
                _ = StartAgentAsync(fromKey: false);
                break;
            case "stop":
                _ = StopAgentAsync();
                break;
            case "openEditor":
                OpenEditor(ModuleContext.GetString(payload, "path"));
                break;
            case "openUrl":
                OpenAllowedUrl(ModuleContext.GetString(payload, "url"));
                break;
            case "openLogs":
                Directory.CreateDirectory(PhoneBoxPaths.LogDir);
                Report(UserLauncher.Open(PhoneBoxPaths.LogDir));
                break;
            case "openFolder":
                if (Directory.Exists(PhoneBoxPaths.AppDir)) Report(UserLauncher.Open(PhoneBoxPaths.AppDir));
                break;
            case "pair":
                _ = StartPairingAsync();
                break;
            case "pairCancel":
                _ = CancelPairingAsync();
                break;
            case "installPhoneApp":
                _ = InstallPhoneAppAsync();
                break;
            case "setSettings":
                ApplySettings(payload);
                break;
            case "pushNow":
                _ = PushNowAsync();
                break;
            case "duo":
                _bridge.SetDuo(ModuleContext.GetBool(payload, "running"));
                break;
        }
    }

    // ---------- State ----------

    private void PostState()
    {
        if (_disposed) return;
        var release = _latest;
        bool installed = _installed != null;
        bool updateAvailable = installed && release != null && IsNewer(release.Version, _installed!.Version);
        var live = _live;
        _ctx.Post("phonebox.state", new
        {
            elevated = _ctx.IsElevated,
            testInstance = ModuleHost.IsTestInstance,
            busy = _busy,
            phase = _phase,
            progress = _progress,
            error = _error,
            installed = _installed == null ? null : new
            {
                version = _installed.Version,
                asset = _installed.Asset,
                zipSha256 = _installed.ZipSha256,
                signed = _installed.Signed,
                signature = _installed.Signature,
                runtime = _installed.Runtime,
                installedAt = _installed.InstalledAt.ToString("yyyy-MM-dd HH:mm"),
                folder = PhoneBoxPaths.AppDir
            },
            latest = release == null ? null : new
            {
                version = release.Version,
                url = release.HtmlUrl,
                published = release.Published == DateTime.MinValue ? "" : release.Published.ToLocalTime().ToString("yyyy-MM-dd"),
                asset = release.Agent?.Name ?? "",
                size = release.Agent?.Size ?? 0,
                sha256 = release.Agent?.Sha256 ?? "",
                apkName = release.Apk?.Name ?? "",
                apkUrl = release.Apk?.Url ?? "",
                apkSize = release.Apk?.Size ?? 0,
                apkQr = ApkQr(release.Apk?.Url)
            },
            latestError = _latestError,
            updateAvailable,
            rid = PhoneBoxInstaller.Rid,
            running = live != null,
            ownProcess = _agent.OwnRunning,
            pid = _agent.Pid,
            port = _agent.Port,
            settingsUrl = _agent.SettingsUrl,
            live = live == null ? null : new
            {
                version = live.Version,
                connected = live.Connected,
                via = live.Via,
                phones = live.Phones,
                unauthorized = live.Unauthorized,
                appMissing = live.AppMissing,
                usbProblem = live.UsbProblem,
                adbFound = live.AdbFound,
                configPath = live.ConfigPath,
                wifiConfigured = live.WifiConfigured,
                wifiActive = live.WifiActive,
                wifiPort = live.WifiPort,
                wifiRestartNeeded = live.WifiRestartNeeded
            },
            settings = _settings,
            bridge = new
            {
                active = _settings.Bridge && live != null,
                lastPush = _bridge.LastPush?.ToString("HH:mm:ss") ?? "",
                lastError = _bridge.LastError,
                keys = new[] { PhoneBoxBridge.KeyNowPlaying, PhoneBoxBridge.KeyMacros, PhoneBoxBridge.KeyMic, PhoneBoxBridge.KeyDuo }
            },
            paths = new
            {
                app = PhoneBoxPaths.AppDir,
                config = PhoneBoxPaths.ConfigDir,
                logs = PhoneBoxPaths.LogDir
            },
            runtimeUrl = PhoneBoxRuntime.DownloadUrl
        });
    }

    private async Task PollAsync()
    {
        if (_disposed) return;
        try
        {
            var live = await _agent.GetInfoAsync(ct: _cts.Token);
            bool changed = (live == null) != (_live == null) || _visible;
            _live = live;
            _bridge.Update(live != null);
            if (changed) PostState();
        }
        catch
        {
            // Never throw from the timer.
        }
    }

    private void ApplySettings(JsonElement payload)
    {
        var s = ModuleContext.Read<PhoneBoxSettings>(payload);
        if (s == null) return;
        _settings = s;
        _ctx.SaveSettings(_settings);
        _bridge.Update(_live != null);
        PostState();
    }

    // ---------- Releases ----------

    private async Task CheckLatestAsync()
    {
        try
        {
            _latest = await PhoneBoxInstaller.GetLatestAsync(_cts.Token);
            _latestError = _latest.Agent == null ? $"The latest release ({_latest.Version}) has no Windows agent for {PhoneBoxInstaller.Rid}." : "";
        }
        catch (Exception ex)
        {
            _latestError = "Could not check GitHub: " + ex.Message;
        }
        _latestAt = DateTime.UtcNow;
        PostState();
    }

    private async Task InstallAsync()
    {
        if (_busy.Length > 0) return;
        _busy = "installing";
        _error = "";
        SetProgress("Checking the latest release", 0);
        bool wasRunning = _live != null && (_agent.OwnRunning || _agent.AnyOwnFolderProcess());
        try
        {
            var release = await PhoneBoxInstaller.GetLatestAsync(_cts.Token);
            _latest = release;
            _latestAt = DateTime.UtcNow;
            _installed = await PhoneBoxInstaller.InstallAsync(release, SetProgress, StopAgentForSwapAsync, _cts.Token);
            _ctx.Toast($"PhoneBox {release.Version} is installed.", "success");
        }
        catch (Exception ex) when (!_disposed)
        {
            _error = ex.Message;
            _ctx.Toast("PhoneBox: " + ex.Message, "error");
        }
        finally
        {
            _busy = "";
            _phase = "";
            _progress = 0;
            PostState();
        }
        if (wasRunning && _installed != null) await StartAgentAsync(fromKey: true);
    }

    private async Task StopAgentForSwapAsync()
    {
        if (_agent.OwnRunning || _agent.AnyOwnFolderProcess()) await _agent.StopAsync();
        _live = null;
    }

    private async Task UninstallAsync()
    {
        if (_busy.Length > 0) return;
        _busy = "uninstalling";
        PostState();
        try
        {
            await StopAgentForSwapAsync();
            _installed = null;
            await PhoneBoxInstaller.UninstallAsync();
            _ctx.Toast("PhoneBox was removed. Its settings stay in " + PhoneBoxPaths.ConfigDir + ".", "success");
        }
        catch (Exception ex)
        {
            _ctx.Toast("PhoneBox: " + ex.Message, "error");
        }
        finally
        {
            _busy = "";
            PostState();
        }
    }

    private void SetProgress(string phase, double progress)
    {
        _phase = phase;
        _progress = progress;
        PostState();
    }

    // ---------- Run ----------

    private async Task StartAgentAsync(bool fromKey)
    {
        if (_busy.Length > 0) return;
        _busy = "starting";
        _error = "";
        PostState();
        string? error;
        try
        {
            error = await _agent.StartAsync(_installed ?? PhoneBoxInstallInfo.Load(), _cts.Token);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        _busy = "";
        _live = await _agent.GetInfoAsync();
        _bridge.Update(_live != null);
        if (error != null)
        {
            _error = error;
            if (fromKey) _ctx.Notify("PhoneBox", error);
            else _ctx.Toast(error, "error");
        }
        PostState();
    }

    private async Task StopAgentAsync()
    {
        if (_busy.Length > 0) return;
        if (!_agent.OwnRunning && !_agent.AnyOwnFolderProcess())
        {
            if (_live != null) _ctx.Toast("This PhoneBox was not started by MultiKey. Quit it from its tray icon.", "info");
            return;
        }
        _busy = "stopping";
        PostState();
        await _agent.StopAsync();
        _busy = "";
        _live = await _agent.GetInfoAsync();
        _bridge.Update(_live != null);
        PostState();
    }

    // ---------- Editor, pairing, phone ----------

    private void OpenEditor(string path)
    {
        // Only paths of the agent's own settings page on 127.0.0.1 (for example "#pages").
        string suffix = path.StartsWith('#') && path.Length < 64 && path.Skip(1).All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? path : "";
        Report(UserLauncher.Open(_agent.SettingsUrl + suffix));
    }

    private static readonly string[] AllowedUrlPrefixes =
    {
        PhoneBoxPaths.RepoUrl,
        "https://dotnet.microsoft.com/",
        "https://developer.android.com/",
        "https://ersinkoc.github.io/phonebox"
    };

    private void OpenAllowedUrl(string url)
    {
        if (AllowedUrlPrefixes.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            Report(UserLauncher.Open(uri.AbsoluteUri));
        }
    }

    /// <summary>Wi-Fi pairing (POST /api/pair/start, local only): the agent's own QR code and link.</summary>
    private async Task StartPairingAsync()
    {
        var (ok, body, error) = await _agent.PostAsync("/api/pair/start");
        if (!ok || body == null)
        {
            _ctx.Post("phonebox.pair", new { error = error.Length > 0 ? error : "PhoneBox is not running." });
            return;
        }
        bool enabled = body["enabled"]?.GetValueKind() == JsonValueKind.True;
        if (!enabled)
        {
            bool configured = body["configured"]?.GetValueKind() == JsonValueKind.True;
            _ctx.Post("phonebox.pair", new
            {
                enabled = false,
                configured,
                error = configured
                    ? "Wi-Fi is switched on in PhoneBox but needs a restart of the agent to apply."
                    : "Wi-Fi pairing is off in PhoneBox. Turn it on in the editor under General › Wi-Fi & Tailscale."
            });
            return;
        }
        _pairAttempt = body["attempt"]?.GetValueKind() == JsonValueKind.Number ? body["attempt"]!.GetValue<long>() : 0;
        _ctx.Post("phonebox.pair", new
        {
            enabled = true,
            pc = Text(body["pc"]),
            port = body["port"]?.GetValueKind() == JsonValueKind.Number ? body["port"]!.GetValue<int>() : 0,
            hosts = (body["hosts"] as JsonArray)?.Select(h => Text(h)).Where(h => h.Length > 0).ToList() ?? new List<string>(),
            check = Text(body["check"]),
            expiresAt = body["expiresAt"]?.GetValueKind() == JsonValueKind.Number ? body["expiresAt"]!.GetValue<long>() : 0,
            // The agent draws the QR code as SVG; the page shows it as an image (an <img> never runs script).
            qr = SvgDataUrl(Text(body["qr"]))
        });
    }

    private async Task CancelPairingAsync()
    {
        if (_pairAttempt == 0) return;
        long attempt = _pairAttempt;
        _pairAttempt = 0;
        await _agent.PostAsync($"/api/pair/cancel?attempt={attempt}");
    }

    private async Task InstallPhoneAppAsync()
    {
        _ctx.Toast("Installing the PhoneBox app on the phone over USB… Accept the prompt on the phone if it asks.", "info");
        var (ok, _, error) = await _agent.PostAsync("/api/phone/install");
        _ctx.Toast(ok ? "The PhoneBox app is installed on the phone." : "PhoneBox: " + error, ok ? "success" : "error");
        await PollAsync();
    }

    private async Task PushNowAsync()
    {
        if (_live == null)
        {
            _ctx.Toast("Start PhoneBox first.", "error");
            return;
        }
        await _bridge.PushNowAsync();
        _ctx.Toast(_bridge.LastError.Length == 0 ? "Sent to PhoneBox." : "PhoneBox: " + _bridge.LastError, _bridge.LastError.Length == 0 ? "success" : "error");
        PostState();
    }

    // ---------- Helpers ----------

    private string ApkQr(string? url)
    {
        if (string.IsNullOrEmpty(url)) return "";
        if (_apkQrFor == url) return _apkQr;
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(data);
            _apkQr = "data:image/png;base64," + Convert.ToBase64String(png.GetGraphic(8));
            _apkQrFor = url;
        }
        catch
        {
            _apkQr = "";
        }
        return _apkQr;
    }

    private static string SvgDataUrl(string svg) =>
        svg.TrimStart().StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
            ? "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg))
            : "";

    private static string Text(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : "";

    /// <summary>Semantic comparison of "0.11.7"-style versions (a pre-release suffix is ignored).</summary>
    internal static bool IsNewer(string candidate, string current)
    {
        static Version Parse(string v)
        {
            string core = v.Split('-', '+')[0];
            return Version.TryParse(core.Count(c => c == '.') == 0 ? core + ".0" : core, out var parsed) ? parsed : new Version(0, 0);
        }
        return Parse(candidate) > Parse(current);
    }

    private void Report(string? error)
    {
        if (error != null) _ctx.Toast(error, "error");
    }

    public void Dispose()
    {
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        _poll?.Dispose();
        _bridge?.Dispose();
        _agent?.Dispose(); // Closes the job: an agent MultiKey started ends with it.
        _cts.Dispose();
    }
}
