using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiKeyDashboard.Modules.Media;
using QRCoder;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Phone remote: a token-protected web page on the LAN that shows the user's shortcuts (or a
/// Stream Deck style button deck) as a touch button pad, plus now playing, volume, power controls
/// and Wake-on-LAN. Optionally reachable from anywhere through Microsoft Dev Tunnels or a Cloudflare
/// quick tunnel, with a PIN.
/// Page side: wwwroot/modules/remote.js; phone page: wwwroot/remote/.
/// This file: lifetime, LAN server, page messages, connected phones, the shared host API.
/// Other parts: RemoteModule.Deck.cs, .Anywhere.cs, .Power.cs, .Wake.cs, .Share.cs (files, text,
/// shared clipboard, Find my PC).
/// </summary>
public sealed partial class RemoteModule : IAppModule, IRemoteHost
{
    private const int DefaultPort = 8787;
    private static readonly string[] IconDirs = { "custom", "favicons", "apps", "media" };

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private RemoteServer? _server;
    private string? _serverError;
    private volatile string _token = "";
    private readonly object _clientsLock = new();
    private readonly Dictionary<string, PhoneClient> _clients = new();
    private readonly Dictionary<string, byte[]> _assetCache = new();
    private readonly Dictionary<string, string> _qrCache = new();
    private System.Threading.Timer? _clientsTimer;
    private System.Threading.Timer? _bindingsTimer;
    private System.Threading.Timer? _volumeTimer;
    private int _clientsDirty;
    private int _volumeDirty;
    private string _bindingsSignature = "";
    private List<LanAddress> _addresses = new();
    private Dictionary<int, (string Category, string Name)> _profiles = new();
    private (bool Checked, bool Exists, int Port) _firewall;
    private MediaSessionService? _media;
    private MasterVolume? _volume;
    private bool _disposed;

    public string Id => "remote";

    private sealed class Settings
    {
        /// <summary>Home network (LAN) access.</summary>
        public bool Enabled { get; set; }
        public int Port { get; set; } = DefaultPort;
        public string Token { get; set; } = "";
        public string PreferredIp { get; set; } = "";
        /// <summary>Advanced/testing: listen on this address only (default: all interfaces).</summary>
        public string BindAddress { get; set; } = "";
        public List<string> HiddenCategories { get; set; } = new();
        public List<string> HiddenBindings { get; set; } = new();
        /// <summary>Port of the firewall rule this app added (0 = none).</summary>
        public int FirewallPort { get; set; }

        // Button deck
        public DeckConfig Deck { get; set; } = new();
        /// <summary>Show the automatic "Shortcuts" page (all shortcuts by category) next to the deck pages.</summary>
        public bool DeckShowAll { get; set; } = true;
        /// <summary>Icon drawings (SVG shapes) for icon names the deck uses, so the phone can draw module icons.</summary>
        public Dictionary<string, string> DeckIcons { get; set; } = new();

        // Access from anywhere
        public bool TunnelEnabled { get; set; }
        /// <summary>"devtunnels", "cloudflare", or "" (not decided: Dev Tunnels if Cloudflare's port 7844 is blocked, else Cloudflare).</summary>
        public string TunnelProvider { get; set; } = "";
        /// <summary>The user picked the provider (an automatic choice may still follow the network check).</summary>
        public bool TunnelProviderChosen { get; set; }
        /// <summary>Id of the persistent dev tunnel ("" = none yet).</summary>
        public string DevTunnelId { get; set; } = "";
        /// <summary>Fixed loopback port the dev tunnel forwards to (its link contains it; 0 = not chosen yet).</summary>
        public int DevTunnelPort { get; set; }
        /// <summary>The dev tunnel's public URL last seen (to tell the user whether the link is unchanged).</summary>
        public string DevTunnelUrl { get; set; } = "";
        /// <summary>PBKDF2 hash of the PIN for internet access ("" = none).</summary>
        public string PinHash { get; set; } = "";
        public bool NotifyRemote { get; set; } = true;
        public List<RemoteSessionRecord> Sessions { get; set; } = new();

        // Power + wake
        public bool PowerEnabled { get; set; } = true;
        public List<WakeTarget> WakeTargets { get; set; } = new();

