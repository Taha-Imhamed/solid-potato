using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>A device found on the local network.</summary>
internal sealed class LanHost
{
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Name { get; set; } = "";
    public string NameSource { get; set; } = "";
    public bool IsSelf { get; set; }
    public bool IsRouter { get; set; }
    public long? PingMs { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public uint Sort { get; set; }
}

/// <summary>
/// Scans the local subnet (capped at 1024 addresses): parallel pings with a short timeout, then the
/// ARP neighbour table (finds devices that ignore ping), reverse DNS / NetBIOS names and OUI vendors.
/// </summary>
internal static class LanScanner
{
    public const int MaxHosts = 1024;

    public static async Task<List<LanHost>> ScanAsync(NetSnapshot net, Action<string, int, int> progress, CancellationToken ct)
    {
        if (!IPAddress.TryParse(net.Ip, out var local) || local.AddressFamily != AddressFamily.InterNetwork)
            throw new InvalidOperationException("No IPv4 network connection to scan.");

        // Never scan more than 1024 addresses: on a bigger subnet, scan the /22 around this PC.
        int prefix = Math.Clamp(net.PrefixLength, 22, 30);
        uint ip = NetInfo.ToUInt(local);
        uint mask = uint.MaxValue << (32 - prefix);
        uint network = ip & mask;
        uint broadcast = network | ~mask;
        var targets = new List<uint>();
        for (uint a = network + 1; a < broadcast && targets.Count < MaxHosts; a++) targets.Add(a);

        // ---- ping sweep ----
        var alive = new Dictionary<uint, long>();
        int done = 0;
        using var gate = new SemaphoreSlim(96);
        var tasks = targets.Select(async address =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(NetInfo.FromUInt(address), 700);
                if (reply.Status == IPStatus.Success)
                {
                    lock (alive) alive[address] = reply.RoundtripTime;
                }
            }
            catch
            {
                // Unreachable.
            }
            finally
            {
                gate.Release();
                int n = Interlocked.Increment(ref done);
                if (n % 16 == 0 || n == targets.Count) progress("ping", n, targets.Count);
            }
        }).ToList();
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();

        // ---- ARP / neighbour table: also lists devices that do not answer ping ----
        var macs = ReadNeighbours(network, broadcast);
        var hosts = new Dictionary<uint, LanHost>();
        foreach (uint address in alive.Keys.Concat(macs.Keys).Distinct())
        {
            hosts[address] = new LanHost
            {
                Ip = NetInfo.FromUInt(address).ToString(),
                Sort = address,
                Mac = macs.TryGetValue(address, out var mac) ? mac : "",
                PingMs = alive.TryGetValue(address, out long ms) ? ms : null
            };
        }

        // This PC and the router are always listed.
        if (!hosts.ContainsKey(ip)) hosts[ip] = new LanHost { Ip = net.Ip, Sort = ip, PingMs = 0 };
        var self = hosts[ip];
        self.IsSelf = true;
        self.Mac = net.Mac;
        self.Name = Environment.MachineName;
        self.NameSource = "this PC";
        if (IPAddress.TryParse(net.Gateway, out var gw) && hosts.TryGetValue(NetInfo.ToUInt(gw), out var router))
            router.IsRouter = true;

        foreach (var host in hosts.Values) host.Vendor = OuiVendors.Lookup(host.Mac);

        // ---- names ----
        var unnamed = hosts.Values.Where(h => !h.IsSelf).ToList();
        done = 0;
        progress("names", 0, unnamed.Count);
        using var nameGate = new SemaphoreSlim(24);
        await Task.WhenAll(unnamed.Select(async host =>
        {
            await nameGate.WaitAsync(ct);
            try
            {
                string? name = await ReverseDnsAsync(host.Ip);
                if (name != null) { host.Name = name; host.NameSource = "DNS"; }
                else
                {
                    name = await NetBiosNameAsync(host.Ip, ct);
                    if (name != null) { host.Name = name; host.NameSource = "NetBIOS"; }
                }
            }
            catch
            {
                // Nameless.
            }
            finally
            {
                nameGate.Release();
                int n = Interlocked.Increment(ref done);
                progress("names", n, unnamed.Count);
            }
        }));
        ct.ThrowIfCancellationRequested();

