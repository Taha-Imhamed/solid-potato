using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>One network adapter's DNS configuration, read live.</summary>
internal sealed class AdapterInfo
{
    public string Id { get; init; } = "";            // "{GUID}"
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Type { get; init; } = "";
    public bool Up { get; init; }
    public bool HasGateway { get; init; }
    public int? Index4 { get; init; }
    public int? Index6 { get; init; }
    /// <summary>Servers in use now (static or from DHCP).</summary>
    public List<string> Dns4 { get; init; } = new();
    public List<string> Dns6 { get; init; } = new();
    /// <summary>Static servers from the registry; empty means "obtain automatically" (DHCP / router advertisement).</summary>
    public List<string> Static4 { get; init; } = new();
    public List<string> Static6 { get; init; } = new();
    public List<string> Dhcp4 { get; init; } = new();
    public List<string> Dhcp6 { get; init; } = new();
    /// <summary>Connected adapters this feature switches: Ethernet / Wi-Fi with a default gateway (VPNs are left alone).</summary>
    public bool Switchable { get; init; }
    public bool PointsToLoopback => Dns4.Any(IsLoopback) || Dns6.Any(IsLoopback);
    public string DnsSuffix { get; init; } = "";

    public static bool IsLoopback(string s) => IPAddress.TryParse(s, out var a) && IPAddress.IsLoopback(a);
}

/// <summary>The original DNS of one adapter, saved before the first change.</summary>
internal sealed class AdapterBackup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool V4Static { get; set; }
    public List<string> V4Servers { get; set; } = new();
    public bool HasV6 { get; set; }
    public bool V6Static { get; set; }
    public List<string> V6Servers { get; set; } = new();
}

internal sealed class DnsBackup
{
    /// <summary>"proxy" (ad blocker) or "quick:&lt;provider&gt;" (filtering DNS).</summary>
    public string Mode { get; set; } = "";
    public DateTime SavedUtc { get; set; }
    public List<AdapterBackup> Adapters { get; set; } = new();
}

