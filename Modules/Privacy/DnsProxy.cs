using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>
/// A small local DNS server (UDP + TCP on loopback) that answers blocked names itself and forwards the
/// rest upstream with a TTL-respecting cache. Only loopback addresses are bound, so it can never act as an
/// open resolver for the network. Every packet is treated as untrusted: malformed queries get FORMERR or
/// are dropped, and nothing here throws out of the receive loops.
/// </summary>
internal sealed class DnsProxy : IDisposable
{
    private const int MaxInFlight = 512;
    private const int MaxTcpConnections = 64;
    private const int CacheMax = 10000;
    private const uint BlockedTtl = 10;
    private const uint MaxCacheTtl = 86400;

    private readonly int _port;
    private readonly List<Socket> _udp = new();
    private readonly List<TcpListener> _tcp = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<CacheKey, CacheEntry> _cache = new();
    private readonly ConcurrentDictionary<CacheKey, Task<byte[]>> _inflight = new();
    private int _inFlightCount;
    private int _tcpCount;
    private long _cacheHits, _cacheMisses;

    private volatile IDnsUpstream _upstream;
    private volatile PlainUpstream? _local;
    private volatile string[] _localSuffixes = Array.Empty<string>();

    public DnsProxy(int port, IDnsUpstream upstream, DnsStats stats)
    {
        _port = port;
        _upstream = upstream;
        Stats = stats;
    }

    public DnsStats Stats { get; }
    public int Port => _port;
    public bool IPv6Bound { get; private set; }
    public bool Running { get; private set; }

    /// <summary>The current rules. Replaced atomically.</summary>
    public FilterSnapshot Filter { get; set; } = FilterSnapshot.Empty;
    /// <summary>When false (paused), everything is forwarded.</summary>
    public bool Blocking { get; set; } = true;
    /// <summary>Answer NXDOMAIN instead of 0.0.0.0 / ::.</summary>
    public bool NxDomain { get; set; }

    public IDnsUpstream Upstream => _upstream;
    public int CacheCount => _cache.Count;
    public double CacheHitRate { get { long h = Interlocked.Read(ref _cacheHits), m = Interlocked.Read(ref _cacheMisses); return h + m == 0 ? 0 : h * 100.0 / (h + m); } }

    // ---- Upstream health (read by the module's health check) ----
    private long _lastSuccessTicks;
    private long _firstFailureTicks;
    public DateTime? LastSuccess => Interlocked.Read(ref _lastSuccessTicks) is var t and > 0 ? new DateTime(t, DateTimeKind.Utc) : null;
    /// <summary>Start of the current run of failures (no success since), or null when healthy.</summary>
    public DateTime? FailingSince => Interlocked.Read(ref _firstFailureTicks) is var t and > 0 ? new DateTime(t, DateTimeKind.Utc) : null;
    public string? LastError { get; private set; }

    public void ReportSuccess()
    {
        Interlocked.Exchange(ref _lastSuccessTicks, DateTime.UtcNow.Ticks);
        Interlocked.Exchange(ref _firstFailureTicks, 0);
        LastError = null;
    }

    public void ReportFailure(string error)
    {
        Interlocked.CompareExchange(ref _firstFailureTicks, DateTime.UtcNow.Ticks, 0);
        LastError = error;
    }

    /// <summary>Replaces the upstream (clears the cache, the old answers may differ).</summary>
    public void SetUpstream(IDnsUpstream upstream)
    {
        var old = _upstream;
        _upstream = upstream;
        _cache.Clear();
        Interlocked.Exchange(ref _firstFailureTicks, 0);
        if (!ReferenceEquals(old, upstream)) Task.Delay(10000).ContinueWith(_ => old.Dispose());
    }

    /// <summary>Names under these suffixes (LAN names, private reverse zones) go to the network's own DNS.</summary>
    public void SetLocalForwarding(PlainUpstream? local, IEnumerable<string> suffixes)
    {
        _local = local is { HasServers: true } ? local : null;
        _localSuffixes = suffixes.Select(s => s.Trim('.').ToLowerInvariant()).Where(s => s.Length > 0).Distinct().ToArray();
    }

    public void ClearCache() => _cache.Clear();

    // ================= Lifetime =================

