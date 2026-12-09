using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>An audio endpoint that belongs to a Bluetooth device, with the KS filter behind it.</summary>
internal sealed record BtAudioEndpoint(
    string EndpointId,
    string Name,
    string DeviceName,
    string FilterId,
    Guid ContainerId,
    bool IsRender,
    bool IsActive,
    bool HandsFree);

/// <summary>
/// Connects and disconnects Bluetooth audio devices the way ToothTray and "Bluetooth Audio
/// Connector" do: every Bluetooth audio endpoint is backed by a kernel-streaming filter of the
/// Bluetooth audio driver, and that filter accepts KSPROPERTY_ONESHOT_RECONNECT / _DISCONNECT
/// (KSPROPSETID_BtAudio) through IKsControl. This works for disconnected (unplugged) endpoints too
/// and needs no administrator rights.
/// </summary>
internal static class BtAudioControl
{
    private static readonly Guid KsPropSetIdBtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private const uint KsPropertyOneshotReconnect = 0;
    private const uint KsPropertyOneshotDisconnect = 1;
    private const uint KsPropertyTypeGet = 0x00000001;

    private const int EDataFlowAll = 2;
    private const uint DeviceStateActive = 0x1;
    private const uint DeviceStateMaskAll = 0xF;
    private const uint ClsctxAll = 0x17;
    private const uint StgmRead = 0;
    private const ushort VtLpwstr = 31;
    private const ushort VtClsid = 72;

    private static readonly Guid IidDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    private static readonly Guid IidKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");

