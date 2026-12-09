using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>A device the phone can wake with a magic packet.</summary>
public sealed class WakeTarget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    /// <summary>AA:BB:CC:DD:EE:FF.</summary>
    public string Mac { get; set; } = "";
    /// <summary>Optional directed broadcast (e.g. 192.168.1.255). Empty = every local network.</summary>
    public string Broadcast { get; set; } = "";
    /// <summary>9 (discard) or 7 (echo).</summary>
    public int Port { get; set; } = 9;
}

/// <summary>A network adapter of this PC, with its wake settings (read-only query).</summary>
internal sealed class WakeAdapter
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Wired { get; set; }
    public string Ip { get; set; } = "";
    public string Broadcast { get; set; } = "";
    /// <summary>"Enabled", "Disabled", "Unsupported" or "" (unknown).</summary>
    public string MagicPacket { get; set; } = "";
    /// <summary>Advanced driver property "Wake on Magic Packet" (display value), or "".</summary>
    public string AdvancedMagic { get; set; } = "";
    /// <summary>Allowed to wake the computer (powercfg /devicequery wake_armed).</summary>
    public bool? Armed { get; set; }
    public List<(string Name, string Value)> Advanced { get; set; } = new();
}

/// <summary>Magic packets, the ARP table and this PC's wake readiness.</summary>
internal static class WakeOnLan
{
    private static readonly Regex MacPattern = new("^[0-9A-Fa-f]{12}$", RegexOptions.Compiled);
    private static readonly Regex ArpLine = new(@"^\s*(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})\s+(\S+)", RegexOptions.Compiled);

    /// <summary>"AA:BB:CC:DD:EE:FF" for any common spelling (colons, dashes, dots or none), else null.</summary>
    public static string? NormalizeMac(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string hex = new string(text.Where(c => !(c is ':' or '-' or '.' or ' ')).ToArray());
        if (!MacPattern.IsMatch(hex)) return null;
        hex = hex.ToUpperInvariant();
        if (hex == "000000000000" || hex == "FFFFFFFFFFFF") return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public static byte[] MacBytes(string mac) =>
        mac.Split(':').Select(b => Convert.ToByte(b, 16)).ToArray();

    public static byte[] MagicPacket(byte[] mac)
    {
        var packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int r = 0; r < 16; r++) Buffer.BlockCopy(mac, 0, packet, 6 + r * 6, 6);
        return packet;
    }

