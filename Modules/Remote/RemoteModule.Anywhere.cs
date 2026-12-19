using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Phone remote, part 3: access from anywhere (Microsoft Dev Tunnels or a Cloudflare quick tunnel), the
/// provider choice with a quick check of Cloudflare's port 7844, the PIN for internet visitors and their sessions.
/// </summary>
public sealed partial class RemoteModule
{
    private const string DevTunnels = "devtunnels";
    private const string Cloudflare = "cloudflare";
    private const string ReachHost = "region1.v2.argotunnel.com";
    private const int ReachPort = 7844;

    private RemoteAuth _auth = new();
    private TunnelLog _tunnelLog = null!;
    private RemoteTunnel _tunnel = null!;
    private RemoteDevTunnel _devTunnel = null!;
    private System.Threading.Timer? _sessionsSaveTimer;
    private System.Threading.Timer? _tunnelStateTimer;
    private int _tunnelStateDirty;
    private string _lastTunnelUrl = "";

    // Cloudflare reachability (TCP connect to ReachHost:7844): unknown, checking, open, blocked, offline.
    private string _reachState = "unknown";
    private string _reachDetail = "";
    private DateTime _reachAt = DateTime.MinValue;
    private int _reachRunning;
    private readonly List<Action> _reachThen = new();
    private bool _resumePending;

    private void StartAnywhere()
    {
        _auth.Load(_settings.PinHash, _settings.Sessions);
        _auth.SessionsChanged += OnSessionsChanged;
        _auth.LockedOut += message =>
        {
            _ctx.Notify("Phone remote", message);
            _ctx.Toast(message, "error");
        };
        _sessionsSaveTimer = new System.Threading.Timer(_ => _ctx.OnUi(PersistSessions), null, Timeout.Infinite, Timeout.Infinite);
        _tunnelStateTimer = new System.Threading.Timer(_ => { Interlocked.Exchange(ref _tunnelStateDirty, 0); _ctx.OnUi(SendState); }, null, Timeout.Infinite, Timeout.Infinite);

        if (_settings.TunnelProvider is not (DevTunnels or Cloudflare)) _settings.TunnelProvider = "";
        _tunnelLog = new TunnelLog(Path.Combine(_ctx.DataDirectory, "remote-tunnel.log"));
        _tunnel = new RemoteTunnel(_ctx.DataDirectory, _tunnelLog);
        _tunnel.Changed += OnTunnelChanged;
        _devTunnel = new RemoteDevTunnel(_ctx.DataDirectory, _tunnelLog, _settings.DevTunnelId);
        _devTunnel.Changed += OnTunnelChanged;
        _devTunnel.Notice += (message, kind) => _ctx.Toast(message, kind);
        _devTunnel.TunnelIdChanged += id => _ctx.OnUi(() =>
        {
            if (_settings.DevTunnelId == id) return;
            _settings.DevTunnelId = id;
            _settings.DevTunnelUrl = "";
            _ctx.SaveSettings(_settings);
        });
    }

    /// <summary>The provider in use: the stored one, or (not decided yet) Dev Tunnels when Cloudflare's port is blocked.</summary>
    private string Provider => _settings.TunnelProvider.Length > 0 ? _settings.TunnelProvider : _reachState == "blocked" ? DevTunnels : Cloudflare;

    private IRemoteTunnel CurrentTunnel => Provider == DevTunnels ? _devTunnel : _tunnel;

    /// <summary>At app start: bring the tunnel back if it was on (only with a PIN; never downloads anything).</summary>
    private void ResumeTunnel()
    {
        if (!_settings.TunnelEnabled) return;
        if (!_auth.HasPin)
        {
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            return;
        }
        if (_settings.TunnelProvider.Length == 0)
        {
            // Settings from before the provider choice: test the network first (4 s at most, in the background).
            _resumePending = true;
            CheckReach(force: true, then: () =>
            {
                _resumePending = false;
                ResumeTunnelNow();
            });
            return;
        }
        ResumeTunnelNow();
    }

    private void ResumeTunnelNow()
    {
        if (!_settings.TunnelEnabled || _disposed) return;
        if (Provider == Cloudflare && !_tunnel.Downloaded)
        {
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            SendState();
            return;
        }
        // Dev Tunnels without the tool: shows "not downloaded" with a download button.
        StartTunnel(allowDownload: false);
    }

