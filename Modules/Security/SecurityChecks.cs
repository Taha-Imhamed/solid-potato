using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Security;

internal sealed class FirewallProfile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool? Enabled { get; set; }
    /// <summary>The network you are on uses this profile.</summary>
    public bool Active { get; set; }
    public bool BlockAllInbound { get; set; }
}

internal sealed class FirewallStatus
{
    public List<FirewallProfile> Profiles { get; } = new();
    /// <summary>Third-party firewalls registered with Windows Security Center.</summary>
    public List<string> Others { get; } = new();
    public string? Error { get; set; }
}

internal sealed class SystemChecks
{
    public bool? RebootPending { get; set; }
    public List<string> RebootSources { get; } = new();
    /// <summary>on, warn, block, off or null (unknown).</summary>
    public string? SmartScreen { get; set; }
    public bool SmartScreenPolicy { get; set; }
    /// <summary>on, evaluation, off or null.</summary>
    public string? SmartAppControl { get; set; }
    public bool? UacEnabled { get; set; }
    /// <summary>always, default, nodim, never.</summary>
    public string? UacLevel { get; set; }
    /// <summary>on, off, encrypting, decrypting, suspended, locked, waiting (device encryption not activated) or null.</summary>
    public string? BitLocker { get; set; }
    public int? BitLockerPercent { get; set; }
    /// <summary>wmi (administrator) or shell (standard user, less detail).</summary>
    public string? BitLockerSource { get; set; }
    public string? BitLockerError { get; set; }
}

/// <summary>Cheap read-only checks: firewall profiles, pending reboot, SmartScreen, UAC and BitLocker on C:.</summary>
internal static class SecurityChecks
{
    // NET_FW_PROFILE_TYPE2
    private static readonly (int Mask, string Id, string Name, string RegKey)[] ProfileTypes =
    {
        (1, "domain", "Domain", "DomainProfile"),
        (2, "private", "Private", "StandardProfile"),
        (4, "public", "Public", "PublicProfile")
    };

