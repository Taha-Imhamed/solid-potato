using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using static MultiKeyDashboard.Modules.Developer.DevNative;

namespace MultiKeyDashboard.Modules.Developer;

internal sealed record PortEntry(string Proto, string LocalAddress, int LocalPort, string RemoteAddress, int RemotePort, string State, int Pid);

/// <summary>TCP and UDP endpoints with their owning process, via GetExtendedTcpTable / GetExtendedUdpTable.</summary>
internal static class PortScanner
{
    private static readonly string[] TcpStates =
    {
        "", "Closed", "Listen", "SynSent", "SynReceived", "Established", "FinWait1", "FinWait2",
        "CloseWait", "Closing", "LastAck", "TimeWait", "DeleteTcb"
    };

    /// <summary>Processes that must never be stopped from here.</summary>
    public static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "MemCompression", "Secure System", "fontdrvhost", "dwm", "LsaIso", "sihost"
    };

    private static int Port(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    public static List<PortEntry> Scan()
    {
        var list = new List<PortEntry>();
        ReadTable<MIB_TCPROW_OWNER_PID>(true, AF_INET, TCP_TABLE_OWNER_PID_ALL, r => list.Add(new PortEntry("TCP",
            new IPAddress(r.LocalAddr).ToString(), Port(r.LocalPort), new IPAddress(r.RemoteAddr).ToString(), Port(r.RemotePort),
            r.State < TcpStates.Length ? TcpStates[r.State] : r.State.ToString(), (int)r.OwningPid)));
        ReadTable<MIB_TCP6ROW_OWNER_PID>(true, AF_INET6, TCP_TABLE_OWNER_PID_ALL, r => list.Add(new PortEntry("TCPv6",
            V6(r.LocalAddr, r.LocalScopeId), Port(r.LocalPort), V6(r.RemoteAddr, r.RemoteScopeId), Port(r.RemotePort),
            r.State < TcpStates.Length ? TcpStates[r.State] : r.State.ToString(), (int)r.OwningPid)));
        ReadTable<MIB_UDPROW_OWNER_PID>(false, AF_INET, UDP_TABLE_OWNER_PID, r => list.Add(new PortEntry("UDP",
            new IPAddress(r.LocalAddr).ToString(), Port(r.LocalPort), "", 0, "", (int)r.OwningPid)));
        ReadTable<MIB_UDP6ROW_OWNER_PID>(false, AF_INET6, UDP_TABLE_OWNER_PID, r => list.Add(new PortEntry("UDPv6",
            V6(r.LocalAddr, r.LocalScopeId), Port(r.LocalPort), "", 0, "", (int)r.OwningPid)));
        return list;
    }

    private static string V6(byte[] bytes, uint scope)
    {
        try { return new IPAddress(bytes, scope).ToString(); }
        catch { return "::"; }
    }

    private static void ReadTable<T>(bool tcp, int af, int tableClass, Action<T> add) where T : struct
    {
        int size = 0;
        int result = tcp ? GetExtendedTcpTable(IntPtr.Zero, ref size, true, af, tableClass, 0)
                         : GetExtendedUdpTable(IntPtr.Zero, ref size, true, af, tableClass, 0);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            size += 4096; // The table can grow between the two calls.
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = tcp ? GetExtendedTcpTable(buffer, ref size, true, af, tableClass, 0)
                             : GetExtendedUdpTable(buffer, ref size, true, af, tableClass, 0);
                if (result == ERROR_INSUFFICIENT_BUFFER) continue;
                if (result != 0) return;
                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf<T>();
                IntPtr row = buffer + 4;
                for (int i = 0; i < count; i++)
                {
                    add(Marshal.PtrToStructure<T>(row));
                    row += rowSize;
                }
                return;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <summary>Name and full path of a process (path may be empty for protected processes when not elevated).</summary>
    public static (string Name, string Path) ProcessInfo(int pid)
    {
        if (pid == 0) return ("System Idle Process", "");
        if (pid == 4) return ("System", "");
        string name = "";
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch
        {
            return ("", "");
        }
        string path = "";
        try
        {
            using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (!handle.IsInvalid)
            {
                var buffer = new char[1024];
                int len = buffer.Length;
                if (QueryFullProcessImageName(handle, 0, buffer, ref len)) path = new string(buffer, 0, len);
            }
        }
        catch
        {
            // Path stays empty.
        }
        return (name, path);
    }
}