    /// <summary>The Phone remote view was opened: refresh the network check and the Dev Tunnels sign-in (both cached).</summary>
    private void RefreshAnywhere()
    {
        CheckReach(force: false);
        if (Provider == DevTunnels) _devTunnel.RefreshAccount(force: false);
    }

    private void DisposeAnywhere()
    {
        _sessionsSaveTimer?.Dispose();
        _tunnelStateTimer?.Dispose();
        try { _tunnel?.Dispose(); } catch { }
        try { _devTunnel?.Dispose(); } catch { }
        try
        {
            _settings.Sessions = _auth.Snapshot();
            _ctx.SaveSettings(_settings);
        }
        catch
        {
            // Closing: best effort.
        }
    }

    private bool HandleAnywhere(string type, JsonElement payload)
    {
        switch (type)
        {
            case "setTunnel":
                SetTunnel(ModuleContext.GetBool(payload, "enabled"));
                return true;
            case "setTunnelProvider":
                SetProvider(ModuleContext.GetString(payload, "provider"));
                return true;
            case "checkNetwork":
                CheckReach(force: true);
                return true;
            case "devDownload":
                _devTunnel.DownloadTool();
                return true;
            case "devLogin":
                _devTunnel.BeginLogin(github: ModuleContext.GetBool(payload, "github"));
                return true;
            case "devLoginCancel":
                _devTunnel.CancelLogin();
                return true;
            case "devOpenLogin":
            {
                // Only the page the CLI printed, and only if it is one of the known sign-in hosts.
                string url = _devTunnel.SafeLoginUrl;
                if (url.Length > 0 && UserLauncher.Open(url) is { } error) _ctx.Toast("Could not open the browser: " + error, "error");
                return true;
            }
            case "devCopyCode":
                CopyToClipboard(_devTunnel.LoginCode, "Code copied.");
                return true;
            case "devRefreshAccount":
                _devTunnel.RefreshAccount(force: true);
                return true;
            case "devLogout":
                if (_settings.TunnelEnabled && Provider == DevTunnels) SetTunnel(false);
                _ = Task.Run(async () =>
                {
                    string? error = await _devTunnel.LogoutAsync();
                    _ctx.Toast(error ?? "Signed out of Dev Tunnels on this PC.", error == null ? "success" : "error");
                });
                return true;
            case "devDeleteTunnel":
                if (_settings.TunnelEnabled && Provider == DevTunnels)
                {
                    _ctx.Toast("Turn off access from anywhere first.", "error");
                    return true;
                }
                _ = Task.Run(async () =>
                {
                    string? error = await _devTunnel.DeleteTunnelAsync();
                    _ctx.Toast(error ?? "Tunnel deleted. Turning access from anywhere on again creates a new link.", error == null ? "success" : "error");
                    _ctx.OnUi(SendState);
                });
                return true;
            case "setPin":
                SetPin(ModuleContext.GetString(payload, "pin"));
                return true;
            case "clearPin":
                if (_settings.TunnelEnabled) SetTunnel(false);
                _auth.SetPinHash("");
                _settings.PinHash = "";
                _ctx.SaveSettings(_settings);
                _server?.DropRemoteClients();
                _ctx.Toast("PIN removed. Access from anywhere is off.", "success");
                SendState();
                return true;
            case "setNotifyRemote":
                _settings.NotifyRemote = ModuleContext.GetBool(payload, "on");
                _ctx.SaveSettings(_settings);
                SendState();
                return true;
            case "revokeSession":
                if (_auth.Revoke(ModuleContext.GetString(payload, "id"))) _server?.DropRevokedClients();
                SendState();
                return true;
            case "revokeAllSessions":
                _auth.RevokeAll();
                _server?.DropRemoteClients();
                _ctx.Toast("Every phone connected from outside was signed out.", "success");
                SendState();
                return true;
            case "removeTunnelTool":
                RemoveTool(ModuleContext.GetString(payload, "provider") == DevTunnels ? DevTunnels : Cloudflare);
                return true;
            default:
                return false;
        }
    }

