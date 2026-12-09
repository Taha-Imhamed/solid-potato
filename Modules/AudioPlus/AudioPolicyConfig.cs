using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Per-app default audio device ("App volume and device preferences" in Windows Settings), through the
/// undocumented WinRT activation factory "Windows.Media.Internal.AudioPolicyConfig". This is the same
/// approach as EarTrumpet. The factory interface has a different IID before and after Windows 10 21H2
/// but the same layout; both are tried. Methods are called through the vtable, so no WinRT marshalling
/// (removed from .NET 5+) is needed.
/// <para>Windows stores the choice per executable path, so it survives app restarts. Not thread-affine,
/// but only ever used from the mixer's work queue.</para>
/// </summary>
internal sealed class AudioPolicyConfig : IDisposable
{
    private const string ClassName = "Windows.Media.Internal.AudioPolicyConfig";
    private static readonly Guid Iid21H2 = new("ab3d4648-e242-459f-b02f-541c70306324");
    private static readonly Guid IidDownlevel = new("2a59116d-6c4f-45e0-a74f-707e3fef9258");

    private const string MmDevApiToken = @"\\?\SWD#MMDEVAPI#";
    private const string RenderInterfaceSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const string CaptureInterfaceSuffix = "#{2eef81be-33fa-4800-9670-1cd474972c3f}";

    // vtable: IUnknown (3) + IInspectable (3) + 19 methods this app doesn't use
    // (add/remove_CtxVolumeChange ... add/remove_ChatContextChanged), then:
    private const int SlotSetPersisted = 25;
    private const int SlotGetPersisted = 26;
    private const int SlotClearAll = 27;

    public const int FlowRender = 0;  // EDataFlow.eRender
    public const int FlowCapture = 1; // EDataFlow.eCapture
    private const int RoleConsole = 0;
    private const int RoleMultimedia = 1;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetPersistedFn(IntPtr self, uint processId, int flow, int role, IntPtr deviceId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPersistedFn(IntPtr self, uint processId, int flow, int role, out IntPtr deviceId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ClearAllFn(IntPtr self);

    private IntPtr _factory;
    private readonly SetPersistedFn _set;
    private readonly GetPersistedFn _get;
    private readonly ClearAllFn _clear;

    private AudioPolicyConfig(IntPtr factory)
    {
        _factory = factory;
        IntPtr vtable = Marshal.ReadIntPtr(factory);
        _set = Marshal.GetDelegateForFunctionPointer<SetPersistedFn>(Marshal.ReadIntPtr(vtable, SlotSetPersisted * IntPtr.Size));
        _get = Marshal.GetDelegateForFunctionPointer<GetPersistedFn>(Marshal.ReadIntPtr(vtable, SlotGetPersisted * IntPtr.Size));
        _clear = Marshal.GetDelegateForFunctionPointer<ClearAllFn>(Marshal.ReadIntPtr(vtable, SlotClearAll * IntPtr.Size));
    }

    /// <summary>Opens the factory, or returns null with a reason (Windows too old or the API changed).</summary>
    public static AudioPolicyConfig? TryCreate(out string? error)
    {
        error = null;
        try
        {
            _ = RoInitialize(1); // RO_INIT_MULTITHREADED; S_FALSE or RPC_E_CHANGED_MODE are fine.

            int hr = WindowsCreateString(ClassName, (uint)ClassName.Length, out IntPtr className);
            if (hr != 0)
            {
                error = $"Could not prepare the Windows audio policy API (0x{hr:X8}).";
                return null;
            }
            try
            {
                var order = Environment.OSVersion.Version.Build >= 21390
                    ? new[] { Iid21H2, IidDownlevel }
                    : new[] { IidDownlevel, Iid21H2 };
                foreach (var candidate in order)
                {
                    Guid iid = candidate;
                    hr = RoGetActivationFactory(className, ref iid, out IntPtr factory);
                    if (hr == 0 && factory != IntPtr.Zero) return new AudioPolicyConfig(factory);
                }
                error = $"This version of Windows does not offer per-app audio routing (0x{hr:X8}).";
                return null;
            }
            finally
            {
                WindowsDeleteString(className);
            }
        }
        catch (Exception ex)
        {
            error = "Per-app audio routing is not available: " + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Sends a process's sound to a device (MMDevice id), or back to the Windows default when deviceId
    /// is empty. Sets the Console and Multimedia roles, like Windows Settings does.
    /// </summary>
    public string? SetDefaultEndpoint(int processId, string? deviceId, int flow = FlowRender)
    {
        if (_factory == IntPtr.Zero) return "Routing is closed.";
        IntPtr hstring = IntPtr.Zero;
        try
        {
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                string full = PackDeviceId(deviceId, flow);
                int created = WindowsCreateString(full, (uint)full.Length, out hstring);
                if (created != 0) return $"Could not prepare the device id (0x{created:X8}).";
            }
            int hr = _set(_factory, (uint)processId, flow, RoleMultimedia, hstring);
            if (hr == 0) hr = _set(_factory, (uint)processId, flow, RoleConsole, hstring);
            return hr == 0 ? null : $"Windows refused the change (0x{hr:X8}).";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            if (hstring != IntPtr.Zero) WindowsDeleteString(hstring);
        }
    }

    /// <summary>The device a process is pinned to (MMDevice id), or "" for the Windows default.</summary>
    public string GetDefaultEndpoint(int processId, int flow = FlowRender)
    {
        if (_factory == IntPtr.Zero) return "";
        try
        {
            int hr = _get(_factory, (uint)processId, flow, RoleMultimedia, out IntPtr hstring);
            if (hr != 0 || hstring == IntPtr.Zero) return "";
            try
            {
                IntPtr raw = WindowsGetStringRawBuffer(hstring, out uint length);
                return raw == IntPtr.Zero ? "" : UnpackDeviceId(Marshal.PtrToStringUni(raw, (int)length));
            }
            finally
            {
                WindowsDeleteString(hstring);
            }
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Forgets every per-app device choice (also those made in Windows Settings).</summary>
    public string? ClearAll()
    {
        if (_factory == IntPtr.Zero) return "Routing is closed.";
        try
        {
            int hr = _clear(_factory);
            return hr == 0 ? null : $"Windows refused the reset (0x{hr:X8}).";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>"{0.0.0.00000000}.{guid}" -> "\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{guid}#{interface class}".</summary>
    internal static string PackDeviceId(string deviceId, int flow) =>
        deviceId.StartsWith(MmDevApiToken, StringComparison.OrdinalIgnoreCase)
            ? deviceId
            : MmDevApiToken + deviceId + (flow == FlowCapture ? CaptureInterfaceSuffix : RenderInterfaceSuffix);

    internal static string UnpackDeviceId(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith(MmDevApiToken, StringComparison.OrdinalIgnoreCase)) value = value[MmDevApiToken.Length..];
        if (value.EndsWith(RenderInterfaceSuffix, StringComparison.OrdinalIgnoreCase)) value = value[..^RenderInterfaceSuffix.Length];
        else if (value.EndsWith(CaptureInterfaceSuffix, StringComparison.OrdinalIgnoreCase)) value = value[..^CaptureInterfaceSuffix.Length];
        return value;
    }

    public void Dispose()
    {
        if (_factory != IntPtr.Zero)
        {
            Marshal.Release(_factory);
            _factory = IntPtr.Zero;
        }
    }

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}
