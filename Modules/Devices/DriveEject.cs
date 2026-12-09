using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Devices;

internal sealed class RemovableDrive
{
    /// <summary>"E".</summary>
    public string Letter { get; init; } = "";
    public string Label { get; init; } = "";
    public string FileSystem { get; init; } = "";
    public long Total { get; init; }
    public long Free { get; init; }
    public bool Ready { get; init; }
    /// <summary>USB, SD card, 1394 or Removable.</summary>
    public string Bus { get; init; } = "";
    public string Model { get; init; } = "";
    public int DiskNumber { get; init; } = -1;
    /// <summary>Other drive letters on the same disk (ejected together).</summary>
    public List<string> Siblings { get; set; } = new();
    public bool CanEject { get; init; }
}

/// <summary>
/// Removable and USB drives with safe eject. A drive letter maps to its disk with
/// IOCTL_STORAGE_GET_DEVICE_NUMBER; the disk's device instance is found by matching that number over the
/// GUID_DEVINTERFACE_DISK interfaces, and the eject request (CM_Request_Device_EjectW) goes to its parent
/// (the USB mass storage device), like "Safely Remove Hardware". A veto (a program holding files open)
/// is reported with the blocking program's name instead of forcing anything.
/// </summary>
internal static class DriveEject
{
    private static readonly Guid DiskInterface = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
    private static readonly object Gate = new();

