using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>A refused obs-websocket login (wrong or missing password).</summary>
internal sealed class ObsAuthException : Exception
{
    public ObsAuthException(string message) : base(message) { }
}

/// <summary>An obs-websocket request that OBS answered with an error.</summary>
internal sealed class ObsRequestException : Exception
{
    public ObsRequestException(string request, int code, string comment)
        : base($"OBS refused {request}: {(string.IsNullOrEmpty(comment) ? "error " + code : comment)}")
    {
        Code = code;
    }

    public int Code { get; }
}

/// <summary>
/// A small, self-contained obs-websocket v5 client (built into OBS Studio 28+): Hello / Identify with the
/// SHA-256 challenge, requests matched by id, and events. One instance is one connection; use
/// <see cref="ObsLink"/> for reconnects. Callbacks run on background threads.
/// </summary>
internal sealed class ObsWebSocket : IDisposable
{
    private const int OpHello = 0;
    private const int OpIdentify = 1;
    private const int OpIdentified = 2;
    private const int OpEvent = 5;
    private const int OpRequest = 6;
    private const int OpRequestResponse = 7;
    private const int EventsOutputs = 1 << 6; // VirtualcamStateChanged and friends
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    public const int CodeResourceNotFound = 600;

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ObsReply>> _pending = new();
    private long _nextId;
    private volatile bool _closed;

    public sealed record ObsReply(bool Ok, int Code, string Comment, JsonElement Data);

    private ObsWebSocket() { }

    public string ObsVersion { get; private set; } = "";
    public string WebSocketVersion { get; private set; } = "";
    public bool IsOpen => !_closed && _socket.State == WebSocketState.Open;

