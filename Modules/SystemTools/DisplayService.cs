using System.Collections.Concurrent;
using System.Management;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class MonitorInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>ddc (external, DDC/CI) or wmi (laptop panel).</summary>
    public string Kind { get; init; } = "";
    public bool Primary { get; init; }
    public bool Supported { get; init; }
    public int Brightness { get; set; } = -1;
    public int Contrast { get; set; } = -1;
    public string? Note { get; init; }
}

/// <summary>
/// Monitor brightness and contrast. External monitors use DDC/CI through dxva2 (each call talks to the
/// monitor over I2C and can take 50-200 ms), laptop panels use WMI. Everything runs on one worker thread;
/// slider moves are coalesced so only the latest value is sent.
/// </summary>
internal sealed class DisplayService : IDisposable
{
    private sealed class DdcMonitor
    {
        public string Id = "";
        public string Name = "";
        public bool Primary;
        public IntPtr Handle;
        public bool HasBrightness;
        public uint BMin, BMax, BCur;
        public bool HasContrast;
        public uint CMin, CMax, CCur;
    }

    private sealed class WmiPanel
    {
        public string Id = "";
        public string Instance = "";
        public int Brightness;
    }

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _worker;
    private readonly List<DdcMonitor> _ddc = new();
    private readonly List<WmiPanel> _wmi = new();
    private readonly List<MonitorInfo> _unsupported = new();
    private readonly ConcurrentDictionary<string, int> _pending = new();
    private int _flushQueued;
    private bool _enumerated;

    public DisplayService()
    {
        _worker = new Thread(Run) { IsBackground = true, Name = "SystemTools displays" };
        _worker.Start();
    }

