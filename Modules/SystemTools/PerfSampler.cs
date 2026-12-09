using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.SystemTools;

/// <summary>One reading of the live counters.</summary>
internal sealed class PerfSnapshot
{
    public double Cpu { get; set; }
    public double[] Cores { get; set; } = Array.Empty<double>();
    public double CpuGhz { get; set; }
    public double Gpu { get; set; }
    public double GpuDedicatedBytes { get; set; }
    public ulong RamUsed { get; set; }
    public ulong RamTotal { get; set; }
    public double NetDown { get; set; }
    public double NetUp { get; set; }
    public string NetName { get; set; } = "";
    public double DiskRead { get; set; }
    public double DiskWrite { get; set; }
    public double DiskActive { get; set; }
}

/// <summary>
/// Live CPU/GPU/disk counters through PDH (English counter names, so it works on any Windows language),
/// memory through GlobalMemoryStatusEx and network throughput from NetworkInterface byte counters.
/// Not thread-safe: the module calls it from its single sampling thread.
/// </summary>
internal sealed class PerfSampler : IDisposable
{
    private IntPtr _query;
    private IntPtr _cpuTotal;
    private IntPtr _cpuCores;
    private IntPtr _cpuPerf;
    private IntPtr _gpuEngines;
    private IntPtr _gpuMemory;
    private IntPtr _diskRead;
    private IntPtr _diskWrite;
    private IntPtr _diskIdle;
    private IntPtr _buffer = IntPtr.Zero;
    private int _bufferSize;

    private long _lastNetRx = -1;
    private long _lastNetTx = -1;
    private readonly Stopwatch _netClock = new();
    private string _netName = "";

    public string CpuName { get; }
    public double CpuBaseMhz { get; }
    public int LogicalCores { get; } = Environment.ProcessorCount;

