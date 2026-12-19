using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>Where the proxy sends queries it does not block.</summary>
internal interface IDnsUpstream : IDisposable
{
    string Name { get; }
    /// <summary>Sends a query and returns the raw response (same ID as the query). Throws on failure.</summary>
    Task<byte[]> QueryAsync(byte[] query, CancellationToken ct);
}

/// <summary>
/// DNS-over-HTTPS (RFC 8484, POST application/dns-message). Endpoints are IP literals so the upstream
/// never depends on the system resolver, which points at this proxy while the ad blocker is on.
/// No HTTP proxy is used: a WPAD/PAC lookup would itself need DNS.
/// </summary>
internal sealed class DohUpstream : IDnsUpstream
{
    private static readonly MediaTypeHeaderValue DnsMessageType = new("application/dns-message");
    private readonly HttpClient _http;
    private readonly Uri[] _endpoints;
    private int _preferred;

    public DohUpstream(string name, params string[] endpoints)
    {
        Name = name;
        _endpoints = endpoints.Select(e => new Uri(e)).ToArray();
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            EnableMultipleHttp2Connections = true,
            AutomaticDecompression = DecompressionMethods.None
        };
        _http = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
    }

    public string Name { get; }

    public async Task<byte[]> QueryAsync(byte[] query, CancellationToken ct)
    {
        ushort id = DnsMessage.ReadId(query);
        var body = (byte[])query.Clone();
        DnsMessage.WriteId(body, 0);                     // RFC 8484: ID 0 makes responses cache-friendly
        Exception? last = null;
        int first = Volatile.Read(ref _preferred);
        for (int attempt = 0; attempt < _endpoints.Length; attempt++)
        {
            int index = (first + attempt) % _endpoints.Length;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(attempt == 0 ? 3.5 : 3));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _endpoints[index])
                {
                    // Quad9 refuses HTTP/1.1 (505); a hand-made request defaults to 1.1, so ask for HTTP/2.
                    Version = HttpVersion.Version20,
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = DnsMessageType;
                request.Headers.Accept.ParseAdd("application/dns-message");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                if (bytes.Length < DnsMessage.HeaderSize || bytes.Length > 65535) throw new InvalidDataException("Bad DNS response.");
                DnsMessage.WriteId(bytes, id);
                if (index != first) Volatile.Write(ref _preferred, index);
                return bytes;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                last = ex is OperationCanceledException ? new TimeoutException($"{_endpoints[index].Host} timed out.") : ex;
            }
        }
        throw last ?? new IOException("No DoH endpoint.");
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Classic DNS over UDP (TCP when truncated) to a list of servers, e.g. the adapter's original DNS.</summary>
internal sealed class PlainUpstream : IDnsUpstream
{
    private readonly IPEndPoint[] _servers;

    public PlainUpstream(string name, IEnumerable<IPAddress> servers)
    {
        Name = name;
        _servers = servers.Where(a => !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
            .Distinct().Select(a => new IPEndPoint(a, 53)).ToArray();
    }

    public string Name { get; }
    public bool HasServers => _servers.Length > 0;
    public IReadOnlyList<IPEndPoint> Servers => _servers;

    public async Task<byte[]> QueryAsync(byte[] query, CancellationToken ct)
    {
        if (_servers.Length == 0) throw new InvalidOperationException("No original DNS servers are known.");
        Exception? last = null;
        foreach (var server in _servers)
        {
            try
            {
                var response = await UdpQueryAsync(server, query, ct).ConfigureAwait(false);
                if (DnsMessage.IsTruncated(response)) response = await TcpQueryAsync(server, query, ct).ConfigureAwait(false);
                return response;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                last = ex;
            }
        }
        throw last ?? new IOException("No DNS server answered.");
    }

    public static async Task<byte[]> UdpQueryAsync(IPEndPoint server, byte[] query, CancellationToken ct, double timeoutSeconds = 2.5)
    {
        using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        await socket.ConnectAsync(server, timeout.Token).ConfigureAwait(false);
        await socket.SendAsync(query, SocketFlags.None, timeout.Token).ConfigureAwait(false);
        var buffer = new byte[4096];
        ushort id = DnsMessage.ReadId(query);
        try
        {
            while (true)
            {
                int n = await socket.ReceiveAsync(buffer, SocketFlags.None, timeout.Token).ConfigureAwait(false);
                if (n >= DnsMessage.HeaderSize && DnsMessage.ReadId(buffer) == id && DnsMessage.IsResponse(buffer))
                    return buffer.AsSpan(0, n).ToArray();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{server.Address} did not answer.");
        }
    }

    public static async Task<byte[]> TcpQueryAsync(IPEndPoint server, byte[] query, CancellationToken ct, double timeoutSeconds = 4)
    {
        using var client = new TcpClient(server.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        await client.ConnectAsync(server, timeout.Token).ConfigureAwait(false);
        var stream = client.GetStream();
        var framed = new byte[query.Length + 2];
        framed[0] = (byte)(query.Length >> 8);
        framed[1] = (byte)query.Length;
        query.CopyTo(framed, 2);
        await stream.WriteAsync(framed, timeout.Token).ConfigureAwait(false);
        var len = new byte[2];
        await stream.ReadExactlyAsync(len, timeout.Token).ConfigureAwait(false);
        var response = new byte[(len[0] << 8) | len[1]];
        await stream.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
        return response;
    }

    public void Dispose() { }
}

/// <summary>Upstream choices offered in the UI.</summary>
internal static class Upstreams
{
    public static readonly (string Id, string Label, string Detail)[] Choices =
    {
        ("cloudflare", "Cloudflare (1.1.1.1)", "DNS-over-HTTPS, fast, no logging of IPs"),
        ("quad9", "Quad9 (9.9.9.9)", "DNS-over-HTTPS, also blocks known malware domains"),
        ("original", "Your network's DNS", "The adapter's original servers, plain DNS (not encrypted)")
    };

    public static IDnsUpstream Create(string id, IEnumerable<IPAddress> originalServers) => id switch
    {
        "quad9" => new DohUpstream("Quad9", "https://9.9.9.9/dns-query", "https://149.112.112.112/dns-query"),
        "original" => new PlainUpstream("Your network's DNS", originalServers),
        _ => new DohUpstream("Cloudflare", "https://1.1.1.1/dns-query", "https://1.0.0.1/dns-query")
    };

    /// <summary>Resolves a name through an upstream (health probe / connectivity test). Returns the time taken.</summary>
    public static async Task<double> ProbeAsync(IDnsUpstream upstream, string name, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var query = DnsMessage.BuildQuery(name, DnsMessage.TypeA, (ushort)Random.Shared.Next(1, 65535));
        var response = await upstream.QueryAsync(query, ct).ConfigureAwait(false);
        if (DnsMessage.Rcode(response) is not (DnsMessage.RcodeNoError or DnsMessage.RcodeNxDomain))
            throw new IOException("Upstream answered SERVFAIL.");
        return sw.Elapsed.TotalMilliseconds;
    }
}
