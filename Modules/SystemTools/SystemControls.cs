using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed record PowerPlan(string Guid, string Name, bool Active);

internal sealed record RadioInfo(string Kind, string Name, bool On, bool Available, string? Error);

/// <summary>Theme, night light, power plans, radios, lock and sleep.</summary>
internal static class SystemControls
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private const string NightLightKey =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string PowerSaver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    // ---------- Dark mode ----------

    /// <summary>True when apps use the dark theme (AppsUseLightTheme = 0).</summary>
    public static bool IsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sets the app and system (taskbar/Start) theme, then tells running apps to repaint.</summary>
    public static string? SetDarkMode(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey, true);
            int light = dark ? 0 : 1;
            key.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            return "Could not change the theme: " + ex.Message;
        }

        // Explorer, the taskbar and UWP apps listen for this broadcast.
        SysNative.SendMessageTimeout(SysNative.HWND_BROADCAST, SysNative.WM_SETTINGCHANGE, IntPtr.Zero,
            "ImmersiveColorSet", SysNative.SMTO_ABORTIFHUNG, 200, out _);
        return null;
    }

    // ---------- Night light ----------

    /// <summary>
    /// Reads the night light state from its CloudStore blob (best effort: the blob format is undocumented).
    /// Byte 18 is 0x15 while night light is on and 0x13 while it is off. Returns null if the format is unknown.
    /// The dashboard only reads this blob; changing it is left to Settings (see OpenNightLightSettings).
    /// </summary>
    public static bool? IsNightLightOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey);
            if (key?.GetValue("Data") is not byte[] data || data.Length < 24) return null;
            if (data[0] != 0x43 || data[1] != 0x42) return null; // "CB" header
            return data[18] switch { 0x15 => true, 0x13 => false, _ => null };
        }
        catch
        {
            return null;
        }
    }

    public static string? OpenNightLightSettings() => UserLauncher.Open("ms-settings:nightlight");

    // ---------- Power plans ----------

    private static readonly Regex PlanLine = new(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.*)\)\s*(\*)?\s*$",
        RegexOptions.Compiled);

    /// <summary>Plans from "powercfg /list" (the active one is marked with *).</summary>
    public static (List<PowerPlan> Plans, string? Error) ListPowerPlans()
    {
        var (code, output) = RunPowercfg("/list");
        var plans = new List<PowerPlan>();
        foreach (string line in output.Split('\n'))
        {
            var m = PlanLine.Match(line.TrimEnd('\r'));
            if (!m.Success) continue;
            plans.Add(new PowerPlan(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim(), m.Groups[3].Success));
        }
        if (plans.Count == 0) return (plans, code == 0 ? "No power plans found." : output.Trim());
        return (plans, null);
    }

    /// <summary>Resolves an alias (balanced, high, saver, ultimate) or a GUID to a GUID.</summary>
    public static string? ResolvePlan(string target) => target.Trim().ToLowerInvariant() switch
    {
        "balanced" => Balanced,
        "high" or "highperformance" or "high-performance" or "performance" => HighPerformance,
        "saver" or "powersaver" or "power-saver" => PowerSaver,
        "ultimate" => Ultimate,
        var t when Guid.TryParse(t, out var g) => g.ToString(),
        _ => null
    };

    public static string? SetPowerPlan(string guid)
    {
        var (plans, error) = ListPowerPlans();
        if (error != null && plans.Count == 0) return error;
        var plan = plans.FirstOrDefault(p => p.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));
        if (plan == null)
        {
            string name = guid switch
            {
                HighPerformance => "High performance",
                PowerSaver => "Power saver",
                Ultimate => "Ultimate performance",
                Balanced => "Balanced",
                _ => "That power plan"
            };
            return $"{name} isn't available on this PC.";
        }
        var (code, output) = RunPowercfg("/setactive " + plan.Guid);
        return code == 0 ? null : "powercfg: " + output.Trim();
    }

    /// <summary>Switches to the next plan in the list.</summary>
    public static string? CyclePowerPlan()
    {
        var (plans, error) = ListPowerPlans();
        if (plans.Count == 0) return error;
        int active = plans.FindIndex(p => p.Active);
        return SetPowerPlan(plans[(active + 1) % plans.Count].Guid);
    }

    private static (int Code, string Output) RunPowercfg(string arguments)
    {
        try
        {
            Encoding encoding;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            }
            catch
            {
                encoding = Encoding.UTF8;
            }

            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding
            })!;
            var stderr = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(10000))
            {
                try { process.Kill(); } catch { }
                return (-1, "powercfg did not respond.");
            }
            return (process.ExitCode, output + stderr.Result);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    // ---------- Radios (Wi-Fi, Bluetooth) ----------

    public static async Task<List<RadioInfo>> GetRadiosAsync()
    {
        var result = new List<RadioInfo>();
        try
        {
            var access = await Radio.RequestAccessAsync();
            var radios = await Radio.GetRadiosAsync();
            foreach (var kind in new[] { RadioKind.WiFi, RadioKind.Bluetooth })
            {
                var radio = radios.FirstOrDefault(r => r.Kind == kind);
                string label = kind == RadioKind.WiFi ? "wifi" : "bluetooth";
                if (radio == null)
                {
                    result.Add(new RadioInfo(label, kind == RadioKind.WiFi ? "Wi-Fi" : "Bluetooth", false, false, null));
                    continue;
                }
                result.Add(new RadioInfo(label, radio.Name, radio.State == RadioState.On, radio.State != RadioState.Disabled,
                    access == RadioAccessStatus.Allowed ? null : "Windows blocks apps from changing radios (Privacy → Radios)."));
            }
        }
        catch (Exception ex)
        {
            result.Add(new RadioInfo("wifi", "Wi-Fi", false, false, ex.Message));
            result.Add(new RadioInfo("bluetooth", "Bluetooth", false, false, ex.Message));
        }
        return result;
    }

    /// <summary>Turns a radio on or off (on = null toggles). Returns an error or null.</summary>
    public static async Task<string?> SetRadioAsync(string kind, bool? on)
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
                return "Windows blocks apps from changing radios. Allow it in Settings → Privacy → Radios.";
            var wanted = kind == "wifi" ? RadioKind.WiFi : RadioKind.Bluetooth;
            var radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == wanted);
            if (radio == null) return kind == "wifi" ? "No Wi-Fi adapter found." : "No Bluetooth adapter found.";
            if (radio.State == RadioState.Disabled) return $"{radio.Name} is disabled in Device Manager.";
            bool target = on ?? radio.State != RadioState.On;
            var status = await radio.SetStateAsync(target ? RadioState.On : RadioState.Off);
            return status == RadioAccessStatus.Allowed ? null : $"Windows refused to change {radio.Name} ({status}).";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // ---------- Session ----------

    public static string? Lock() => SysNative.LockWorkStation() ? null : "Could not lock the PC.";

    public static string? Sleep()
    {
        SysNative.EnableShutdownPrivilege(); // SetSuspendState needs SeShutdownPrivilege enabled in the token.
        return SysNative.SetSuspendState(false, false, false) ? null : "Windows refused to sleep (another app may be blocking it).";
    }

    /// <summary>Shows the desktop (Win+D). Must run on an STA thread (the UI thread).</summary>
    public static string? ToggleDesktop()
    {
        try
        {
            Type? type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return "Shell is not available.";
            dynamic shell = Activator.CreateInstance(type)!;
            shell.ToggleDesktop();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