    public static FirewallStatus ReadFirewall()
    {
        var status = new FirewallStatus();
        object? policy = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type == null) throw new InvalidOperationException("Windows Firewall is not available.");
            policy = Activator.CreateInstance(type)!;
            int current = Convert.ToInt32(type.InvokeMember("CurrentProfileTypes", BindingFlags.GetProperty, null, policy, null));
            foreach (var (mask, id, name, _) in ProfileTypes)
            {
                var profile = new FirewallProfile { Id = id, Name = name, Active = (current & mask) != 0 };
                profile.Enabled = Convert.ToBoolean(type.InvokeMember("FirewallEnabled", BindingFlags.GetProperty, null, policy, new object[] { mask }));
                try { profile.BlockAllInbound = Convert.ToBoolean(type.InvokeMember("BlockAllInboundTraffic", BindingFlags.GetProperty, null, policy, new object[] { mask })); }
                catch { }
                status.Profiles.Add(profile);
            }
        }
        catch (Exception ex)
        {
            // Fall back to the registry (no "active" information there).
            status.Profiles.Clear();
            status.Error = ex is TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message;
            foreach (var (_, id, name, reg) in ProfileTypes)
            {
                bool? enabled = null;
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{reg}");
                    if (key?.GetValue("EnableFirewall") is int v) enabled = v != 0;
                }
                catch { }
                status.Profiles.Add(new FirewallProfile { Id = id, Name = name, Enabled = enabled });
            }
            if (status.Profiles.Any(p => p.Enabled != null)) status.Error = null;
        }
        finally
        {
            if (policy != null && Marshal.IsComObject(policy)) Marshal.FinalReleaseComObject(policy);
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM FirewallProduct");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    uint state = o["productState"] is uint u ? u : 0;
                    if ((state & 0x1000) != 0 && o["displayName"] is string n && n.Length > 0) status.Others.Add(n.Trim());
                }
            }
        }
        catch
        {
            // Security Center not available.
        }
        return status;
    }

    public static SystemChecks ReadChecks(bool elevated)
    {
        var c = new SystemChecks();
        ReadReboot(c);
        ReadSmartScreen(c);
        ReadUac(c);
        ReadBitLocker(c, elevated);
        return c;
    }

    private static void ReadReboot(SystemChecks c)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.SystemInfo");
            if (type != null)
            {
                object info = Activator.CreateInstance(type)!;
                try
                {
                    if (Convert.ToBoolean(type.InvokeMember("RebootRequired", BindingFlags.GetProperty, null, info, null)))
                        c.RebootSources.Add("Windows Update");
                    c.RebootPending = c.RebootSources.Count > 0;
                }
                finally
                {
                    Marshal.FinalReleaseComObject(info);
                }
            }
        }
        catch
        {
            // Fall back to the registry markers below.
        }

        try
        {
            using var wu = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu != null && !c.RebootSources.Contains("Windows Update")) c.RebootSources.Add("Windows Update");
            using var cbs = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs != null) c.RebootSources.Add("Windows features");
            c.RebootPending = c.RebootSources.Count > 0;
        }
        catch
        {
            // Unknown.
        }
    }

    private static void ReadSmartScreen(SystemChecks c)
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\System");
            if (policy?.GetValue("EnableSmartScreen") is int enabled)
            {
                c.SmartScreenPolicy = true;
                string level = policy.GetValue("ShellSmartScreenLevel") as string ?? "Warn";
                c.SmartScreen = enabled == 0 ? "off" : level.Equals("Block", StringComparison.OrdinalIgnoreCase) ? "block" : "warn";
            }
            else
            {
                using var explorer = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer");
                string value = explorer?.GetValue("SmartScreenEnabled") as string ?? "";
                c.SmartScreen = value.ToLowerInvariant() switch
                {
                    "off" => "off",
                    "block" or "requireadmin" => "block",
                    "warn" or "prompt" => "warn",
                    _ => "on" // Not set: the Windows default (on, warn).
                };
            }
        }
        catch
        {
            c.SmartScreen = null;
        }

        try
        {
            using var ci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Policy");
            if (ci?.GetValue("VerifiedAndReputablePolicyState") is int sac)
                c.SmartAppControl = sac switch { 1 => "on", 2 => "evaluation", _ => "off" };
        }
        catch { }
    }

    private static void ReadUac(SystemChecks c)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            int lua = key?.GetValue("EnableLUA") is int l ? l : 1;
            int consent = key?.GetValue("ConsentPromptBehaviorAdmin") is int b ? b : 5;
            int secure = key?.GetValue("PromptOnSecureDesktop") is int sd ? sd : 1;
            c.UacEnabled = lua != 0;
            c.UacLevel = lua == 0 ? "never"
                : consent == 0 ? "never"
                : consent is 1 or 2 ? "always"
                : secure == 0 ? "nodim"
                : "default";
        }
        catch
        {
            c.UacEnabled = null;
        }
    }

    private static void ReadBitLocker(SystemChecks c, bool elevated)
    {
        string drive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');
        if (elevated)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftVolumeEncryption",
                    $"SELECT * FROM Win32_EncryptableVolume WHERE DriveLetter = '{drive}'");
                using var results = searcher.Get();
                foreach (ManagementObject o in results)
                {
                    using (o)
                    {
                        int protection = Convert.ToInt32(o["ProtectionStatus"] ?? 2);
                        int conversion = -1;
                        try
                        {
                            using var outParams = o.InvokeMethod("GetConversionStatus", null, null);
                            conversion = Convert.ToInt32(outParams?["ConversionStatus"] ?? -1);
                            c.BitLockerPercent = Convert.ToInt32(outParams?["EncryptionPercentage"] ?? 0);
                        }
                        catch { }
                        c.BitLocker = conversion switch
                        {
                            2 => "encrypting",
                            3 => "decrypting",
                            4 or 5 => "suspended",
                            0 => "off",
                            _ => protection switch { 1 => "on", 0 => conversion == 1 ? "suspended" : "off", _ => "locked" }
                        };
                        c.BitLockerSource = "wmi";
                    }
                    return;
                }
                c.BitLocker = "off";
                c.BitLockerSource = "wmi";
                return;
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace)
            {
                c.BitLockerError = "BitLocker is not available on this edition of Windows.";
                return;
            }
            catch (Exception ex)
            {
                c.BitLockerError = ex.Message;
            }
        }

        // Standard user: Explorer's volume property works without administrator.
        var value = ShellBitLocker(drive);
        if (value.HasValue)
        {
            c.BitLocker = value.Value switch
            {
                1 => "on",
                2 => "off",
                3 => "encrypting",
                4 => "decrypting",
                5 => "suspended",
                6 => "locked",
                8 => "waiting",
                _ => null
            };
            c.BitLockerSource = "shell";
        }
    }

    /// <summary>
    /// System.Volume.BitLockerProtection through Shell.Application (needs an STA thread):
    /// 0 not encryptable, 1 on, 2 off, 3 encrypting, 4 decrypting, 5 suspended, 6 on (locked), 8 waiting for activation.
    /// </summary>
    private static int? ShellBitLocker(string drive)
    {
        int? result = null;
        var thread = new Thread(() =>
        {
            object? shell = null;
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null) return;
                shell = Activator.CreateInstance(type)!;
                dynamic sh = shell;
                dynamic? folder = sh.NameSpace(drive + "\\");
                if (folder == null) return;
                object? value = folder.Self.ExtendedProperty("System.Volume.BitLockerProtection");
                if (value != null) result = Convert.ToInt32(value);
            }
            catch
            {
                // Unknown.
            }
            finally
            {
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
        })
        { IsBackground = true, Name = "Security BitLocker check" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(5000);
        return result;
    }
}