        // Send files and text, shared clipboard, Find my PC
        /// <summary>Phone and PC can send each other files and text.</summary>
        public bool ShareEnabled { get; set; } = true;
        /// <summary>Where files from the phone go ("" = Downloads\MultiKey Received).</summary>
        public string ReceiveFolder { get; set; } = "";
        /// <summary>Largest file the phone may send, in MB.</summary>
        public int MaxUploadMB { get; set; } = 2048;
        /// <summary>The phone may read recent clipboard text and send its own (off by default).</summary>
        public bool ClipboardShare { get; set; }
        /// <summary>Find my PC on the phone: status, lock, message on screen, ring.</summary>
        public bool FindEnabled { get; set; } = true;
    }

    private sealed class PhoneClient
    {
        public string Ip = "";
        public string UserAgent = "";
        public bool Remote;
        public DateTime FirstSeen;
        public DateTime LastSeen;
        public int Live;
    }

    // ---------- Lifetime ----------

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        bool changed = false;
        if (string.IsNullOrEmpty(_settings.Token) || _settings.Token.Length < 32)
        {
            _settings.Token = NewToken();
            changed = true;
        }
        if (_settings.Port is < 1024 or > 65535)
        {
            _settings.Port = DefaultPort;
            changed = true;
        }
        if (changed) context.SaveSettings(_settings);
        _token = _settings.Token;

        _clientsTimer = new System.Threading.Timer(_ => FlushClients(), null, Timeout.Infinite, Timeout.Infinite);
        _bindingsTimer = new System.Threading.Timer(_ => CheckBindings(), null, Timeout.Infinite, Timeout.Infinite);
        _volumeTimer = new System.Threading.Timer(_ => FlushVolume(), null, Timeout.Infinite, Timeout.Infinite);

        _media = MediaSessionService.Instance;
        if (_media != null) _media.Changed += OnMediaChanged;
        _volume = MasterVolume.Instance;
        if (_volume != null) _volume.Changed += OnVolumeChanged;

