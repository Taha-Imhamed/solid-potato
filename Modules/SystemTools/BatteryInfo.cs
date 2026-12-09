using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class BatteryPack
{
    public string Name { get; set; } = "Battery";
    public string? Manufacturer { get; set; }
    public string? Chemistry { get; set; }
    /// <summary>mWh.</summary>
    public long? DesignCapacity { get; set; }
    public long? FullChargeCapacity { get; set; }
    public long? RemainingCapacity { get; set; }
    public int? CycleCount { get; set; }
    /// <summary>mW: positive while charging, negative while discharging, null when unknown.</summary>
    public int? Rate { get; set; }
    /// <summary>mV.</summary>
    public int? Voltage { get; set; }
    public double? WearPercent { get; set; }
}

internal sealed class BatteryReport
{
    public bool Present { get; set; }
    public int? Percent { get; set; }
    public bool PluggedIn { get; set; }
    public bool Charging { get; set; }
    /// <summary>Seconds of battery left as Windows estimates it (null when unknown or plugged in).</summary>
    public int? SecondsLeft { get; set; }
    public bool BatterySaver { get; set; }
    public string Source { get; set; } = "";
    public string? Error { get; set; }
    public List<BatteryPack> Packs { get; } = new();
}

/// <summary>
/// Battery health for laptops: design vs full-charge capacity, cycle count and charge rate from the
/// battery class driver's WMI classes (root\WMI), falling back to "powercfg /batteryreport /xml" for the
/// capacities when WMI does not expose them. Desktops report Present = false.
/// </summary>
internal static class BatteryInfo
{
    public static BatteryReport Read()
    {
        var report = new BatteryReport();
        if (GetSystemPowerStatus(out var ps))
        {
            // 128 = no system battery, 255 = unknown status.
            report.Present = ps.BatteryFlag != 128 && ps.BatteryFlag != 255;
            report.Percent = ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent : null;
            report.PluggedIn = ps.ACLineStatus == 1;
            report.Charging = (ps.BatteryFlag & 8) != 0;
            report.SecondsLeft = ps.BatteryLifeTime != uint.MaxValue && !report.PluggedIn ? (int)ps.BatteryLifeTime : null;
            report.BatterySaver = ps.SystemStatusFlag == 1;
        }
        if (!report.Present) return report;

        try
        {
            ReadWmi(report);
            report.Source = "wmi";
        }
        catch (Exception ex)
        {
            report.Error = ex.Message;
        }

        if (report.Packs.Count == 0 || report.Packs.Any(p => p.DesignCapacity is null or 0 || p.FullChargeCapacity is null or 0))
        {
            string? error = ReadPowercfg(report);
            if (error == null) report.Source = report.Source == "wmi" ? "wmi+powercfg" : "powercfg";
            else report.Error ??= error;
        }

        foreach (var p in report.Packs)
        {
            if (p.DesignCapacity > 0 && p.FullChargeCapacity > 0)
                p.WearPercent = Math.Round(Math.Max(0, 100.0 - p.FullChargeCapacity.Value * 100.0 / p.DesignCapacity.Value), 1);
        }
        return report;
    }

    private static void ReadWmi(BatteryReport report)
    {
        var packs = new Dictionary<string, BatteryPack>(StringComparer.OrdinalIgnoreCase);
        BatteryPack Pack(ManagementObject o)
        {
            string key = o["InstanceName"] as string ?? "0";
            if (!packs.TryGetValue(key, out var p)) packs[key] = p = new BatteryPack();
            return p;
        }

        ForEach("BatteryStaticData", o =>
        {
            var p = Pack(o);
            p.DesignCapacity = ToLong(o["DesignedCapacity"]);
            p.Name = (o["DeviceName"] as string)?.Trim() is { Length: > 0 } n ? n : p.Name;
            p.Manufacturer = (o["ManufactureName"] as string)?.Trim();
            p.Chemistry = ChemistryName(o["Chemistry"]);
        });
        ForEach("BatteryFullChargedCapacity", o => Pack(o).FullChargeCapacity = ToLong(o["FullChargedCapacity"]));
        ForEach("BatteryCycleCount", o =>
        {
            long? c = ToLong(o["CycleCount"]);
            if (c > 0) Pack(o).CycleCount = (int)c.Value;
        });
        ForEach("BatteryStatus", o =>
        {
            var p = Pack(o);
            p.RemainingCapacity = ToLong(o["RemainingCapacity"]);
            p.Voltage = (int?)ToLong(o["Voltage"]);
            long? charge = ToLong(o["ChargeRate"]);
            long? discharge = ToLong(o["DischargeRate"]);
            if (o["Charging"] is true && charge > 0) p.Rate = (int)charge.Value;
            else if (o["Discharging"] is true && discharge > 0) p.Rate = -(int)discharge.Value;
            else p.Rate = 0;
        });
        report.Packs.AddRange(packs.Values);
    }

