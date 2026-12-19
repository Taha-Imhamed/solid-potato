using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.ScreenTime;

internal sealed class PowerSettings
{
    public bool Enabled { get; set; }
    public double PricePerKwh { get; set; } = 0.30;
    public string Currency { get; set; } = "€";
    /// <summary>Motherboard, RAM, drives, fans and power-supply losses at idle. -1 = automatic.</summary>
    public double BaseWatts { get; set; } = -1;
    /// <summary>Monitor(s), counted only while you are using the PC. -1 = automatic.</summary>
    public double MonitorWatts { get; set; } = -1;
    /// <summary>CPU power at full load for the model. 0 = guessed from the CPU name.</summary>
    public double CpuTdpWatts { get; set; }
    /// <summary>Graphics card power at full load for the model, when no sensor reads it. 0 = not modelled.</summary>
    public double GpuWatts { get; set; }
}

internal sealed class PowerReading
{
    public double Watts;
    public double CpuWatts;
    public double GpuWatts;
    public double BaseWatts;
    public double MonitorWatts;
    public string CpuSource = "model";
    public string GpuSource = "none";
    public double CpuLoad;
    public double? GpuLoad;
}

/// <summary>
/// Estimates the PC's power draw every 5 s while enabled and adds up energy per day.
/// CPU package and GPU power come from LibreHardwareMonitor sensors when available (CPU needs
/// administrator rights and the PawnIO driver; NVIDIA/AMD GPU power usually works without). Otherwise a
/// model is used: CPU load x the CPU's rated power, plus configurable base and monitor watts.
/// The result is always an estimate: a wall-plug meter is the only exact measure.
/// </summary>
internal sealed class PowerEstimator : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _lock = new();
    private readonly string _file;
    private readonly bool _elevated;
    private readonly Func<bool> _userActive;
    private System.Threading.Timer? _timer;
    private Computer? _computer;
    private bool _opening, _disposed;
    private DateTime _lastSample;
    private DateTime _lastSave;
    private Dictionary<string, double> _wh = new();
    private PowerSettings _settings = new();

    public PowerReading? Last { get; private set; }
    public string CpuName { get; }
    public bool IsLaptop { get; }
    public double AutoTdp { get; }
    public string? SensorError { get; private set; }

    public PowerEstimator(string file, bool elevated, Func<bool> userActive)
    {
        _file = file;
        _elevated = elevated;
        _userActive = userActive;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            CpuName = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Processor";
        }
        catch { CpuName = "Processor"; }
        try { IsLaptop = !System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery); } catch { }
        AutoTdp = GuessTdp(CpuName, IsLaptop);
        Load();
    }

    public double BaseWatts => _settings.BaseWatts >= 0 ? _settings.BaseWatts : IsLaptop ? 8 : 45;
    public double MonitorWatts => _settings.MonitorWatts >= 0 ? _settings.MonitorWatts : IsLaptop ? 4 : 25;
    public double CpuTdp => _settings.CpuTdpWatts > 0 ? _settings.CpuTdpWatts : AutoTdp;

    public void Apply(PowerSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
            if (settings.Enabled && _timer == null && !_disposed)
            {
                ScreenTimeNative.CpuLoad(); // Prime the CPU delta.
                _lastSample = DateTime.UtcNow;
                _timer = new System.Threading.Timer(_ => Sample(), null, 5000, 5000);
                OpenSensors();
            }
            else if (!settings.Enabled && _timer != null)
            {
                _timer.Dispose();
                _timer = null;
                Last = null;
                SaveLocked();
                CloseSensors();
            }
        }
    }

    // ---------- Sensors ----------

    private void OpenSensors()
    {
        if (_computer != null || _opening) return;
        _opening = true;
        var thread = new Thread(() =>
        {
            Computer? c = null;
            try
            {
                // CPU power sensors need admin + PawnIO; without admin only the GPU is opened.
                c = new Computer { IsCpuEnabled = _elevated, IsGpuEnabled = true };
                c.Open();
            }
            catch (Exception ex)
            {
                try { c?.Close(); } catch { }
                c = null;
                SensorError = ex.Message;
            }
            lock (_lock)
            {
                _opening = false;
                if (_disposed || !_settings.Enabled) { try { c?.Close(); } catch { } return; }
                _computer = c;
            }
        })
        { IsBackground = true, Name = "ScreenTime power sensors" };
        thread.Start();
    }

    private void CloseSensors()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
    }

    private (double? Cpu, double? Gpu, double? GpuLoad) ReadSensors()
    {
        double? cpu = null, gpu = null, gpuLoad = null;
        var computer = _computer;
        if (computer == null) return (null, null, null);
        try
        {
            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                string type = hw.HardwareType.ToString();
                if (type == "Cpu")
                {
                    var pkg = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power && s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) && s.Value is > 0);
                    if (pkg?.Value is float v && float.IsFinite(v) && v < 1000) cpu = (cpu ?? 0) + v;
                }
                else if (type.StartsWith("Gpu", StringComparison.Ordinal))
                {
                    var powers = hw.Sensors.Where(s => s.SensorType == SensorType.Power && s.Value is float p && float.IsFinite(p) && p > 0 && p < 1500).ToList();
                    var best = powers.FirstOrDefault(s => Regex.IsMatch(s.Name, "Package|Board|Total|PPT", RegexOptions.IgnoreCase)) ?? powers.OrderByDescending(s => s.Value).FirstOrDefault();
                    if (best?.Value is float g) gpu = (gpu ?? 0) + g;
                    var load = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load && s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase));
                    if (load?.Value is float l && float.IsFinite(l)) gpuLoad = Math.Max(gpuLoad ?? 0, l / 100.0);
                }
            }
        }
        catch (Exception ex)
        {
            SensorError = ex.Message;
        }
        return (cpu, gpu, gpuLoad);
    }

    // ---------- Sampling ----------

    private void Sample()
    {
        try
        {
            double load = ScreenTimeNative.CpuLoad();
            var (cpuSensor, gpuSensor, gpuLoad) = ReadSensors();
            var r = new PowerReading { CpuLoad = load, GpuLoad = gpuLoad, BaseWatts = BaseWatts };

            if (cpuSensor is double c) { r.CpuWatts = c; r.CpuSource = "sensor"; }
            else { r.CpuWatts = CpuTdp * (0.1 + 0.9 * load); r.CpuSource = "model"; }

            if (gpuSensor is double g) { r.GpuWatts = g; r.GpuSource = "sensor"; }
            else if (_settings.GpuWatts > 0) { r.GpuWatts = _settings.GpuWatts * (0.12 + 0.88 * (gpuLoad ?? 0)); r.GpuSource = "model"; }

            r.MonitorWatts = _userActive() ? MonitorWatts : 0;
            r.Watts = r.CpuWatts + r.GpuWatts + r.BaseWatts + r.MonitorWatts;

            var now = DateTime.UtcNow;
            double dt = Math.Min(15, (now - _lastSample).TotalSeconds); // A sleep gap counts as nothing.
            _lastSample = now;
            lock (_lock)
            {
                string key = UsageStore.Key(DateTime.Now.Date);
                _wh[key] = _wh.GetValueOrDefault(key) + r.Watts * Math.Max(0, dt) / 3600.0;
                Last = r;
                if ((now - _lastSave).TotalSeconds >= 60) SaveLocked();
            }
        }
        catch
        {
            // Never throw from the timer.
        }
    }

    /// <summary>kWh for the days from <paramref name="from"/> to <paramref name="to"/> (inclusive).</summary>
    public double Kwh(DateTime from, DateTime to)
    {
        lock (_lock)
        {
            double wh = 0;
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1)) wh += _wh.GetValueOrDefault(UsageStore.Key(d));
            return wh / 1000.0;
        }
    }

    public List<(string Date, double Kwh)> Days(int count)
    {
        lock (_lock)
        {
            var list = new List<(string, double)>();
            for (int i = count - 1; i >= 0; i--)
            {
                string key = UsageStore.Key(DateTime.Now.Date.AddDays(-i));
                list.Add((key, _wh.GetValueOrDefault(key) / 1000.0));
            }
            return list;
        }
    }

    public void ClearHistory()
    {
        lock (_lock)
        {
            _wh.Clear();
            SaveLocked();
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_file)) _wh = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(_file), Json) ?? new();
        }
        catch { _wh = new(); }
    }

    private void SaveLocked()
    {
        try
        {
            // Keep about 13 months for "this month" and comparisons.
            string oldest = UsageStore.Key(DateTime.Now.Date.AddDays(-400));
            foreach (var k in _wh.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) _wh.Remove(k);
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_wh, Json));
            File.Move(_file + ".tmp", _file, overwrite: true);
            _lastSave = DateTime.UtcNow;
        }
        catch { }
    }

    /// <summary>Rated CPU power from the model name (Intel/AMD suffix conventions); a rough default otherwise.</summary>
    public static double GuessTdp(string name, bool laptop)
    {
        string n = name.ToUpperInvariant();
        Match m;
        if ((m = Regex.Match(n, @"ULTRA\s+[3579]\s+\d{3}([A-Z]*)")).Success)
            return m.Groups[1].Value switch { "V" => 17, "U" => 15, "H" => 28, "HX" => 55, "K" or "KF" => 125, "F" or "" => 65, _ => laptop ? 28 : 65 };
        if ((m = Regex.Match(n, @"I[3579]-\d{4,5}([A-Z]*)")).Success)
            return m.Groups[1].Value switch { "U" or "Y" or "G1" or "G4" or "G7" => 15, "P" => 28, "H" or "HK" or "HS" or "H45" => 45, "HX" => 55, "K" or "KF" or "KS" => 125, "T" => 35, "F" or "" => 65, _ => laptop ? 28 : 65 };
        if ((m = Regex.Match(n, @"RYZEN\s+(?:AI\s+)?[3579]\s+(?:PRO\s+)?\d{3,4}([A-Z0-9]*)")).Success)
        {
            string s = m.Groups[1].Value;
            if (s.Contains("X3D")) return 120;
            return s switch { "U" => 15, "HS" => 35, "H" => 45, "HX" => 55, "X" => 105, "XT" => 105, "G" => 65, "GE" => 35, "" => 65, _ => laptop ? 28 : 65 };
        }
        return laptop ? 25 : 65;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            SaveLocked();
            CloseSensors();
        }
    }
}
