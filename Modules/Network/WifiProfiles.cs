using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MultiKeyDashboard.Modules.Network;

/// <summary>A saved Wi-Fi profile.</summary>
internal sealed record WifiProfile(string Name, string Interface, string Security);

/// <summary>
/// Saved Wi-Fi profiles and their keys. Lists with the native WLAN API (language independent) and falls
/// back to netsh. Keys are read from the profile XML (keyMaterial): WlanGetProfile with the plaintext flag,
/// else "netsh wlan export profile key=clear" into a private temp folder that is deleted at once. Both need
/// administrator rights. Keys are never logged, cached or written anywhere else.
/// </summary>
internal static class WifiProfiles
{
    private const uint WlanProfileGetPlaintextKey = 4;

    public static (List<WifiProfile> Profiles, string? Error) List()
    {
        try
        {
            var native = ListNative();
            if (native != null) return (native, null);
        }
        catch
        {
            // Fall back to netsh.
        }

        try
        {
            var (code, output) = RunNetsh("wlan show profiles");
            if (code != 0) return (new List<WifiProfile>(), "The Wi-Fi service is not running or there is no Wi-Fi adapter.");
            return (ParseNetshProfiles(output), null);
        }
        catch (Exception ex)
        {
            return (new List<WifiProfile>(), ex.Message);
        }
    }

    /// <summary>
    /// Returns the key (empty for open networks) or an error. Never include the key in an error message.
    /// </summary>
    public static (string? Key, string? Error) GetKey(string profileName, bool elevated)
    {
        if (!elevated) return (null, "needs administrator");
        var (profiles, _) = List();
        var profile = profiles.FirstOrDefault(p => p.Name == profileName);
        if (profile == null) return (null, "That Wi-Fi profile no longer exists.");

        string? xml = null;
        try { xml = GetProfileXmlNative(profile, plaintext: true); } catch { }
        var parsed = xml != null ? ParseKey(xml) : null;
        if (parsed is { Protected: false }) return (parsed.Value.Key, null);

        // Fallback: netsh export to a private temp folder, read, delete immediately.
        xml = ExportWithNetsh(profile.Name);
        parsed = xml != null ? ParseKey(xml) : null;
        if (parsed is { Protected: false }) return (parsed.Value.Key, null);
        return (null, parsed is { Protected: true } ? "Windows did not reveal the key (administrator rights needed)." : "Could not read this profile.");
    }

    /// <summary>What a "join this network" QR code needs, minus the key.</summary>
    public sealed record ShareInfo(string Profile, string Ssid, string Type, bool Hidden, string Security);

    /// <summary>
    /// Builds the standard Wi-Fi QR payload <c>WIFI:T:&lt;WPA|WEP|nopass&gt;;S:&lt;ssid&gt;;P:&lt;key&gt;;H:&lt;true|false&gt;;;</c>
    /// for a saved profile. Open networks need no key and so work without administrator rights; protected
    /// ones need the key, which needs administrator. The payload holds the key: never log or store it.
    /// </summary>
    public static (string? Payload, ShareInfo? Info, string? Error) GetSharePayload(string profileName, bool elevated)
    {
        var (profiles, _) = List();
        var profile = profiles.FirstOrDefault(p => p.Name == profileName);
        if (profile == null) return (null, null, "That Wi-Fi profile no longer exists.");

        string? xml = null;
        try { xml = GetProfileXmlNative(profile, plaintext: false); } catch { }
        if (xml == null) return (null, null, "Could not read this Wi-Fi profile.");
        var info = ParseShareInfo(profile.Name, xml);
        if (info == null) return (null, null, "Could not read this Wi-Fi profile.");
        if (info.Type == "enterprise")
            return (null, info, "This is an enterprise (802.1X) network: phones sign in with a user name, so it cannot be shared as a QR code.");

        string key = "";
        if (info.Type != "nopass")
        {
            if (!elevated) return (null, info, "needs administrator");
            var (k, error) = GetKey(profile.Name, elevated);
            if (error != null || k == null) return (null, info, error ?? "Could not read the password.");
            key = k;
        }
        return (BuildPayload(info.Type, info.Ssid, key, info.Hidden), info, null);
    }