    // PKEY_Device_FriendlyName, PKEY_DeviceInterface_FriendlyName, PKEY_Device_ContainerId
    private static readonly PropertyKey PkeyDeviceFriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly PropertyKey PkeyInterfaceFriendlyName = new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);
    private static readonly PropertyKey PkeyContainerId = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

    /// <summary>Lists every Bluetooth audio endpoint (any state). Never throws.</summary>
    public static List<BtAudioEndpoint> Enumerate()
    {
        var result = new List<BtAudioEndpoint>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.EnumAudioEndpoints(EDataFlowAll, DeviceStateMaskAll, out collection) != 0 || collection == null)
                return result;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device == null) continue;
                    var endpoint = Describe(device);
                    if (endpoint != null) result.Add(endpoint);
                }
                catch
                {
                    // Skip endpoints that cannot be inspected.
                }
                finally
                {
                    Release(device);
                }
            }
        }
        catch
        {
            // Audio subsystem unavailable.
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
        return result;
    }

    /// <summary>Every audio endpoint with its KS filter (or the step that failed). For the diagnostics view.</summary>
    public static List<object> Diagnose()
    {
        var result = new List<object>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.EnumAudioEndpoints(EDataFlowAll, DeviceStateMaskAll, out collection) != 0 || collection == null)
                return result;
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                IPropertyStore? store = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device == null) continue;
                    device.GetState(out uint state);
                    string name = "";
                    Guid container = Guid.Empty;
                    if (device.OpenPropertyStore(StgmRead, out store) == 0 && store != null)
                    {
                        name = ReadString(store, PkeyDeviceFriendlyName) ?? "";
                        container = ReadGuid(store, PkeyContainerId) ?? Guid.Empty;
                    }
                    string filter = FilterIdOf(device, out string? failure) ?? "";
                    result.Add(new { name, state, container, filter, failure });
                }
                catch (Exception ex)
                {
                    result.Add(new { error = ex.Message });
                }
                finally
                {
                    Release(store);
                    Release(device);
                }
            }
        }
        catch (Exception ex)
        {
            result.Add(new { error = ex.Message });
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }
        return result;
    }

    /// <summary>The device id of the KS filter the endpoint's connector is wired to.</summary>
    private static string? FilterIdOf(IMMDevice device, out string? failure)
    {
        failure = null;
        object? topologyObject = null;
        IConnector? connector = null;
        try
        {
            var iid = IidDeviceTopology;
            int hr = device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out topologyObject);
            if (hr != 0 || topologyObject is not IDeviceTopology topology) { failure = $"topology 0x{hr:X8}"; return null; }
            hr = topology.GetConnector(0, out connector);
            if (hr != 0 || connector == null) { failure = $"connector 0x{hr:X8}"; return null; }
            hr = connector.GetDeviceIdConnectedTo(out string filterId);
            if (hr != 0) { failure = $"connectedTo 0x{hr:X8}"; return null; }
            return filterId;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return null;
        }
        finally
        {
            Release(connector);
            Release(topologyObject);
        }
    }

    private static BtAudioEndpoint? Describe(IMMDevice device)
    {
        device.GetId(out string endpointId);
        device.GetState(out uint state);

        string? filterId = FilterIdOf(device, out _);

        // KS filters of the Bluetooth audio stack live under BTHENUM (A2DP), BTHHFENUM (hands-free)
        // or BTHLEENUM (LE audio).
        if (string.IsNullOrEmpty(filterId) || filterId.IndexOf(@"\\?\bth", StringComparison.OrdinalIgnoreCase) < 0)
            return null;

        string name = "", deviceName = "";
        Guid container = Guid.Empty;
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) == 0 && store != null)
            {
                name = ReadString(store, PkeyDeviceFriendlyName) ?? "";
                deviceName = ReadString(store, PkeyInterfaceFriendlyName) ?? "";
                container = ReadGuid(store, PkeyContainerId) ?? Guid.Empty;
            }
        }
        catch
        {
            // Names are optional.
        }
        finally
        {
            Release(store);
        }

        bool render = endpointId.StartsWith("{0.0.0.", StringComparison.Ordinal);
        bool handsFree = filterId.IndexOf("bthhfenum", StringComparison.OrdinalIgnoreCase) >= 0;
        return new BtAudioEndpoint(endpointId, name, deviceName, filterId, container, render,
            (state & DeviceStateActive) != 0, handsFree);
    }

    /// <summary>
    /// Sends the one-shot reconnect or disconnect request to each KS filter. Returns null when at least
    /// one filter accepted it, otherwise an error.
    /// </summary>
    public static string? Send(IEnumerable<string> filterIds, bool connect)
    {
        var ids = filterIds.Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return "No Bluetooth audio driver found for this device.";

        IMMDeviceEnumerator? enumerator = null;
        int accepted = 0;
        string? lastError = null;
        try
        {
            enumerator = CreateEnumerator();
            foreach (string filterId in ids)
            {
                IMMDevice? filter = null;
                object? controlObject = null;
                try
                {
                    int hr = enumerator.GetDevice(filterId, out filter);
                    if (hr != 0 || filter == null) { lastError = $"Audio driver not found (0x{hr:X8})."; continue; }
                    var iid = IidKsControl;
                    hr = filter.Activate(ref iid, ClsctxAll, IntPtr.Zero, out controlObject);
                    if (hr != 0 || controlObject is not IKsControl control) { lastError = $"Audio driver refused control (0x{hr:X8})."; continue; }

                    var property = new KsProperty
                    {
                        Set = KsPropSetIdBtAudio,
                        Id = connect ? KsPropertyOneshotReconnect : KsPropertyOneshotDisconnect,
                        Flags = KsPropertyTypeGet
                    };
                    hr = control.KsProperty(ref property, (uint)Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _);
                    if (hr == 0) accepted++;
                    else lastError = $"The Bluetooth driver refused the request (0x{hr:X8}).";
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
                finally
                {
                    Release(controlObject);
                    Release(filter);
                }
            }
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }
        finally
        {
            Release(enumerator);
        }
        return accepted > 0 ? null : lastError ?? "The request was not accepted.";
    }

    // ---------- helpers ----------

    private static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out PropVariant value) != 0) return null;
        try
        {
            return value.Vt == VtLpwstr && value.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(value.Pointer) : null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    private static Guid? ReadGuid(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out PropVariant value) != 0) return null;
        try
        {
            return value.Vt == VtClsid && value.Pointer != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(value.Pointer) : null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    private static void Release(object? com)
    {
        try
        {
            if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        }
        catch
        {
            // Already released.
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey
    {
        public readonly Guid FormatId;
        public readonly uint PropertyId;
        public PropertyKey(Guid formatId, uint propertyId) { FormatId = formatId; PropertyId = propertyId; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Vt;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    /// <summary>KSPROPERTY (KSIDENTIFIER): 24 bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    /// <summary>
    /// The enumerator is a per-process singleton that NAudio may already wrap, so create it by CLSID and
    /// only cast to the interface (a cast to a coclass type would fail on NAudio's wrapper).
    /// </summary>
    private static IMMDeviceEnumerator CreateEnumerator() =>
        (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), true)!)!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
        [PreserveSig] int GetSubunitCount(out uint count);
        [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
        [PreserveSig] int GetPartById(uint id, out IntPtr part);
        [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSignalPath(IntPtr from, IntPtr to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IntPtr parts);
    }

    [ComImport, Guid("9c2c4058-23f5-41de-877a-df3af236a09e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetConnectorType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsProperty property, uint propertyLength, IntPtr propertyData, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsMethod(IntPtr method, uint methodLength, IntPtr methodData, uint dataLength, out uint bytesReturned);
        [PreserveSig] int KsEvent(IntPtr ksEvent, uint eventLength, IntPtr eventData, uint dataLength, out uint bytesReturned);
    }
}
