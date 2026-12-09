using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>A LAN IPv4 address a phone can reach.</summary>
public sealed record LanAddress(string Ip, string Adapter, string Kind, bool Virtual, bool HasGateway, int InterfaceIndex)
{
    /// <summary>Public, Private, DomainAuthenticated or "" when unknown.</summary>
    public string Profile { get; init; } = "";
    public string NetworkName { get; init; } = "";
}

/// <summary>LAN addresses and Windows network profiles (Public / Private).</summary>
internal static class RemoteNetwork
{
    private static readonly string[] VirtualHints =
    {
        "virtual", "hyper-v", "vmware", "virtualbox", "vethernet", "wsl", "docker", "npcap", "loopback",
        "tap-", "tap adapter", "wintun", "wireguard", "tailscale", "zerotier", "vpn", "teredo", "bluetooth", "pseudo"
    };

    /// <summary>IPv4 addresses on up, non-loopback adapters. Real Wi-Fi/Ethernet first; virtual ones only if nothing else.</summary>
    public static List<LanAddress> GetAddresses()
    {
        var all = new List<LanAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); }
                catch { continue; }

                int index = -1;
                try { index = props.GetIPv4Properties()?.Index ?? -1; } catch { }
                bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                  && !g.Address.Equals(IPAddress.Any));
                string text = (nic.Name + " " + nic.Description).ToLowerInvariant();
                bool isVirtual = VirtualHints.Any(text.Contains);
                string kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "wifi"
                    : nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                        or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx ? "ethernet" : "other";

                foreach (var address in props.UnicastAddresses)
                {
                    var ip = address.Address;
                    if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                    byte[] b = ip.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue; // APIPA: no DHCP, unreachable.
                    all.Add(new LanAddress(ip.ToString(), nic.Name, kind, isVirtual, hasGateway, index));
                }
            }
        }
        catch
        {
            // No network information.
        }

        var real = all.Where(a => !a.Virtual && a.Kind != "other").ToList();
        var list = real.Count > 0 ? real : all;
        return list
            .OrderByDescending(a => a.HasGateway)
            .ThenBy(a => a.Kind == "ethernet" ? 0 : a.Kind == "wifi" ? 1 : 2)
            .ThenBy(a => IsPrivate(a.Ip) ? 0 : 1)
            .ToList();
    }

    private static bool IsPrivate(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address)) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>
    /// Network category per interface index (Get-NetConnectionProfile). Slow (~1 s): background only.
    /// </summary>
    public static Dictionary<int, (string Category, string Name)> GetProfiles()
    {
        var result = new Dictionary<int, (string, string)>();
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" +
                            "Get-NetConnectionProfile | ForEach-Object { [pscustomobject]@{ i = $_.InterfaceIndex; c = [string]$_.NetworkCategory; n = [string]$_.Name } } | ConvertTo-Json -Compress\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process == null) return result;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                try { process.Kill(); } catch { }
                return result;
            }
            string json = output.Result.Trim();
            if (json.Length == 0) return result;
            using var doc = JsonDocument.Parse(json);
            IEnumerable<JsonElement> items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { doc.RootElement };
            foreach (var item in items)
            {
                if (!item.TryGetProperty("i", out var i) || i.ValueKind != JsonValueKind.Number) continue;
                string category = item.TryGetProperty("c", out var c) ? c.GetString() ?? "" : "";
                string name = item.TryGetProperty("n", out var n) ? n.GetString() ?? "" : "";
                result[i.GetInt32()] = (category, name);
            }
        }
        catch
        {
            // Unknown profile: the view just doesn't warn.
        }
        return result;
    }
}

/// <summary>
/// The inbound Windows Firewall rule for the remote: TCP on one port, local subnet only,
/// Private profile only. Changing rules needs administrator rights.
/// </summary>
internal static class RemoteFirewall
{
    public const string RuleName = "MultiKey Dashboard Remote";

    /// <summary>True if the rule exists; Port is the local port it allows (0 if unknown).</summary>
    public static (bool Exists, int Port) Query()
    {
        var (code, output) = Netsh($"advfirewall firewall show rule name=\"{RuleName}\" verbose");
        if (code != 0) return (false, 0);
        // "LocalPort:   8787" (the label is localized, so look for any line with a lone port number after a colon).
        foreach (string line in output.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string label = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            if (label.Replace(" ", "").Equals("LocalPort", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out int port))
            {
                return (true, port);
            }
        }
        return (true, 0);
    }

    /// <summary>Replaces the rule with one for <paramref name="port"/>. Needs elevation. Returns an error or null.</summary>
    public static string? Add(int port)
    {
        if (!ModuleHost.Elevated) return "Allowing the remote through the firewall needs the app to run as administrator.";
        if (port is < 1 or > 65535) return "Invalid port.";
        Remove();
        var (code, output) = Netsh(
            $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP localport={port} remoteip=localsubnet profile=private");
        return code == 0 ? null : FirstLine(output, "netsh failed.");
    }

    /// <summary>Deletes the rule if it exists. Needs elevation. Returns an error or null.</summary>
    public static string? Remove()
    {
        if (!ModuleHost.Elevated) return "Removing the firewall rule needs the app to run as administrator.";
        if (!Query().Exists) return null;
        var (code, output) = Netsh($"advfirewall firewall delete rule name=\"{RuleName}\"");
        return code == 0 ? null : FirstLine(output, "netsh failed.");
    }

    private static string FirstLine(string text, string fallback)
    {
        string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 0 ? line : fallback;
    }

    private static (int Code, string Output) Netsh(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process == null) return (-1, "Could not start netsh.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                try { process.Kill(); } catch { }
                return (-1, "netsh timed out.");
            }
            return (process.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