    /// <summary>The connection ended (null = closed by us). Background thread, raised once.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>An OBS event: (eventType, eventData). Background thread.</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>The obs-websocket v5 authentication string: base64(sha256(base64(sha256(password + salt)) + challenge)).</summary>
    public static string ComputeAuth(string password, string salt, string challenge)
    {
        string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    /// <summary>Connects and identifies. Throws <see cref="ObsAuthException"/> for password problems.</summary>
    public static async Task<ObsWebSocket> ConnectAsync(string host, int port, string password, TimeSpan timeout, CancellationToken ct = default)
    {
        var client = new ObsWebSocket();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        try
        {
            client._socket.Options.AddSubProtocol("obswebsocket.json");
            client._socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            string hostPart = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host; // IPv6 literal
            await client._socket.ConnectAsync(new Uri($"ws://{hostPart}:{port}"), linked.Token).ConfigureAwait(false);

            using var hello = await client.ReceiveAsync(linked.Token).ConfigureAwait(false)
                              ?? throw new InvalidOperationException("OBS closed the connection.");
            if (Op(hello.RootElement) != OpHello) throw new InvalidOperationException("That is not an obs-websocket server.");
            var d = hello.RootElement.GetProperty("d");
            client.ObsVersion = Str(d, "obsStudioVersion");
            client.WebSocketVersion = Str(d, "obsWebSocketVersion");

            var identify = new JsonObject { ["rpcVersion"] = 1, ["eventSubscriptions"] = EventsOutputs };
            if (d.TryGetProperty("authentication", out var auth) && auth.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrEmpty(password)) throw new ObsAuthException("OBS asks for a password. Copy it from OBS: Tools > WebSocket Server Settings > Show Connect Info.");
                identify["authentication"] = ComputeAuth(password, Str(auth, "salt"), Str(auth, "challenge"));
            }
            await client.SendAsync(new JsonObject { ["op"] = OpIdentify, ["d"] = identify }, linked.Token).ConfigureAwait(false);

            using var identified = await client.ReceiveAsync(linked.Token).ConfigureAwait(false);
            if (identified == null)
            {
                var status = (int?)client._socket.CloseStatus ?? 0;
                if (status == 4009) throw new ObsAuthException("OBS refused the password. Check it in OBS: Tools > WebSocket Server Settings > Show Connect Info.");
                throw new InvalidOperationException("OBS closed the connection" + (client._socket.CloseStatusDescription is { Length: > 0 } why ? ": " + why : "."));
            }
            if (Op(identified.RootElement) != OpIdentified) throw new InvalidOperationException("OBS did not accept the login.");

            _ = Task.Run(client.ReceiveLoop);
            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException($"OBS did not answer on {host}:{port}.");
        }
        catch (WebSocketException ex)
        {
            client.Dispose();
            throw new InvalidOperationException($"Can't reach OBS on {host}:{port}. Is OBS open with the WebSocket server on? ({ex.Message})", ex);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Sends a request and waits for its answer (10 s).</summary>
    public async Task<ObsReply> RequestAsync(string requestType, JsonObject? data = null, CancellationToken ct = default)
    {
        if (!IsOpen) throw new InvalidOperationException("Not connected to OBS.");
        string id = Interlocked.Increment(ref _nextId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var tcs = new TaskCompletionSource<ObsReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var d = new JsonObject { ["requestType"] = requestType, ["requestId"] = id };
            if (data != null) d["requestData"] = data;
            await SendAsync(new JsonObject { ["op"] = OpRequest, ["d"] = d }, ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"OBS did not answer {requestType}.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Like <see cref="RequestAsync"/> but throws <see cref="ObsRequestException"/> when OBS says no.</summary>
    public async Task<JsonElement> CallAsync(string requestType, JsonObject? data = null, CancellationToken ct = default)
    {
        var reply = await RequestAsync(requestType, data, ct).ConfigureAwait(false);
        if (!reply.Ok) throw new ObsRequestException(requestType, reply.Code, reply.Comment);
        return reply.Data;
    }

    private async Task ReceiveLoop()
    {
        Exception? error = null;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                using var doc = await ReceiveAsync(_cts.Token).ConfigureAwait(false);
                if (doc == null) break;
                var root = doc.RootElement;
                int op = Op(root);
                if (!root.TryGetProperty("d", out var d)) continue;
                if (op == OpRequestResponse)
                {
                    string id = Str(d, "requestId");
                    if (!_pending.TryGetValue(id, out var tcs)) continue;
                    bool ok = false;
                    int code = 0;
                    string comment = "";
                    if (d.TryGetProperty("requestStatus", out var st))
                    {
                        ok = st.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.True;
                        code = st.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                        comment = Str(st, "comment");
                    }
                    var data = d.TryGetProperty("responseData", out var rd) ? rd.Clone() : default;
                    tcs.TrySetResult(new ObsReply(ok, code, comment, data));
                }
                else if (op == OpEvent)
                {
                    try { EventReceived?.Invoke(Str(d, "eventType"), d.TryGetProperty("eventData", out var ed) ? ed.Clone() : default); } catch { }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            error = ex;
        }
        Close(error ?? (_cts.IsCancellationRequested ? null : new InvalidOperationException("OBS closed the connection.")));
    }

    private void Close(Exception? error)
    {
        if (_closed) return;
        _closed = true;
        foreach (var pending in _pending.Values) pending.TrySetException(new InvalidOperationException("The OBS connection closed."));
        try { Closed?.Invoke(error); } catch { }
    }

    private async Task SendAsync(JsonObject message, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>One whole text message as JSON, or null when the server closed.</summary>
    private async Task<JsonDocument?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (ms.Length > MaxMessageBytes) throw new InvalidDataException("OBS sent a message that is too large.");
            if (result.EndOfMessage) break;
        }
        return JsonDocument.Parse(ms.ToArray());
    }

    private static int Op(JsonElement root) =>
        root.TryGetProperty("op", out var op) && op.ValueKind == JsonValueKind.Number ? op.GetInt32() : -1;

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static double Num(JsonElement e, string name, double fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    public void Dispose()
    {
        if (!_cts.IsCancellationRequested) _cts.Cancel();
        try
        {
            if (_socket.State == WebSocketState.Open)
                _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).Wait(500);
        }
        catch
        {
            // Closing anyway.
        }
        try { _socket.Dispose(); } catch { }
        Close(null);
    }
}

/// <summary>
/// Keeps one obs-websocket connection alive while wanted: connects, and after a drop reconnects with
/// back-off (2, 4, 8, 15, 30 s). A wrong password stops retrying until the settings change.
/// </summary>
internal sealed class ObsLink : IDisposable
{
    private static readonly int[] RetryMs = { 2000, 4000, 8000, 15000, 30000 };

    private readonly object _lock = new();
    private ObsWebSocket? _client;
    private CancellationTokenSource? _loop;
    private string _host = "127.0.0.1";
    private int _port = 4455;
    private string _password = "";
    private volatile bool _disposed;

    /// <summary>disconnected, connecting, connected or error.</summary>
    public string State { get; private set; } = "disconnected";
    public string? Error { get; private set; }
    public string ObsVersion { get; private set; } = "";
    public bool Wanted { get; private set; }

    public ObsWebSocket? Client
    {
        get { lock (_lock) return _client is { IsOpen: true } c ? c : null; }
    }

    /// <summary>State, error or an OBS event changed. Background thread.</summary>
    public event Action? Changed;
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>Starts (or restarts with new settings) keeping the connection up.</summary>
    public void Connect(string host, int port, string password)
    {
        lock (_lock)
        {
            bool same = Wanted && host == _host && port == _port && password == _password && State is "connected" or "connecting";
            _host = host;
            _port = port;
            _password = password;
            Wanted = true;
            if (same) return;
            StopLoop();
            _loop = new CancellationTokenSource();
            var token = _loop.Token;
            _ = Task.Run(() => Loop(token));
        }
    }

    public void Disconnect()
    {
        lock (_lock)
        {
            Wanted = false;
            StopLoop();
        }
        Set("disconnected", null);
    }

    /// <summary>Waits up to <paramref name="timeout"/> for a connection (connecting first if needed).</summary>
    public async Task<ObsWebSocket> WaitConnectedAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            ct.ThrowIfCancellationRequested();
            var c = Client;
            if (c != null) return c;
            if (!Wanted) break;
            if (State == "error" && _authFailed) throw new ObsAuthException(Error ?? "OBS refused the password.");
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException(Error ?? "Can't reach OBS. Is OBS open with the WebSocket server on?");
    }

    private volatile bool _authFailed;

    private async Task Loop(CancellationToken token)
    {
        int attempt = 0;
        while (!token.IsCancellationRequested && !_disposed)
        {
            Set("connecting", Error);
            ObsWebSocket? client = null;
            try
            {
                client = await ObsWebSocket.ConnectAsync(_host, _port, _password, TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Closed += e => closed.TrySetResult(e);
                client.EventReceived += (type, data) =>
                {
                    try { EventReceived?.Invoke(type, data); } catch { }
                };
                lock (_lock)
                {
                    if (token.IsCancellationRequested) { client.Dispose(); return; }
                    _client = client;
                }
                _authFailed = false;
                attempt = 0;
                ObsVersion = client.ObsVersion;
                Set("connected", null);
                using (token.Register(() => closed.TrySetResult(null)))
                {
                    await closed.Task.ConfigureAwait(false);
                }
                lock (_lock)
                {
                    if (ReferenceEquals(_client, client)) _client = null;
                }
                client.Dispose();
                if (token.IsCancellationRequested) return;
                Set("connecting", "The connection to OBS dropped. Reconnecting…");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                client?.Dispose();
                return;
            }
            catch (ObsAuthException ex)
            {
                client?.Dispose();
                _authFailed = true;
                Set("error", ex.Message);
                return; // A retry can't fix a wrong password.
            }
            catch (Exception ex)
            {
                client?.Dispose();
                Set("error", ex.Message);
            }
            try
            {
                await Task.Delay(RetryMs[Math.Min(attempt++, RetryMs.Length - 1)], token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
        var c = _client;
        _client = null;
        c?.Dispose();
    }

    private void Set(string state, string? error)
    {
        if (State == state && Error == error) return;
        State = state;
        Error = error;
        if (_disposed) return;
        try { Changed?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_lock)
        {
            Wanted = false;
            StopLoop();
        }
    }
}
