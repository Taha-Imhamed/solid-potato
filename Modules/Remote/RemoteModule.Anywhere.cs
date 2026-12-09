using System.IO;
using System.Net;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Phone remote, part 3: access from anywhere (Cloudflare quick tunnel), the PIN for internet
/// visitors and their sessions.
/// </summary>
public sealed partial class RemoteModule
{
    private RemoteAuth _auth = new();
    private RemoteTunnel _tunnel = null!;
    private System.Threading.Timer? _sessionsSaveTimer;
    private System.Threading.Timer? _tunnelStateTimer;
    private int _tunnelStateDirty;
    private string _lastTunnelUrl = "";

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

        _tunnel = new RemoteTunnel(_ctx.DataDirectory);
        _tunnel.Changed += OnTunnelChanged;
    }

    /// <summary>At app start: bring the tunnel back if it was on (only with a PIN and an already verified download).</summary>
    private void ResumeTunnel()
    {
        if (!_settings.TunnelEnabled) return;
        if (!_auth.HasPin || !_tunnel.Downloaded)
        {
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            return;
        }
        StartTunnel(allowDownload: false);
    }

    private void DisposeAnywhere()
    {
        _sessionsSaveTimer?.Dispose();
        _tunnelStateTimer?.Dispose();
        try { _tunnel?.Dispose(); } catch { }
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
                if (_settings.TunnelEnabled)
                {
                    _ctx.Toast("Turn off access from anywhere first.", "error");
                    return true;
                }
                try
                {
                    if (File.Exists(_tunnel.ExePath)) File.Delete(_tunnel.ExePath);
                    _ctx.Toast("Removed the downloaded cloudflared.", "success");
                }
                catch (Exception ex)
                {
                    _ctx.Toast("Could not remove cloudflared: " + ex.Message, "error");
                }
                SendState();
                return true;
            default:
                return false;
        }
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
            _server?.StopTunnelListener();
            ReleaseServerIfIdle();
            lock (_clientsLock)
            {
                foreach (var c in _clients.Values.Where(c => c.Remote)) c.Live = 0;
            }
        }
        SendState();
    }

    private void StartTunnel(bool allowDownload)
    {
        var server = EnsureServer();
        string? error = server.StartTunnelListener();
        if (error != null)
        {
            ReleaseServerIfIdle();
            _settings.TunnelEnabled = false;
            _ctx.SaveSettings(_settings);
            _ctx.Toast("Access from anywhere: " + error, "error");
            return;
        }
        ReleaseServerIfIdle(); // Starts the shortcut watcher now that a server exists.
        _tunnel.Start(server.TunnelPort, allowDownload);
    }

    private void OnTunnelChanged()
    {
        string url = _tunnel.Url;
        if (url != _lastTunnelUrl)
        {
            _lastTunnelUrl = url;
            if (url.Length > 0) _ctx.Toast("Access from anywhere is ready. The link is new: scan the QR code again.", "success");
        }
        // Download progress changes often: at most a few updates a second.
        if (Interlocked.Exchange(ref _tunnelStateDirty, 1) == 0)
        {
            try { _tunnelStateTimer?.Change(200, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private string TunnelLink => _tunnel.Url.Length > 0 ? _tunnel.Url + "/?t=" + _token : "";

    private object TunnelPayload()
    {
        string link = TunnelLink;
        return new
        {
            enabled = _settings.TunnelEnabled,
            state = _settings.TunnelEnabled ? _tunnel.State : "off",
            progress = _tunnel.Progress,
            url = link,
            host = _tunnel.Url,
            qr = link.Length > 0 && _settings.TunnelEnabled ? QrDataUrl(link) : null,
            error = _tunnel.Error,
            signer = _tunnel.Signer,
            version = _tunnel.Version,
            downloaded = _tunnel.Downloaded,
            since = _tunnel.UrlSince?.ToString("o"),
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