    public PerfSampler()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            CpuName = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Processor";
            CpuBaseMhz = Convert.ToDouble(key?.GetValue("~MHz") ?? 0);
        }
        catch
        {
            CpuName = "Processor";
        }

        if (SysNative.PdhOpenQuery(null, IntPtr.Zero, out _query) != 0)
        {
            _query = IntPtr.Zero;
            return;
        }

        _cpuTotal = Add(@"\Processor Information(_Total)\% Processor Utility") ?? Add(@"\Processor(_Total)\% Processor Time") ?? IntPtr.Zero;
        _cpuCores = Add(@"\Processor Information(*)\% Processor Utility") ?? Add(@"\Processor(*)\% Processor Time") ?? IntPtr.Zero;
        _cpuPerf = Add(@"\Processor Information(_Total)\% Processor Performance") ?? IntPtr.Zero;
        _gpuEngines = Add(@"\GPU Engine(*)\Utilization Percentage") ?? IntPtr.Zero;
        _gpuMemory = Add(@"\GPU Adapter Memory(*)\Dedicated Usage") ?? IntPtr.Zero;
        _diskRead = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec") ?? IntPtr.Zero;
        _diskWrite = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec") ?? IntPtr.Zero;
        _diskIdle = Add(@"\PhysicalDisk(_Total)\% Idle Time") ?? IntPtr.Zero;
        SysNative.PdhCollectQueryData(_query); // Rate counters need a first sample.
    }

    private IntPtr? Add(string path) =>
        SysNative.PdhAddEnglishCounter(_query, path, IntPtr.Zero, out IntPtr counter) == 0 ? counter : null;

    public PerfSnapshot Sample()
    {
        var snap = new PerfSnapshot();
        if (_query != IntPtr.Zero && SysNative.PdhCollectQueryData(_query) == 0)
        {
            snap.Cpu = Clamp(Single(_cpuTotal));
            snap.Cores = ReadCores();
            double perf = Single(_cpuPerf);
            if (perf > 0 && CpuBaseMhz > 0) snap.CpuGhz = Math.Round(CpuBaseMhz * perf / 100.0 / 1000.0, 2);
            snap.Gpu = Clamp(ReadGpu());
            snap.GpuDedicatedBytes = ReadArray(_gpuMemory).Select(i => i.Value).DefaultIfEmpty(0).Max();
            snap.DiskRead = Math.Max(0, Single(_diskRead));
            snap.DiskWrite = Math.Max(0, Single(_diskWrite));
            snap.DiskActive = _diskIdle != IntPtr.Zero ? Clamp(100 - Single(_diskIdle)) : 0;
        }

        var mem = new SysNative.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<SysNative.MEMORYSTATUSEX>() };
        if (SysNative.GlobalMemoryStatusEx(ref mem))
        {
            snap.RamTotal = mem.ullTotalPhys;
            snap.RamUsed = mem.ullTotalPhys - mem.ullAvailPhys;
        }

        SampleNetwork(snap);
        return snap;
    }

    private static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 100) : 0;

    private double Single(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return 0;
        if (SysNative.PdhGetFormattedCounterValue(counter, SysNative.PDH_FMT_DOUBLE | SysNative.PDH_FMT_NOCAP100, out _, out var value) != 0) return 0;
        return value.CStatus is SysNative.PDH_CSTATUS_VALID_DATA or SysNative.PDH_CSTATUS_NEW_DATA ? value.DoubleValue : 0;
    }

    private double[] ReadCores()
    {
        // Instances are "group,index" plus "_Total" and "group,_Total" rollups.
        return ReadArray(_cpuCores)
            .Where(i => !i.Name.Contains("_Total", StringComparison.OrdinalIgnoreCase))
            .Select(i =>
            {
                var parts = i.Name.Split(',');
                int group = parts.Length == 2 && int.TryParse(parts[0], out int g) ? g : 0;
                int index = int.TryParse(parts[^1], out int x) ? x : 0;
                return (Order: group * 1000 + index, i.Value);
            })
            .OrderBy(i => i.Order)
            .Select(i => Math.Round(Clamp(i.Value), 1))
            .ToArray();
    }

    /// <summary>Task Manager's GPU %: sum each engine's utilisation over all processes, then take the busiest engine.</summary>
    private double ReadGpu()
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in ReadArray(_gpuEngines))
        {
            // pid_1234_luid_0x00000000_0x0000D1B8_phys_0_eng_3_engtype_3D
            int at = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            string key = at >= 0 ? name[at..] : name;
            engines[key] = engines.TryGetValue(key, out double sum) ? sum + value : value;
        }
        return engines.Count == 0 ? 0 : engines.Values.Max();
    }

    private List<(string Name, double Value)> ReadArray(IntPtr counter)
    {
        var result = new List<(string, double)>();
        if (counter == IntPtr.Zero) return result;

        uint size = 0;
        int status = SysNative.PdhGetFormattedCounterArray(counter, SysNative.PDH_FMT_DOUBLE | SysNative.PDH_FMT_NOCAP100, ref size, out uint count, IntPtr.Zero);
        if (status != SysNative.PDH_MORE_DATA || size == 0) return result;

        if (_bufferSize < size)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _bufferSize = (int)size * 2;
            _buffer = Marshal.AllocHGlobal(_bufferSize);
        }
        size = (uint)_bufferSize;
        if (SysNative.PdhGetFormattedCounterArray(counter, SysNative.PDH_FMT_DOUBLE | SysNative.PDH_FMT_NOCAP100, ref size, out count, _buffer) != 0) return result;

        // PDH_FMT_COUNTERVALUE_ITEM_W: { LPWSTR szName; PDH_FMT_COUNTERVALUE { DWORD CStatus; (pad); double } } = 24 bytes on x64.
        int itemSize = IntPtr.Size + 16;
        for (int i = 0; i < count; i++)
        {
            IntPtr item = _buffer + i * itemSize;
            string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
            int cstatus = Marshal.ReadInt32(item, IntPtr.Size);
            if (cstatus != SysNative.PDH_CSTATUS_VALID_DATA && cstatus != SysNative.PDH_CSTATUS_NEW_DATA) continue;
            double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, IntPtr.Size + 8));
            if (double.IsFinite(value)) result.Add((name, value));
        }
        return result;
    }

    private void SampleNetwork(PerfSnapshot snap)
    {
        try
        {
            long rx = 0, tx = 0;
            long best = -1;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
                // Name the adapter that has a gateway and carries the most traffic.
                long total = stats.BytesReceived + stats.BytesSent;
                bool hasGateway = nic.GetIPProperties().GatewayAddresses.Count > 0;
                if (hasGateway && total > best)
                {
                    best = total;
                    _netName = nic.Name;
                }
            }

            double seconds = _netClock.Elapsed.TotalSeconds;
            if (_lastNetRx >= 0 && seconds > 0.05)
            {
                snap.NetDown = Math.Max(0, (rx - _lastNetRx) / seconds);
                snap.NetUp = Math.Max(0, (tx - _lastNetTx) / seconds);
            }
            _lastNetRx = rx;
            _lastNetTx = tx;
            _netClock.Restart();
            snap.NetName = _netName;
        }
        catch
        {
            // Adapters can disappear mid-enumeration; skip this sample.
        }
    }

    /// <summary>Fixed and removable drives that are ready.</summary>
    public static List<object> ReadDrives()
    {
        var list = new List<object>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                list.Add(new
                {
                    name = drive.Name.TrimEnd('\\'),
                    label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? (drive.DriveType == DriveType.Removable ? "Removable" : "Local Disk")
                        : drive.VolumeLabel,
                    format = drive.DriveFormat,
                    removable = drive.DriveType == DriveType.Removable,
                    total = drive.TotalSize,
                    free = drive.TotalFreeSpace
                });
            }
            catch
            {
                // Drive vanished or is locked (BitLocker): skip it.
            }
        }
        return list;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) SysNative.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }
}