    private void RemoveTool(string provider)
    {
        bool dev = provider == DevTunnels;
        if (_settings.TunnelEnabled && Provider == provider)
        {
            _ctx.Toast("Turn off access from anywhere first.", "error");
            return;
        }
        if (dev && _devTunnel.LoginState is "starting" or "waiting" or "finishing")
        {
            _ctx.Toast("Finish or cancel the sign-in first.", "error");
            return;
        }
        string path = dev ? _devTunnel.ExePath : _tunnel.ExePath;
        string name = dev ? "devtunnel" : "cloudflared";
        try
        {
            if (File.Exists(path)) File.Delete(path);
            _ctx.Toast($"Removed the downloaded {name}.", "success");
        }
        catch (Exception ex)
        {
            _ctx.Toast($"Could not remove {name}: " + ex.Message, "error");
        }
        SendState();
    }

    private void SetPin(string pin)
    {
        string? error = RemoteAuth.ValidateNewPin(pin);
        if (error != null)
        {
            _ctx.Toast(error, "error");
            return;
        }
        // PBKDF2 takes a moment: hash off the UI thread.
        _ = Task.Run(() =>
        {
            string hash = RemoteAuth.HashPin(pin);
            _ctx.OnUi(() =>
            {
                bool had = _auth.HasPin;
                _auth.SetPinHash(hash); // Signs everyone out.
                _settings.PinHash = hash;
                _settings.Sessions = new();
                _ctx.SaveSettings(_settings);
                _server?.DropRemoteClients();
                _ctx.Toast(had ? "PIN changed. Phones connected from outside need to enter the new PIN." : "PIN saved.", "success");
                SendState();
            });
        });
    }

    private void SetTunnel(bool enabled)
    {
        if (enabled)
        {
            if (!_auth.HasPin)
            {
                _ctx.Toast("Set a PIN first: phones that connect from outside must enter it.", "error");
                SendState();
                return;
            }
            _settings.TunnelEnabled = true;
            _ctx.SaveSettings(_settings);
            StartTunnel(allowDownload: true);
        }
        else
        {
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            _tunnel.Stop();
            _devTunnel.Stop();
            _server?.StopTunnelListener();
            ReleaseServerIfIdle();
            lock (_clientsLock)
            {
                foreach (var c in _clients.Values.Where(c => c.Remote)) c.Live = 0;
            }
        }
        SendState();
    }

    /// <summary>The user picked a provider: store it; restart the tunnel with it if it is on; fetch Dev Tunnels' tool.</summary>
    private void SetProvider(string provider)
    {
        if (provider is not (DevTunnels or Cloudflare)) return;
        string before = Provider;
        _settings.TunnelProvider = provider;
        _settings.TunnelProviderChosen = true;
        _ctx.SaveSettings(_settings);
        if (_settings.TunnelEnabled && before != provider)
        {
            StartTunnel(allowDownload: true);
        }
        else if (provider == DevTunnels)
        {
            if (!_devTunnel.Downloaded) _devTunnel.DownloadTool();
            else _devTunnel.RefreshAccount(force: false);
        }
        SendState();
    }

    private void StartTunnel(bool allowDownload)
    {
        bool dev = Provider == DevTunnels;
        var server = EnsureServer();
        string? error = dev ? StartDevTunnelListener(server) : server.StartTunnelListener();
        if (error != null)
        {
            ReleaseServerIfIdle();
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            _ctx.Toast("Access from anywhere: " + error, "error");
            return;
        }
        ReleaseServerIfIdle(); // Starts the shortcut watcher now that a server exists.
        server.TunnelViaDevTunnels = dev;
        if (dev)
        {
            _tunnel.Stop();
            _devTunnel.Start(server.TunnelPort, allowDownload);
        }
        else
        {
            _devTunnel.Stop();
            _tunnel.Start(server.TunnelPort, allowDownload);
        }
    }

    /// <summary>
    /// The dev tunnel forwards to a fixed loopback port (its link contains the port): the stored one, or a
    /// new random one outside Windows' ephemeral range (then stored; the tunnel's port is updated to match).
    /// </summary>
    private string? StartDevTunnelListener(RemoteServer server)
    {
        int stored = _settings.DevTunnelPort;
        if (stored is >= 1024 and <= 65535 && server.StartTunnelListener(stored) == null) return null;
        string? error = null;
        for (int i = 0; i < 20; i++)
        {
            int port = RandomNumberGenerator.GetInt32(20000, 45000);
            error = server.StartTunnelListener(port);
            if (error != null) continue;
            if (stored != 0) _ctx.Toast($"Port {stored} is in use on this PC: the Dev Tunnels link changes once.", "info");
            _settings.DevTunnelPort = port;
            _ctx.SaveSettings(_settings);
            return null;
        }
        return error ?? "No free local port.";
    }