        StartPower();
        StartShare();
        StartAnywhere();

        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        if (_settings.Enabled) StartLan(showErrors: false);
        if (_settings.Enabled) _ = Task.Run(RefreshNetworkAsync);
        ResumeTunnel();
    }

    public void Dispose()
    {
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        if (_media != null) _media.Changed -= OnMediaChanged;
        if (_volume != null) _volume.Changed -= OnVolumeChanged;
        _clientsTimer?.Dispose();
        _bindingsTimer?.Dispose();
        _volumeTimer?.Dispose();
        DisposeAnywhere();
        DisposeShare();
        DisposePower();
        _server?.Dispose();
        _server = null;
    }

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private IPAddress ListenAddress =>
        IPAddress.TryParse(_settings.BindAddress, out var address) ? address : IPAddress.Any;

    private bool LanRunning => _server?.LanRunning == true;

    private RemoteServer EnsureServer() => _server ??= new RemoteServer(this);

    /// <summary>Drops the server object once neither the LAN nor the tunnel listener is on.</summary>
    private void ReleaseServerIfIdle()
    {
        if (_server != null && _server.Idle)
        {
            _server.Dispose();
            _server = null;
        }
        _bindingsTimer?.Change(_server != null ? 3000 : Timeout.Infinite, _server != null ? 3000 : Timeout.Infinite);
    }

    private void StartLan(bool showErrors)
    {
        _serverError = EnsureServer().StartLan(ListenAddress, _settings.Port);
        if (_serverError != null && showErrors) _ctx.Toast("Phone remote: " + _serverError, "error");
        ReleaseServerIfIdle();
    }

    private void StopLan()
    {
        _server?.StopLan();
        _serverError = null;
        ReleaseServerIfIdle();
        lock (_clientsLock)
        {
            foreach (var c in _clients.Values.Where(c => !c.Remote)) c.Live = 0;
        }
    }

    // ---------- Page messages ----------

    public void Handle(string type, JsonElement payload)
    {
        if (HandleDeck(type, payload) || HandleAnywhere(type, payload) || HandlePower(type, payload) || HandleWake(type, payload) || HandleShare(type, payload)) return;
        switch (type)
        {
            case "get":
                SendState();
                SendDeck();
                // Adapters, network profile and firewall: only when the view is open (spawns PowerShell/netsh).
                if (ModuleContext.GetBool(payload, "refresh"))
                {
                    _ = Task.Run(RefreshNetworkAsync);
                    RefreshAnywhere();
                }
                break;
            case "setEnabled":
                SetEnabled(ModuleContext.GetBool(payload, "enabled"));
                break;
            case "setPort":
                SetPort(ModuleContext.GetInt(payload, "port"));
                break;
            case "regenerate":
                _settings.Token = NewToken();
                _token = _settings.Token;
                _ctx.SaveSettings(_settings);
                _server?.DropEventClients();
                // The internet link changes too: sign every phone out.
                _auth.RevokeAll();
                _ctx.Toast("New access link created. Phones need to scan the new QR code.", "success");
                SendState();
                break;
            case "selectIp":
                _settings.PreferredIp = ModuleContext.GetString(payload, "ip");
                _ctx.SaveSettings(_settings);
                SendState();
                break;
            case "setHidden":
                SetHidden(ModuleContext.GetString(payload, "kind"), ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "hidden"));
                break;
            case "firewallAdd":
                _ = Task.Run(() => FirewallChange(add: true));
                break;
            case "firewallRemove":
                _ = Task.Run(() => FirewallChange(add: false));
                break;
            case "copy":
                CopyToClipboard(ModuleContext.GetString(payload, "text"));
                break;
            case "forgetClients":
                lock (_clientsLock)
                {
                    foreach (var key in _clients.Where(c => c.Value.Live == 0).Select(c => c.Key).ToList()) _clients.Remove(key);
                }
                PostClients();
                break;
        }
    }

    public void OnPageReady()
    {
        SendState();
        SendDeck();
        HookWebView();
        PostShare();
    }

    private void SetEnabled(bool enabled)
    {
        if (enabled == _settings.Enabled && enabled == LanRunning)
        {
            SendState();
            return;
        }
        if (enabled)
        {
            StartLan(showErrors: true);
            _settings.Enabled = LanRunning;
            _ = Task.Run(RefreshNetworkAsync);
        }
        else
        {
            StopLan();
            _settings.Enabled = false;
            if (_settings.FirewallPort != 0 && _ctx.IsElevated) _ = Task.Run(() => FirewallChange(add: false));
        }
        _ctx.SaveSettings(_settings);
        SendState();
    }

    private void SetPort(int port)
    {
        if (port is < 1024 or > 65535)
        {
            _ctx.Toast("Choose a port between 1024 and 65535.", "error");
            SendState();
            return;
        }
        if (port == _settings.Port)
        {
            SendState();
            return;
        }

        int oldPort = _settings.Port;
        _settings.Port = port;
        if (_settings.Enabled)
        {
            StartLan(showErrors: true);
            if (!LanRunning)
            {
                // Keep the old port working if the new one is taken.
                _settings.Port = oldPort;
                StartLan(showErrors: false);
                SendState();
                return;
            }
        }
        _ctx.SaveSettings(_settings);
        SendState();

        // The firewall rule allows one port only: move it along (or drop it when we can't).
        if (_settings.FirewallPort != 0 && _settings.FirewallPort != port && _ctx.IsElevated)
        {
            _ = Task.Run(() => FirewallChange(add: _settings.Enabled));
        }
    }

    private void SetHidden(string kind, string id, bool hidden)
    {
        if (id.Length == 0 || id.Length > 200) return;
        var list = kind == "category" ? _settings.HiddenCategories : kind == "binding" ? _settings.HiddenBindings : null;
        if (list == null) return;
        list.RemoveAll(x => x == id);
        if (hidden) list.Add(id);
        _ctx.SaveSettings(_settings);
        SendState();
        BroadcastBindings();
    }

    private void CopyToClipboard(string text, string done = "Link copied.", int maxLength = 2000)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maxLength) return;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                _ctx.Toast(done, "success");
                return;
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
        _ctx.Toast("Could not copy: the clipboard is busy.", "error");
    }

    // ---------- Firewall ----------

    private void FirewallChange(bool add)
    {
        string? error;
        int port = _settings.Port;
        if (add)
        {
            error = RemoteFirewall.Add(port);
            if (error == null) _ctx.OnUi(() => { _settings.FirewallPort = port; _ctx.SaveSettings(_settings); });
        }
        else
        {
            error = RemoteFirewall.Remove();
            if (error == null) _ctx.OnUi(() => { _settings.FirewallPort = 0; _ctx.SaveSettings(_settings); });
        }
        var query = RemoteFirewall.Query();
        _firewall = (true, query.Exists, query.Port);
        if (error != null) _ctx.Toast("Firewall: " + error, "error");
        else _ctx.Toast(add ? $"Phones on your network can now reach port {port}." : "Firewall rule removed.", "success");
        _ctx.OnUi(SendState);
    }

    // ---------- Network ----------

    private int _networkRefreshing;
    private DateTime _profilesAt = DateTime.MinValue;

    private void OnNetworkChanged(object? sender, EventArgs e) => _ = Task.Run(async () =>
    {
        _profilesAt = DateTime.MinValue;
        await Task.Delay(1500);
        await RefreshNetworkAsync();
    });

    private Task RefreshNetworkAsync()
    {
        if (_disposed || Interlocked.Exchange(ref _networkRefreshing, 1) == 1) return Task.CompletedTask;
        try
        {
            _addresses = RemoteNetwork.GetAddresses();
            _ctx.OnUi(SendState);
            // Network profiles come from PowerShell (slow): reuse them for a while unless the network changed.
            if (DateTime.UtcNow - _profilesAt > TimeSpan.FromSeconds(30))
            {
                _profiles = RemoteNetwork.GetProfiles();
                _profilesAt = DateTime.UtcNow;
            }
            var query = RemoteFirewall.Query();
            _firewall = (true, query.Exists, query.Port);
            _ctx.OnUi(SendState);
        }
        catch
        {
            // Keep the previous values.
        }
        finally
        {
            Interlocked.Exchange(ref _networkRefreshing, 0);
        }
        return Task.CompletedTask;
    }

    private string SelectedIp()
    {
        var addresses = _addresses;
        if (ListenAddress is { } bind && !bind.Equals(IPAddress.Any)) return bind.ToString();
        if (addresses.Any(a => a.Ip == _settings.PreferredIp)) return _settings.PreferredIp;
        return addresses.FirstOrDefault()?.Ip ?? "127.0.0.1";
    }

    private string Url => $"http://{SelectedIp()}:{_settings.Port}/?t={_token}";

    /// <summary>A QR code PNG as a data: URL (a few recent ones are cached).</summary>
    private string QrDataUrl(string text)
    {
        lock (_qrCache)
        {
            if (_qrCache.TryGetValue(text, out var cached)) return cached;
        }
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(data);
            byte[] bytes = png.GetGraphic(10);
            string url = "data:image/png;base64," + Convert.ToBase64String(bytes);
            lock (_qrCache)
            {
                if (_qrCache.Count > 6) _qrCache.Clear();
                _qrCache[text] = url;
            }
            return url;
        }
        catch
        {
            return "";
        }
    }

    private void SendState()
    {
        if (_disposed) return;
        string ip = SelectedIp();
        string url = Url;
        var selected = _addresses.FirstOrDefault(a => a.Ip == ip);
        string profile = "";
        string networkName = "";
        if (selected != null && _profiles.TryGetValue(selected.InterfaceIndex, out var p))
        {
            profile = p.Category;
            networkName = p.Name;
        }
        var bind = ListenAddress;
        bool running = LanRunning;

        _ctx.Post("remote.state", new
        {
            enabled = _settings.Enabled,
            running,
            error = _serverError,
            port = _settings.Port,
            url,
            qr = _settings.Enabled && running ? QrDataUrl(url) : null,
            tokenLength = _token.Length,
            selectedIp = ip,
            bindAddress = bind.Equals(IPAddress.Any) ? "" : bind.ToString(),
            addresses = _addresses.Select(a => new
            {
                ip = a.Ip,
                adapter = a.Adapter,
                kind = a.Kind,
                profile = _profiles.TryGetValue(a.InterfaceIndex, out var ap) ? ap.Category : "",
                network = _profiles.TryGetValue(a.InterfaceIndex, out var an) ? an.Name : ""
            }).ToList(),
            network = new { profile, name = networkName },
            elevated = _ctx.IsElevated,
            firewall = new
            {
                @checked = _firewall.Checked,
                exists = _firewall.Exists,
                port = _firewall.Port,
                matches = _firewall.Exists && (_firewall.Port == _settings.Port || _firewall.Port == 0),
                ours = _settings.FirewallPort,
                ruleName = RemoteFirewall.RuleName
            },
            hiddenCategories = _settings.HiddenCategories,
            hiddenBindings = _settings.HiddenBindings,
            deckShowAll = _settings.DeckShowAll,
            tunnel = TunnelPayload(),
            power = PowerPayload(),
            wake = new { targets = _settings.WakeTargets }
        });
        PostClients();
    }

    // ---------- Connected phones ----------

    public void ClientSeen(IPAddress ip, string userAgent, int liveDelta, bool remote)
    {
        if (userAgent.Length > 300) userAgent = userAgent[..300];
        string key = (remote ? "r|" : "l|") + ip + "|" + userAgent;
        bool isNew;
        lock (_clientsLock)
        {
            isNew = !_clients.TryGetValue(key, out var client);
            if (client == null)
            {
                if (_clients.Count >= 30)
                {
                    var oldest = _clients.Where(c => c.Value.Live == 0).OrderBy(c => c.Value.LastSeen).FirstOrDefault();
                    if (oldest.Key != null) _clients.Remove(oldest.Key);
                }
                client = new PhoneClient { Ip = ip.ToString(), UserAgent = userAgent, Remote = remote, FirstSeen = DateTime.UtcNow };
                _clients[key] = client;
            }
            client.LastSeen = DateTime.UtcNow;
            client.Live = Math.Max(0, client.Live + liveDelta);
        }
        if (isNew || liveDelta != 0)
        {
            if (Interlocked.Exchange(ref _clientsDirty, 1) == 0)
            {
                try { _clientsTimer?.Change(300, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void FlushClients()
    {
        Interlocked.Exchange(ref _clientsDirty, 0);
        PostClients();
    }

    private void PostClients()
    {
        object list;
        lock (_clientsLock)
        {
            list = _clients.Values.OrderByDescending(c => c.Live > 0).ThenByDescending(c => c.LastSeen).Select(c => new
            {
                ip = c.Ip,
                userAgent = c.UserAgent,
                device = DescribeAgent(c.UserAgent),
                remote = c.Remote,
                firstSeen = c.FirstSeen.ToString("o"),
                lastSeen = c.LastSeen.ToString("o"),
                live = c.Live > 0
            }).ToList();
        }
        _ctx.Post("remote.clients", list);
    }

    private static string DescribeAgent(string ua)
    {
        if (string.IsNullOrEmpty(ua)) return "Unknown device";
        string device = ua.Contains("iPhone") ? "iPhone"
            : ua.Contains("iPad") ? "iPad"
            : ua.Contains("Android") ? (ua.Contains("Mobile") ? "Android phone" : "Android tablet")
            : ua.Contains("Windows") ? "Windows PC"
            : ua.Contains("Macintosh") ? "Mac"
            : ua.Contains("Linux") ? "Linux"
            : "Device";
        string browser = ua.Contains("EdgA/") || ua.Contains("Edg/") ? "Edge"
            : ua.Contains("SamsungBrowser") ? "Samsung Internet"
            : ua.Contains("Firefox/") || ua.Contains("FxiOS") ? "Firefox"
            : ua.Contains("CriOS") || ua.Contains("Chrome/") ? "Chrome"
            : ua.Contains("Safari/") ? "Safari"
            : ua.Contains("curl/") ? "curl"
            : "";
        return browser.Length > 0 ? $"{device} · {browser}" : device;
    }

    // ---------- Live updates to phones ----------

    private void OnMediaChanged()
    {
        var server = _server;
        if (server == null || server.EventClientCount == 0) return;
        _ = Task.Run(async () => server.Broadcast("media", await GetMediaAsync()));
    }

    private void OnVolumeChanged()
    {
        if (_server == null || _server.EventClientCount == 0) return;
        if (Interlocked.Exchange(ref _volumeDirty, 1) == 0)
        {
            try { _volumeTimer?.Change(150, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private void FlushVolume()
    {
        Interlocked.Exchange(ref _volumeDirty, 0);
        _server?.Broadcast("volume", GetVolume());
    }

    /// <summary>Every few seconds while phones are connected: push the shortcut list (and deck) if it changed.</summary>
    private void CheckBindings()
    {
        var server = _server;
        if (server == null || server.EventClientCount == 0 || _disposed) return;
        _ctx.OnUi(() =>
        {
            string signature = BindingsSignature();
            if (signature == _bindingsSignature) return;
            _bindingsSignature = signature;
            BroadcastBindings();
            BroadcastDeck();
        });
    }

    private void BroadcastBindings()
    {
        var server = _server;
        if (server == null || server.EventClientCount == 0) return;
        var payload = BuildBindings();
        server.Broadcast("bindings", payload);
    }

    private string BindingsSignature()
    {
        var sb = new StringBuilder();
        foreach (var b in _ctx.Config.Bindings)
        {
            sb.Append(b.Id).Append('|').Append(b.Name).Append('|').Append(b.Icon).Append('|').Append(b.Category)
              .Append('|').Append(b.Action.Type).Append('|').Append(b.Action.Target).Append('\n');
        }
        return sb.ToString();
    }

    // ---------- IRemoteHost (server threads) ----------

    public bool CheckToken(string? token) => RemoteServer.TokenEquals(token, _token);

    public (byte[] Data, string ContentType)? GetAsset(string name, bool signedIn)
    {
        switch (name)
        {
            case "index.html":
            {
                byte[]? page = ReadAsset("remote", "index.html");
                if (page == null) return null;
                // Internet visitors see the PC's name only after the PIN.
                string html = Encoding.UTF8.GetString(page)
                    .Replace("__MK_TOKEN__", _token)
                    .Replace("__MK_TITLE__", signedIn ? WebUtility.HtmlEncode(Environment.MachineName) : "Remote access");
                return (Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
            }
            case "phone.js":
                return ReadAsset("remote", "phone.js") is { } js ? (js, "text/javascript; charset=utf-8") : null;
            case "phone.css":
                return ReadAsset("remote", "phone.css") is { } css ? (css, "text/css; charset=utf-8") : null;
            case "icons.js":
                return ReadAsset("", "icons.js") is { } icons ? (icons, "text/javascript; charset=utf-8") : null;
            case "manifest.webmanifest":
            {
                string manifest = JsonSerializer.Serialize(new
                {
                    name = "MultiKey Remote",
                    short_name = "MultiKey",
                    start_url = "/?t=" + _token,
                    scope = "/",
                    display = "standalone",
                    orientation = "portrait",
                    background_color = "#0b0d12",
                    theme_color = "#0b0d12"
                });
                return (Encoding.UTF8.GetBytes(manifest), "application/manifest+json; charset=utf-8");
            }
            default:
                return null;
        }
    }

    /// <summary>Reads one of the fixed page files from wwwroot (cached).</summary>
    private byte[]? ReadAsset(string folder, string file)
    {
        string key = folder + "/" + file;
        lock (_assetCache)
        {
            if (_assetCache.TryGetValue(key, out var cached)) return cached;
        }
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "wwwroot", folder, file);
            if (!File.Exists(path)) return null;
            byte[] data = File.ReadAllBytes(path);
            lock (_assetCache) _assetCache[key] = data;
            return data;
        }
        catch
        {
            return null;
        }
    }

    public string? ResolveIcon(string dir, string file)
    {
        if (!IconDirs.Contains(dir, StringComparer.Ordinal)) return null;
        if (!IconService.IsSafeFileName(file) || file.StartsWith('.') || file.Contains("..")) return null;
        try
        {
            string root = Path.GetFullPath(_ctx.IconsDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, dir, file));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            // Refuse links/junctions that could point outside the icons folder.
            var info = new FileInfo(full);
            if (!info.Exists || info.LinkTarget != null) return null;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            if (info.Directory?.LinkTarget != null) return null;
            return full;
        }
        catch
        {
            return null;
        }
    }

    public async Task<object> GetStateAsync(bool remote)
    {
        var (bindings, deck, wake) = await _ctx.Dispatcher.InvokeAsync(() =>
            (BuildBindings(), BuildDeck(), (object)WakeListForPhone())).Task;
        return new
        {
            computer = Environment.MachineName,
            bindings,
            deck,
            media = await GetMediaAsync(),
            volume = GetVolume(),
            power = PowerPayload(),
            wake,
            share = PhoneShareFlags(),
            remote
        };
    }

    public Task<object> GetMediaAsync()
    {
        var media = MediaSessionService.Instance;
        string token = Uri.EscapeDataString(_token);
        var current = media?.Current;
        object payload = new
        {
            available = media?.Available ?? false,
            current = current == null || (current.Title.Length == 0 && current.Artist.Length == 0)
                ? null
                : MediaSessionService.ToPayload(current, file => $"/icons/media/{Uri.EscapeDataString(file)}?t={token}")
        };
        return Task.FromResult(payload);
    }

    public object GetVolume() => MasterVolume.Instance?.ToPayload() ?? new { available = false, volume = 0, muted = false, device = "" };

    public async Task<string?> RunBindingAsync(string id)
    {
        try
        {
            return await _ctx.Dispatcher.InvokeAsync(() =>
            {
                if (!VisibleBindings().Any(b => b.Id == id)) return "This shortcut is not available on the phone.";
                return _ctx.RunBinding(id);
            }).Task;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<string?> MediaCommandAsync(string command)
    {
        var media = MediaSessionService.Instance;
        if (media == null) return "Media controls are not available.";
        return await media.ControlAsync(command);
    }

    public async Task<string?> SetVolumeAsync(int? volume, bool? mute)
    {
        var master = MasterVolume.Instance;
        if (master == null) return "Volume control is not available.";
        if (volume != null)
        {
            string? error = await master.SetVolumeAsync(Math.Clamp(volume.Value, 0, 100));
            if (error != null) return error;
        }
        if (mute != null) return await master.SetMuteAsync(mute.Value);
        return null;
    }

    // ---------- Shortcuts for the phone (UI thread) ----------

    private IEnumerable<BindingConfig> VisibleBindings()
    {
        var hiddenCategories = new HashSet<string>(_settings.HiddenCategories, StringComparer.OrdinalIgnoreCase);
        var hiddenBindings = new HashSet<string>(_settings.HiddenBindings);
        var mainDevices = new HashSet<string>(_ctx.Config.Devices.Where(d => d.Role == "main").Select(d => d.HardwareId));
        return _ctx.Config.Bindings
            .Where(b => !mainDevices.Contains(b.HardwareId))
            .Where(b => !hiddenCategories.Contains(CategoryOf(b)) && !hiddenBindings.Contains(b.Id))
            .ToList();
    }

    private static string CategoryOf(BindingConfig b) => string.IsNullOrWhiteSpace(b.Category) ? "general" : b.Category;

    /// <summary>An icons.local URL as a path the phone can load from this server (with the token), or "".</summary>
    private string LocalIconUrl(string? url)
    {
        const string prefix = "https://" + IconService.HostName + "/";
        if (string.IsNullOrEmpty(url) || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
        return "/icons/" + url[prefix.Length..] + "?t=" + Uri.EscapeDataString(_token);
    }

    private object BuildBindings()
    {
        var groups = VisibleBindings()
            .GroupBy(CategoryOf, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key.Equals("general", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                id = g.Key,
                name = CategoryName(g.Key),
                items = g.Select(b => new
                {
                    id = b.Id,
                    name = BindingName(b),
                    icon = string.IsNullOrEmpty(b.Icon) ? "auto" : b.Icon,
                    customUrl = LocalIconUrl(_ctx.Icons.GetCustomIconUrl(b.Icon)),
                    autoUrl = LocalIconUrl(SafeAutoIcon(b)),
                    glyph = Glyph(b.Action),
                    type = b.Action.Type
                }).ToList()
            })
            .ToList();
        return groups;
    }

    private static string BindingName(BindingConfig b) =>
        string.IsNullOrWhiteSpace(b.Name) ? (b.Action.Label.Length > 0 ? b.Action.Label : b.Action.Target) : b.Name;

    private string? SafeAutoIcon(BindingConfig b)
    {
        try { return _ctx.Icons.GetAutoIconUrl(b.Action.Type, b.Action.Target, fetchIfMissing: false); }
        catch { return null; }
    }

    private static string CategoryName(string id) => id.ToLowerInvariant() switch
    {
        "general" => "General",
        "games" => "Games",
        _ => id.Length == 0 ? "General" : char.ToUpperInvariant(id[0]) + id[1..]
    };

    private static string Glyph(ActionConfig action)
    {
        string target = action.Target ?? "";
        return action.Type switch
        {
            "launch" => "app-window",
            "open" => target.StartsWith("http", StringComparison.OrdinalIgnoreCase) || target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "globe" : "folder",
            "media" => target switch
            {
                "playpause" => "play-pause",
                "next" => "skip-forward",
                "prev" => "skip-back",
                "volup" => "volume-2",
                "voldown" => "volume-1",
                "mute" => "volume-x",
                "micmute" => "mic-off",
                _ => "sliders"
            },
            "shortcut" => "command",
            "sound" => "audio-lines",
            "media.spotify" => "music",
            "media.session" => target == "shuffle" ? "shuffle" : "repeat",
            "remote.power" => PowerGlyph(target.Split(':')[0]),
            _ => "sparkles"
        };
    }
}
