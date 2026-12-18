using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Read-only detection for the "How do I set this up?" guides: OBS, its WebSocket server, the OBS
/// Virtual Camera, VB-Cable, Discord and webcams. Nothing here changes any setting. Slow parts (disk,
/// registry, Core Audio, a TCP probe) so call it off the UI thread.
/// </summary>
internal static class SetupChecks
{
    /// <summary>The OBS Virtual Camera DirectShow filter (obs-studio win-dshow virtualcam-module).</summary>
    private const string ObsVirtualCamClsid = "{A3FCE0F5-3493-419F-958A-ABA1250EC20B}";
    /// <summary>CLSID_VideoInputDeviceCategory.</summary>
    private const string VideoInputCategory = "{860BB310-5D01-11d0-BD3B-00A0C911CE86}";

    public sealed record WebSocketConfig(bool Found, bool Enabled, int Port, bool AuthRequired, string Password);

    public static bool ObsInstalled(out string path)
    {
        path = "";
        try
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey(@"SOFTWARE\OBS Studio");
                if (key?.GetValue(null) is string dir && File.Exists(Path.Combine(dir, "bin", "64bit", "obs64.exe")))
                {
                    path = Path.Combine(dir, "bin", "64bit", "obs64.exe");
                    return true;
                }
            }
        }
        catch
        {
            // Fall through to the usual folders.
        }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            if (string.IsNullOrEmpty(root)) continue;
            string candidate = Path.Combine(root, "obs-studio", "bin", "64bit", "obs64.exe");
            if (File.Exists(candidate))
            {
                path = candidate;
                return true;
            }
        }
        // Steam and portable installs: OBS keeps its settings folder either way.
        return false;
    }

    public static bool ProcessRunning(string name)
    {
        try
        {
            var list = Process.GetProcessesByName(name);
            foreach (var p in list) p.Dispose();
            return list.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool ObsRunning() => ProcessRunning("obs64") || ProcessRunning("obs32") || ProcessRunning("obs");

    public static bool DiscordRunning() => ProcessRunning("Discord") || ProcessRunning("DiscordPTB") || ProcessRunning("DiscordCanary");

    /// <summary>OBS 28+'s WebSocket server settings (plugin_config\obs-websocket\config.json), read-only.</summary>
    public static WebSocketConfig ReadWebSocketConfig()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "obs-studio", "plugin_config", "obs-websocket", "config.json");
            if (!File.Exists(file)) return new WebSocketConfig(false, false, 4455, false, "");
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            bool enabled = root.TryGetProperty("server_enabled", out var e) && e.ValueKind == JsonValueKind.True;
            int port = root.TryGetProperty("server_port", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 4455;
            bool auth = root.TryGetProperty("auth_required", out var a) && a.ValueKind == JsonValueKind.True;
            string password = root.TryGetProperty("server_password", out var pw) && pw.ValueKind == JsonValueKind.String ? pw.GetString() ?? "" : "";
            return new WebSocketConfig(true, enabled, port, auth, password);
        }
        catch
        {
            return new WebSocketConfig(false, false, 4455, false, "");
        }
    }

    /// <summary>True when something accepts TCP connections on host:port within the timeout.</summary>
    public static bool PortOpen(string host, int port, int timeoutMs = 600)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            return task.Wait(timeoutMs) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>VB-Cable's playback side ("CABLE Input"), not the 16-channel variant.</summary>
    public static (bool Found, string Id, string Name) FindCable()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            (bool, string, string) fallback = (false, "", "");
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    string name = device.FriendlyName ?? "";
                    if (!name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("16ch", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)) return (true, device.ID, name);
                    if (!fallback.Item1) fallback = (true, device.ID, name);
                }
            }
            return fallback;
        }
        catch
        {
            return (false, "", "");
        }
    }

    /// <summary>The OBS Virtual Camera is registered with Windows (OBS 26+ installs it; OBS 30+ registers on first start).</summary>
    public static bool VirtualCamInstalled()
    {
        try
        {
            using (var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{ObsVirtualCamClsid}"))
            {
                if (key != null) return true;
            }
            using var instances = Registry.ClassesRoot.OpenSubKey($@"CLSID\{VideoInputCategory}\Instance");
            if (instances == null) return false;
            foreach (string sub in instances.GetSubKeyNames())
            {
                using var k = instances.OpenSubKey(sub);
                if (k?.GetValue("FriendlyName") is string name && name.Contains("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch
        {
            // Not readable: treat as missing.
        }
        return false;
    }

    /// <summary>Real webcams (virtual cameras such as OBS's own are left out).</summary>
    public static List<string> Webcams()
    {
        var names = new List<string>();
        try
        {
            var task = Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(Windows.Devices.Enumeration.DeviceClass.VideoCapture).AsTask();
            if (!task.Wait(TimeSpan.FromSeconds(4))) return names;
            foreach (var d in task.Result)
            {
                if (!d.IsEnabled || string.IsNullOrWhiteSpace(d.Name)) continue;
                if (d.Name.Contains("OBS Virtual", StringComparison.OrdinalIgnoreCase)) continue;
                if (!names.Contains(d.Name)) names.Add(d.Name);
            }
        }
        catch
        {
            // No camera API: listed as none.
        }
        return names;
    }

    /// <summary>The output devices Discord is playing on right now (to warn when it is CABLE Input: that would loop).</summary>
    /// <summary>
    /// True when one app's sessions show it playing to <paramref name="deviceId"/>. A session there can be
    /// a leftover, so it counts when it is playing now or when that device is the only one the app uses.
    /// </summary>
    public static bool AppOnDevice(List<AppAudioFinder.Session> appSessions, string? deviceId) =>
        deviceId != null && appSessions.Any(s => s.DeviceId == deviceId)
        && (appSessions.Any(s => s.DeviceId == deviceId && s.Active) || appSessions.All(s => s.DeviceId == deviceId));

    public static List<string> DiscordOutputs(List<AppAudioFinder.Session> sessions) =>
        sessions.Where(s => s.Exe.StartsWith("discord", StringComparison.Ordinal)).Select(s => s.DeviceId).Distinct().ToList();
}

/// <summary>Per-user DPAPI encryption for the stored OBS password (crypt32, no extra package).</summary>
internal static class SecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.AudioPlus.Obs");

    public static string Protect(string secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        byte[] data = Encoding.UTF8.GetBytes(secret);
        try
        {
            return Convert.ToBase64String(Crypt(data, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    public static string Unprotect(string blob)
    {
        if (string.IsNullOrEmpty(blob)) return "";
        try
        {
            byte[] plain = Crypt(Convert.FromBase64String(blob), protect: false);
            string s = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return s;
        }
        catch
        {
            return ""; // Another user or machine: ask again.
        }
    }

    private static byte[] Crypt(byte[] input, bool protect)
    {
        var inBlob = new DataBlob();
        var entropy = new DataBlob();
        var outBlob = new DataBlob();
        var inHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            inBlob.Size = input.Length;
            inBlob.Data = inHandle.AddrOfPinnedObject();
            entropy.Size = Entropy.Length;
            entropy.Data = entHandle.AddrOfPinnedObject();
            const int UiForbidden = 0x1;
            bool ok = protect
                ? CryptProtectData(ref inBlob, "MultiKey OBS", ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref outBlob);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            var result = new byte[outBlob.Size];
            Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
            return result;
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
            if (outBlob.Data != IntPtr.Zero)
            {
                ZeroOut(outBlob.Data, outBlob.Size);
                LocalFree(outBlob.Data);
            }
        }
    }

    private static void ZeroOut(IntPtr p, int size)
    {
        for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);
}