    // ---------- Cloudflare reachability ----------

    /// <summary>
    /// TCP connect to Cloudflare's tunnel edge on 7844 (4 s timeout) in the background. Cached for 5 minutes
    /// unless forced. <paramref name="then"/> runs on the UI thread after the result is applied.
    /// </summary>
    private void CheckReach(bool force, Action? then = null)
    {
        if (then != null) lock (_reachThen) _reachThen.Add(then);
        if (!force && _reachState is "open" or "blocked" && DateTime.UtcNow - _reachAt < TimeSpan.FromMinutes(5))
        {
            RunReachThen();
            return;
        }
        if (Interlocked.Exchange(ref _reachRunning, 1) == 1) return; // The running check calls "then".
        _reachState = "checking";
        _ctx.OnUi(SendState);
        _ = Task.Run(async () =>
        {
            string state;
            string detail = "";
            try
            {
                using var client = new TcpClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await client.ConnectAsync(ReachHost, ReachPort, timeout.Token);
                state = "open";
            }
            catch (OperationCanceledException)
            {
                state = "blocked";
                detail = $"No answer from {ReachHost} on port {ReachPort} within 4 seconds.";
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData)
            {
                state = "offline";
                detail = "Could not look up Cloudflare's tunnel server. Is the PC online?";
            }
            catch (SocketException ex)
            {
                state = "blocked";
                detail = ex.SocketErrorCode == SocketError.ConnectionRefused ? $"Port {ReachPort} was refused." : ex.Message;
            }
            catch (Exception ex)
            {
                state = "offline";
                detail = ex.Message;
            }
            _ctx.OnUi(() =>
            {
                _reachState = state;
                _reachDetail = detail;
                _reachAt = DateTime.UtcNow;
                Interlocked.Exchange(ref _reachRunning, 0);
                ApplyReach();
                RunReachThen();
                SendState();
            });
        });
    }

    private void RunReachThen()
    {
        List<Action> actions;
        lock (_reachThen)
        {
            actions = _reachThen.ToList();
            _reachThen.Clear();
        }
        foreach (var action in actions) _ctx.OnUi(action);
    }

    /// <summary>
    /// Settles a provider the user didn't pick: Dev Tunnels when Cloudflare is blocked, else Cloudflare.
    /// A provider the user picked stays (the view shows the warning instead).
    /// </summary>
    private void ApplyReach()
    {
        if (_settings.TunnelProviderChosen || _reachState is not ("open" or "blocked")) return;
        string want = _reachState == "blocked" ? DevTunnels : _settings.TunnelProvider.Length > 0 ? _settings.TunnelProvider : Cloudflare;
        if (want == _settings.TunnelProvider) return;
        bool wasCloudflareOnline = _settings.TunnelEnabled && Provider == Cloudflare && _tunnel.State == "running";
        string before = Provider;
        _settings.TunnelProvider = want;
        _ctx.SaveSettings(_settings);
        if (want == DevTunnels && before == Cloudflare) _tunnel.Stop();
        // Switch a tunnel that is on (and not working through Cloudflare anyway); never downloads by itself.
        if (_settings.TunnelEnabled && !_resumePending && !wasCloudflareOnline && before != want) StartTunnel(allowDownload: false);
    }

    // ---------- State ----------