    /// <summary>
    /// Sends the magic packet from every up IPv4 interface to 255.255.255.255 and to that interface's
    /// subnet broadcast, plus the target's own broadcast address. Returns (packets sent, error).
    /// </summary>
    public static (int Sent, string? Error) Send(WakeTarget target, bool dryRun)
    {
        string? mac = NormalizeMac(target.Mac);
        if (mac == null) return (0, "Invalid MAC address.");
        int port = target.Port is 7 or 9 ? target.Port : 9;
        byte[] packet = MagicPacket(MacBytes(mac));

        var destinations = new List<(IPAddress Local, IPAddress Remote)>();
        foreach (var (local, broadcast) in LocalIPv4())
        {
            destinations.Add((local, IPAddress.Broadcast));
            destinations.Add((local, broadcast));
        }
        if (IPAddress.TryParse(target.Broadcast, out var extra) && extra.AddressFamily == AddressFamily.InterNetwork)
        {
            destinations.Add((IPAddress.Any, extra));
        }
        if (destinations.Count == 0) destinations.Add((IPAddress.Any, IPAddress.Broadcast));
        if (dryRun) return (destinations.Distinct().Count(), null);

        int sent = 0;
        string? lastError = null;
        foreach (var (local, remote) in destinations.Distinct())
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.EnableBroadcast = true;
                socket.Bind(new IPEndPoint(local, 0));
                var endpoint = new IPEndPoint(remote, port);
                for (int i = 0; i < 3; i++) socket.SendTo(packet, endpoint);
                sent++;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }
        return sent > 0 ? (sent, null) : (0, lastError ?? "No network to send on.");
    }

    /// <summary>(local address, subnet broadcast) for every up, non-loopback IPv4 interface.</summary>
    public static List<(IPAddress Local, IPAddress Broadcast)> LocalIPv4()
    {
        var list = new List<(IPAddress, IPAddress)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var u in nic.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(u.Address)) continue;
                    var b = DirectedBroadcast(u.Address, u.IPv4Mask);
                    if (b != null) list.Add((u.Address, b));
                }
            }
        }
        catch
        {
            // No network information.
        }
        return list;
    }

    public static IPAddress? DirectedBroadcast(IPAddress ip, IPAddress? mask)
    {
        if (mask == null) return null;
        byte[] a = ip.GetAddressBytes();
        byte[] m = mask.GetAddressBytes();
        if (a.Length != 4 || m.Length != 4) return null;
        var b = new byte[4];
        for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }

    /// <summary>The ARP table (devices this PC talked to recently): ip, mac. Unicast entries only.</summary>
    public static List<(string Ip, string Mac)> ReadArp()
    {
        var result = new List<(string, string)>();
        var (code, output) = RunTool(Path.Combine(Environment.SystemDirectory, "ARP.EXE"), new[] { "-a" }, 8000);
        if (code != 0) return result;
        foreach (string line in output.Split('\n'))
        {
            var m = ArpLine.Match(line);
            if (!m.Success) continue;
            string? mac = NormalizeMac(m.Groups[2].Value);
            if (mac == null) continue;
            // Skip multicast/broadcast MACs (lowest bit of the first byte set).
            if ((Convert.ToByte(mac[..2], 16) & 1) == 1) continue;
            string ip = m.Groups[1].Value;
            if (!IPAddress.TryParse(ip, out var address)) continue;
            byte[] b = address.GetAddressBytes();
            if (b[0] >= 224 || b[3] == 255) continue;
            if (!result.Any(r => r.Item1 == ip)) result.Add((ip, mac));
        }
        return result;
    }

    /// <summary>Best-effort host names for a few IPs (reverse DNS, short timeout).</summary>
    public static async Task<Dictionary<string, string>> ResolveNamesAsync(IEnumerable<string> ips)
    {
        var names = new Dictionary<string, string>();
        var tasks = ips.Take(40).Select(async ip =>
        {
            try
            {
                var lookup = Dns.GetHostEntryAsync(ip);
                if (await Task.WhenAny(lookup, Task.Delay(1500)) == lookup && lookup.Result.HostName is { Length: > 0 } host && host != ip)
                {
                    lock (names) names[ip] = host.Split('.')[0];
                }
            }
            catch
            {
                // No name.
            }
        });
        await Task.WhenAll(tasks);
        return names;
    }

    // ---------- This PC ----------

    /// <summary>Physical adapters with MAC/IP from .NET (fast).</summary>
    public static List<WakeAdapter> LocalAdapters()
    {
        var list = new List<WakeAdapter>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                bool wired = nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx;
                bool wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                if (!wired && !wifi) continue;
                string text = (nic.Name + " " + nic.Description).ToLowerInvariant();
                if (new[] { "virtual", "hyper-v", "vmware", "virtualbox", "vethernet", "wsl", "docker", "npcap", "tap-", "wintun", "wireguard", "tailscale", "zerotier", "vpn", "bluetooth", "loopback", "filter", "scheduler", "lightweight", "wfp ", "-0000", "miniport" }.Any(text.Contains)) continue;
                string? mac = NormalizeMac(nic.GetPhysicalAddress().ToString());
                if (mac == null) continue;
                var ipv4 = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                list.Add(new WakeAdapter
                {
                    Name = nic.Name,
                    Description = nic.Description,
                    Mac = mac,
                    Status = nic.OperationalStatus.ToString(),
                    Wired = wired,
                    Ip = ipv4?.Address.ToString() ?? "",
                    Broadcast = ipv4 != null ? DirectedBroadcast(ipv4.Address, ipv4.IPv4Mask)?.ToString() ?? "" : ""
                });
            }
        }
        catch
        {
            // No network information.
        }
        // Filter drivers (WFP, QoS, ...) can show up as extra interfaces with the same MAC: keep the real one.
        return list.GroupBy(a => a.Mac).Select(g => g.OrderByDescending(a => a.Status == "Up").ThenBy(a => a.Name.Length).First())
            .OrderByDescending(a => a.Wired).ThenByDescending(a => a.Status == "Up").ToList();
    }

    /// <summary>
    /// Adds the wake settings to the adapters (read-only: Get-NetAdapterPowerManagement,
    /// Get-NetAdapterAdvancedProperty and powercfg /devicequery wake_armed). Slow: background only.
    /// </summary>
    public static void QueryWakeSettings(List<WakeAdapter> adapters)
    {
        const string script =
            "$ErrorActionPreference='SilentlyContinue';" +
            "@(Get-NetAdapter -Physical | ForEach-Object { $pm = Get-NetAdapterPowerManagement -Name $_.Name;" +
            "$adv = @(Get-NetAdapterAdvancedProperty -Name $_.Name | Where-Object { $_.RegistryKeyword -match 'Wake|WoL|PME' } | ForEach-Object { [pscustomobject]@{ k = [string]$_.RegistryKeyword; n = [string]$_.DisplayName; v = [string]$_.DisplayValue; r = [string]($_.RegistryValue -join ',') } });" +
            "[pscustomobject]@{ name = [string]$_.Name; desc = [string]$_.InterfaceDescription; magic = [string]$pm.WakeOnMagicPacket; adv = $adv } }) | ConvertTo-Json -Depth 4 -Compress";
        var (code, output) = RunTool(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script }, 15000);
        if (code == 0 && output.Trim().Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(output.Trim());
                var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
                foreach (var item in items)
                {
                    string name = Str(item, "name");
                    var adapter = adapters.FirstOrDefault(a => a.Name == name);
                    if (adapter == null) continue;
                    adapter.MagicPacket = Str(item, "magic");
                    if (item.TryGetProperty("adv", out var adv) && adv.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var p in adv.EnumerateArray())
                        {
                            string key = Str(p, "k");
                            string display = Str(p, "n");
                            string value = Str(p, "v");
                            adapter.Advanced.Add((display.Length > 0 ? display : key, value));
                            if (key.Equals("*WakeOnMagicPacket", StringComparison.OrdinalIgnoreCase))
                            {
                                // DisplayValue is localized ("Wlaczone", "Aktiviert"...): use the raw registry value.
                                string raw = Str(p, "r");
                                adapter.AdvancedMagic = raw == "1" ? "Enabled" : raw == "0" ? "Disabled" : value;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Unknown: the view shows "could not check".
            }
        }

        var (armedCode, armed) = RunTool(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), new[] { "/devicequery", "wake_armed" }, 10000);
        if (armedCode == 0)
        {
            var names = armed.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            foreach (var a in adapters) a.Armed = names.Any(n => n.Equals(a.Description, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Fast Startup (hybrid shutdown) is on: a shut-down PC usually can't be woken then.</summary>
    public static bool? FastStartupOn()
    {
        try
        {
            using var power = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            using var hib = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            if (power?.GetValue("HiberbootEnabled") is not int hiberboot) return null;
            bool hibernateEnabled = hib?.GetValue("HibernateEnabled") is not int h || h != 0;
            return hiberboot == 1 && hibernateEnabled;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Arms an adapter to wake the PC (needs administrator): powercfg /deviceenablewake plus the
    /// driver's Wake on Magic Packet settings. <paramref name="adapter"/> must come from the query.
    /// </summary>
    public static string? EnableWake(WakeAdapter adapter)
    {
        if (!ModuleHost.Elevated) return "Turning on wake needs the app to run as administrator.";
        if (ModuleHost.IsTestInstance) return "Changing adapter settings is disabled in test copies.";
        // Names come from Windows, but they still go into a PowerShell string: allow only plain characters.
        if (!Regex.IsMatch(adapter.Name, @"^[\w \-\.\(\)#]{1,100}$") || !Regex.IsMatch(adapter.Description, @"^[\w \-\.\(\)#,/]{1,200}$"))
        {
            return "This adapter name has characters the app won't pass to system tools.";
        }

        var errors = new List<string>();
        var (code, output) = RunTool(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), new[] { "/deviceenablewake", adapter.Description }, 10000);
        if (code != 0) errors.Add("powercfg: " + FirstLine(output));

        string name = adapter.Name.Replace("'", "''");
        string script = "$ErrorActionPreference='Stop';" +
                        $"Set-NetAdapterPowerManagement -Name '{name}' -WakeOnMagicPacket Enabled;" +
                        $"try {{ Set-NetAdapterAdvancedProperty -Name '{name}' -RegistryKeyword '*WakeOnMagicPacket' -RegistryValue 1 -NoRestart }} catch {{ }}";
        var (psCode, psOut) = RunTool(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script }, 20000);
        if (psCode != 0) errors.Add("adapter: " + FirstLine(psOut));
        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    private static string FirstLine(string text)
    {
        string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 160 ? line[..160] : line.Length > 0 ? line : "failed";
    }

    private static (int Code, string Output) RunTool(string exe, IEnumerable<string> args, int timeoutMs)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process == null) return (-1, "Could not start " + Path.GetFileName(exe));
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch { }
                return (-1, "Timed out.");
            }
            return (process.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