    /// <summary>The QR text, with \ ; , : and " escaped by a backslash as the format requires.</summary>
    public static string BuildPayload(string type, string ssid, string key, bool hidden)
    {
        var sb = new StringBuilder("WIFI:");
        sb.Append("T:").Append(type).Append(';');
        sb.Append("S:").Append(EscapeQr(ssid)).Append(';');
        if (type != "nopass") sb.Append("P:").Append(EscapeQr(key)).Append(';');
        sb.Append("H:").Append(hidden ? "true" : "false").Append(';');
        sb.Append(';');
        return sb.ToString();
    }

    public static string EscapeQr(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        foreach (char c in value)
        {
            if (c is '\\' or ';' or ',' or ':' or '"') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static ShareInfo? ParseShareInfo(string profileName, string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var ssidConfig = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "SSIDConfig");
            var ssidElement = ssidConfig?.Elements().FirstOrDefault(e => e.Name.LocalName == "SSID");
            string ssid = ssidElement?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value ?? "";
            if (ssid.Length == 0)
            {
                string hex = ssidElement?.Elements().FirstOrDefault(e => e.Name.LocalName == "hex")?.Value ?? "";
                try { ssid = hex.Length > 0 ? Encoding.UTF8.GetString(Convert.FromHexString(hex)) : ""; } catch { ssid = ""; }
            }
            if (ssid.Length == 0) ssid = profileName;
            bool hidden = ssidConfig?.Elements().FirstOrDefault(e => e.Name.LocalName == "nonBroadcast")?.Value
                .Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            string auth = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "authentication")?.Value ?? "";
            string encryption = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "encryption")?.Value ?? "";

