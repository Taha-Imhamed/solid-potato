using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// Serves the processed camera picture to this PC only, for an OBS browser source and for the preview in
/// the dashboard. A minimal HTTP/1.1 server in the style of the Streaming overlay server: 127.0.0.1 only,
/// GET on fixed routes under a random token, a Host-header check against DNS rebinding, header size and
/// time limits and a connection cap. It only ever sends pictures; nothing a client sends changes anything.
///
///   /cam/&lt;token&gt;              the page for an OBS browser source (canvas fed over a WebSocket, with transparency)
///   /cam/&lt;token&gt;/ws           the WebSocket: one binary message per frame
///   /cam/&lt;token&gt;/stream.mjpg  the same picture as Motion JPEG (dashboard preview, other tools)
///   /cam/&lt;token&gt;/frame.jpg    the newest frame
/// </summary>
internal sealed class CameraServer : IDisposable
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxClients = 12;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private sealed record Frame(byte[]? Jpeg, byte[]? Color, byte[]? Mask);

    private sealed class Client
    {
        public required NetworkStream Stream;
        public required bool WebSocket;
        public required bool Preview;
        public required CancellationTokenSource Cts;
        public readonly SemaphoreSlim Signal = new(0, 1);
        public Frame? Pending;
    }

    private readonly ConcurrentDictionary<Client, byte> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _token = "";
    private volatile Frame? _latest;
    private int _connections;

    public int Port { get; private set; }
    public bool Running => _listener != null;

    /// <summary>Clients that take the feed (OBS), not counting the dashboard preview.</summary>
    public int FeedClients => _clients.Keys.Count(c => !c.Preview);
    public int PreviewClients => _clients.Keys.Count(c => c.Preview);
    public bool AnyClients => !_clients.IsEmpty;
    public bool AnyWebSocket => _clients.Keys.Any(c => c.WebSocket);
    public bool AnyMjpeg => _clients.Keys.Any(c => !c.WebSocket);

    /// <summary>A client connected or left. Background thread.</summary>
    public event Action? ClientsChanged;

    public string PageUrl => $"http://127.0.0.1:{Port}/cam/{_token}";
    public string StreamUrl => $"http://127.0.0.1:{Port}/cam/{_token}/stream.mjpg";

    /// <summary>Starts on the preferred port, or one of the next nine when it is taken. Returns an error or null.</summary>
    public string? Start(int preferredPort, string token)
    {
        if (_listener != null) return null;
        _token = token;
        Exception? last = null;
        for (int port = preferredPort; port < preferredPort + 10 && port < 65536; port++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(16);
                _listener = listener;
                _cts = new CancellationTokenSource();
                Port = port;
                var ct = _cts.Token;
                _ = Task.Run(() => AcceptLoopAsync(listener, ct));
                return null;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }
        Port = 0;
        return "The camera feed could not start on this PC: " + (last?.Message ?? "no free port");
    }

    public void Stop()
    {
        var listener = _listener;
        _listener = null;
        try { _cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        foreach (var c in _clients.Keys) Drop(c);
        _cts?.Dispose();
        _cts = null;
        _latest = null;
        Port = 0;
    }

    public void Dispose() => Stop();

    /// <summary>Hands a new frame to every client. A client that is still sending the last one skips it.</summary>
    public void Publish(byte[]? jpeg, byte[]? color, byte[]? mask)
    {
        var frame = new Frame(jpeg, color, mask);
        if (jpeg != null) _latest = frame;
        foreach (var c in _clients.Keys)
        {
            Volatile.Write(ref c.Pending, frame);
            try
            {
                if (c.Signal.CurrentCount == 0) c.Signal.Release();
            }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Forgets the last frame, so a stopped camera's picture can't be fetched later.</summary>
    public void Clear() => _latest = null;

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                return;
            }
            if (Interlocked.Increment(ref _connections) > MaxClients * 2)
            {
                Interlocked.Decrement(ref _connections);
                tcp.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleAsync(tcp, ct).ConfigureAwait(false);
                }
                catch
                {
                    // A broken connection only ends that connection.
                }
                finally
                {
                    Interlocked.Decrement(ref _connections);
                    tcp.Dispose();
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleAsync(TcpClient tcp, CancellationToken ct)
    {
        tcp.NoDelay = true;
        var stream = tcp.GetStream();
        string? head;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(RequestTimeout);
            head = await ReadHeadAsync(stream, timeout.Token).ConfigureAwait(false);
        }
        if (head == null) return;
        string[] lines = head.Split("\r\n");
        string[] request = lines[0].Split(' ');
        if (request.Length != 3 || request[0] != "GET")
        {
            await SendTextAsync(stream, "405 Method Not Allowed", "text/plain", "GET only", ct).ConfigureAwait(false);
            return;
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        // DNS rebinding: only our own loopback names may be asked for.
        headers.TryGetValue("Host", out string? host);
        if (host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}")
        {
            await SendTextAsync(stream, "403 Forbidden", "text/plain", "Forbidden", ct).ConfigureAwait(false);
            return;
        }

        string path = request[1];
        string query = "";
        int q = path.IndexOf('?');
        if (q >= 0)
        {
            query = path[(q + 1)..];
            path = path[..q];
        }
        string root = "/cam/" + _token;
        if (_token.Length == 0 || !path.StartsWith(root, StringComparison.Ordinal))
        {
            await SendTextAsync(stream, "404 Not Found", "text/plain", "Not found", ct).ConfigureAwait(false);
            return;
        }
        string rest = path[root.Length..];
        switch (rest)
        {
            case "" or "/":
                await SendTextAsync(stream, "200 OK", "text/html; charset=utf-8", Page(root), ct).ConfigureAwait(false);
                return;
            case "/frame.jpg":
            {
                byte[]? jpeg = _latest?.Jpeg;
                if (jpeg == null) await SendTextAsync(stream, "503 Service Unavailable", "text/plain", "The camera is off", ct).ConfigureAwait(false);
                else await SendAsync(stream, "200 OK", "image/jpeg", jpeg, ct).ConfigureAwait(false);
                return;
            }
            case "/stream.mjpg":
                await ServeAsync(stream, webSocket: false, preview: query.Contains("preview=1", StringComparison.Ordinal), headers, ct).ConfigureAwait(false);
                return;
            case "/ws":
                await ServeAsync(stream, webSocket: true, preview: false, headers, ct).ConfigureAwait(false);
                return;
            default:
                await SendTextAsync(stream, "404 Not Found", "text/plain", "Not found", ct).ConfigureAwait(false);
                return;
        }
    }

    private async Task ServeAsync(NetworkStream stream, bool webSocket, bool preview, Dictionary<string, string> headers, CancellationToken ct)
    {
        if (_clients.Count >= MaxClients)
        {
            await SendTextAsync(stream, "503 Service Unavailable", "text/plain", "Too many viewers", ct).ConfigureAwait(false);
            return;
        }
        if (webSocket)
        {
            if (!headers.TryGetValue("Sec-WebSocket-Key", out string? key) || key.Length is 0 or > 64
                || !headers.TryGetValue("Upgrade", out string? upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase))
            {
                await SendTextAsync(stream, "400 Bad Request", "text/plain", "WebSocket only", ct).ConfigureAwait(false);
                return;
            }
            // Browsers send Origin: only our own page (or the dashboard) may open the socket.
            if (headers.TryGetValue("Origin", out string? origin) && origin.Length > 0
                && origin != $"http://127.0.0.1:{Port}" && origin != $"http://localhost:{Port}" && origin != "https://app.local")
            {
                await SendTextAsync(stream, "403 Forbidden", "text/plain", "Forbidden", ct).ConfigureAwait(false);
                return;
            }
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), ct).ConfigureAwait(false);
        }
        else
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary=mkframe\r\nCache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n\r\n"), ct).ConfigureAwait(false);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var client = new Client { Stream = stream, WebSocket = webSocket, Preview = preview, Cts = cts };
        _clients[client] = 0;
        Raise();
        try
        {
            // Notice when the other side leaves (and answer WebSocket pings and closes).
            var reader = Task.Run(() => ReadUntilClosedAsync(client), CancellationToken.None);
            var header = new byte[16]; // 2 + 8 (length) + 1 (kind) + 4 (colour length)
            while (!cts.IsCancellationRequested)
            {
                if (!await client.Signal.WaitAsync(5000, cts.Token).ConfigureAwait(false))
                {
                    if (reader.IsCompleted) break;
                    continue;
                }
                var frame = Interlocked.Exchange(ref client.Pending, null);
                if (frame == null) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                timeout.CancelAfter(5000);
                if (webSocket)
                {
                    bool alpha = frame.Color != null && frame.Mask != null;
                    if (!alpha && frame.Jpeg == null) continue;
                    // Message: [0][jpeg] or [1][colour length, 4 bytes LE][colour jpeg][mask jpeg].
                    long length = alpha ? 5L + frame.Color!.Length + frame.Mask!.Length : 1L + frame.Jpeg!.Length;
                    int n = 0;
                    header[n++] = 0x82;
                    if (length < 126) header[n++] = (byte)length;
                    else if (length < 65536)
                    {
                        header[n++] = 126;
                        header[n++] = (byte)(length >> 8);
                        header[n++] = (byte)length;
                    }
                    else
                    {
                        header[n++] = 127;
                        for (int shift = 56; shift >= 0; shift -= 8) header[n++] = (byte)(length >> shift);
                    }
                    header[n++] = (byte)(alpha ? 1 : 0);
                    if (alpha)
                    {
                        int len = frame.Color!.Length;
                        header[n++] = (byte)len;
                        header[n++] = (byte)(len >> 8);
                        header[n++] = (byte)(len >> 16);
                        header[n++] = (byte)(len >> 24);
                    }
                    await stream.WriteAsync(header.AsMemory(0, n), timeout.Token).ConfigureAwait(false);
                    if (alpha)
                    {
                        await stream.WriteAsync(frame.Color, timeout.Token).ConfigureAwait(false);
                        await stream.WriteAsync(frame.Mask, timeout.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        await stream.WriteAsync(frame.Jpeg, timeout.Token).ConfigureAwait(false);
                    }
                }
                else
                {
                    if (frame.Jpeg == null) continue;
                    byte[] part = Encoding.ASCII.GetBytes($"--mkframe\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Jpeg.Length}\r\n\r\n");
                    await stream.WriteAsync(part, timeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync(frame.Jpeg, timeout.Token).ConfigureAwait(false);
                    await stream.WriteAsync("\r\n"u8.ToArray(), timeout.Token).ConfigureAwait(false);
                }
                await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            _clients.TryRemove(client, out _);
            try { cts.Cancel(); } catch { }
            Raise();
        }
    }

    /// <summary>Reads what the client sends until it closes. WebSocket: skips frames and stops at a close frame.</summary>
    private static async Task ReadUntilClosedAsync(Client client)
    {
        var buffer = new byte[2048];
        try
        {
            if (!client.WebSocket)
            {
                while (await client.Stream.ReadAsync(buffer, client.Cts.Token).ConfigureAwait(false) > 0) { }
                return;
            }
            var head = new byte[14];
            while (true)
            {
                await client.Stream.ReadExactlyAsync(head.AsMemory(0, 2), client.Cts.Token).ConfigureAwait(false);
                int opcode = head[0] & 0x0F;
                bool masked = (head[1] & 0x80) != 0;
                long length = head[1] & 0x7F;
                if (length == 126)
                {
                    await client.Stream.ReadExactlyAsync(head.AsMemory(0, 2), client.Cts.Token).ConfigureAwait(false);
                    length = (head[0] << 8) | head[1];
                }
                else if (length == 127)
                {
                    await client.Stream.ReadExactlyAsync(head.AsMemory(0, 8), client.Cts.Token).ConfigureAwait(false);
                    length = 0;
                    for (int i = 0; i < 8; i++) length = (length << 8) | head[i];
                }
                // The page never sends anything large: a big or unmasked frame is not our page.
                if (!masked || length is < 0 or > 4096 || opcode == 8) return;
                await client.Stream.ReadExactlyAsync(head.AsMemory(0, 4), client.Cts.Token).ConfigureAwait(false);
                long left = length;
                while (left > 0)
                {
                    int read = await client.Stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), client.Cts.Token).ConfigureAwait(false);
                    if (read <= 0) return;
                    left -= read;
                }
            }
        }
        catch
        {
            // Closed.
        }
        finally
        {
            try { client.Cts.Cancel(); } catch { }
        }
    }

    private void Drop(Client c)
    {
        try { c.Cts.Cancel(); } catch { }
        try { c.Stream.Dispose(); } catch { }
    }

    private void Raise()
    {
        try { ClientsChanged?.Invoke(); } catch { }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHeaderBytes];
        int used = 0;
        while (used < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(used, buffer.Length - used), ct).ConfigureAwait(false);
            if (read <= 0) return null;
            used += read;
            int end = buffer.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return null;
    }

    private static Task SendTextAsync(NetworkStream stream, string status, string type, string body, CancellationToken ct) =>
        SendAsync(stream, status, type, Encoding.UTF8.GetBytes(body), ct);

    private static async Task SendAsync(NetworkStream stream, string status, string type, byte[] body, CancellationToken ct)
    {
        string head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n"
                      + "X-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*\r\n\r\n";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token).ConfigureAwait(false);
        await stream.WriteAsync(body, timeout.Token).ConfigureAwait(false);
        await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
    }

    /// <summary>The OBS browser-source page: a transparent canvas that draws each frame it gets.</summary>
    private static string Page(string root) => """
<!doctype html>
<html><head><meta charset="utf-8"><title>MultiKey Camera</title>
<style>html,body{margin:0;width:100%;height:100%;background:transparent;overflow:hidden}canvas{display:block;width:100%;height:100%;object-fit:contain}</style>
</head><body><canvas id="c" width="1280" height="720"></canvas>
<script>
(() => {
  const canvas = document.getElementById('c');
  const ctx = canvas.getContext('2d');
  const maskCanvas = document.createElement('canvas');
  const maskCtx = maskCanvas.getContext('2d', { willReadFrequently: true });
  let next = null, busy = false, last = 0;
  const bitmap = (buf, at, len) => createImageBitmap(new Blob([new Uint8Array(buf, at, len)], { type: 'image/jpeg' }));
  async function draw(buf) {
    const view = new DataView(buf);
    if (view.getUint8(0) === 0) {
      const img = await bitmap(buf, 1, buf.byteLength - 1);
      if (canvas.width !== img.width || canvas.height !== img.height) { canvas.width = img.width; canvas.height = img.height; }
      ctx.globalCompositeOperation = 'copy';
      ctx.drawImage(img, 0, 0);
      img.close();
    } else {
      const n = view.getUint32(1, true);
      const [img, mask] = await Promise.all([bitmap(buf, 5, n), bitmap(buf, 5 + n, buf.byteLength - 5 - n)]);
      if (canvas.width !== img.width || canvas.height !== img.height) { canvas.width = img.width; canvas.height = img.height; }
      if (maskCanvas.width !== mask.width || maskCanvas.height !== mask.height) { maskCanvas.width = mask.width; maskCanvas.height = mask.height; }
      maskCtx.globalCompositeOperation = 'copy';
      maskCtx.drawImage(mask, 0, 0);
      const data = maskCtx.getImageData(0, 0, mask.width, mask.height);
      const p = data.data;
      for (let i = 0; i < p.length; i += 4) p[i + 3] = p[i];
      maskCtx.putImageData(data, 0, 0);
      ctx.globalCompositeOperation = 'copy';
      ctx.drawImage(img, 0, 0);
      ctx.globalCompositeOperation = 'destination-in';
      ctx.drawImage(maskCanvas, 0, 0, canvas.width, canvas.height);
      img.close(); mask.close();
    }
    last = performance.now();
  }
  async function pump() {
    if (busy) return;
    busy = true;
    while (next) { const b = next; next = null; try { await draw(b); } catch (e) { } }
    busy = false;
  }
  function connect() {
    const ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '__ROOT__/ws');
    ws.binaryType = 'arraybuffer';
    ws.onmessage = (e) => { next = e.data; pump(); };
    ws.onclose = () => setTimeout(connect, 1000);
    ws.onerror = () => { try { ws.close(); } catch (e) { } };
  }
  // No frames for two seconds: the camera is off, so show nothing instead of a frozen picture.
  setInterval(() => { if (last && performance.now() - last > 2000) { ctx.clearRect(0, 0, canvas.width, canvas.height); last = 0; } }, 500);
  connect();
  window.mkFrames = () => last;
})();
</script></body></html>
""".Replace("__ROOT__", root);
}