    private void Run()
    {
        try
        {
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { work(); } catch { /* Never let one failed DDC call stop the worker. */ }
            }
        }
        catch (ObjectDisposedException) { }
    }

    private void Enqueue(Action work)
    {
        try { _queue.Add(work); } catch (InvalidOperationException) { /* Disposed or completed. */ }
    }

    /// <summary>Re-enumerates monitors and reports them (callback on the worker thread).</summary>
    public void Refresh(Action<List<MonitorInfo>> done) => Enqueue(() =>
    {
        Enumerate();
        done(Snapshot());
    });

    /// <summary>Sets brightness or contrast (percent). Rapid calls are coalesced.</summary>
    public void Set(string id, string what, int percent)
    {
        _pending[what + "|" + id] = Math.Clamp(percent, 0, 100);
        if (Interlocked.Exchange(ref _flushQueued, 1) == 0) Enqueue(Flush);
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        foreach (var key in _pending.Keys.ToList())
        {
            if (!_pending.TryRemove(key, out int value)) continue;
            int bar = key.IndexOf('|');
            Apply(key[(bar + 1)..], key[..bar], value);
        }
    }

    /// <summary>Changes the brightness of every monitor by <paramref name="delta"/> percent, or sets it when absolute.</summary>
    public void Step(int delta, bool absolute, Action<string?, List<MonitorInfo>> done) => Enqueue(() =>
    {
        if (!_enumerated) Enumerate();
        int changed = 0;
        foreach (var m in _ddc.Where(m => m.HasBrightness))
        {
            // Re-read: the user may have used the monitor's own buttons.
            if (SysNative.GetMonitorBrightness(m.Handle, out uint min, out uint cur, out uint max))
            {
                m.BMin = min; m.BCur = cur; m.BMax = max;
            }
            int now = ToPercent(m.BCur, m.BMin, m.BMax);
            if (Apply(m.Id, "brightness", absolute ? delta : now + delta)) changed++;
        }
        foreach (var p in _wmi)
        {
            p.Brightness = ReadWmiBrightness(p.Instance) ?? p.Brightness;
            if (Apply(p.Id, "brightness", absolute ? delta : p.Brightness + delta)) changed++;
        }
        done(changed > 0 ? null : "No monitor supports brightness control (DDC/CI may be off in the monitor's menu).", Snapshot());
    });

    private bool Apply(string id, string what, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var ddc = _ddc.FirstOrDefault(m => m.Id == id);
        if (ddc != null)
        {
            if (what == "contrast" && ddc.HasContrast)
            {
                uint value = FromPercent(percent, ddc.CMin, ddc.CMax);
                if (!SysNative.SetMonitorContrast(ddc.Handle, value)) return false;
                ddc.CCur = value;
                return true;
            }
            if (what == "brightness" && ddc.HasBrightness)
            {
                uint value = FromPercent(percent, ddc.BMin, ddc.BMax);
                if (!SysNative.SetMonitorBrightness(ddc.Handle, value)) return false;
                ddc.BCur = value;
                return true;
            }
            return false;
        }

        var panel = _wmi.FirstOrDefault(p => p.Id == id);
        if (panel != null && what == "brightness")
        {
            if (!SetWmiBrightness(panel.Instance, percent)) return false;
            panel.Brightness = percent;
            return true;
        }
        return false;
    }

    private static int ToPercent(uint value, uint min, uint max) =>
        max <= min ? (int)value : (int)Math.Round((value - (double)min) * 100.0 / (max - min));

    private static uint FromPercent(int percent, uint min, uint max) =>
        max <= min ? (uint)percent : (uint)Math.Round(min + (max - min) * percent / 100.0);

    private List<MonitorInfo> Snapshot()
    {
        var list = new List<MonitorInfo>();
        foreach (var p in _wmi)
        {
            list.Add(new MonitorInfo
            {
                Id = p.Id, Name = "Built-in display", Kind = "wmi", Primary = true, Supported = true,
                Brightness = p.Brightness, Contrast = -1
            });
        }
        foreach (var m in _ddc)
        {
            list.Add(new MonitorInfo
            {
                Id = m.Id, Name = m.Name, Kind = "ddc", Primary = m.Primary, Supported = m.HasBrightness,
                Brightness = m.HasBrightness ? ToPercent(m.BCur, m.BMin, m.BMax) : -1,
                Contrast = m.HasContrast ? ToPercent(m.CCur, m.CMin, m.CMax) : -1
            });
        }
        list.AddRange(_unsupported);
        return list;
    }

    // ---------- Enumeration ----------

    private void Enumerate()
    {
        DestroyHandles();
        _unsupported.Clear();
        _wmi.Clear();
        _enumerated = true;

        // Laptop panels (WMI).
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness, Active FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    if (o["Active"] is bool active && !active) continue;
                    string instance = o["InstanceName"] as string ?? "";
                    _wmi.Add(new WmiPanel { Id = "wmi:" + instance, Instance = instance, Brightness = Convert.ToInt32(o["CurrentBrightness"] ?? 0) });
                }
            }
        }
        catch
        {
            // Desktops have no WmiMonitorBrightness class: not an error.
        }

        var names = FriendlyNames();
        var monitors = new List<IntPtr>();
        SysNative.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref SysNative.RECT _, IntPtr _) =>
        {
            monitors.Add(h);
            return true;
        }, IntPtr.Zero);

        int number = 0;
        foreach (var hMonitor in monitors)
        {
            number++;
            var info = new SysNative.MONITORINFOEX { cbSize = Marshal.SizeOf<SysNative.MONITORINFOEX>() };
            SysNative.GetMonitorInfo(hMonitor, ref info);
            string device = info.szDevice ?? "";
            bool primary = (info.dwFlags & 1) != 0;
            names.TryGetValue(device, out var friendly);

            // The laptop's own panel is controlled through WMI, not DDC/CI.
            if (friendly.Internal && _wmi.Count > 0) continue;

            if (!SysNative.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                AddUnsupported(device, friendly.Name, number, primary, friendly.Internal);
                continue;
            }

            var physical = new SysNative.PHYSICAL_MONITOR[count];
            if (!SysNative.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
            {
                AddUnsupported(device, friendly.Name, number, primary, friendly.Internal);
                continue;
            }

            for (int i = 0; i < physical.Length; i++)
            {
                var m = new DdcMonitor
                {
                    Id = $"ddc:{device}:{i}",
                    Name = !string.IsNullOrWhiteSpace(friendly.Name) && count == 1 ? friendly.Name
                        : !string.IsNullOrWhiteSpace(physical[i].szPhysicalMonitorDescription) && !physical[i].szPhysicalMonitorDescription.StartsWith("Generic", StringComparison.OrdinalIgnoreCase)
                            ? physical[i].szPhysicalMonitorDescription
                            : $"Display {number}",
                    Primary = primary,
                    Handle = physical[i].hPhysicalMonitor
                };

                // DDC/CI is flaky right after enumeration: one retry.
                m.HasBrightness = SysNative.GetMonitorBrightness(m.Handle, out m.BMin, out m.BCur, out m.BMax)
                                  || SysNative.GetMonitorBrightness(m.Handle, out m.BMin, out m.BCur, out m.BMax);
                m.HasContrast = m.HasBrightness && SysNative.GetMonitorContrast(m.Handle, out m.CMin, out m.CCur, out m.CMax);

                if (m.HasBrightness)
                {
                    _ddc.Add(m);
                }
                else
                {
                    SysNative.DestroyPhysicalMonitor(m.Handle);
                    AddUnsupported(device + ":" + i, m.Name, number, primary, friendly.Internal);
                }
            }
        }
    }

    private void AddUnsupported(string device, string? name, int number, bool primary, bool isInternal)
    {
        _unsupported.Add(new MonitorInfo
        {
            Id = "none:" + device,
            Name = string.IsNullOrWhiteSpace(name) ? $"Display {number}" : name,
            Kind = "ddc",
            Primary = primary,
            Supported = false,
            Note = isInternal
                ? "This panel does not report a brightness control."
                : "No DDC/CI response. Turn on DDC/CI in the monitor's on-screen menu (some docks and TVs don't pass it through)."
        });
    }

    /// <summary>GDI device name (\\.\DISPLAY1) to the monitor's EDID name and whether it is a built-in panel.</summary>
    private static Dictionary<string, (string Name, bool Internal)> FriendlyNames()
    {
        var map = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (SysNative.GetDisplayConfigBufferSizes(SysNative.QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0) return map;
            var paths = new SysNative.DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new SysNative.DISPLAYCONFIG_MODE_INFO[modeCount];
            if (SysNative.QueryDisplayConfig(SysNative.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return map;

            for (int i = 0; i < pathCount; i++)
            {
                var source = new SysNative.DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new SysNative.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = SysNative.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<SysNative.DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id
                    }
                };
                if (SysNative.DisplayConfigGetDeviceInfo(ref source) != 0) continue;

                var target = new SysNative.DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new SysNative.DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = SysNative.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<SysNative.DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = paths[i].targetInfo.adapterId,
                        id = paths[i].targetInfo.id
                    }
                };
                if (SysNative.DisplayConfigGetDeviceInfo(ref target) != 0) continue;

                bool isInternal = target.outputTechnology is SysNative.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL
                    or SysNative.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED
                    or SysNative.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED;
                if (!map.ContainsKey(source.viewGdiDeviceName))
                    map[source.viewGdiDeviceName] = (target.monitorFriendlyDeviceName ?? "", isInternal);
            }
        }
        catch
        {
            // Names are cosmetic.
        }
        return map;
    }

    // ---------- WMI ----------

    private static int? ReadWmiBrightness(string instance)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    if (string.Equals(o["InstanceName"] as string, instance, StringComparison.OrdinalIgnoreCase))
                        return Convert.ToInt32(o["CurrentBrightness"] ?? 0);
                }
            }
        }
        catch { }
        return null;
    }

    private static bool SetWmiBrightness(string instance, int percent)
    {
        try
        {
            using var cls = new ManagementClass(@"root\WMI", "WmiMonitorBrightnessMethods", null);
            using var instances = cls.GetInstances();
            foreach (ManagementObject o in instances)
            {
                using (o)
                {
                    if (!string.Equals(o["InstanceName"] as string, instance, StringComparison.OrdinalIgnoreCase)) continue;
                    o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private void DestroyHandles()
    {
        foreach (var m in _ddc)
        {
            try { SysNative.DestroyPhysicalMonitor(m.Handle); } catch { }
        }
        _ddc.Clear();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _worker.Join(3000);
        DestroyHandles();
        _queue.Dispose();
    }
}
