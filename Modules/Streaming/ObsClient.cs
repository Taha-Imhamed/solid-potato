using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>
/// A small obs-websocket v5 client (built into OBS Studio 28+): Hello / Identify with the SHA-256
/// challenge, requests with ids, events, re-identify (to switch the high-volume meter events on and
/// off) and automatic reconnects. All callbacks run on background threads.
/// </summary>
internal sealed class ObsClient : IDisposable
{
    // Op codes.
    private const int OpHello = 0;
    private const int OpIdentify = 1;
    private const int OpIdentified = 2;
    private const int OpReidentify = 3;
    private const int OpEvent = 5;
    private const int OpRequest = 6;
    private const int OpRequestResponse = 7;

    // Event subscription bits: every low-volume category (General .. Ui), plus InputVolumeMeters on demand.
    private const int EventsAll = 0x7FF;
    private const int EventsVolumeMeters = 1 << 16;

    private const int MaxMessageBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly int[] RetryDelaysMs = { 2000, 4000, 8000, 15000, 30000 };

    private readonly object _lock = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ObsResponse>> _pending = new();
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private string _host = "127.0.0.1";
    private int _port = 4455;
    private string _password = "";
    private bool _wantConnected;
    private bool _meters;
    private int _attempt;
    private long _generation;
    private volatile bool _disposed;

    /// <summary>disconnected, connecting, connected or error.</summary>
    public string State { get; private set; } = "disconnected";
    public string? LastError { get; private set; }
    public string ObsVersion { get; private set; } = "";
    public string WebSocketVersion { get; private set; } = "";
    public bool IsConnected => State == "connected";
    public string Endpoint => $"ws://{_host}:{_port}";

    /// <summary>State changed (connecting, connected, disconnected, error).</summary>
    public event Action? StateChanged;

    /// <summary>An OBS event: (eventType, eventData).</summary>
    public event Action<string, JsonElement>? EventReceived;

    public sealed record ObsResponse(bool Ok, int Code, string Comment, JsonElement Data);

    /// <summary>Connects (or reconnects with new settings). Keeps retrying until <see cref="Disconnect"/>.</summary>
    public void Connect(string host, int port, string password)
    {
        lock (_lock)
        {
            _host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
            _port = port is > 0 and < 65536 ? port : 4455;
            _password = password ?? "";
            _wantConnected = true;
            _attempt = 0;
        }
        Restart();
    }

    public void Disconnect()
    {
        lock (_lock) _wantConnected = false;
        Teardown();
        SetState("disconnected", null);
    }

    /// <summary>Turns the InputVolumeMeters event stream (about 20 per second) on or off.</summary>
    public void SetMeters(bool on)
    {
        if (_meters == on) return;
        _meters = on;
        if (!IsConnected) return;
        _ = SendRawAsync(new JsonObject
        {
            ["op"] = OpReidentify,
            ["d"] = new JsonObject { ["eventSubscriptions"] = Subscriptions }
        });
    }

    private int Subscriptions => EventsAll | (_meters ? EventsVolumeMeters : 0);

    private void Restart()
    {
        Teardown();
        long generation = Interlocked.Increment(ref _generation);
        var cts = new CancellationTokenSource();
        lock (_lock) _cts = cts;
        _ = Task.Run(() => RunAsync(generation, cts.Token));
    }

    private void Teardown()
    {
        CancellationTokenSource? cts;
        ClientWebSocket? socket;
        lock (_lock)
        {
            cts = _cts;
            socket = _socket;
            _cts = null;
            _socket = null;
        }
        try { cts?.Cancel(); } catch { }
        try { socket?.Abort(); } catch { }
        try { socket?.Dispose(); } catch { }
        FailPending("Disconnected from OBS.");
    }

    private void FailPending(string message)
    {
        foreach (var key in _pending.Keys.ToArray())
        {
            if (_pending.TryRemove(key, out var tcs)) tcs.TrySetResult(new ObsResponse(false, -1, message, default));
        }
    }

    private void SetState(string state, string? error)
    {
        bool changed = State != state || LastError != error;
        State = state;
        LastError = error;
        if (changed)
        {
            try { StateChanged?.Invoke(); } catch { }
        }
    }

