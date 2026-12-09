using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>The connection the PC uses to reach the internet.</summary>
internal sealed class NetSnapshot
{
    public bool Connected { get; set; }
    public string Kind { get; set; } = "none"; // wifi, ethernet, other, none
    public string AdapterName { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Ssid { get; set; }
    public int? SignalBars { get; set; }
    public string Ip { get; set; } = "";
    public int PrefixLength { get; set; }
    public string Gateway { get; set; } = "";
    public List<string> Dns { get; set; } = new();
    public string Mac { get; set; } = "";
    public long LinkSpeedMbps { get; set; }
    public string? Ipv6 { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string InterfaceId { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public int InterfaceIndex { get; set; }
}

/// <summary>Reads the primary network interface, Wi-Fi details and throughput counters.</summary>
internal static class NetInfo
{
    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

    /// <summary>The interface Windows would use for internet traffic, else the first one that is up with a gateway.</summary>
    public static NetworkInterface? Primary()
    {
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return null; }

        try
        {
            uint dest = BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes(), 0);
            if (GetBestInterface(dest, out uint index) == 0)
            {
                foreach (var ni in all)
                {
                    try
                    {
                        if (ni.OperationalStatus == OperationalStatus.Up && ni.GetIPProperties().GetIPv4Properties()?.Index == index)
                            return ni;
                    }
                    catch
                    {
                        // No IPv4 on this interface.
                    }
                }
            }
        }
        catch
        {
            // Fall through to the heuristic.
        }

        return all.FirstOrDefault(ni =>
        {
            try
            {
                return ni.OperationalStatus == OperationalStatus.Up &&
                       ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                       ni.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
            }
            catch
            {
                return false;
            }
        });
    }

    public static NetSnapshot Read()
    {
        var snap = new NetSnapshot();
        var ni = Primary();
        if (ni == null) return snap;

        snap.Connected = true;
        snap.AdapterName = ni.Name;
        snap.Description = ni.Description;
        snap.InterfaceId = ni.Id;
        snap.LinkSpeedMbps = ni.Speed > 0 ? ni.Speed / 1_000_000 : 0;
        snap.Kind = ni.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "wifi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "ethernet",
            _ => "other"
        };
        try
        {
            var mac = ni.GetPhysicalAddress().GetAddressBytes();
            if (mac.Length == 6) snap.Mac = string.Join(":", mac.Select(b => b.ToString("X2")));
        }
        catch
        {
            // No MAC (tunnels).
        }

        try
        {
            var props = ni.GetIPProperties();
            snap.InterfaceIndex = props.GetIPv4Properties()?.Index ?? 0;
            var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 != null)
            {
                snap.Ip = v4.Address.ToString();
                snap.PrefixLength = v4.PrefixLength;
            }
            snap.Ipv6 = props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
                .Select(a => a.Address.ToString()).FirstOrDefault();
            snap.Gateway = props.GatewayAddresses.Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "";
            snap.Dns = props.DnsAddresses.Select(a => a.ToString()).Distinct().Take(4).ToList();
        }
        catch
        {
            // Partial information is fine.
        }

        if (snap.Kind == "wifi") ReadWifi(snap);
        return snap;
    }

    /// <summary>SSID and signal from the Windows connection profile (SSID may need location permission on Windows 11).</summary>
    private static void ReadWifi(NetSnapshot snap)
    {
        try
        {
            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                if (!profile.IsWlanConnectionProfile) continue;
                var adapterId = profile.NetworkAdapter?.NetworkAdapterId;
                if (adapterId == null || !snap.InterfaceId.Contains(adapterId.Value.ToString(), StringComparison.OrdinalIgnoreCase))
                    continue;
                string? ssid = null;
                try { ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid(); } catch { }
                snap.Ssid = string.IsNullOrWhiteSpace(ssid) ? profile.ProfileName : ssid;
                snap.SignalBars = profile.GetSignalBars();
                return;
            }
        }
        catch
        {
            // WinRT networking unavailable.
        }
    }

    /// <summary>Total bytes received/sent on an interface.</summary>
    public static (long Received, long Sent)? Counters(string interfaceId)
    {
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == interfaceId);
            if (ni == null) return null;
            var stats = ni.GetIPStatistics();
            return (stats.BytesReceived, stats.BytesSent);
        }
        catch
        {
            return null;
        }
    }

    public static uint ToUInt(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static IPAddress FromUInt(uint value) =>
        new(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });
}