/// <summary>
/// Reads and changes the DNS servers of network adapters. Before the first change the original settings
/// (static list or "automatic") are written to a backup file, and that entry is never overwritten until it
/// has been restored, so a crash, a second change or a reboot can always go back to the real original.
/// The backup lives in %ProgramData% (machine-wide, so the uninstaller finds it whoever runs it).
/// </summary>
internal static class AdapterDns
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static readonly object FileLock = new();
    /// <summary>Serialises DNS changes between the Privacy and Pi-hole views.</summary>
    public static readonly object ChangeLock = new();

    private const string Tcpip4Key = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
    private const string Tcpip6Key = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";

    private static readonly NetworkInterfaceType[] SwitchableTypes =
    {
        NetworkInterfaceType.Ethernet, NetworkInterfaceType.Wireless80211, NetworkInterfaceType.GigabitEthernet,
        NetworkInterfaceType.FastEthernetT, NetworkInterfaceType.FastEthernetFx, NetworkInterfaceType.Ethernet3Megabit
    };

    // ================= Backup file =================

    /// <summary>Test copies (MKD_DATA_DIR) keep everything in their own data folder.</summary>
    public static string PrimaryBackupPath => ModuleHost.IsTestInstance
        ? Path.Combine(ModuleHost.DataDirectory, "privacy", "dns-backup.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MultiKeyDashboard", "privacy-dns-backup.json");

    public static string FallbackBackupPath => Path.Combine(ModuleHost.DataDirectory, "privacy", "dns-backup.json");

    private static IEnumerable<string> BackupPaths() => new[] { PrimaryBackupPath, FallbackBackupPath }.Distinct(StringComparer.OrdinalIgnoreCase);

    public static DnsBackup? LoadBackup()
    {
        lock (FileLock)
        {
            DnsBackup? merged = null;
            foreach (var path in BackupPaths())
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var b = JsonSerializer.Deserialize<DnsBackup>(File.ReadAllText(path), Json);
                    if (b == null || b.Adapters.Count == 0) continue;
                    if (merged == null) merged = b;
                    else foreach (var a in b.Adapters.Where(a => merged.Adapters.All(m => m.Id != a.Id))) merged.Adapters.Add(a);
                }
                catch
                {
                    // Unreadable file: ignore it rather than act on bad data.
                }
            }
            return merged;
        }
    }

    private static void SaveBackup(DnsBackup backup)
    {
        lock (FileLock)
        {
            var paths = BackupPaths().ToList();
            if (backup.Adapters.Count == 0)
            {
                foreach (var p in paths) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
                return;
            }
            string text = JsonSerializer.Serialize(backup, Json);
            Exception? last = null;
            foreach (var path in paths)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, text);
                    File.Move(tmp, path, true);
                    // Saved in the preferred place: remove a stale copy elsewhere.
                    foreach (var other in paths.Where(p => p != path)) { try { if (File.Exists(other)) File.Delete(other); } catch { } }
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            throw new IOException("Could not save the original DNS settings: " + last?.Message);
        }
    }

    // ================= Reading =================

    public static List<AdapterInfo> ReadAdapters()
    {
        var list = new List<AdapterInfo>();
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return list; }

        foreach (var nic in nics)
        {
            try
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = nic.GetIPProperties();
                int? index4 = null, index6 = null;
                try { index4 = props.GetIPv4Properties()?.Index; } catch { }
                try { index6 = props.GetIPv6Properties()?.Index; } catch { }
                if (index4 == null && index6 == null) continue;

                bool up = nic.OperationalStatus == OperationalStatus.Up;
                bool gateway = props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                var dns = props.DnsAddresses.ToList();
                string id = nic.Id;

                list.Add(new AdapterInfo
                {
                    Id = id,
                    Name = nic.Name,
                    Description = nic.Description,
                    Type = TypeLabel(nic.NetworkInterfaceType),
                    Up = up,
                    HasGateway = gateway,
                    Index4 = index4,
                    Index6 = index6,
                    Dns4 = dns.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList(),
                    Dns6 = dns.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && IsRealV6(a))
                        .Select(StripScope).Distinct().ToList(),
                    Static4 = ReadList(Tcpip4Key + id, "NameServer"),
                    Static6 = ReadList(Tcpip6Key + id, "NameServer"),
                    Dhcp4 = ReadList(Tcpip4Key + id, "DhcpNameServer"),
                    Dhcp6 = ReadBinaryV6(Tcpip6Key + id, "Dhcpv6DNSServers"),
                    Switchable = up && gateway && index4 != null && SwitchableTypes.Contains(nic.NetworkInterfaceType),
                    DnsSuffix = props.DnsSuffix ?? ""
                });
            }
            catch
            {
                // One odd adapter must not hide the others.
            }
        }
        return list.OrderByDescending(a => a.Switchable).ThenByDescending(a => a.Up).ThenBy(a => a.Name).ToList();
    }

    // fec0::/10 "site-local" defaults (fec0:0:0:ffff::1..3) appear when no IPv6 DNS is known: not real servers.
    private static bool IsRealV6(IPAddress a) => !a.ToString().StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase);

    private static string StripScope(IPAddress a)
    {
        var s = a.ToString();
        int pct = s.IndexOf('%');
        return pct > 0 ? s[..pct] : s;
    }

    private static string TypeLabel(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
        NetworkInterfaceType.Ppp => "VPN",
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Mobile",
        _ => "Other"
    };

    private static List<string> ReadList(string key, string value)
    {
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(key);
            if (k?.GetValue(value) is string s)
                return s.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Where(x => IPAddress.TryParse(x, out _)).ToList();
        }
        catch { }
        return new List<string>();
    }

    private static List<string> ReadBinaryV6(string key, string value)
    {
        var list = new List<string>();
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(key);
            if (k?.GetValue(value) is byte[] bytes)
                for (int i = 0; i + 16 <= bytes.Length; i += 16) list.Add(new IPAddress(bytes.AsSpan(i, 16)).ToString());
        }
        catch { }
        return list;
    }

    /// <summary>True if something listens on port 53 of 127.0.0.1 (or all addresses).</summary>
    public static bool SomethingListensOn53()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners()
                .Any(ep => ep.Port == 53 && (IPAddress.IsLoopback(ep.Address) || ep.Address.Equals(IPAddress.Any)));
        }
        catch
        {
            return true; // unknown: assume yes, so nothing is "repaired" on a guess
        }
    }

    // ================= Changing =================

    /// <summary>
    /// Points the given adapters at <paramref name="v4"/>/<paramref name="v6"/>, saving each adapter's
    /// original settings first (only if not already saved). On any failure the caller should Restore().
    /// </summary>
    public static void Apply(IEnumerable<AdapterInfo> adapters, string[] v4, string[] v6, string mode, ChangePlan plan)
    {
        var targets = adapters.ToList();
        if (targets.Count == 0)
        {
            plan.Errors.Add("No connected Ethernet or Wi-Fi adapter was found.");
            return;
        }

        var backup = LoadBackup() ?? new DnsBackup();
        foreach (var a in targets)
        {
            if (backup.Adapters.Any(b => b.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase))) continue;
            // An adapter already pointing only at loopback (left over from a crash with no backup) almost
            // certainly was "automatic" before.
            bool static4 = a.Static4.Count > 0 && !a.Static4.All(AdapterInfo.IsLoopback);
            bool static6 = a.Static6.Count > 0 && !a.Static6.All(AdapterInfo.IsLoopback);
            backup.Adapters.Add(new AdapterBackup
            {
                Id = a.Id,
                Name = a.Name,
                V4Static = static4,
                V4Servers = static4 ? a.Static4.ToList() : new List<string>(),
                HasV6 = a.Index6 != null,
                V6Static = static6,
                V6Servers = static6 ? a.Static6.ToList() : new List<string>()
            });
            plan.Add($"Remember \"{a.Name}\": IPv4 {(static4 ? string.Join(", ", a.Static4) : "automatic (DHCP)")}, IPv6 {(static6 ? string.Join(", ", a.Static6) : "automatic")}");
        }
        backup.Mode = mode;
        backup.SavedUtc = DateTime.UtcNow;
        plan.Add("Save the original settings to " + PrimaryBackupPath);
        if (!plan.DryRun)
        {
            try { SaveBackup(backup); }
            catch (Exception ex)
            {
                // Without a saved original we must not change anything.
                plan.Errors.Add(ex.Message);
                return;
            }
        }

        foreach (var a in targets)
        {
            if (a.Index4 is int i4) SetServers("ipv4", i4, v4, plan);
            if (a.Index6 is int i6 && v6.Length > 0) SetServers("ipv6", i6, v6, plan);
        }
        SysCommand.FlushDnsCache(plan);
    }

    /// <summary>Restores every saved adapter (optionally only for one mode). Entries are removed once restored.</summary>
    public static int Restore(ChangePlan plan, string? onlyMode = null)
    {
        var backup = LoadBackup();
        if (backup == null || backup.Adapters.Count == 0) return 0;
        if (onlyMode != null && !string.Equals(backup.Mode, onlyMode, StringComparison.OrdinalIgnoreCase)
            && !(onlyMode == "quick" && backup.Mode.StartsWith("quick", StringComparison.OrdinalIgnoreCase))) return 0;

        var current = ReadAdapters();
        int restored = 0;
        foreach (var b in backup.Adapters.ToList())
        {
            int errorsBefore = plan.Errors.Count;
            var a = current.FirstOrDefault(x => x.Id.Equals(b.Id, StringComparison.OrdinalIgnoreCase));
            if (a != null)
            {
                if (a.Index4 is int i4) SetOrReset("ipv4", i4, b.V4Static, b.V4Servers, plan);
                if (a.Index6 is int i6 && b.HasV6) SetOrReset("ipv6", i6, b.V6Static, b.V6Servers, plan);
            }
            else
            {
                // Adapter not present right now (unplugged, disabled): write the registry directly so it comes back right.
                WriteRegistryNameServer(Tcpip4Key + b.Id, b.V4Static ? string.Join(",", b.V4Servers) : "", plan);
                if (b.HasV6) WriteRegistryNameServer(Tcpip6Key + b.Id, b.V6Static ? string.Join(",", b.V6Servers) : "", plan);
            }
            if (plan.Errors.Count == errorsBefore)
            {
                backup.Adapters.Remove(b);
                restored++;
            }
        }
        if (!plan.DryRun)
        {
            try { SaveBackup(backup); } catch (Exception ex) { plan.Errors.Add(ex.Message); }
        }
        else if (backup.Adapters.Count == 0)
        {
            plan.Add("Delete the saved settings file");
        }
        SysCommand.FlushDnsCache(plan);
        return restored;
    }

    /// <summary>Sets adapters that point at loopback but have no saved original back to automatic.</summary>
    public static void ResetToAutomatic(IEnumerable<AdapterInfo> adapters, ChangePlan plan)
    {
        foreach (var a in adapters)
        {
            if (a.Index4 is int i4 && a.Dns4.Any(AdapterInfo.IsLoopback)) SysCommand.Netsh($"interface ipv4 set dnsservers name={i4} source=dhcp", plan);
            if (a.Index6 is int i6 && a.Dns6.Any(AdapterInfo.IsLoopback)) SysCommand.Netsh($"interface ipv6 set dnsservers name={i6} source=dhcp", plan);
        }
        SysCommand.FlushDnsCache(plan);
    }

    private static void SetOrReset(string family, int index, bool isStatic, List<string> servers, ChangePlan plan)
    {
        if (isStatic && servers.Count > 0) SetServers(family, index, servers.ToArray(), plan);
        else SysCommand.Netsh($"interface {family} set dnsservers name={index} source=dhcp", plan);
    }

    private static void SetServers(string family, int index, string[] servers, ChangePlan plan)
    {
        var valid = servers.Where(s => IPAddress.TryParse(s, out _)).ToArray();
        if (valid.Length == 0) return;
        if (SysCommand.Netsh($"interface {family} set dnsservers name={index} source=static address={valid[0]} validate=no", plan) != null) return;
        for (int i = 1; i < valid.Length; i++)
            SysCommand.Netsh($"interface {family} add dnsservers name={index} address={valid[i]} index={i + 1} validate=no", plan);
    }

    private static void WriteRegistryNameServer(string key, string value, ChangePlan plan)
    {
        plan.Add($@"HKLM\{key}\NameServer = ""{value}""");
        if (plan.DryRun) return;
        try
        {
            using var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(key, writable: true);
            k?.SetValue("NameServer", value, RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            plan.Errors.Add(ex.Message);
        }
    }

    /// <summary>
    /// For the uninstaller: restores any saved original DNS (no UI, no module). 0 = nothing to do or restored,
    /// 1 = some adapters could not be restored (their backup is kept).
    /// </summary>
    public static int RestoreForSetup()
    {
        try
        {
            var plan = new ChangePlan(false);
            Restore(plan);
            return plan.Errors.Count == 0 ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }
}
