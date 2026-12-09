using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class TempSensor
{
    public string Name { get; init; } = "";
    public double Value { get; init; }
    public double? Max { get; init; }
}

internal sealed class TempGroup
{
    public string Name { get; init; } = "";
    /// <summary>cpu, gpu, storage or board.</summary>
    public string Kind { get; init; } = "";
    public double? Value { get; set; }
    public double? Max { get; set; }
    public List<TempSensor> Sensors { get; } = new();
}

internal sealed class TempSnapshot
{
    /// <summary>loading, ok, needsAdmin, needsPawnIO, noSensors or error.</summary>
    public string CpuStatus { get; set; } = "loading";
    public string? Error { get; set; }
    public double? Cpu { get; set; }
    public double? Gpu { get; set; }
    public string? GpuName { get; set; }
    public bool PawnIoInstalled { get; set; }
    public bool Elevated { get; set; }
    public List<TempGroup> Groups { get; } = new();
}

/// <summary>
/// Temperatures through LibreHardwareMonitorLib. Opening the library is slow (it probes every
/// controller), so it happens once on a background task; reads happen on the module's sampling thread.
/// LHM 0.9.6 reads CPU and motherboard sensors through the PawnIO driver (no more WinRing0), which
/// needs administrator rights; NVIDIA/AMD GPU and NVMe temperatures work without it.
/// </summary>
internal sealed class SensorService : IDisposable
{
    private readonly object _lock = new();
    private readonly bool _elevated;
    private Computer? _computer;
    private bool _opening;
    private bool _disposed;
    private string? _error;
    private bool? _pawnIo;

    public SensorService(bool elevated) => _elevated = elevated;

    /// <summary>Starts opening the hardware library in the background (once).</summary>
    public void EnsureOpen()
    {
        lock (_lock)
        {
            if (_computer != null || _opening || _disposed || _error != null) return;
            _opening = true;
        }

        var thread = new Thread(Open) { IsBackground = true, Name = "SystemTools sensors open" };
        thread.Start();
    }

    private void Open()
    {
        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = true
            };
            computer.Open();
        }
        catch (Exception ex)
        {
            try { computer?.Close(); } catch { }
            computer = null;
            lock (_lock) _error = "Hardware sensors could not be opened: " + ex.Message;
        }

        lock (_lock)
        {
            _opening = false;
            if (_disposed)
            {
                try { computer?.Close(); } catch { }
                return;
            }
            _computer = computer;
        }
    }

    /// <summary>True when the PawnIO driver service is installed (LHM 0.9.6 needs it for CPU/motherboard sensors).</summary>
    public bool PawnIoInstalled
    {
        get
        {
            if (_pawnIo.HasValue) return _pawnIo.Value;
            bool installed = false;
            try
            {
                // LHM itself looks at PawnIO's uninstall entry; the driver service key covers manual installs.
                using var uninstall = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                installed = uninstall != null || service != null;
            }
            catch { }
            _pawnIo = installed;
            return installed;
        }
    }

    /// <summary>Forget the cached PawnIO check (after the user may have installed it).</summary>
    public void Recheck()
    {
        _pawnIo = null;
        lock (_lock)
        {
            if (_error != null && _computer == null) _error = null; // Allow another open attempt.
        }
    }

    public TempSnapshot Read()
    {
        var snap = new TempSnapshot { PawnIoInstalled = PawnIoInstalled, Elevated = _elevated };
        lock (_lock)
        {
            if (_disposed) return snap;
            if (_computer == null)
            {
                snap.CpuStatus = _error != null ? "error" : "loading";
                snap.Error = _error;
                return snap;
            }

            try
            {
                foreach (var hardware in _computer.Hardware) Collect(hardware, snap);
            }
            catch (Exception ex)
            {
                snap.Error = ex.Message;
            }
        }

        var cpu = snap.Groups.FirstOrDefault(g => g.Kind == "cpu" && g.Value.HasValue);
        snap.Cpu = cpu?.Value;
        var gpu = snap.Groups.Where(g => g.Kind == "gpu" && g.Value.HasValue).OrderByDescending(g => g.Value).FirstOrDefault();
        snap.Gpu = gpu?.Value;

        snap.CpuStatus = snap.Cpu.HasValue ? "ok"
            : !_elevated ? "needsAdmin"
            : !snap.PawnIoInstalled ? "needsPawnIO"
            : "noSensors";
        return snap;
    }

    private static void Collect(IHardware hardware, TempSnapshot snap)
    {
        try
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Update();
        }
        catch
        {
            return; // A device that fails to update (unplugged drive...) is skipped this round.
        }

        string type = hardware.HardwareType.ToString();
        string kind = type switch
        {
            "Cpu" => "cpu",
            "Storage" => "storage",
            "Motherboard" => "board",
            _ when type.StartsWith("Gpu", StringComparison.Ordinal) => "gpu",
            _ => ""
        };
        if (kind == "") return;

        if (kind == "gpu" && snap.GpuName == null) snap.GpuName = hardware.Name;

        var group = new TempGroup { Name = hardware.Name, Kind = kind };
        foreach (var sensor in AllTemperatureSensors(hardware))
        {
            if (sensor.Value is not float v || !float.IsFinite(v) || v <= 0 || v > 150) continue;
            group.Sensors.Add(new TempSensor
            {
                Name = sensor.Name,
                Value = Math.Round(v, 1),
                Max = sensor.Max is float m && float.IsFinite(m) ? Math.Round(m, 1) : null
            });
        }
        if (group.Sensors.Count == 0) return;

        // The headline value for each device.
        TempSensor? primary = kind switch
        {
            "cpu" => Find(group, "CPU Package") ?? Find(group, "Core (Tctl/Tdie)") ?? Find(group, "Tctl") ?? Find(group, "Core Max")
                     ?? group.Sensors.OrderByDescending(s => s.Value).First(),
            "gpu" => Find(group, "GPU Core") ?? Find(group, "GPU Hot Spot") ?? group.Sensors.First(),
            "storage" => Find(group, "Composite Temperature") ?? Find(group, "Temperature") ?? group.Sensors.First(),
            _ => group.Sensors.OrderByDescending(s => s.Value).First()
        };
        group.Value = primary.Value;
        group.Max = primary.Max;

        // Keep the list short: package/core-max style entries first, then individual cores.
        if (kind == "cpu" && group.Sensors.Count > 12)
        {
            var keep = group.Sensors.Where(s => !s.Name.StartsWith("CPU Core #", StringComparison.OrdinalIgnoreCase)).ToList();
            group.Sensors.Clear();
            group.Sensors.AddRange(keep);
        }
        snap.Groups.Add(group);
    }

    private static TempSensor? Find(TempGroup group, string name) =>
        group.Sensors.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<ISensor> AllTemperatureSensors(IHardware hardware)
    {
        foreach (var sensor in hardware.Sensors)
            if (sensor.SensorType == SensorType.Temperature) yield return sensor;
        foreach (var sub in hardware.SubHardware)
            foreach (var sensor in sub.Sensors)
                if (sensor.SensorType == SensorType.Temperature) yield return sensor;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            try { _computer?.Close(); } catch { }
            _computer = null;
        }
    }
}
