using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>What the HTTP server needs from the module.</summary>
internal interface IRemoteHost
{
    /// <summary>Constant-time token check.</summary>
    bool CheckToken(string? token);

    /// <summary>
    /// A fixed page asset ("index.html", "phone.js", "phone.css", "icons.js", "manifest.webmanifest"), or null.
    /// <paramref name="signedIn"/> is false for internet visitors who haven't entered the PIN yet.
    /// </summary>
    (byte[] Data, string ContentType)? GetAsset(string name, bool signedIn);

    /// <summary>Full path of an icon file under the icons folder (dir/file), or null if not allowed.</summary>
    string? ResolveIcon(string dir, string file);

    Task<object> GetStateAsync(bool remote);
    Task<object> GetMediaAsync();
    object GetVolume();
    Task<string?> RunBindingAsync(string id);
    Task<string?> PressDeckAsync(string id);
    Task<string?> PowerAsync(string action, int delaySeconds, bool remote);
    Task<string?> WakeAsync(string id);
    Task<string?> MediaCommandAsync(string command);
    Task<string?> SetVolumeAsync(int? volume, bool? mute);

    /// <summary>An authorized request arrived (for the "connected phones" list).</summary>
    void ClientSeen(IPAddress ip, string userAgent, int liveDelta, bool remote);

    // ----- Internet access (Cloudflare tunnel) -----

    /// <summary>Internet requests are accepted at all (access from anywhere on and a PIN set).</summary>
    bool RemoteAllowed { get; }

    /// <summary>The session hash for a session cookie, or null if it isn't a valid session.</summary>
    string? CheckSession(string? cookie, IPAddress ip, string userAgent);

    /// <summary>Is this session (hash) still valid? Used to drop live streams of revoked sessions.</summary>
    bool SessionValid(string sessionHash);

    Task<PinResult> TryPinAsync(IPAddress ip, string pin, string userAgent);
    void SignOut(string sessionHash);

    // ----- Send files and text, shared clipboard, Find my PC (RemoteModule.Share.cs) -----

    /// <summary>What the phone's Send tab shows: limits and the items waiting for the phone.</summary>
    object GetShareState();
    ShareResult UploadStart(IPAddress ip, string name, long size, string userAgent);
    Task<ShareResult> UploadChunkAsync(IPAddress ip, string id, long offset, byte[] data);
    ShareResult UploadCancel(IPAddress ip, string id);
    ShareResult ReceiveText(IPAddress ip, string text, string userAgent);
    /// <summary>A file waiting for the phone (path and name), or null.</summary>
    (string Path, string Name)? GetOutboxFile(string id);
    void OutboxDownloaded(string id);
    object GetClipboard();
    ShareResult ClipboardFromPhone(IPAddress ip, string text);
    Task<object> GetFindStatusAsync();
    Task<ShareResult> FindActionAsync(IPAddress ip, string action, string text, bool remote);
}

/// <summary>Answer of a share call: JSON for the phone plus the HTTP status (200, or 4xx with "error").</summary>
internal sealed record ShareResult(int Status, object Payload)
{
    public static ShareResult Ok(object payload) => new(200, payload);
    public static ShareResult Fail(int status, string error, object? extra = null) => new(status, extra ?? new { ok = false, error });
}

