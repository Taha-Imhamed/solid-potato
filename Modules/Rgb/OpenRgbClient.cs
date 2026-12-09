using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;

namespace MultiKeyDashboard.Modules.Rgb;

/// <summary>
/// A TCP client for the OpenRGB SDK server. One reader thread receives every packet: replies
/// complete the pending request, DEVICE_LIST_UPDATED raises <see cref="DeviceListChanged"/>.
/// Requests are serialised; LED updates are fire-and-forget writes.
/// </summary>
internal sealed class OpenRgbClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly object _writeLock = new();
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly Thread _reader;
    private TaskCompletionSource<byte[]>? _pending;
    private uint _pendingId;
    private volatile bool _closed;

    /// <summary>Raised (reader thread) when the server says its device list changed.</summary>
    public event Action? DeviceListChanged;

    /// <summary>Raised once (any thread) when the connection is lost.</summary>
    public event Action<string>? Closed;

    /// <summary>Negotiated protocol version: min(server, client).</summary>
    public uint Protocol { get; private set; }

    /// <summary>The server's own highest protocol version (0 for servers that don't answer).</summary>
    public uint ServerProtocol { get; private set; }

    public bool IsOpen => !_closed;

    private OpenRgbClient(TcpClient tcp)
    {
        _tcp = tcp;
        _tcp.NoDelay = true;
        _tcp.SendTimeout = 3000;
        _stream = tcp.GetStream();
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "OpenRGB reader" };
        _reader.Start();
    }

    /// <summary>Connects, negotiates the protocol version and sets the client name.</summary>
    public static async Task<OpenRgbClient> ConnectAsync(string host, int port, string clientName, CancellationToken ct)
    {
        var tcp = new TcpClient();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(2500);
                await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            tcp.Dispose();
            throw;
        }

        var client = new OpenRgbClient(tcp);
        try
        {
            // Servers on protocol 0 don't know this packet and stay silent: treat a timeout as version 0.
            var reply = await client.RequestAsync(0, OpenRgbPacket.RequestProtocolVersion,
                OpenRgbPacket.U32Payload(OpenRgbPacket.ClientProtocolVersion), TimeSpan.FromMilliseconds(1500), ct, allowTimeout: true).ConfigureAwait(false);
            client.ServerProtocol = reply is { Length: >= 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(reply) : 0;
            client.Protocol = Math.Min(client.ServerProtocol, OpenRgbPacket.ClientProtocolVersion);
            client.Send(0, OpenRgbPacket.SetClientName, OpenRgbPacket.ClientName(clientName));
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<int> GetControllerCountAsync(CancellationToken ct)
    {
        var reply = await RequestAsync(0, OpenRgbPacket.RequestControllerCount, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        if (reply == null || reply.Length < 4) throw new IOException("Bad controller count reply.");
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(reply);
    }

    public async Task<RgbController> GetControllerAsync(int index, CancellationToken ct)
    {
        var payload = Protocol > 0 ? OpenRgbPacket.U32Payload(Protocol) : Array.Empty<byte>();
        var reply = await RequestAsync((uint)index, OpenRgbPacket.RequestControllerData, payload, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        if (reply == null) throw new IOException("No controller data.");
        return OpenRgbPacket.ParseController(index, reply, Protocol);
    }

    public async Task<List<RgbController>> GetControllersAsync(CancellationToken ct)
    {
        int count = await GetControllerCountAsync(ct).ConfigureAwait(false);
        var list = new List<RgbController>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(await GetControllerAsync(i, ct).ConfigureAwait(false));
        }
        return list;
    }

    /// <summary>Switches the device to its custom ("Direct") mode so it accepts per-LED colours.</summary>
    public void SetCustomMode(int device) => Send((uint)device, OpenRgbPacket.SetCustomMode, ReadOnlySpan<byte>.Empty);

    public void UpdateLeds(int device, ReadOnlySpan<uint> colors) =>
        Send((uint)device, OpenRgbPacket.UpdateLeds, OpenRgbPacket.LedsPayload(colors));

    public void UpdateZoneLeds(int device, int zone, ReadOnlySpan<uint> colors) =>
        Send((uint)device, OpenRgbPacket.UpdateZoneLeds, OpenRgbPacket.ZoneLedsPayload((uint)zone, colors));

    /// <summary>Puts a device back into one of its own modes (used to hand control back).</summary>
    public void UpdateMode(int device, int modeIndex, RgbMode mode) =>
        Send((uint)device, OpenRgbPacket.UpdateMode, OpenRgbPacket.ModePayload(modeIndex, mode, Protocol));

    private async Task<byte[]?> RequestAsync(uint device, uint packetId, ReadOnlyMemory<byte> payload, TimeSpan timeout,
        CancellationToken ct, bool allowTimeout = false)
    {
        await _requestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_writeLock)
            {
                _pending = tcs;
                _pendingId = packetId;
            }
            Send(device, packetId, payload.Span);
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct)).ConfigureAwait(false);
            if (done == tcs.Task) return await tcs.Task.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (allowTimeout) return null;
            throw new TimeoutException("OpenRGB did not answer.");
        }
        finally
        {
            lock (_writeLock) _pending = null;
            _requestLock.Release();
        }
    }

    private void Send(uint device, uint packetId, ReadOnlySpan<byte> payload)
    {
        if (_closed) throw new IOException("Not connected to OpenRGB.");
        var packet = OpenRgbPacket.Build(device, packetId, payload);
        try
        {
            lock (_writeLock) _stream.Write(packet, 0, packet.Length);
        }
        catch (Exception ex)
        {
            Close("Connection lost: " + ex.Message);
            throw new IOException("Connection to OpenRGB lost.", ex);
        }
    }

    private void ReadLoop()
    {
        var header = new byte[OpenRgbPacket.HeaderSize];
        try
        {
            while (!_closed)
            {
                ReadExactly(header);
                if (!header.AsSpan(0, 4).SequenceEqual(OpenRgbPacket.Magic)) throw new IOException("Bad packet from server.");
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
                if (size > 64 * 1024 * 1024) throw new IOException("Packet too large.");
                var data = new byte[size];
                ReadExactly(data);

                if (id == OpenRgbPacket.DeviceListUpdated)
                {
                    try { DeviceListChanged?.Invoke(); } catch { }
                    continue;
                }

                TaskCompletionSource<byte[]>? pending = null;
                lock (_writeLock)
                {
                    if (_pending != null && _pendingId == id)
                    {
                        pending = _pending;
                        _pending = null;
                    }
                }
                pending?.TrySetResult(data);
            }
        }
        catch (Exception ex)
        {
            Close(_closed ? "Closed." : "Connection lost: " + ex.Message);
        }
    }

    private void ReadExactly(byte[] buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = _stream.Read(buffer, read, buffer.Length - read);
            if (n <= 0) throw new IOException("OpenRGB closed the connection.");
            read += n;
        }
    }

    private void Close(string reason)
    {
        if (_closed) return;
        _closed = true;
        try { _tcp.Close(); } catch { }
        TaskCompletionSource<byte[]>? pending;
        lock (_writeLock)
        {
            pending = _pending;
            _pending = null;
        }
        pending?.TrySetException(new IOException(reason));
        try { Closed?.Invoke(reason); } catch { }
    }

    public void Dispose()
    {
        Close("Closed.");
        _tcp.Dispose();
    }
}