            string type = auth switch
            {
                "open" when encryption.Equals("WEP", StringComparison.OrdinalIgnoreCase) => "WEP",
                "open" or "OWE" or "" => "nopass",
                "shared" => "WEP",
                "WPAPSK" or "WPA2PSK" or "WPA3SAE" => "WPA",
                _ => "enterprise"
            };
            return new ShareInfo(profileName, ssid, type, hidden, SecurityFromXml(xml));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The profile name of the network the Wi-Fi adapter is connected to, or null.</summary>
    public static string? CurrentProfileName()
    {
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return null;
            try
            {
                foreach (var (guid, _) in Interfaces(handle))
                {
                    var g = guid;
                    // wlan_intf_opcode_current_connection = 7 -> WLAN_CONNECTION_ATTRIBUTES.
                    if (WlanQueryInterface(handle, ref g, 7, IntPtr.Zero, out _, out IntPtr data, out _) != 0) continue;
                    try
                    {
                        int state = Marshal.ReadInt32(data); // wlan_interface_state_connected = 1
                        string name = Marshal.PtrToStringUni(data + 8) ?? "";
                        if (state == 1 && name.Length > 0) return name;
                    }
                    finally
                    {
                        WlanFreeMemory(data);
                    }
                }
                return null;
            }
            finally
            {
                WlanCloseHandle(handle, IntPtr.Zero);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>keyMaterial from a WLANProfile XML; open networks return an empty key.</summary>
    private static (string Key, bool Protected)? ParseKey(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var keyMaterial = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "keyMaterial");
            var auth = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "authentication")?.Value ?? "";
            if (keyMaterial == null)
                return auth.Equals("open", StringComparison.OrdinalIgnoreCase) || auth.Length == 0 ? ("", false) : null;
            bool isProtected = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "protected")?.Value
                .Equals("true", StringComparison.OrdinalIgnoreCase) == true;
            return (keyMaterial.Value, isProtected);
        }
        catch
        {
            return null;
        }
    }

    private static string SecurityFromXml(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            string auth = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "authentication")?.Value ?? "";
            return auth switch
            {
                "open" => "Open",
                "WPA2PSK" => "WPA2",
                "WPA3SAE" => "WPA3",
                "WPAPSK" => "WPA",
                "WPA2" or "WPA3" or "WPA3ENT" or "WPA3ENT192" => "Enterprise",
                "" => "",
                _ => auth
            };
        }
        catch
        {
            return "";
        }
    }

    // ---------- netsh ----------

    /// <summary>
    /// "    All User Profile     : Name" lines. The label is localized, so take every indented
    /// "label : value" line after the first dashed separator.
    /// </summary>
    private static List<WifiProfile> ParseNetshProfiles(string output)
    {
        var result = new List<WifiProfile>();
        string iface = "";
        bool inList = false;
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var header = Regex.Match(line, @"^\S.*?\s(\S+):\s*$");
            if (header.Success && !line.StartsWith(" ")) iface = header.Groups[1].Value;
            if (line.TrimStart().StartsWith("---")) { inList = true; continue; }
            if (!inList) continue;
            var m = Regex.Match(line, @"^\s{2,}[^:]+?\s:\s(.+)$");
            if (m.Success)
            {
                string name = m.Groups[1].Value.Trim();
                if (name.Length > 0 && !name.StartsWith("<")) result.Add(new WifiProfile(name, iface, ""));
            }
        }
        return result.DistinctBy(p => p.Name).ToList();
    }

    private static string? ExportWithNetsh(string profileName)
    {
        if (profileName.Contains('"')) return null;
        string folder = Path.Combine(Path.GetTempPath(), "mkd-wifi-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var (code, _) = RunNetsh($"wlan export profile name=\"{profileName}\" key=clear folder=\"{folder}\"");
            if (code != 0) return null;
            string? file = Directory.GetFiles(folder, "*.xml").FirstOrDefault();
            return file != null ? File.ReadAllText(file) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    private static (int Code, string Output) RunNetsh(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"),
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        })!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(); } catch { }
            return (-1, "");
        }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    // ---------- native WLAN API ----------

    private static List<WifiProfile>? ListNative()
    {
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return null;
        try
        {
            var result = new List<WifiProfile>();
            foreach (var (guid, description) in Interfaces(handle))
            {
                var g = guid;
                if (WlanGetProfileList(handle, ref g, IntPtr.Zero, out IntPtr list) != 0) continue;
                try
                {
                    int count = Marshal.ReadInt32(list);
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr item = list + 8 + i * 516; // WLAN_PROFILE_INFO: WCHAR[256] + DWORD
                        string name = Marshal.PtrToStringUni(item) ?? "";
                        if (name.Length == 0 || result.Any(p => p.Name == name)) continue;
                        string security = "";
                        try
                        {
                            uint flags = 0;
                            if (WlanGetProfile(handle, ref g, name, IntPtr.Zero, out IntPtr xmlPtr, ref flags, out _) == 0)
                            {
                                string xml = Marshal.PtrToStringUni(xmlPtr) ?? "";
                                WlanFreeMemory(xmlPtr);
                                security = SecurityFromXml(xml);
                            }
                        }
                        catch
                        {
                            // Security type is optional.
                        }
                        result.Add(new WifiProfile(name, description, security));
                    }
                }
                finally
                {
                    WlanFreeMemory(list);
                }
            }
            return result;
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    private static string? GetProfileXmlNative(WifiProfile profile, bool plaintext)
    {
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0) return null;
        try
        {
            foreach (var (guid, _) in Interfaces(handle))
            {
                var g = guid;
                uint flags = plaintext ? WlanProfileGetPlaintextKey : 0;
                if (WlanGetProfile(handle, ref g, profile.Name, IntPtr.Zero, out IntPtr xmlPtr, ref flags, out _) != 0) continue;
                try
                {
                    return Marshal.PtrToStringUni(xmlPtr);
                }
                finally
                {
                    WlanFreeMemory(xmlPtr);
                }
            }
            return null;
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    private static List<(Guid Guid, string Description)> Interfaces(IntPtr handle)
    {
        var result = new List<(Guid, string)>();
        if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr list) != 0) return result;
        try
        {
            int count = Marshal.ReadInt32(list);
            for (int i = 0; i < count; i++)
            {
                IntPtr item = list + 8 + i * 532; // WLAN_INTERFACE_INFO: GUID + WCHAR[256] + state
                var guid = Marshal.PtrToStructure<Guid>(item);
                string description = Marshal.PtrToStringUni(item + 16) ?? "";
                result.Add((guid, description));
            }
        }
        finally
        {
            WlanFreeMemory(list);
        }
        return result;
    }

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetProfileList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr reserved, out IntPtr profileList);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    private static extern int WlanGetProfile(IntPtr clientHandle, ref Guid interfaceGuid, string profileName, IntPtr reserved,
        out IntPtr profileXml, ref uint flags, out uint grantedAccess);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out int dataSize, out IntPtr data, out int opcodeValueType);
}