    /// <summary>
    /// Binds 127.0.0.1 (required, UDP and TCP) and ::1 (optional). Throws with a readable message
    /// if the IPv4 port is taken, in which case nothing stays bound.
    /// </summary>
    public void Start()
    {
        try
        {
            BindUdp(IPAddress.Loopback, required: true);
            BindTcp(IPAddress.Loopback, required: true);
            if (Socket.OSSupportsIPv6)
            {
                bool udp6 = BindUdp(IPAddress.IPv6Loopback, required: false);
                bool tcp6 = udp6 && BindTcp(IPAddress.IPv6Loopback, required: false);
                IPv6Bound = udp6 && tcp6;
            }
        }
        catch
        {
            StopSockets();
            throw;
        }

        foreach (var socket in _udp) _ = Task.Run(() => UdpLoop(socket));
        foreach (var listener in _tcp) _ = Task.Run(() => TcpLoop(listener));
        Running = true;
    }

    private bool BindUdp(IPAddress address, bool required)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse = true;
            // Windows reports ICMP "port unreachable" from an earlier send as an error on the next receive
            // (WSAECONNRESET), which would end the loop. SIO_UDP_CONNRESET off disables that.
            const int SioUdpConnReset = unchecked((int)0x9800000C);
            try { socket.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null); } catch { }
            socket.Bind(new IPEndPoint(address, _port));
            _udp.Add(socket);
            return true;
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            if (!required) return false;
            throw new InvalidOperationException(ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {_port} on {address} is already in use by another program (another DNS server, Hyper-V or Internet Connection Sharing)."
                : ex.SocketErrorCode == SocketError.AccessDenied
                    ? $"Windows refused access to port {_port} on {address}."
                    : $"Could not open UDP port {_port} on {address}: {ex.Message}");
        }
    }

    private bool BindTcp(IPAddress address, bool required)
    {
        var listener = new TcpListener(address, _port) { ExclusiveAddressUse = true };
        try
        {
            listener.Start(64);
            _tcp.Add(listener);
            return true;
        }
        catch (SocketException ex)
        {
            if (!required) return false;
            throw new InvalidOperationException(ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"TCP port {_port} on {address} is already in use by another program."
                : $"Could not open TCP port {_port} on {address}: {ex.Message}");
        }
    }

    private void StopSockets()
    {
        foreach (var s in _udp) { try { s.Dispose(); } catch { } }
        foreach (var l in _tcp) { try { l.Stop(); } catch { } }
        _udp.Clear();
        _tcp.Clear();
    }

    public void Dispose()
    {
        Running = false;
        try { _cts.Cancel(); } catch { }
        StopSockets();
        try { _upstream.Dispose(); } catch { }
        _cts.Dispose();
    }

    // ================= UDP =================

    private async Task UdpLoop(Socket socket)
    {
        var buffer = new byte[4096];
        EndPoint any = socket.AddressFamily == AddressFamily.InterNetworkV6 ? new IPEndPoint(IPAddress.IPv6Any, 0) : new IPEndPoint(IPAddress.Any, 0);
        while (!_cts.IsCancellationRequested)
        {
            SocketReceiveFromResult r;
            try
            {
                r = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize or SocketError.NetworkReset)
            {
                continue;
            }
            catch (SocketException)
            {
                if (_cts.IsCancellationRequested) break;
                await Task.Delay(50).ConfigureAwait(false);
                continue;
            }

            if (r.ReceivedBytes < DnsMessage.HeaderSize) continue;   // too short to even answer
            if (Interlocked.Increment(ref _inFlightCount) > MaxInFlight)
            {
                Interlocked.Decrement(ref _inFlightCount);
                continue;                                             // overloaded: drop, the client retries
            }
            var packet = buffer.AsSpan(0, r.ReceivedBytes).ToArray();
            var remote = r.RemoteEndPoint;
            _ = Task.Run(async () =>
            {
                try
                {
                    var response = await HandleAsync(packet, tcp: false, ClientName(remote)).ConfigureAwait(false);
                    if (response != null) await socket.SendToAsync(response, SocketFlags.None, remote).ConfigureAwait(false);
                }
                catch { }
                finally { Interlocked.Decrement(ref _inFlightCount); }
            });
        }
    }

    // ================= TCP =================

    private async Task TcpLoop(TcpListener listener)
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)
            {
                if (_cts.IsCancellationRequested) break;
                await Task.Delay(50).ConfigureAwait(false);
                continue;
            }
            if (Interlocked.Increment(ref _tcpCount) > MaxTcpConnections)
            {
                Interlocked.Decrement(ref _tcpCount);
                client.Dispose();
                continue;
            }
            _ = Task.Run(() => ServeTcp(client));
        }
    }

    private async Task ServeTcp(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                string clientName = ClientName(client.Client.RemoteEndPoint);
                var stream = client.GetStream();
                var lenBuf = new byte[2];
                for (int i = 0; i < 100 && !_cts.IsCancellationRequested; i++)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    idle.CancelAfter(TimeSpan.FromSeconds(10));
                    try
                    {
                        await stream.ReadExactlyAsync(lenBuf, idle.Token).ConfigureAwait(false);
                    }
                    catch { return; }                                   // closed, idle or reset
                    int len = (lenBuf[0] << 8) | lenBuf[1];
                    if (len < DnsMessage.HeaderSize) return;
                    var query = new byte[len];
                    try { await stream.ReadExactlyAsync(query, idle.Token).ConfigureAwait(false); }
                    catch { return; }

                    var response = await HandleAsync(query, tcp: true, client: clientName).ConfigureAwait(false);
                    if (response == null) return;
                    var framed = new byte[response.Length + 2];
                    BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)response.Length);
                    response.CopyTo(framed, 2);
                    await stream.WriteAsync(framed, idle.Token).ConfigureAwait(false);
                }
            }
        }
        catch { }
        finally
        {
            Interlocked.Decrement(ref _tcpCount);
        }
    }

    // ================= Query handling =================

    /// <summary>Answers one query. Null means "drop it". Public for the tests.</summary>
    public async Task<byte[]?> HandleAsync(byte[] query, bool tcp, string client = "127.0.0.1")
    {
        if (!DnsMessage.TryParseQuery(query, out var q, out int udpSize, out int failRcode))
            return failRcode < 0 ? null : DnsMessage.BuildError(query, failRcode, null);

        var sw = Stopwatch.StartNew();
        string name = q.Name;

        // Firefox's canary domain: NXDOMAIN tells Firefox not to switch on its own DNS-over-HTTPS.
        if (Blocking && name == "use-application-dns.net")
        {
            Stats.Record(name, q.Type, "blocked", "canary", 0, client);
            return DnsMessage.BuildError(query, DnsMessage.RcodeNxDomain, q);
        }

        string rule = "";
        if (Blocking && q.Class == 1)
        {
            var verdict = Filter.Check(name);
            if (verdict is FilterVerdict.Blocked or FilterVerdict.BlockedByRule)
            {
                Stats.Record(name, q.Type, "blocked", verdict == FilterVerdict.BlockedByRule ? "deny" : "gravity", sw.Elapsed.TotalMilliseconds, client);
                return DnsMessage.BuildBlocked(query, q, NxDomain, BlockedTtl);
            }
            if (verdict is FilterVerdict.AllowedByRule) rule = "allow";
        }

        var key = new CacheKey(name, q.Type, q.Class, (query[3] & 0x10) != 0);
        if (_cache.TryGetValue(key, out var entry))
        {
            var cached = entry.Materialize(DnsMessage.ReadId(query));
            if (cached != null)
            {
                Interlocked.Increment(ref _cacheHits);
                Stats.Record(name, q.Type, "cached", rule, sw.Elapsed.TotalMilliseconds, client);
                return FitUdp(cached, q, query, tcp, udpSize);
            }
            _cache.TryRemove(key, out _);
        }
        Interlocked.Increment(ref _cacheMisses);

        bool local = IsLocalName(name, out var localUpstream);
        try
        {
            // Identical queries in flight share one upstream request.
            var normalized = (byte[])query.Clone();
            DnsMessage.WriteId(normalized, 0);
            var task = _inflight.GetOrAdd(key, _ => ForwardAsync(normalized, localUpstream ?? _upstream, !local));
            byte[] response;
            try
            {
                response = await task.ConfigureAwait(false);
            }
            finally
            {
                _inflight.TryRemove(new KeyValuePair<CacheKey, Task<byte[]>>(key, task));
            }

            if (!DnsMessage.QuestionMatches(response, q)) throw new InvalidDataException("Upstream answered a different question.");
            var copy = (byte[])response.Clone();
            DnsMessage.WriteId(copy, DnsMessage.ReadId(query));
            TryCache(key, copy);
            Stats.Record(name, q.Type, local ? "local" : "allowed", rule, sw.Elapsed.TotalMilliseconds, client);
            return FitUdp(copy, q, query, tcp, udpSize);
        }
        catch (Exception ex)
        {
            if (!local) ReportFailure(ex.Message);
            Stats.Record(name, q.Type, "failed", rule, sw.Elapsed.TotalMilliseconds, client);
            return DnsMessage.BuildError(query, DnsMessage.RcodeServFail, q);
        }
    }

    private async Task<byte[]> ForwardAsync(byte[] query, IDnsUpstream upstream, bool trackHealth)
    {
        var response = await upstream.QueryAsync(query, _cts.Token).ConfigureAwait(false);
        if (trackHealth)
        {
            if (DnsMessage.Rcode(response) == DnsMessage.RcodeServFail) ReportFailure("Upstream answered SERVFAIL.");
            else ReportSuccess();
        }
        return response;
    }

    private bool IsLocalName(string name, out IDnsUpstream? upstream)
    {
        upstream = null;
        var local = _local;
        if (local == null) return false;
        bool match = name.IndexOf('.') < 0;                   // single-label names
        if (!match)
        {
            foreach (var suffix in _localSuffixes)
            {
                if (name == suffix || name.EndsWith("." + suffix, StringComparison.Ordinal)) { match = true; break; }
            }
        }
        if (match) upstream = local;
        return match;
    }

    private static string ClientName(EndPoint? ep) =>
        ep is IPEndPoint ip ? (ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address).ToString() : "?";

    private static byte[] FitUdp(byte[] response, DnsQuestion q, byte[] query, bool tcp, int udpSize) =>
        !tcp && response.Length > udpSize ? DnsMessage.Truncate(response, q, query) : response;

    // ================= Cache =================

    private void TryCache(CacheKey key, byte[] response)
    {
        int rcode = DnsMessage.Rcode(response);
        if (rcode is not (DnsMessage.RcodeNoError or DnsMessage.RcodeNxDomain)) return;
        if (DnsMessage.IsTruncated(response)) return;
        if (!DnsMessage.TryScanResponse(response, out var offsets, out uint minTtl)) return;
        if (offsets.Count == 0) minTtl = 30;                    // no records and no SOA: cache briefly
        if (minTtl == 0) return;
        minTtl = Math.Min(minTtl, MaxCacheTtl);

        if (_cache.Count >= CacheMax) EvictCache();
        _cache[key] = new CacheEntry(response, offsets.ToArray(), Environment.TickCount64, minTtl);
    }

    private void EvictCache()
    {
        long now = Environment.TickCount64;
        foreach (var kv in _cache)
        {
            if (kv.Value.Expired(now)) _cache.TryRemove(kv.Key, out _);
        }
        if (_cache.Count < CacheMax * 9 / 10) return;
        foreach (var kv in _cache.OrderBy(kv => kv.Value.Stored).Take(_cache.Count - CacheMax / 2).ToList())
            _cache.TryRemove(kv.Key, out _);
    }

    private readonly record struct CacheKey(string Name, ushort Type, ushort Class, bool CheckingDisabled);

    private sealed class CacheEntry
    {
        private readonly byte[] _response;
        private readonly int[] _ttlOffsets;
        private readonly uint _ttl;

        public CacheEntry(byte[] response, int[] ttlOffsets, long stored, uint ttl)
        {
            _response = response;
            _ttlOffsets = ttlOffsets;
            Stored = stored;
            _ttl = ttl;
        }

        public long Stored { get; }
        public bool Expired(long now) => (now - Stored) / 1000 >= _ttl;

        /// <summary>A copy with the client's ID and every TTL lowered by the time spent in the cache.</summary>
        public byte[]? Materialize(ushort id)
        {
            long now = Environment.TickCount64;
            if (Expired(now)) return null;
            uint elapsed = (uint)((now - Stored) / 1000);
            var copy = (byte[])_response.Clone();
            DnsMessage.WriteId(copy, id);
            foreach (int offset in _ttlOffsets)
            {
                var span = copy.AsSpan(offset, 4);
                uint ttl = BinaryPrimitives.ReadUInt32BigEndian(span);
                BinaryPrimitives.WriteUInt32BigEndian(span, ttl > elapsed ? ttl - elapsed : 0);
            }
            return copy;
        }
    }
}