    private void OnTunnelChanged()
    {
        var current = CurrentTunnel;
        string url = current.Url;
        if (url != _lastTunnelUrl)
        {
            _lastTunnelUrl = url;
            if (url.Length > 0 && ReferenceEquals(current, _devTunnel))
            {
                _ctx.OnUi(() =>
                {
                    bool same = url == _settings.DevTunnelUrl;
                    if (!same)
                    {
                        _settings.DevTunnelUrl = url;
                        _ctx.SaveSettings(_settings);
                    }
                    _ctx.Toast(same
                        ? "Access from anywhere is online. Your link is the same as before."
                        : "Access from anywhere is ready. Scan the QR code once: this link stays the same.", "success");
                });
            }
            else if (url.Length > 0)
            {
                _ctx.Toast("Access from anywhere is ready. The link is new: scan the QR code again.", "success");
            }
        }
        // Download progress changes often: at most a few updates a second.
        if (Interlocked.Exchange(ref _tunnelStateDirty, 1) == 0)
        {
            try { _tunnelStateTimer?.Change(200, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private string TunnelLink => CurrentTunnel.Url.Length > 0 ? CurrentTunnel.Url + "/?t=" + _token : "";

    private object TunnelPayload()
    {
        var current = CurrentTunnel;
        bool dev = ReferenceEquals(current, _devTunnel);
        string link = TunnelLink;
        string state = _settings.TunnelEnabled ? current.State : "off";
        bool showLog = state is "error" or "restarting" || (state is "connecting" or "starting" or "preparing" && current.Error.Length > 0);
        var d = _devTunnel;
        return new
        {
            enabled = _settings.TunnelEnabled,
            provider = Provider,
            providerChosen = _settings.TunnelProviderChosen,
            providerDecided = _settings.TunnelProvider.Length > 0,
            reach = new { state = _reachState, detail = _reachDetail, host = ReachHost, port = ReachPort },
            cloudflareBlocked = _tunnel.Blocked,
            state,
            progress = current.Progress,
            url = link,
            host = current.Url,
            stable = dev,
            qr = link.Length > 0 && _settings.TunnelEnabled ? QrDataUrl(link) : null,
            error = current.Error,
            logTail = showLog ? _tunnelLog.Tail(8) : new List<string>(),
            signer = current.Signer,
            version = current.Version,
            downloaded = current.Downloaded,
            cloudflareDownloaded = _tunnel.Downloaded,
            since = current.UrlSince?.ToString("o"),
            dev = new
            {
                downloaded = d.Downloaded,
                toolState = d.ToolState,
                toolError = d.ToolError,
                progress = d.Progress,
                signer = d.Signer,
                version = d.Version,
                accountChecked = d.AccountChecked,
                accountChecking = d.AccountChecking,
                loggedIn = d.LoggedIn,
                account = d.AccountName,
                accountProvider = d.AccountProvider,
                login = new
                {
                    state = d.LoginState,
                    kind = d.LoginKind,
                    url = d.SafeLoginUrl,
                    code = d.LoginCode,
                    error = d.LoginError
                },
                tunnelId = d.TunnelId,
                lastUrl = _settings.DevTunnelUrl,
                operation = d.Operation
            },
            pinSet = _auth.HasPin,
            notify = _settings.NotifyRemote,
            sessions = _auth.Snapshot().Select(s => new
            {
                id = s.Id,
                ip = s.Ip,
                device = DescribeAgent(s.UserAgent),
                userAgent = s.UserAgent,
                created = s.Created.ToString("o"),
                lastSeen = s.LastSeen.ToString("o"),
                expires = s.Expires.ToString("o")
            }).ToList()
        };
    }

    private void OnSessionsChanged(bool persist)
    {
        if (persist)
        {
            try { _sessionsSaveTimer?.Change(500, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
        else if (Interlocked.Exchange(ref _tunnelStateDirty, 1) == 0)
        {
            try { _tunnelStateTimer?.Change(1000, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private void PersistSessions()
    {
        if (_disposed) return;
        _settings.Sessions = _auth.Snapshot();
        _ctx.SaveSettings(_settings);
        SendState();
    }

    // ---------- IRemoteHost: internet visitors (server threads) ----------

    public bool RemoteAllowed => _settings.TunnelEnabled && _auth.HasPin;

    public string? CheckSession(string? cookie, IPAddress ip, string userAgent)
    {
        string? hash = _auth.Validate(cookie, out bool wasIdle);
        if (hash != null && wasIdle && _settings.NotifyRemote)
        {
            _ctx.Notify("Phone remote", $"{DescribeAgent(userAgent)} connected from outside ({ip}).");
        }
        return hash;
    }

    public bool SessionValid(string sessionHash) => _auth.IsValidHash(sessionHash);

    public async Task<PinResult> TryPinAsync(IPAddress ip, string pin, string userAgent)
    {
        if (!RemoteAllowed) return new PinResult(false, null, "Access from anywhere is turned off.", 0);
        var result = await _auth.TryPinAsync(ip, pin, userAgent);
        if (result.Ok && _settings.NotifyRemote)
        {
            _ctx.Notify("Phone remote", $"{DescribeAgent(userAgent)} signed in from outside ({ip}). Sign it out in Phone remote if this wasn't you.");
        }
        return result;
    }

    public void SignOut(string sessionHash) => _auth.Revoke(sessionHash);
}
