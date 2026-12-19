using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>What the overlay server needs from the module.</summary>
internal interface IOverlayHost
{
    /// <summary>The now-playing payload (or null when nothing plays).</summary>
    object? NowPlaying();

    /// <summary>Recent chat messages, oldest first.</summary>
    IReadOnlyList<ChatMessage> RecentChat();

    /// <summary>Full path of a cover image file, or null when the name isn't one of the media service's covers.</summary>
    string? CoverPath(string file);
}

/// <summary>
/// A minimal HTTP/1.1 server for OBS browser sources, modelled on the Remote module's server but
/// much smaller: loopback only (127.0.0.1), GET/HEAD on fixed routes, header size and time limits,
/// a Host-header check against DNS rebinding, a connection cap, and Server-Sent Events for live data.
/// Nothing it serves changes anything: it is read-only by design.
/// </summary>
internal sealed class OverlayServer : IDisposable
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxConnections = 48;
    private const int MaxEventClients = 32;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly string[] CoverExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" };
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IOverlayHost _host;
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private readonly ConcurrentDictionary<EventClient, byte> _events = new();
    private readonly System.Threading.Timer _heartbeat;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public OverlayServer(IOverlayHost host)
    {
        _host = host;
        _heartbeat = new System.Threading.Timer(_ => Heartbeat(), null, 15000, 15000);
    }

    public int Port { get; private set; }
    public bool Running => _listener != null;
    public int ClientCount => _events.Count;

    private sealed class EventClient
    {
        public required NetworkStream Stream;
        public required string Topic;
        public required CancellationTokenSource Cts;
        private readonly SemaphoreSlim _write = new(1, 1);

        public async Task<bool> SendAsync(byte[] data)
        {
            if (!await _write.WaitAsync(2000)) return false;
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
                _write.Release();
            }
        }
    }

    /// <summary>Starts listening on 127.0.0.1:port. Returns an error or null.</summary>
    public string? Start(int port)
    {
        Stop();
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start(32);
            _listener = listener;
            _cts = new CancellationTokenSource();
            Port = port;
            var ct = _cts.Token;
            _ = Task.Run(() => AcceptLoopAsync(listener, ct));
            return null;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied)
        {
            Port = 0;
            return $"Port {port} is already in use by another program. Pick another port.";
        }
        catch (Exception ex)
        {
            Port = 0;
            return ex.Message;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts = null;
        Port = 0;
        foreach (var client in _events.Keys)
        {
            try { client.Cts.Cancel(); } catch { }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (InvalidOperationException) { break; }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested) break;
                continue;
            }

            if (!_slots.Wait(0))
            {
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(client, ct); }
                catch { /* One bad connection never stops the server. */ }
                finally
                {
                    client.Dispose();
                    _slots.Release();
                }
            });
        }
    }

    // ---------- Broadcasting ----------

    /// <summary>Sends an event to every client listening on a topic (nowplaying, keys, chat).</summary>
    public void Broadcast(string topic, string eventName, object payload)
    {
        if (_events.IsEmpty) return;
        byte[] data = EventBytes(eventName, payload);
        foreach (var client in _events.Keys)
        {
            if (client.Topic == topic) _ = SendOrDropAsync(client, data);
        }
    }

    public bool HasClients(string topic) => _events.Keys.Any(c => c.Topic == topic);

    private void Heartbeat()
    {
        byte[] ping = Encoding.ASCII.GetBytes(": ping\n\n");
        foreach (var client in _events.Keys) _ = SendOrDropAsync(client, ping);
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

    // ---------- One request ----------

    private async Task HandleAsync(TcpClient client, CancellationToken serverCt)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        timeout.CancelAfter(RequestTimeout);

        string method, path, query;
        Dictionary<string, string> headers;
        try
        {
            (method, path, query, headers) = await ReadRequestAsync(stream, timeout.Token);
        }
        catch (HttpError e)
        {
            await SendAsync(stream, e.Status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(e.Message), timeout.Token);
            return;
        }
        catch
        {
            return;
        }

        if (method != "GET" && method != "HEAD")
        {
            await SendAsync(stream, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method not allowed"), timeout.Token, extra: "Allow: GET, HEAD\r\n");
            return;
        }

        // DNS rebinding: a web page that rebinds its own name to 127.0.0.1 still sends its own Host.
        headers.TryGetValue("host", out var hostHeader);
        if (!HostAllowed(hostHeader))
        {
            await SendAsync(stream, 421, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Misdirected request"), timeout.Token);
            return;
        }

        bool head = method == "HEAD";
        switch (path)
        {
            case "/":
            case "/overlay":
            case "/overlay/":
                await SendHtmlAsync(stream, OverlayPages.Index(Port), timeout.Token, head);
                return;
            case "/overlay/nowplaying":
                await SendHtmlAsync(stream, OverlayPages.NowPlaying, timeout.Token, head);
                return;
            case "/overlay/keys":
                await SendHtmlAsync(stream, OverlayPages.Keys, timeout.Token, head);
                return;
            case "/overlay/chat":
                await SendHtmlAsync(stream, OverlayPages.Chat, timeout.Token, head);
                return;
            case "/events/nowplaying":
            case "/events/keys":
            case "/events/chat":
                if (head)
                {
                    await SendAsync(stream, 200, "text/event-stream", Array.Empty<byte>(), timeout.Token, head: true);
                    return;
                }
                await ServeEventsAsync(stream, path["/events/".Length..], serverCt);
                return;
            case "/favicon.ico":
                await SendAsync(stream, 204, "text/plain", Array.Empty<byte>(), timeout.Token);
                return;
        }

        if (path.StartsWith("/cover/", StringComparison.Ordinal))
        {
            await ServeCoverAsync(stream, Uri.UnescapeDataString(path["/cover/".Length..]), timeout.Token, head);
            return;
        }

        await SendAsync(stream, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"), timeout.Token);
    }

    private bool HostAllowed(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        host = host.Trim().ToLowerInvariant();
        string port = ":" + Port;
        return host == "127.0.0.1" + port || host == "localhost" + port || host == "127.0.0.1" || host == "localhost";
    }

    private sealed class HttpError : Exception
    {
        public HttpError(int status, string message) : base(message) => Status = status;
        public int Status { get; }
    }

    private static async Task<(string Method, string Path, string Query, Dictionary<string, string> Headers)> ReadRequestAsync(
        NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        int filled = 0;
        int end;
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(filled), ct);
            if (read == 0) throw new IOException("Closed");
            filled += read;
            end = IndexOfHeaderEnd(buffer, filled);
            if (end >= 0) break;
            if (filled >= buffer.Length) throw new HttpError(431, "Request header too large");
        }

        string text = Encoding.ASCII.GetString(buffer, 0, end);
        string[] lines = text.Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) throw new HttpError(400, "Bad request");
        string target = first[1];
        if (!target.StartsWith('/') || target.Length > 2048) throw new HttpError(400, "Bad request");
        int q = target.IndexOf('?');
        string path = q >= 0 ? target[..q] : target;
        string query = q >= 0 ? target[(q + 1)..] : "";

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim().ToLowerInvariant()] = lines[i][(colon + 1)..].Trim();
        }
        if (headers.ContainsKey("content-length") && headers["content-length"] != "0") throw new HttpError(413, "No request bodies");
        if (headers.ContainsKey("transfer-encoding")) throw new HttpError(413, "No request bodies");
        return (first[0], path, query, headers);
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int count)
    {
        for (int i = 3; i < count; i++)
        {
            if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' && buffer[i - 1] == '\r' && buffer[i] == '\n') return i - 3;
        }
        return -1;
    }

    private static Task SendHtmlAsync(NetworkStream stream, string html, CancellationToken ct, bool head) =>
        SendAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), ct, head: head,
            extra: "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; " +
                   "img-src 'self' data: https://static-cdn.jtvnw.net; connect-src 'self'; frame-ancestors 'self' https://app.local\r\n" +
                   "Referrer-Policy: no-referrer\r\n");

    private async Task ServeCoverAsync(NetworkStream stream, string file, CancellationToken ct, bool head)
    {
        string? full = IconService.IsSafeFileName(file)
                       && CoverExtensions.Contains(Path.GetExtension(file).ToLowerInvariant())
            ? _host.CoverPath(file)
            : null;
        if (full == null || !File.Exists(full))
        {
            await SendAsync(stream, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"), ct);
            return;
        }
        var info = new FileInfo(full);
        if (info.Length > 8 * 1024 * 1024)
        {
            await SendAsync(stream, 404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"), ct);
            return;
        }
        string type = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            _ => "image/jpeg"
        };
        byte[] data = await File.ReadAllBytesAsync(full, ct);
        await SendAsync(stream, 200, type, data, ct, head: head, extra: "Cache-Control: max-age=86400\r\n");
    }

    private async Task ServeEventsAsync(NetworkStream stream, string topic, CancellationToken serverCt)
    {
        if (_events.Count >= MaxEventClients)
        {
            await SendAsync(stream, 503, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Too many overlay connections"), serverCt);
            return;
        }
        string head = "HTTP/1.1 200 OK\r\n" +
                      "Content-Type: text/event-stream; charset=utf-8\r\n" +
                      "Cache-Control: no-store\r\n" +
                      "X-Content-Type-Options: nosniff\r\n" +
                      "Connection: keep-alive\r\n\r\n" +
                      "retry: 3000\n\n";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        var client = new EventClient { Stream = stream, Topic = topic, Cts = cts };
        if (!await client.SendAsync(Encoding.UTF8.GetBytes(head))) return;
        _events[client] = 0;
        try
        {
            // Initial state.
            switch (topic)
            {
                case "nowplaying":
                    await client.SendAsync(EventBytes("nowplaying", _host.NowPlaying() ?? new { title = "" }));
                    break;
                case "chat":
                    await client.SendAsync(EventBytes("backlog", _host.RecentChat()));
                    break;
            }
            // Wait until the overlay goes away (a read returns 0) or the server stops.
            var scratch = new byte[256];
            while (!cts.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(scratch, cts.Token);
                if (read == 0) break;
            }
        }
        catch
        {
            // Closed.
        }
        finally
        {
            _events.TryRemove(client, out _);
        }
    }

    private static async Task SendAsync(NetworkStream stream, int status, string contentType, byte[] body, CancellationToken ct,
        bool head = false, string extra = "")
    {
        string reason = status switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            413 => "Payload Too Large",
            421 => "Misdirected Request",
            431 => "Request Header Fields Too Large",
            503 => "Service Unavailable",
            _ => "Error"
        };
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        if (!extra.Contains("Cache-Control")) sb.Append("Cache-Control: no-store\r\n");
        sb.Append(extra);
        sb.Append("Connection: close\r\n\r\n");
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
            if (!head && body.Length > 0) await stream.WriteAsync(body, ct);
            await stream.FlushAsync(ct);
        }
        catch
        {
            // Client went away.
        }
    }

    public void Dispose()
    {
        Stop();
        try { _heartbeat.Dispose(); } catch { }
    }
}