    private async Task RunAsync(long generation, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed)
        {
            string host, password;
            int port;
            lock (_lock)
            {
                if (!_wantConnected) return;
                host = _host;
                port = _port;
                password = _password;
            }

            bool authFailed = false;
            SetState("connecting", LastError);
            var socket = new ClientWebSocket();
            socket.Options.AddSubProtocol("obswebsocket.json");
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            lock (_lock)
            {
                if (generation != Interlocked.Read(ref _generation)) { socket.Dispose(); return; }
                _socket = socket;
            }

            try
            {
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                    string uriHost = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
                    await socket.ConnectAsync(new Uri($"ws://{uriHost}:{port}"), connectTimeout.Token);
                }
                await ReceiveLoopAsync(socket, password, ct);
                // The loop ends when the socket closes.
                if (socket.CloseStatus is { } status && (int)status == 4009) authFailed = true;
                string? reason = socket.CloseStatusDescription;
                if (!ct.IsCancellationRequested)
                {
                    SetState("error", authFailed
                        ? "Authentication failed: check the password (OBS > Tools > WebSocket Server Settings)."
                        : "OBS closed the connection" + (string.IsNullOrWhiteSpace(reason) ? "." : ": " + reason));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                SetState("error", Describe(ex, host, port));
            }
            finally
            {
                lock (_lock)
                {
                    if (_socket == socket) _socket = null;
                }
                try { socket.Dispose(); } catch { }
                FailPending("Disconnected from OBS.");
            }

            if (authFailed)
            {
                // Retrying with the same wrong password only spams OBS's log; wait for new settings.
                lock (_lock) _wantConnected = false;
                return;
            }

            int delay = RetryDelaysMs[Math.Min(_attempt, RetryDelaysMs.Length - 1)];
            _attempt++;
            try { await Task.Delay(delay, ct); }
            catch { return; }
        }
    }

    private static string Describe(Exception ex, string host, int port)
    {
        var inner = ex;
        while (inner.InnerException != null) inner = inner.InnerException;
        if (inner is System.Net.Sockets.SocketException se && se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
        {
            return $"OBS is not running, or its WebSocket server is off (nothing listening on {host}:{port}).";
        }
        if (ex is OperationCanceledException) return $"Timed out connecting to {host}:{port}.";
        return inner.Message;
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, string password, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                    return;
                }
                message.Write(buffer, 0, result.Count);
                if (message.Length > MaxMessageBytes) throw new InvalidDataException("OBS sent an oversized message.");
            }
            while (!result.EndOfMessage);

            JsonDocument doc;
            try { doc = JsonDocument.Parse(message.ToArray()); }
            catch { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("op", out var opEl) || !opEl.TryGetInt32(out int op)) continue;
                root.TryGetProperty("d", out var d);
                switch (op)
                {
                    case OpHello:
                        await IdentifyAsync(d, password);
                        break;
                    case OpIdentified:
                        _attempt = 0;
                        SetState("connected", null);
                        _ = Task.Run(LoadVersionAsync);
                        break;
                    case OpEvent:
                        string eventType = Str(d, "eventType");
                        var data = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("eventData", out var ed) ? ed.Clone() : default;
                        try { EventReceived?.Invoke(eventType, data); } catch { }
                        break;
                    case OpRequestResponse:
                        string id = Str(d, "requestId");
                        if (_pending.TryRemove(id, out var tcs))
                        {
                            bool ok = false;
                            int code = 0;
                            string comment = "";
                            if (d.TryGetProperty("requestStatus", out var status))
                            {
                                ok = status.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.True;
                                if (status.TryGetProperty("code", out var c) && c.TryGetInt32(out int ci)) code = ci;
                                comment = Str(status, "comment");
                            }
                            var resp = d.TryGetProperty("responseData", out var rd) ? rd.Clone() : default;
                            tcs.TrySetResult(new ObsResponse(ok, code, comment, resp));
                        }
                        break;
                }
            }
        }
    }

    private async Task IdentifyAsync(JsonElement hello, string password)
    {
        var identify = new JsonObject
        {
            ["rpcVersion"] = 1,
            ["eventSubscriptions"] = Subscriptions
        };
        WebSocketVersion = Str(hello, "obsWebSocketVersion");
        if (hello.ValueKind == JsonValueKind.Object && hello.TryGetProperty("authentication", out var auth) && auth.ValueKind == JsonValueKind.Object)
        {
            identify["authentication"] = ComputeAuth(password, Str(auth, "salt"), Str(auth, "challenge"));
        }
        await SendRawAsync(new JsonObject { ["op"] = OpIdentify, ["d"] = identify });
    }

    /// <summary>base64(sha256(base64(sha256(password + salt)) + challenge)), per the obs-websocket v5 spec.</summary>
    internal static string ComputeAuth(string password, string salt, string challenge)
    {
        string secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    private async Task LoadVersionAsync()
    {
        var r = await RequestAsync("GetVersion");
        if (r.Ok) ObsVersion = Str(r.Data, "obsVersion");
        try { StateChanged?.Invoke(); } catch { }
    }

    /// <summary>Sends a request and waits for its response (never throws).</summary>
    public async Task<ObsResponse> RequestAsync(string requestType, JsonObject? data = null)
    {
        if (!IsConnected) return new ObsResponse(false, -1, "OBS is not connected.", default);
        string id = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<ObsResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var payload = new JsonObject { ["requestType"] = requestType, ["requestId"] = id };
        if (data != null) payload["requestData"] = data;
        if (!await SendRawAsync(new JsonObject { ["op"] = OpRequest, ["d"] = payload }))
        {
            _pending.TryRemove(id, out _);
            return new ObsResponse(false, -1, "Could not send to OBS.", default);
        }
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(RequestTimeout));
        if (finished != tcs.Task)
        {
            _pending.TryRemove(id, out _);
            return new ObsResponse(false, -1, $"OBS did not answer {requestType} in time.", default);
        }
        return await tcs.Task;
    }

    private async Task<bool> SendRawAsync(JsonObject message)
    {
        ClientWebSocket? socket;
        lock (_lock) socket = _socket;
        if (socket == null || socket.State != WebSocketState.Open) return false;
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendGate.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    internal static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static double Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public void Dispose()
    {
        _disposed = true;
        lock (_lock) _wantConnected = false;
        Teardown();
    }
}