    public static List<RemovableDrive> List()
    {
        var result = new List<RemovableDrive>();
        string systemDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")[..1].ToUpperInvariant();
        Dictionary<int, uint>? disks = null;

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                string letter = drive.Name[..1].ToUpperInvariant();
                if (letter == systemDrive) continue;

                var (diskNumber, bus, model) = QueryVolume(letter);
                string busName = bus switch
                {
                    7 => "USB",
                    0xC => "SD card",
                    0xD => "MMC",
                    4 => "FireWire",
                    _ => ""
                };
                // Fixed drives only when they hang off USB/SD (external SSDs); internal disks never.
                if (drive.DriveType == DriveType.Fixed && busName.Length == 0) continue;
                if (busName.Length == 0) busName = "Removable";

                bool canEject = false;
                if (diskNumber >= 0)
                {
                    disks ??= DiskInstances();
                    canEject = disks.ContainsKey(diskNumber);
                }

                bool ready = drive.IsReady;
                result.Add(new RemovableDrive
                {
                    Letter = letter,
                    Label = ready ? SafeLabel(drive) : "",
                    FileSystem = ready ? drive.DriveFormat : "",
                    Total = ready ? drive.TotalSize : 0,
                    Free = ready ? drive.AvailableFreeSpace : 0,
                    Ready = ready,
                    Bus = busName,
                    Model = model,
                    DiskNumber = diskNumber,
                    CanEject = canEject
                });
            }
            catch
            {
                // A drive that vanished while reading it.
            }
        }

        foreach (var d in result)
        {
            if (d.DiskNumber < 0) continue;
            d.Siblings = result.Where(o => o != d && o.DiskNumber == d.DiskNumber).Select(o => o.Letter).ToList();
        }
        return result;
    }

    /// <summary>
    /// Safely removes the disk that holds this drive letter. Blocking: call from a background thread.
    /// Returns null on success or a message that says what is in the way.
    /// </summary>
    public static string? Eject(string letter)
    {
        letter = (letter ?? "").Trim().TrimEnd(':', '\\').ToUpperInvariant();
        if (letter.Length != 1 || letter[0] < 'A' || letter[0] > 'Z') return "Give a drive letter such as E.";

        lock (Gate)
        {
            var (diskNumber, _, _) = QueryVolume(letter);
            if (diskNumber < 0) return $"{letter}: is not a removable drive (or is no longer plugged in).";
            if (!DiskInstances().TryGetValue(diskNumber, out uint diskInst)) return $"Windows has no removable device for {letter}:.";

            // Eject the parent (USB mass storage device) when Windows marks it removable; else the disk itself.
            uint target = diskInst;
            if (CM_Get_Parent(out uint parent, diskInst, 0) == 0 && IsRemovable(parent)) target = parent;
            else if (!IsRemovable(diskInst)) return $"Windows does not allow {letter}: to be ejected (it is not a removable device).";

            var vetoName = new StringBuilder(260);
            int vetoType = 0;
            int cr = -1;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) Thread.Sleep(500);
                vetoName.Clear();
                cr = CM_Request_Device_EjectW(target, out vetoType, vetoName, vetoName.Capacity, 0);
                if (cr == 0 && vetoType == 0) return null;
                // Only a "files still closing" veto is worth retrying.
                if (vetoType != 3) break;
            }
            return VetoMessage(letter, vetoType, vetoName.ToString(), cr);
        }
    }

    private static string VetoMessage(string letter, int vetoType, string vetoName, int cr)
    {
        string who = Path.GetFileName(vetoName.TrimEnd('\\'));
        if (who.Length == 0) who = vetoName;
        string drive = letter + ":";
        return vetoType switch
        {
            3 => $"{drive} is still busy writing. Wait a moment and try again.",
            4 => who.Length > 0 ? $"{drive} is in use by {who}. Close it and try again." : $"{drive} is in use by a program. Close it and try again.",
            5 => who.Length > 0 ? $"{drive} is in use by the {who} service." : $"{drive} is in use by a Windows service.",
            6 => $"{drive} has files open in a program. Close them and try again.",
            7 => who.Length > 0 ? $"{drive} is held by another device ({who})." : $"{drive} is held by another device.",
            8 or 12 => $"A driver refused to release {drive}.",
            10 => $"{drive} cannot be removed now (power).",
            11 => $"Windows needs {drive} and will not remove it.",
            13 => $"Ejecting {drive} needs administrator rights.",
            14 => $"{drive} was already removed.",
            0 when cr == 0 => $"{drive} was ejected.",
            0 => $"Windows could not eject {drive} (CM error {cr}).",
            _ => who.Length > 0 ? $"{drive} could not be ejected: in use by {who}." : $"{drive} could not be ejected (veto {vetoType})."
        };
    }

    // ---------- volume / disk mapping ----------

    /// <summary>Disk number, storage bus type and "Vendor Product" of a drive letter (-1 when unknown).</summary>
    private static (int DiskNumber, int Bus, string Model) QueryVolume(string letter)
    {
        using var handle = OpenDevice(@"\\.\" + letter + ":");
        if (handle.IsInvalid) return (-1, 0, "");
        int disk = DeviceNumber(handle);
        var (bus, model) = Descriptor(handle);
        return (disk, bus, model);
    }

    /// <summary>Disk number -> disk device instance, for every present disk.</summary>
    private static Dictionary<int, uint> DiskInstances()
    {
        var map = new Dictionary<int, uint>();
        Guid guid = DiskInterface;
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return map;
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
            {
                var info = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out int needed, ref info);
                if (needed <= 0) continue;
                IntPtr detail = Marshal.AllocHGlobal(needed);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize is 8 on x64 (DWORD + WCHAR[1] padded).
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, needed, out _, ref info)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? "";
                    using var handle = OpenDevice(path);
                    if (handle.IsInvalid) continue;
                    int number = DeviceNumber(handle);
                    if (number >= 0) map[number] = info.DevInst;
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return map;
    }

    private static bool IsRemovable(uint devInst)
    {
        int size = 4;
        var buffer = new byte[4];
        if (CM_Get_DevNode_Registry_PropertyW(devInst, CM_DRP_CAPABILITIES, out _, buffer, ref size, 0) != 0) return false;
        return (BitConverter.ToUInt32(buffer, 0) & CM_DEVCAP_REMOVABLE) != 0;
    }

    private static SafeFileHandle OpenDevice(string path) =>
        CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

    private static int DeviceNumber(SafeFileHandle handle)
    {
        var buffer = new byte[12];
        if (!DeviceIoControl(handle, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, buffer, buffer.Length, out _, IntPtr.Zero))
            return -1;
        uint deviceType = BitConverter.ToUInt32(buffer, 0);
        return deviceType == FILE_DEVICE_DISK ? BitConverter.ToInt32(buffer, 4) : -1;
    }

    private static (int Bus, string Model) Descriptor(SafeFileHandle handle)
    {
        // STORAGE_PROPERTY_QUERY { StorageDeviceProperty, PropertyStandardQuery, AdditionalParameters[1] }.
        var query = new byte[12];
        var buffer = new byte[1024];
        IntPtr q = Marshal.AllocHGlobal(query.Length);
        try
        {
            Marshal.Copy(query, 0, q, query.Length);
            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, q, query.Length, buffer, buffer.Length, out int returned, IntPtr.Zero) || returned < 32)
                return (0, "");
        }
        finally
        {
            Marshal.FreeHGlobal(q);
        }
        // STORAGE_DEVICE_DESCRIPTOR: VendorIdOffset @12, ProductIdOffset @16, BusType @28.
        int bus = BitConverter.ToInt32(buffer, 28);
        string vendor = AnsiAt(buffer, BitConverter.ToInt32(buffer, 12));
        string product = AnsiAt(buffer, BitConverter.ToInt32(buffer, 16));
        string model = string.Join(" ", new[] { vendor, product }.Where(s => s.Length > 0));
        return (bus, model);
    }

    private static string AnsiAt(byte[] buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length) return "";
        int end = Array.IndexOf(buffer, (byte)0, offset);
        if (end < 0) end = buffer.Length;
        return Encoding.ASCII.GetString(buffer, offset, end - offset).Trim();
    }

    private static string SafeLabel(DriveInfo drive)
    {
        try { return drive.VolumeLabel; }
        catch { return ""; }
    }

    // ---------- native ----------

    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x2D1080;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;
    private const uint FILE_DEVICE_DISK = 7;
    private const uint FILE_SHARE_READ = 1;
    private const uint FILE_SHARE_WRITE = 2;
    private const uint OPEN_EXISTING = 3;
    private const uint DIGCF_PRESENT = 0x2;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private const uint CM_DRP_CAPABILITIES = 0x10;
    private const uint CM_DEVCAP_REMOVABLE = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, int inSize,
        [Out] byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail,
        int detailSize, out int requiredSize, ref SP_DEVINFO_DATA info);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Request_Device_EjectW(uint devInst, out int vetoType, StringBuilder vetoName, int nameLength, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, out uint type, byte[] buffer, ref int length, uint flags);
}