        return hosts.Values.OrderBy(h => h.Sort).ToList();
    }

    private static async Task<string?> ReverseDnsAsync(string ip)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(1500));
            string name = entry.HostName?.Trim() ?? "";
            if (name.Length == 0 || name == ip || IPAddress.TryParse(name, out _)) return null;
            return name;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>NetBIOS node status query (UDP 137): returns the machine's unique workstation name.</summary>
    private static async Task<string?> NetBiosNameAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var request = new byte[50];
            request[0] = (byte)Random.Shared.Next(256);
            request[1] = (byte)Random.Shared.Next(256);
            request[5] = 1; // QDCOUNT
            request[12] = 0x20;
            request[13] = (byte)'C'; request[14] = (byte)'K'; // "*" encoded
            for (int i = 15; i < 45; i++) request[i] = (byte)'A'; // padding nulls encoded
            request[45] = 0;
            request[47] = 0x21; // NBSTAT
            request[49] = 0x01; // IN
            await udp.SendAsync(request, request.Length, new IPEndPoint(IPAddress.Parse(ip), 137));

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(700);
            var response = await udp.ReceiveAsync(timeout.Token);
            byte[] data = response.Buffer;
            if (data.Length < 57) return null;
            int count = data[56];
            for (int i = 0, offset = 57; i < count && offset + 18 <= data.Length; i++, offset += 18)
            {
                string name = Encoding.ASCII.GetString(data, offset, 15).Trim();
                byte suffix = data[offset + 15];
                bool group = (data[offset + 16] & 0x80) != 0;
                if (suffix == 0x00 && !group && name.Length > 0) return name;
            }
        }
        catch
        {
            // No NetBIOS.
        }
        return null;
    }

    // ---------- neighbour table (GetIpNetTable2) ----------

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpNetTable2(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr memory);

    /// <summary>IPv4 neighbours inside [network, broadcast] that have a usable MAC.</summary>
    public static Dictionary<uint, string> ReadNeighbours(uint network, uint broadcast)
    {
        var result = new Dictionary<uint, string>();
        IntPtr table = IntPtr.Zero;
        try
        {
            if (GetIpNetTable2(2 /* AF_INET */, out table) != 0 || table == IntPtr.Zero) return result;
            int count = Marshal.ReadInt32(table);
            const int rowSize = 88;
            IntPtr rows = table + 8;
            for (int i = 0; i < count; i++)
            {
                IntPtr row = rows + i * rowSize;
                if (Marshal.ReadInt16(row) != 2) continue; // sin_family
                byte[] addr = new byte[4];
                Marshal.Copy(row + 4, addr, 0, 4);
                uint address = ((uint)addr[0] << 24) | ((uint)addr[1] << 16) | ((uint)addr[2] << 8) | addr[3];
                if (address <= network || address >= broadcast) continue;

                int macLength = Marshal.ReadInt32(row + 72);
                int state = Marshal.ReadInt32(row + 76);
                // NL_NEIGHBOR_STATE: 0 unreachable, 1 incomplete, 2 probe, 3 delay, 4 stale, 5 reachable, 6 permanent.
                if (state < 2 || macLength != 6) continue;
                byte[] mac = new byte[6];
                Marshal.Copy(row + 40, mac, 0, 6);
                if (mac.All(b => b == 0) || mac.All(b => b == 0xFF) || (mac[0] & 0x01) != 0) continue; // empty, broadcast, multicast
                result[address] = string.Join(":", mac.Select(b => b.ToString("X2")));
            }
        }
        catch
        {
            // Table not available.
        }
        finally
        {
            if (table != IntPtr.Zero) FreeMibTable(table);
        }
        return result;
    }
}