/// <summary>
/// A deliberately small HTTP/1.1 server on TcpListener (HttpListener would need URL ACLs).
/// Fixed routes only, token on every request, request size limits, time limits, one
/// background task per connection, and Server-Sent Events for live updates.
///
/// Two listeners: the LAN one (all interfaces, or one address) and, for access from anywhere, a
/// loopback-only one that only the tunnel tool (cloudflared: random port; devtunnel: a fixed port,
/// as its link contains it) is pointed at. Every request on the tunnel listener, and every loopback
/// request carrying Cloudflare headers, counts as coming from the internet: it needs the token AND
/// a PIN session cookie. The Host and Origin headers (Dev Tunnels rewrites them to localhost) are not
/// checked; the relay's client-address header only feeds the per-address limits.
/// </summary>
internal sealed class RemoteServer : IDisposable
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxBodyBytes = 16 * 1024;
    /// <summary>One upload chunk from the phone (raw bytes, read only after the token and PIN checks).</summary>
    public const int MaxChunkBytes = 4 * 1024 * 1024;
    private const string ChunkPath = "/api/files/chunk";
    private const int MaxConnections = 64;
    private const int MaxEventClients = 24;
    private const int MaxEventClientsPerIp = 4;
    private const int MaxAuthFailuresPerMinute = 30;
    private const string SessionCookie = "mk_s";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly string[] IconExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".svg", ".bmp" };
    private static readonly string[] CloudflareHeaders = { "Cf-Connecting-IP", "Cf-Ray", "Cf-Visitor", "Cdn-Loop" };

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IRemoteHost _host;
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private readonly ConcurrentDictionary<EventClient, byte> _events = new();
    private readonly ConcurrentDictionary<IPAddress, (int Count, DateTime Since)> _failures = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _listenLock = new();
    private readonly System.Threading.Timer _heartbeat;
    private Listener? _lan;
    private Listener? _tunnel;
    /// <summary>The same tunnel port on [::1] (best effort), for tools that connect to "localhost" over IPv6.</summary>
    private Listener? _tunnel6;

    public RemoteServer(IRemoteHost host)
    {
        _host = host;
        _heartbeat = new System.Threading.Timer(_ => Heartbeat(), null, 20000, 20000);
    }

    /// <summary>Port of the LAN listener (0 when off).</summary>
    public int Port => _lan?.Port ?? 0;
    public IPAddress BindAddress => _lan?.Address ?? IPAddress.Any;
    public bool LanRunning => _lan != null;
    /// <summary>Loopback port the tunnel tool forwards to (0 when off).</summary>
    public int TunnelPort => _tunnel?.Port ?? 0;
    public bool Idle => _lan == null && _tunnel == null;

    /// <summary>
    /// Which tunnel provider is pointed at the tunnel listener, i.e. which proxy header carries the phone's
    /// address there: Cloudflare's Cf-Connecting-IP, or the X-Forwarded-For the Dev Tunnels relay adds. The
    /// other provider's header is ignored, so a phone can't pick its own address to dodge the PIN lockouts.
    /// </summary>
    public volatile bool TunnelViaDevTunnels;
    public int EventClientCount => _events.Count;

    private sealed class Listener
    {
        public required TcpListener Socket;
        public required bool Tunnel;
        public required CancellationTokenSource Cts;
        public required int Port;
        public required IPAddress Address;
    }

    private sealed class EventClient
    {
        public required NetworkStream Stream;
        public required IPAddress Ip;
        public required CancellationTokenSource Cts;
        public bool Remote;
        public string? Session;
        public readonly SemaphoreSlim WriteLock = new(1, 1);
        public readonly DateTime Since = DateTime.UtcNow;

        public async Task<bool> SendAsync(byte[] data)
        {
            if (Cts.IsCancellationRequested) return false;
            try
            {
                if (!await WriteLock.WaitAsync(5000, Cts.Token)) return false;
            }
            catch
            {
                return false;
            }
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cts.Token);
                timeout.CancelAfter(5000);
                await Stream.WriteAsync(data, timeout.Token);
                await Stream.FlushAsync(timeout.Token);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                WriteLock.Release();
            }
        }
    }

    private sealed class Request
    {
        public string Method = "";
        public string Path = "";
        public Dictionary<string, string> Query = new(StringComparer.Ordinal);
        public Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body = Array.Empty<byte>();
        /// <summary>An upload chunk's body, read after authorization (null otherwise).</summary>
        public BodyReader? DeferredBody;
        /// <summary>Content-Length of the deferred body, or -1 when it comes chunked.</summary>
        public int DeferredLength;
        public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : "";

        public string? Cookie(string name)
        {
            foreach (string part in Header("Cookie").Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && part[..eq].Trim() == name) return part[(eq + 1)..].Trim();
            }
            return null;
        }
    }

    /// <summary>Who is asking: the client address (the phone's internet address for tunnel requests).</summary>
    private sealed record Caller(IPAddress Ip, bool Remote, string? Session, string UserAgent);

    private sealed class HttpError : Exception
    {
        public HttpError(int status, string message) : base(message) => Status = status;
        public int Status { get; }
    }

    // ---------- Lifetime ----------

    /// <summary>Starts (or moves) the LAN listener. Returns an error message or null.</summary>
    public string? StartLan(IPAddress address, int port)
    {
        lock (_listenLock)
        {
            StopListener(ref _lan);
            try
            {
                var listener = new TcpListener(address, port);
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(128);
                _lan = new Listener { Socket = listener, Tunnel = false, Cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token), Port = port, Address = address };
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                return $"Port {port} is already in use by another program. Choose a different port.";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
            var lan = _lan;
            _ = Task.Run(() => AcceptLoopAsync(lan));
            return null;
        }
    }

    public void StopLan()
    {
        lock (_listenLock) StopListener(ref _lan);
        DropEventClients(c => !c.Remote);
    }

    /// <summary>
    /// Starts the loopback-only listener for the tunnel tool: on a free port (<paramref name="port"/> 0, cloudflared),
    /// or on exactly <paramref name="port"/> (Dev Tunnels: its link contains the port). Moves an existing
    /// listener to the requested port. Returns an error (e.g. the port is in use) or null.
    /// </summary>
    public string? StartTunnelListener(int port = 0)
    {
        lock (_listenLock)
        {
            if (_tunnel != null && (port == 0 || _tunnel.Port == port)) return null;
            if (_tunnel != null)
            {
                StopListener(ref _tunnel);
                StopListener(ref _tunnel6);
                DropEventClients(c => c.Remote);
            }
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(64);
                int bound = ((IPEndPoint)listener.LocalEndpoint).Port;
                _tunnel = new Listener { Socket = listener, Tunnel = true, Cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token), Port = bound, Address = IPAddress.Loopback };
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
            {
                return $"Port {port} is already in use.";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
            var tunnel = _tunnel;
            _ = Task.Run(() => AcceptLoopAsync(tunnel));

            try
            {
                if (Socket.OSSupportsIPv6)
                {
                    var listener6 = new TcpListener(IPAddress.IPv6Loopback, tunnel.Port);
                    listener6.Server.ExclusiveAddressUse = true;
                    listener6.Start(64);
                    _tunnel6 = new Listener { Socket = listener6, Tunnel = true, Cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token), Port = tunnel.Port, Address = IPAddress.IPv6Loopback };
                    var tunnel6 = _tunnel6;
                    _ = Task.Run(() => AcceptLoopAsync(tunnel6));
                }
            }
            catch
            {
                // IPv4 loopback is enough for cloudflared (it is given 127.0.0.1) and usually for devtunnel.
            }
            return null;
        }
    }

    public void StopTunnelListener()
    {
        lock (_listenLock)
        {
            StopListener(ref _tunnel);
            StopListener(ref _tunnel6);
        }
        DropEventClients(c => c.Remote);
    }

    private static void StopListener(ref Listener? listener)
    {
        if (listener == null) return;
        try { listener.Cts.Cancel(); } catch { }
        try { listener.Socket.Stop(); } catch { }
        listener = null;
    }

    private async Task AcceptLoopAsync(Listener listener)
    {
        var ct = listener.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.Socket.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }
            catch (InvalidOperationException)
            {
                break; // Listener stopped.
            }

            if (!_slots.Wait(0))
            {
                client.Dispose(); // Too many connections: drop.
                continue;
            }
            bool tunnel = listener.Tunnel;
            _ = Task.Run(async () =>
            {
                try { await HandleConnectionAsync(client, tunnel); }
                catch { /* Never let one connection take the server down. */ }
                finally
                {
                    client.Dispose();
                    _slots.Release();
                }
            });
        }
    }

    private void Heartbeat()
    {
        // Internet phones whose session was revoked (or when access from anywhere was turned off) go now.
        bool remoteAllowed = _host.RemoteAllowed;
        foreach (var client in _events.Keys.Where(c => c.Remote))
        {
            if (!remoteAllowed || client.Session == null || !_host.SessionValid(client.Session))
            {
                try { client.Cts.Cancel(); } catch { }
            }
        }
        byte[] ping = Encoding.ASCII.GetBytes(": ping\n\n");
        foreach (var client in _events.Keys) _ = SendOrDropAsync(client, ping);
    }

    /// <summary>Sends a Server-Sent Event to every connected phone.</summary>
    public void Broadcast(string eventName, object payload)
    {
        if (_events.IsEmpty) return;
        byte[] data = EventBytes(eventName, payload);
        foreach (var client in _events.Keys) _ = SendOrDropAsync(client, data);
    }

    /// <summary>Disconnects all live phones (e.g. after the token changed).</summary>
    public void DropEventClients() => DropEventClients(_ => true);

    /// <summary>Disconnects the live internet phones (tunnel off).</summary>
    public void DropRemoteClients() => DropEventClients(c => c.Remote);

    /// <summary>Disconnects live internet phones whose session is no longer valid (signed out from the PC).</summary>
    public void DropRevokedClients() => DropEventClients(c => c.Remote && (c.Session == null || !_host.SessionValid(c.Session)));

    private void DropEventClients(Func<EventClient, bool> which)
    {
        foreach (var client in _events.Keys.Where(which))
        {
            try { client.Cts.Cancel(); } catch { }
        }
    }

    private static async Task SendOrDropAsync(EventClient client, byte[] data)
    {
        if (!await client.SendAsync(data))
        {
            try { client.Cts.Cancel(); } catch { }
        }
    }

    private static byte[] EventBytes(string eventName, object payload) =>
        Encoding.UTF8.GetBytes($"event: {eventName}\ndata: {JsonSerializer.Serialize(payload, Json)}\n\n");

    // ---------- One connection ----------

    private async Task HandleConnectionAsync(TcpClient client, bool tunnelListener)
    {
        client.NoDelay = true;
        client.ReceiveBufferSize = 16 * 1024;
        var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        var stream = client.GetStream();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(RequestTimeout);

        Request request;
        try
        {
            // cloudflared may forward bodies chunked; the LAN listener keeps refusing chunked bodies.
            request = await ReadRequestAsync(stream, timeout.Token, allowChunked: tunnelListener);
        }
        catch (HttpError error)
        {
            await TrySendAsync(stream, error.Status, error.Message, timeout.Token);
            return;
        }
        catch
        {
            return; // Timeout or the client went away.
        }

        try
        {
            await RouteAsync(stream, remote, request, timeout, tunnelListener);
        }
        catch (HttpError error)
        {
            await TrySendAsync(stream, error.Status, error.Message, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Timed out or stopping.
        }
        catch (IOException)
        {
            // Client went away.
        }
        catch
        {
            await TrySendAsync(stream, 500, "Internal error", timeout.Token);
        }
    }

    /// <summary>Reads from what is already buffered first, then from the socket.</summary>
    internal sealed class BodyReader
    {
        private readonly NetworkStream _stream;
        private readonly byte[] _buffer;
        private int _pos;
        private readonly int _end;

        public BodyReader(NetworkStream stream, byte[] buffer, int pos, int end)
        {
            _stream = stream;
            _buffer = buffer;
            _pos = pos;
            _end = end;
        }

        public async Task<int> ReadByteAsync(CancellationToken ct)
        {
            if (_pos < _end) return _buffer[_pos++];
            byte[] one = new byte[1];
            int read = await _stream.ReadAsync(one, ct);
            if (read == 0) throw new IOException("Closed");
            return one[0];
        }

        public async Task ReadExactAsync(byte[] into, int offset, int count, CancellationToken ct)
        {
            int fromBuffer = Math.Min(count, _end - _pos);
            if (fromBuffer > 0)
            {
                Array.Copy(_buffer, _pos, into, offset, fromBuffer);
                _pos += fromBuffer;
                offset += fromBuffer;
                count -= fromBuffer;
            }
            while (count > 0)
            {
                int read = await _stream.ReadAsync(into.AsMemory(offset, count), ct);
                if (read == 0) throw new IOException("Closed");
                offset += read;
                count -= read;
            }
        }

        public async Task<string> ReadLineAsync(int max, CancellationToken ct)
        {
            var sb = new StringBuilder();
            while (true)
            {
                int b = await ReadByteAsync(ct);
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
                if (sb.Length > max) throw new HttpError(400, "Bad chunk");
            }
            return sb.ToString();
        }
    }

    private static async Task<Request> ReadRequestAsync(NetworkStream stream, CancellationToken ct, bool allowChunked)
    {
        byte[] buffer = new byte[MaxHeaderBytes];
        int length = 0;
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            if (length == buffer.Length) throw new HttpError(431, "Request headers too large");
            int read = await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), ct);
            if (read == 0) throw new IOException("Closed");
            int searchFrom = Math.Max(0, length - 3);
            length += read;
            headerEnd = IndexOfHeaderEnd(buffer, searchFrom, length);
        }

        string head = Encoding.Latin1.GetString(buffer, 0, headerEnd);
        string[] lines = head.Split("\r\n");
        string[] parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) throw new HttpError(400, "Bad request");

        var request = new Request { Method = parts[0] };
        string target = parts[1];
        if (target.Length == 0 || target[0] != '/' || target.Length > 2048) throw new HttpError(400, "Bad request");
        int q = target.IndexOf('?');
        request.Path = q >= 0 ? target[..q] : target;
        if (q >= 0) ParseQuery(target[(q + 1)..], request.Query);

        if (lines.Length > 64) throw new HttpError(431, "Too many headers");
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) throw new HttpError(400, "Bad header");
            request.Headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int bodyStart = headerEnd + 4;
        // Upload chunks are bigger: their body is read later, once the token and session are checked.
        bool defer = request.Method == "POST" && request.Path == ChunkPath;
        if (request.Headers.TryGetValue("Transfer-Encoding", out var te))
        {
            if (!allowChunked || !te.Equals("chunked", StringComparison.OrdinalIgnoreCase) || request.Headers.ContainsKey("Content-Length"))
            {
                throw new HttpError(501, "Chunked bodies are not supported");
            }
            var chunkedReader = new BodyReader(stream, buffer, bodyStart, length);
            if (defer)
            {
                request.DeferredBody = chunkedReader;
                request.DeferredLength = -1;
                return request;
            }
            request.Body = await ReadChunkedAsync(chunkedReader, MaxBodyBytes, ct);
            return request;
        }

        int contentLength = 0;
        if (request.Headers.TryGetValue("Content-Length", out var cl)
            && (!int.TryParse(cl, out contentLength) || contentLength < 0))
        {
            throw new HttpError(400, "Bad Content-Length");
        }
        if (contentLength > (defer ? MaxChunkBytes : MaxBodyBytes)) throw new HttpError(413, "Request too large");

        if (defer)
        {
            request.DeferredBody = new BodyReader(stream, buffer, bodyStart, length);
            request.DeferredLength = contentLength;
            return request;
        }

        if (contentLength > 0)
        {
            byte[] body = new byte[contentLength];
            await new BodyReader(stream, buffer, bodyStart, length).ReadExactAsync(body, 0, contentLength, ct);
            request.Body = body;
        }
        return request;
    }

    /// <summary>A chunked body, capped at <paramref name="max"/> bytes in total.</summary>
    private static async Task<byte[]> ReadChunkedAsync(BodyReader reader, int max, CancellationToken ct)
    {
        using var body = new MemoryStream();
        while (true)
        {
            string line = await reader.ReadLineAsync(64, ct);
            int semi = line.IndexOf(';');
            string hex = (semi >= 0 ? line[..semi] : line).Trim();
            if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int size) || size < 0) throw new HttpError(400, "Bad chunk");
            if (size == 0) break;
            if (body.Length + size > max) throw new HttpError(413, "Request too large");
            byte[] chunk = new byte[size];
            await reader.ReadExactAsync(chunk, 0, size, ct);
            body.Write(chunk);
            if ((await reader.ReadLineAsync(2, ct)).Length != 0) throw new HttpError(400, "Bad chunk");
        }
        // Trailers (ignored) until the empty line.
        for (int i = 0; i < 16; i++)
        {
            if ((await reader.ReadLineAsync(1024, ct)).Length == 0) return body.ToArray();
        }
        throw new HttpError(400, "Bad chunk");
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int from, int length)
    {
        for (int i = from; i + 3 < length; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n') return i;
        }
        return -1;
    }

    private static void ParseQuery(string query, Dictionary<string, string> into)
    {
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair[..eq] : pair;
            string value = eq >= 0 ? pair[(eq + 1)..] : "";
            try
            {
                into[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch
            {
                // Ignore malformed pairs.
            }
        }
    }

    // ---------- Tunnel detection ----------

    /// <summary>
    /// The phone's own address for a tunnel request (Cloudflare sets Cf-Connecting-IP; a client
    /// can't override it). IPv6 is cut to its /64 so one home network can't rotate addresses.
    /// </summary>
    private static IPAddress? CloudflareClientIp(Request request) =>
        IPAddress.TryParse(request.Header("Cf-Connecting-IP"), out var ip) ? NormalizeClientIp(ip) : null;

    /// <summary>
    /// The phone's address behind the Dev Tunnels relay: the last X-Forwarded-For entry, which is the one the
    /// relay itself adds (anything before it may come from the client).
    /// </summary>
    private static IPAddress? ForwardedClientIp(Request request)
    {
        string header = request.Header("X-Forwarded-For");
        if (header.Length == 0) return null;
        string last = header.Split(',')[^1].Trim();
        // "[2001:db8::1]:1234" or "203.0.113.5:1234" forms.
        if (last.StartsWith('[') && last.IndexOf(']') is int close and > 0) last = last[1..close];
        else if (last.Count(c => c == ':') == 1) last = last[..last.IndexOf(':')];
        return IPAddress.TryParse(last, out var ip) ? NormalizeClientIp(ip) : null;
    }

    /// <summary>IPv4-mapped to IPv4; IPv6 cut to its /64 so one home network can't rotate addresses.</summary>
    private static IPAddress NormalizeClientIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] b = ip.GetAddressBytes();
            for (int i = 8; i < 16; i++) b[i] = 0;
            return new IPAddress(b);
        }
        return ip;
    }

    // ---------- Routing ----------

    private async Task RouteAsync(NetworkStream stream, IPAddress remote, Request request, CancellationTokenSource timeout, bool tunnelListener)
    {
        var ct = timeout.Token;
        bool isGet = request.Method is "GET" or "HEAD";
        bool head = request.Method == "HEAD";

        // Internet requests: anything on the tunnel listener, and loopback requests that came through Cloudflare.
        bool viaTunnel = tunnelListener || (IPAddress.IsLoopback(remote) && CloudflareHeaders.Any(h => request.Headers.ContainsKey(h)));
        IPAddress clientIp = !viaTunnel ? remote
            : tunnelListener && TunnelViaDevTunnels ? ForwardedClientIp(request) ?? remote
            : CloudflareClientIp(request) ?? remote;
        string userAgent = request.Header("User-Agent");

        if (request.Path == "/favicon.ico")
        {
            await SendAsync(stream, 204, "text/plain", Array.Empty<byte>(), ct);
            return;
        }

        if (IsBlocked(clientIp))
        {
            await SendAsync(stream, 429, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Too many attempts. Try again in a minute."), ct);
            return;
        }

        bool isApi = request.Path.StartsWith("/api/", StringComparison.Ordinal);
        // API calls must carry the token in a header (a custom header also blocks cross-site form posts).
        // Page, assets, icons and the event stream may use ?t= because <script>, <img> and EventSource can't set headers.
        string? token = request.Headers.TryGetValue("X-MK-Token", out var h) ? h
            : !isApi && request.Query.TryGetValue("t", out var t) ? t : null;

        if (!_host.CheckToken(token))
        {
            RecordFailure(clientIp);
            if (request.Path is "/" or "/index.html")
            {
                await SendAsync(stream, 401, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(UnauthorizedPage), ct, head: head);
            }
            else
            {
                await SendAsync(stream, 401, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Unauthorized"), ct, head: head);
            }
            return;
        }

        string? session = null;
        if (viaTunnel)
        {
            if (!_host.RemoteAllowed)
            {
                await SendAsync(stream, 403, request.Path is "/" or "/index.html" ? "text/html; charset=utf-8" : "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes(request.Path is "/" or "/index.html" ? RemoteOffPage : "Access from anywhere is turned off."), ct, head: head);
                return;
            }

            session = _host.CheckSession(request.Cookie(SessionCookie), clientIp, userAgent);
            if (session == null)
            {
                // Not signed in yet: only the page itself (it asks for the PIN) and the PIN check.
                switch (request.Path)
                {
                    case "/":
                    case "/index.html":
                        RequireGet(isGet);
                        await SendAssetAsync(stream, "index.html", false, ct, head);
                        return;
                    case "/phone.js":
                    case "/phone.css":
                    case "/icons.js":
                    case "/manifest.webmanifest":
                        RequireGet(isGet);
                        await SendAssetAsync(stream, request.Path[1..], false, ct, head);
                        return;
                    case "/api/pin":
                        await HandlePinAsync(stream, clientIp, userAgent, request, ct);
                        return;
                    default:
                        await SendAsync(stream, 401, "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(new { error = "PIN required", pin = true }, Json), ct,
                            new[] { ("X-MK-Auth", "pin") }, head);
                        return;
                }
            }
        }

        var caller = new Caller(clientIp, viaTunnel, session, userAgent);
        _host.ClientSeen(clientIp, userAgent, 0, viaTunnel);

        switch (request.Path)
        {
            case "/":
            case "/index.html":
                RequireGet(isGet);
                await SendAssetAsync(stream, "index.html", true, ct, head);
                return;
            case "/phone.js":
            case "/phone.css":
            case "/icons.js":
            case "/manifest.webmanifest":
                RequireGet(isGet);
                await SendAssetAsync(stream, request.Path[1..], true, ct, head);
                return;
            case "/events":
                RequireGet(request.Method == "GET");
                await ServeEventsAsync(stream, caller, timeout);
                return;
            case "/api/state":
                RequireGet(isGet);
                await SendJsonAsync(stream, await _host.GetStateAsync(viaTunnel), ct);
                return;
            case "/api/pin":
            {
                // Already signed in (or on the home network): nothing to check.
                using var body = ParseJsonBody(request);
                await SendJsonAsync(stream, new { ok = true }, ct);
                return;
            }
            case "/api/signout":
            {
                using var body = ParseJsonBody(request);
                if (session != null) _host.SignOut(session);
                await SendAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, Json), ct,
                    new[] { ("Set-Cookie", $"{SessionCookie}=; Path=/; Max-Age=0; HttpOnly; Secure; SameSite=Strict") });
                return;
            }
            case "/api/run":
            {
                using var body = ParseJsonBody(request);
                string id = StringProperty(body.RootElement, "id");
                if (id.Length == 0 || id.Length > 100) throw new HttpError(400, "Missing id");
                string? error = await _host.RunBindingAsync(id);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
            case "/api/deck/press":
            {
                using var body = ParseJsonBody(request);
                string id = StringProperty(body.RootElement, "id");
                if (id.Length == 0 || id.Length > 40) throw new HttpError(400, "Missing id");
                string? error = await _host.PressDeckAsync(id);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
            case "/api/power":
            {
                using var body = ParseJsonBody(request);
                string action = StringProperty(body.RootElement, "action");
                if (!RemoteDeckRules.PowerActions.Contains(action)) throw new HttpError(400, "Unknown action");
                int delay = body.RootElement.TryGetProperty("delay", out var d) && d.ValueKind == JsonValueKind.Number ? (int)Math.Round(d.GetDouble()) : 0;
                if (delay is < 0 or > RemotePower.MaxDelaySeconds) throw new HttpError(400, "Bad delay");
                string? error = await _host.PowerAsync(action, delay, viaTunnel);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
            case "/api/wake":
            {
                using var body = ParseJsonBody(request);
                string id = StringProperty(body.RootElement, "id");
                if (id.Length == 0 || id.Length > 40) throw new HttpError(400, "Missing id");
                string? error = await _host.WakeAsync(id);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
            case "/api/media":
            {
                using var body = ParseJsonBody(request);
                string cmd = StringProperty(body.RootElement, "cmd");
                if (cmd is not ("playpause" or "next" or "prev" or "shuffle" or "repeat")) throw new HttpError(400, "Unknown command");
                string? error = await _host.MediaCommandAsync(cmd);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
            case "/api/volume":
            {
                using var body = ParseJsonBody(request);
                var root = body.RootElement;
                int? volume = root.TryGetProperty("volume", out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : null;
                bool? mute = root.TryGetProperty("mute", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False ? m.GetBoolean() : null;
                if (volume == null && mute == null) throw new HttpError(400, "Nothing to change");
                string? error = await _host.SetVolumeAsync(volume, mute);
                await SendJsonAsync(stream, new { ok = error == null, error }, ct);
                return;
            }
        }

        if (await RouteShareAsync(stream, request, caller, timeout, isGet, head)) return;

        if (request.Path.StartsWith("/icons/", StringComparison.Ordinal))
        {
            RequireGet(isGet);
            await ServeIconAsync(stream, request.Path["/icons/".Length..], ct, head);
            return;
        }

        throw new HttpError(404, "Not found");
    }

    // ---------- Send files and text, shared clipboard, Find my PC ----------

    /// <summary>The share routes. Every caller here already passed the token check (and the PIN when remote).</summary>
    private async Task<bool> RouteShareAsync(NetworkStream stream, Request request, Caller caller, CancellationTokenSource timeout, bool isGet, bool head)
    {
        var ct = timeout.Token;
        switch (request.Path)
        {
            case "/api/share":
                RequireGet(isGet);
                await SendJsonAsync(stream, _host.GetShareState(), ct);
                return true;
            case "/api/files/start":
            {
                using var body = ParseJsonBody(request);
                var root = body.RootElement;
                string name = StringProperty(root, "name");
                long size = root.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out long n) ? n : -1;
                if (name.Length == 0 || name.Length > 512 || size < 0) throw new HttpError(400, "Missing name or size");
                await SendShareAsync(stream, _host.UploadStart(caller.Ip, name, size, caller.UserAgent), ct);
                return true;
            }
            case ChunkPath:
            {
                if (request.DeferredBody == null) throw new HttpError(400, "Missing body");
                if (!request.Header("Content-Type").StartsWith("application/octet-stream", StringComparison.OrdinalIgnoreCase)) throw new HttpError(415, "Expected application/octet-stream");
                string id = request.Query.TryGetValue("id", out var qid) ? qid : "";
                if (!request.Query.TryGetValue("offset", out var qo) || !long.TryParse(qo, out long offset) || offset < 0) throw new HttpError(400, "Bad offset");
                if (id.Length is 0 or > 64) throw new HttpError(400, "Bad id");
                // A 4 MB chunk over a slow mobile link takes a while.
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                byte[] data;
                if (request.DeferredLength >= 0)
                {
                    data = new byte[request.DeferredLength];
                    if (data.Length > 0) await request.DeferredBody.ReadExactAsync(data, 0, data.Length, ct);
                }
                else
                {
                    data = await ReadChunkedAsync(request.DeferredBody, MaxChunkBytes, ct);
                }
                timeout.CancelAfter(RequestTimeout);
                await SendShareAsync(stream, await _host.UploadChunkAsync(caller.Ip, id, offset, data), ct);
                return true;
            }
            case "/api/files/cancel":
            {
                using var body = ParseJsonBody(request);
                await SendShareAsync(stream, _host.UploadCancel(caller.Ip, StringProperty(body.RootElement, "id")), ct);
                return true;
            }
            case "/api/text":
            {
                using var body = ParseJsonBody(request);
                await SendShareAsync(stream, _host.ReceiveText(caller.Ip, StringProperty(body.RootElement, "text"), caller.UserAgent), ct);
                return true;
            }
            case "/api/clipboard":
                if (isGet)
                {
                    await SendJsonAsync(stream, _host.GetClipboard(), ct);
                }
                else
                {
                    using var body = ParseJsonBody(request);
                    await SendShareAsync(stream, _host.ClipboardFromPhone(caller.Ip, StringProperty(body.RootElement, "text")), ct);
                }
                return true;
            case "/api/find":
                if (isGet)
                {
                    await SendJsonAsync(stream, await _host.GetFindStatusAsync(), ct);
                }
                else
                {
                    using var body = ParseJsonBody(request);
                    string action = StringProperty(body.RootElement, "action");
                    if (action is not ("lock" or "message" or "ring" or "stop" or "dismiss")) throw new HttpError(400, "Unknown action");
                    await SendShareAsync(stream, await _host.FindActionAsync(caller.Ip, action, StringProperty(body.RootElement, "text"), caller.Remote), ct);
                }
                return true;
        }

        if (request.Path.StartsWith("/dl/", StringComparison.Ordinal))
        {
            // Downloads are plain links (<a download>), so they carry the token as ?t= like the page assets.
            RequireGet(isGet);
            await ServeDownloadAsync(stream, request.Path["/dl/".Length..], timeout, head);
            return true;
        }
        return false;
    }

    private static Task SendShareAsync(NetworkStream stream, ShareResult result, CancellationToken ct) =>
        SendAsync(stream, result.Status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(result.Payload, Json), ct);

    /// <summary>Streams a file the PC put up for the phone. The request timeout restarts for every block.</summary>
    private async Task ServeDownloadAsync(NetworkStream stream, string id, CancellationTokenSource timeout, bool head)
    {
        if (id.Length is 0 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c))) throw new HttpError(404, "Not found");
        var file = _host.GetOutboxFile(id) ?? throw new HttpError(404, "Not found");
        FileStream fs;
        try
        {
            fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
        }
        catch
        {
            throw new HttpError(410, "The file is no longer on the PC.");
        }
        await using (fs)
        {
            long length = fs.Length;
            var headers = new List<(string, string)>
            {
                ("Content-Disposition", ContentDisposition(file.Name)),
                ("Content-Security-Policy", "default-src 'none'; sandbox")
            };
            await SendHeadAsync(stream, 200, "application/octet-stream", length, headers, timeout.Token);
            if (head) return;
            byte[] block = new byte[64 * 1024];
            long sent = 0;
            while (sent < length)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                int read = await fs.ReadAsync(block.AsMemory(0, (int)Math.Min(block.Length, length - sent)), timeout.Token);
                if (read == 0) break; // The file shrank: the phone sees a short download.
                await stream.WriteAsync(block.AsMemory(0, read), timeout.Token);
                sent += read;
            }
            await stream.FlushAsync(timeout.Token);
            if (sent == length) _host.OutboxDownloaded(id);
        }
    }

    /// <summary>attachment; filename="ascii fallback"; filename*=UTF-8''percent-encoded (RFC 6266).</summary>
    internal static string ContentDisposition(string name)
    {
        var ascii = new StringBuilder();
        foreach (char c in name) ascii.Append(c is >= ' ' and < (char)127 and not '"' and not '\\' and not ';' and not '%' ? c : '_');
        var encoded = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(name))
        {
            char c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~') encoded.Append(c);
            else encoded.Append('%').Append(b.ToString("X2"));
        }
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }

    private static string StringProperty(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";

    private async Task HandlePinAsync(NetworkStream stream, IPAddress clientIp, string userAgent, Request request, CancellationToken ct)
    {
        using var body = ParseJsonBody(request);
        string pin = StringProperty(body.RootElement, "pin");
        if (pin.Length > 32) throw new HttpError(400, "Bad PIN");
        var result = await _host.TryPinAsync(clientIp, pin, userAgent);
        if (result.Ok && result.Cookie != null)
        {
            int maxAge = (int)RemoteAuth.SessionLifetime.TotalSeconds;
            await SendAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { ok = true }, Json), ct,
                new[] { ("Set-Cookie", $"{SessionCookie}={result.Cookie}; Path=/; Max-Age={maxAge}; HttpOnly; Secure; SameSite=Strict") });
            return;
        }
        int status = result.RetryAfterSeconds > 0 ? 429 : 403;
        var headers = result.RetryAfterSeconds > 0 ? new[] { ("Retry-After", result.RetryAfterSeconds.ToString()) } : null;
        await SendAsync(stream, status, "application/json; charset=utf-8",
            JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error = result.Error, retryAfter = result.RetryAfterSeconds }, Json), ct, headers);
    }

    private static void RequireGet(bool isGet)
    {
        if (!isGet) throw new HttpError(405, "Method not allowed");
    }

    private static JsonDocument ParseJsonBody(Request request)
    {
        if (request.Method != "POST") throw new HttpError(405, "Method not allowed");
        if (!request.Header("Content-Type").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpError(415, "Expected JSON");
        }
        try
        {
            var doc = JsonDocument.Parse(request.Body, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new HttpError(400, "Expected a JSON object");
            }
            return doc;
        }
        catch (JsonException)
        {
            throw new HttpError(400, "Bad JSON");
        }
    }

    private bool IsBlocked(IPAddress ip) =>
        _failures.TryGetValue(ip, out var f) && f.Count >= MaxAuthFailuresPerMinute && DateTime.UtcNow - f.Since < TimeSpan.FromMinutes(1);

    private void RecordFailure(IPAddress ip)
    {
        _failures.AddOrUpdate(ip, _ => (1, DateTime.UtcNow), (_, f) =>
            DateTime.UtcNow - f.Since > TimeSpan.FromMinutes(1) ? (1, DateTime.UtcNow) : (f.Count + 1, f.Since));
        if (_failures.Count > 1000) _failures.Clear();
    }

    private async Task SendAssetAsync(NetworkStream stream, string name, bool signedIn, CancellationToken ct, bool head)
    {
        var asset = _host.GetAsset(name, signedIn) ?? throw new HttpError(404, "Not found");
        var headers = new List<(string, string)>();
        if (name == "index.html")
        {
            headers.Add(("Content-Security-Policy",
                "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"));
        }
        await SendAsync(stream, 200, asset.ContentType, asset.Data, ct, headers, head);
    }

    private async Task ServeIconAsync(NetworkStream stream, string rest, CancellationToken ct, bool head)
    {
        string[] segments = rest.Split('/');
        if (segments.Length != 2) throw new HttpError(404, "Not found");
        string dir, file;
        try
        {
            dir = Uri.UnescapeDataString(segments[0]);
            file = Uri.UnescapeDataString(segments[1]);
        }
        catch
        {
            throw new HttpError(400, "Bad path");
        }
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (!IconExtensions.Contains(ext)) throw new HttpError(404, "Not found");
        string? path = _host.ResolveIcon(dir, file);
        if (path == null) throw new HttpError(404, "Not found");

        byte[] data;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 5 * 1024 * 1024) throw new HttpError(404, "Not found");
            data = await File.ReadAllBytesAsync(path, ct);
        }
        catch (HttpError)
        {
            throw;
        }
        catch
        {
            throw new HttpError(404, "Not found");
        }

        string type = ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".ico" => "image/x-icon",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream"
        };
        // Uploaded SVGs could carry script: sandbox them so opening one directly can't run anything.
        var headers = new List<(string, string)>
        {
            ("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; sandbox"),
            ("Cache-Control", "private, max-age=86400")
        };
        await SendAsync(stream, 200, type, data, ct, headers, head);
    }

    private async Task ServeEventsAsync(NetworkStream stream, Caller caller, CancellationTokenSource requestTimeout)
    {
        // Make room: phones that reload leave old streams behind until the next heartbeat.
        var sameIp = _events.Keys.Where(c => c.Ip.Equals(caller.Ip)).OrderBy(c => c.Since).ToList();
        for (int i = 0; i <= sameIp.Count - MaxEventClientsPerIp; i++) sameIp[i].Cts.Cancel();
        if (_events.Count >= MaxEventClients) throw new HttpError(503, "Too many live connections");

        // The event stream lives on: no request timeout from here on.
        requestTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var client = new EventClient { Stream = stream, Ip = caller.Ip, Cts = cts, Remote = caller.Remote, Session = caller.Session };

        string headers = "HTTP/1.1 200 OK\r\n" +
                         "Content-Type: text/event-stream; charset=utf-8\r\n" +
                         "Cache-Control: no-store\r\n" +
                         "X-Content-Type-Options: nosniff\r\n" +
                         "X-Accel-Buffering: no\r\n" +
                         "Connection: keep-alive\r\n\r\n" +
                         "retry: 3000\n\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cts.Token);

        _events[client] = 0;
        _host.ClientSeen(caller.Ip, caller.UserAgent, +1, caller.Remote);
        try
        {
            var media = await _host.GetMediaAsync();
            await client.SendAsync(EventBytes("media", media));
            await client.SendAsync(EventBytes("volume", _host.GetVolume()));

            // Wait until the phone disconnects (read returns 0) or we stop.
            byte[] sink = new byte[512];
            while (!cts.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(sink, cts.Token);
                if (read == 0) break;
            }
        }
        catch
        {
            // Disconnected.
        }
        finally
        {
            _events.TryRemove(client, out _);
            _host.ClientSeen(caller.Ip, caller.UserAgent, -1, caller.Remote);
        }
    }

    // ---------- Responses ----------

    private const string PageStyle =
        "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
        "<meta name=\"theme-color\" content=\"#0b0d12\"><meta name=\"referrer\" content=\"no-referrer\"><title>MultiKey Remote</title><style>" +
        "body{margin:0;min-height:100vh;display:grid;place-items:center;background:#0b0d12;color:#e9ecf3;font-family:system-ui,-apple-system,'Segoe UI',sans-serif;text-align:center;padding:24px;box-sizing:border-box}" +
        "h1{font-size:20px;margin:0 0 8px}p{color:#9aa2b4;font-size:15px;line-height:1.5;max-width:320px;margin:0 auto}" +
        "</style></head><body><div>";

    private const string UnauthorizedPage = PageStyle +
        "<h1>Access code needed</h1><p>Scan the QR code in MultiKey Dashboard (Phone remote) again to connect.</p></div></body></html>";

    private const string RemoteOffPage = PageStyle +
        "<h1>Not available from outside</h1><p>Access from anywhere is turned off in MultiKey Dashboard on the PC.</p></div></body></html>";

    private static Task SendJsonAsync(NetworkStream stream, object payload, CancellationToken ct) =>
        SendAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(payload, Json), ct);

    private static async Task TrySendAsync(NetworkStream stream, int status, string message, CancellationToken ct)
    {
        try
        {
            await SendAsync(stream, status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(message), ct);
        }
        catch
        {
            // Client went away.
        }
    }

    private static async Task SendAsync(NetworkStream stream, int status, string contentType, byte[] body, CancellationToken ct,
        IEnumerable<(string Name, string Value)>? extraHeaders = null, bool head = false)
    {
        await SendHeadAsync(stream, status, contentType, body.Length, extraHeaders, ct);
        if (!head && body.Length > 0) await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task SendHeadAsync(NetworkStream stream, int status, string contentType, long length,
        IEnumerable<(string Name, string Value)>? extraHeaders, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
        sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(length).Append("\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Referrer-Policy: no-referrer\r\n");
        sb.Append("X-Frame-Options: DENY\r\n");
        bool cacheSet = false;
        if (extraHeaders != null)
        {
            foreach (var (name, value) in extraHeaders)
            {
                sb.Append(name).Append(": ").Append(value).Append("\r\n");
                if (name == "Cache-Control") cacheSet = true;
            }
        }
        if (!cacheSet) sb.Append("Cache-Control: no-store\r\n");
        sb.Append("\r\n");
        // Header values are ASCII (file names go through ContentDisposition).
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        410 => "Gone",
        413 => "Payload Too Large",
        415 => "Unsupported Media Type",
        429 => "Too Many Requests",
        431 => "Request Header Fields Too Large",
        501 => "Not Implemented",
        503 => "Service Unavailable",
        _ => "Error"
    };

    /// <summary>Constant-time comparison (hashing first also hides the length).</summary>
    public static bool TokenEquals(string? given, string expected)
    {
        if (string.IsNullOrEmpty(given) || string.IsNullOrEmpty(expected)) return false;
        byte[] a = SHA256.HashData(Encoding.UTF8.GetBytes(given));
        byte[] b = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        lock (_listenLock)
        {
            StopListener(ref _lan);
            StopListener(ref _tunnel);
            StopListener(ref _tunnel6);
        }
        _heartbeat.Dispose();
        DropEventClients();
    }
}