    private static void ForEach(string cls, Action<ManagementObject> read)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM " + cls);
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o) read(o);
            }
        }
        catch (ManagementException)
        {
            // Class not provided by this battery driver (or access denied): other sources fill the gap.
        }
    }

    /// <summary>Runs powercfg's battery report into a temp XML file and reads the capacities from it.</summary>
    private static string? ReadPowercfg(BatteryReport report)
    {
        string file = Path.Combine(Path.GetTempPath(), $"mkd-battery-{Environment.ProcessId}-{Guid.NewGuid():N}.xml");
        try
        {
            using (var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                Arguments = $"/batteryreport /xml /output \"{file}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!)
            {
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                if (!process.WaitForExit(20000))
                {
                    try { process.Kill(); } catch { }
                    return "powercfg did not finish.";
                }
            }
            if (!File.Exists(file)) return "powercfg did not write a battery report.";

            var xml = XDocument.Load(file);
            var batteries = xml.Descendants().Where(e => e.Name.LocalName == "Battery").ToList();
            for (int i = 0; i < batteries.Count; i++)
            {
                var b = batteries[i];
                string? Val(string name) => b.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value?.Trim();
                var pack = i < report.Packs.Count ? report.Packs[i] : null;
                if (pack == null)
                {
                    pack = new BatteryPack();
                    report.Packs.Add(pack);
                }
                if (pack.DesignCapacity is null or 0 && long.TryParse(Val("DesignCapacity"), out long design)) pack.DesignCapacity = design;
                if (pack.FullChargeCapacity is null or 0 && long.TryParse(Val("FullChargeCapacity"), out long full)) pack.FullChargeCapacity = full;
                if (pack.CycleCount is null && int.TryParse(Val("CycleCount"), out int cycles) && cycles > 0) pack.CycleCount = cycles;
                if (Val("Id") is { Length: > 0 } id && pack.Name == "Battery") pack.Name = id;
                pack.Manufacturer ??= Val("Manufacturer");
                pack.Chemistry ??= Val("Chemistry");
            }
            return null;
        }
        catch (Exception ex)
        {
            return "Battery report failed: " + ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    private static long? ToLong(object? value)
    {
        try { return value == null ? null : Convert.ToInt64(value); }
        catch { return null; }
    }

    private static string? ChemistryName(object? value)
    {
        // BatteryStaticData.Chemistry is a 4-character code packed into a uint ("LION", "PbAc"...).
        if (value is not uint code || code == 0) return null;
        var chars = BitConverter.GetBytes(code).Select(b => (char)b).Where(c => !char.IsControl(c)).ToArray();
        string s = new string(chars).Trim();
        // The byte order differs between drivers: try both readings.
        foreach (string candidate in new[] { s, new string(s.Reverse().ToArray()) })
        {
            string? name = candidate.ToUpperInvariant() switch
            {
                "LION" or "LI-I" => "Lithium-ion",
                "LIP" or "LIPO" => "Lithium polymer",
                "NIMH" => "Nickel metal hydride",
                "PBAC" => "Lead acid",
                _ => null
            };
            if (name != null) return name;
        }
        return s.Length > 0 ? s : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
