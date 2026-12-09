using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Devices.Enumeration.Pnp;
using Windows.Gaming.Input;
using Windows.Storage.Streams;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>A paired Bluetooth device as shown on the page.</summary>
internal sealed class BtDeviceState
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public bool IsLe { get; init; }
    public bool Connected { get; set; }
    public string Kind { get; set; } = "other";
    public Guid ContainerId { get; set; }
    public string Address { get; set; } = "";
    public int? Battery { get; set; }
    public string? BatterySource { get; set; }
    public bool HasAudio { get; set; }
    public bool KindResolved { get; set; }
    public DateTime LastGattRead { get; set; } = DateTime.MinValue;
}

/// <summary>A game controller that reports a battery (Windows.Gaming.Input).</summary>
internal sealed record ControllerBattery(string Id, string Name, int Percent, bool Charging);

/// <summary>
/// Paired Bluetooth devices (Classic + LE) kept up to date with DeviceWatchers, plus battery
/// levels from the PnP battery property, the GATT Battery Service and game controllers.
/// </summary>
internal sealed class BluetoothManager : IDisposable
{
    /// <summary>DEVPKEY_Bluetooth_Battery (a byte, 0-100), set by the hands-free / LE HID stacks.</summary>
    public const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    private const string IsConnectedKey = "System.Devices.Aep.IsConnected";
    private const string ContainerKey = "System.Devices.Aep.ContainerId";
    private const string AddressKey = "System.Devices.Aep.DeviceAddress";
    private static readonly string[] AepProperties = { IsConnectedKey, ContainerKey, AddressKey };

    private readonly object _lock = new();
    private readonly Dictionary<string, BtDeviceState> _devices = new(StringComparer.OrdinalIgnoreCase);
    private DeviceWatcher? _classicWatcher;
    private DeviceWatcher? _leWatcher;
    private List<BtAudioEndpoint> _audioEndpoints = new();
    private List<ControllerBattery> _controllers = new();
    private volatile bool _disposed;
    private int _enumerationsDone;
    private EventHandler<RawGameController>? _controllerHandler;

    /// <summary>The list or a device's state changed.</summary>
    public event Action? Changed;

    /// <summary>A device connected (true) or disconnected (false).</summary>
    public event Action<BtDeviceState, bool>? ConnectionChanged;

    public bool Ready => _enumerationsDone >= 2;
    public string? Error { get; private set; }

    public void Start()
    {
        try
        {
            _classicWatcher = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                AepProperties, DeviceInformationKind.AssociationEndpoint);
            _leWatcher = DeviceInformation.CreateWatcher(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                AepProperties, DeviceInformationKind.AssociationEndpoint);

            foreach (var (watcher, le) in new[] { (_classicWatcher, false), (_leWatcher, true) })
            {
                watcher.Added += (_, info) => OnAdded(info, le);
                watcher.Updated += (_, update) => OnUpdated(update);
                watcher.Removed += (_, update) => OnRemoved(update.Id);
                watcher.EnumerationCompleted += (_, _) =>
                {
                    Interlocked.Increment(ref _enumerationsDone);
                    RaiseChanged();
                };
                watcher.Start();
            }
        }
        catch (Exception ex)
        {
            Error = "Bluetooth is not available: " + ex.Message;
            _enumerationsDone = 2;
            RaiseChanged();
        }

        try
        {
            _controllerHandler = (_, _) => RefreshControllers();
            RawGameController.RawGameControllerAdded += _controllerHandler;
            RawGameController.RawGameControllerRemoved += _controllerHandler;
            RefreshControllers();
        }
        catch
        {
            // Windows.Gaming.Input unavailable (Windows N without the media pack, ...).
        }

        RefreshAudioEndpoints();
    }

    public List<BtDeviceState> Snapshot()
    {
        lock (_lock)
        {
            // Dual-mode devices can appear in both lists: keep the Classic entry.
            var classicAddresses = _devices.Values.Where(d => !d.IsLe && d.Address.Length > 0)
                .Select(d => d.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _devices.Values
                .Where(d => !(d.IsLe && classicAddresses.Contains(d.Address)))
                .OrderByDescending(d => d.Connected)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    public List<ControllerBattery> Controllers
    {
        get { lock (_lock) return _controllers.ToList(); }
    }

    public BtDeviceState? Find(string idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        lock (_lock)
        {
            if (_devices.TryGetValue(idOrName, out var byId)) return byId;
            return _devices.Values.FirstOrDefault(d => d.Name.Equals(idOrName.Trim(), StringComparison.CurrentCultureIgnoreCase));
        }
    }

    // ---------- watcher events ----------

    private void OnAdded(DeviceInformation info, bool le)
    {
        if (_disposed) return;
        var device = new BtDeviceState
        {
            Id = info.Id,
            Name = string.IsNullOrWhiteSpace(info.Name) ? "Unnamed device" : info.Name,
            IsLe = le,
            Connected = GetBool(info.Properties, IsConnectedKey),
            ContainerId = GetGuid(info.Properties, ContainerKey),
            Address = GetString(info.Properties, AddressKey)
        };
        device.Kind = KindFromName(device.Name, le);
        lock (_lock)
        {
            _devices[info.Id] = device;
            device.HasAudio = MatchEndpoints(device, _audioEndpoints).Count > 0;
        }
        RaiseChanged();
        _ = ResolveKindAsync(device);
    }

    private void OnUpdated(DeviceInformationUpdate update)
    {
        if (_disposed) return;
        BtDeviceState? device;
        bool? connectedNow = null;
        lock (_lock)
        {
            if (!_devices.TryGetValue(update.Id, out device)) return;
            if (update.Properties.ContainsKey(IsConnectedKey))
            {
                bool connected = GetBool(update.Properties, IsConnectedKey);
                if (connected != device.Connected)
                {
                    device.Connected = connected;
                    connectedNow = connected;
                }
            }
            if (update.Properties.TryGetValue("System.ItemNameDisplay", out var name) && name is string s && s.Length > 0)
                device.Name = s;
        }
        if (connectedNow.HasValue)
        {
            if (!connectedNow.Value && device.BatterySource == "gatt") device.Battery = null;
            ConnectionChanged?.Invoke(device, connectedNow.Value);
        }
        RaiseChanged();
    }

    private void OnRemoved(string id)
    {
        if (_disposed) return;
        lock (_lock) _devices.Remove(id);
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Reads the class of device (Classic) or appearance (LE) to pick an icon.</summary>
    private async Task ResolveKindAsync(BtDeviceState device)
    {
        try
        {
            string? kind = null;
            if (!device.IsLe)
            {
                using var classic = await BluetoothDevice.FromIdAsync(device.Id).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                if (classic != null)
                {
                    kind = KindFromClassOfDevice(classic.ClassOfDevice.RawValue);
                    if (device.Address.Length == 0) device.Address = FormatAddress(classic.BluetoothAddress);
                }
            }
            else
            {
                using var le = await BluetoothLEDevice.FromIdAsync(device.Id).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                if (le != null)
                {
                    kind = KindFromAppearance(le.Appearance?.RawValue ?? 0);
                    if (device.Address.Length == 0) device.Address = FormatAddress(le.BluetoothAddress);
                }
            }
            if (kind != null && kind != "other") device.Kind = kind;
            device.KindResolved = true;
            RaiseChanged();
        }
        catch
        {
            // Keep the name-based guess.
        }
    }

    // ---------- audio endpoints ----------

    /// <summary>Re-reads the Bluetooth audio endpoints (cheap; any thread).</summary>
    public List<BtAudioEndpoint> RefreshAudioEndpoints()
    {
        var endpoints = BtAudioControl.Enumerate();
        bool changed = false;
        lock (_lock)
        {
            _audioEndpoints = endpoints;
            foreach (var device in _devices.Values)
            {
                bool hasAudio = MatchEndpoints(device, endpoints).Count > 0;
                changed |= hasAudio != device.HasAudio;
                device.HasAudio = hasAudio;
                if (hasAudio && device.Kind == "other") device.Kind = "headset";
            }
        }
        if (changed) RaiseChanged();
        return endpoints;
    }

    /// <summary>The audio endpoints of one device: by container id, else by name.</summary>
    public static List<BtAudioEndpoint> MatchEndpoints(BtDeviceState device, List<BtAudioEndpoint> endpoints)
    {
        if (device.ContainerId != Guid.Empty)
        {
            var byContainer = endpoints.Where(e => e.ContainerId == device.ContainerId).ToList();
            if (byContainer.Count > 0) return byContainer;
        }
        string name = device.Name.Trim();
        if (name.Length == 0) return new List<BtAudioEndpoint>();
        return endpoints.Where(e =>
                e.DeviceName.Equals(name, StringComparison.CurrentCultureIgnoreCase) ||
                e.Name.Contains("(" + name + ")", StringComparison.CurrentCultureIgnoreCase))
            .ToList();
    }

    public List<BtAudioEndpoint> EndpointsFor(BtDeviceState device)
    {
        lock (_lock) return MatchEndpoints(device, _audioEndpoints);
    }

    // ---------- batteries ----------

    /// <summary>Re-reads battery levels. GATT reads only for connected LE devices, at most every 5 minutes.</summary>
    public async Task RefreshBatteriesAsync(bool forceGatt = false)
    {
        foreach (var device in Snapshot())
        {
            if (_disposed) return;
            int? level = null;
            string? source = null;
            try
            {
                level = await ReadPnpBatteryAsync(device.ContainerId);
                if (level.HasValue) source = "pnp";
            }
            catch
            {
                // Property not available.
            }

            if (!level.HasValue && device.IsLe && device.Connected &&
                (forceGatt || DateTime.UtcNow - device.LastGattRead > TimeSpan.FromMinutes(5)))
            {
                device.LastGattRead = DateTime.UtcNow;
                level = await ReadGattBatteryAsync(device.Id);
                if (level.HasValue) source = "gatt";
            }
            else if (!level.HasValue && device.BatterySource == "gatt" && device.Connected)
            {
                // Keep the last GATT reading between polls.
                level = device.Battery;
                source = "gatt";
            }

            if (level != device.Battery || source != device.BatterySource)
            {
                device.Battery = level;
                device.BatterySource = source;
            }
        }
        RefreshControllers(raise: false);
        RaiseChanged();
    }

    /// <summary>Highest battery value among the device nodes of a container (the hands-free child often holds it).</summary>
    public static async Task<int?> ReadPnpBatteryAsync(Guid container)
    {
        if (container == Guid.Empty) return null;
        string aqs = $"System.Devices.ContainerId:=\"{{{container}}}\"";
        var nodes = await PnpObject.FindAllAsync(PnpObjectType.Device, new[] { BatteryKey }, aqs)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(8));
        int? best = null;
        foreach (var node in nodes)
        {
            if (node.Properties.TryGetValue(BatteryKey, out object? value) && value != null)
            {
                try
                {
                    int level = Convert.ToInt32(value);
                    if (level is >= 0 and <= 100) best = Math.Max(best ?? 0, level);
                }
                catch
                {
                    // Unexpected type.
                }
            }
        }
        return best;
    }

    /// <summary>Reads the GATT Battery Level characteristic (0x180F / 0x2A19) with a timeout. Never pairs.</summary>
    private static async Task<int?> ReadGattBatteryAsync(string id)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        GattDeviceServicesResult? services = null;
        try
        {
            using var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(cts.Token);
            if (device == null) return null;
            services = await device.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached).AsTask(cts.Token);
            if (services.Status != GattCommunicationStatus.Success) return null;
            foreach (var service in services.Services)
            {
                var characteristics = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel,
                    BluetoothCacheMode.Uncached).AsTask(cts.Token);
                if (characteristics.Status != GattCommunicationStatus.Success) continue;
                foreach (var characteristic in characteristics.Characteristics)
                {
                    var read = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(cts.Token);
                    if (read.Status != GattCommunicationStatus.Success || read.Value == null || read.Value.Length < 1) continue;
                    using var reader = DataReader.FromBuffer(read.Value);
                    int level = reader.ReadByte();
                    if (level <= 100) return level;
                }
            }
        }
        catch
        {
            // Timed out, access denied or out of range.
        }
        finally
        {
            if (services != null)
            {
                foreach (var service in services.Services)
                {
                    try { service.Dispose(); } catch { }
                }
            }
        }
        return null;
    }

    private void RefreshControllers(bool raise = true)
    {
        var list = new List<ControllerBattery>();
        try
        {
            foreach (var controller in RawGameController.RawGameControllers)
            {
                var report = controller.TryGetBatteryReport();
                if (report == null) continue;
                int? full = report.FullChargeCapacityInMilliwattHours;
                int? remaining = report.RemainingCapacityInMilliwattHours;
                if (full is not > 0 || remaining is null) continue; // Wired or no battery information.
                int percent = (int)Math.Clamp(Math.Round(remaining.Value * 100.0 / full.Value), 0, 100);
                string name = string.IsNullOrWhiteSpace(controller.DisplayName) ? "Game controller" : controller.DisplayName;
                list.Add(new ControllerBattery(controller.NonRoamableId, name, percent,
                    report.Status == Windows.System.Power.BatteryStatus.Charging));
            }
        }
        catch
        {
            // Gaming input unavailable.
        }
        lock (_lock) _controllers = list;
        if (raise) RaiseChanged();
    }

    // ---------- kinds ----------

    /// <summary>Major/minor class of device (Bluetooth assigned numbers) to a UI kind.</summary>
    public static string KindFromClassOfDevice(uint raw)
    {
        uint major = (raw >> 8) & 0x1F;
        uint minor = (raw >> 2) & 0x3F;
        switch (major)
        {
            case 1: return "computer";
            case 2: return "phone";
            case 4: // Audio/video
                return minor switch
                {
                    1 or 2 or 6 => "headset", // wearable headset, hands-free, headphones
                    5 or 7 or 8 => "speaker", // loudspeaker, portable audio, car audio
                    _ => "headset"
                };
            case 5: // Peripheral
                if ((minor & 0x0F) is 1 or 2) return "controller"; // joystick, gamepad
                if ((minor & 0x30) == 0x10) return "keyboard";
                if ((minor & 0x30) == 0x20) return "mouse";
                if ((minor & 0x30) == 0x30) return "keyboard";
                return "other";
            case 6: return "other"; // imaging
            case 7: return "watch";
            default: return "other";
        }
    }

    /// <summary>GAP appearance (category = value >> 6) to a UI kind.</summary>
    public static string KindFromAppearance(ushort raw)
    {
        int category = raw >> 6;
        int sub = raw & 0x3F;
        return category switch
        {
            0x01 => "phone",
            0x02 => "computer",
            0x03 => "watch",
            0x0F => sub switch { 1 => "keyboard", 2 => "mouse", 3 or 4 => "controller", _ => "other" },
            0x21 or 0x25 => "headset", // audio sink, wearable audio device
            0x22 => "speaker",
            _ => "other"
        };
    }

    public static string KindFromName(string name, bool le)
    {
        string n = name.ToLowerInvariant();
        if (ContainsAny(n, "controller", "xbox", "gamepad", "dualsense", "dualshock", "joy-con", "8bitdo")) return "controller";
        if (ContainsAny(n, "mouse", "mx master", "mx anywhere", "trackpad")) return "mouse";
        if (ContainsAny(n, "keyboard", "keys", "k380", "mx keys")) return "keyboard";
        if (ContainsAny(n, "buds", "headset", "headphone", "airpods", "earbuds", "wh-", "wf-", "jabra", "bose", "phonestop", "sony", "beats")) return "headset";
        if (ContainsAny(n, "speaker", "soundbar", "jbl", "boom")) return "speaker";
        if (ContainsAny(n, "iphone", "galaxy", "pixel", "phone")) return "phone";
        if (ContainsAny(n, "watch", "band")) return "watch";
        return "other";
    }

    private static bool ContainsAny(string text, params string[] words) => words.Any(text.Contains);

    // ---------- property helpers ----------

    private static bool GetBool(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var value) && value is bool b && b;

    private static Guid GetGuid(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var value) && value is Guid g ? g : Guid.Empty;

    private static string GetString(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var value) && value is string s ? s.ToUpperInvariant() : "";

    private static string FormatAddress(ulong address)
    {
        string hex = address.ToString("X12");
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (_controllerHandler != null)
            {
                RawGameController.RawGameControllerAdded -= _controllerHandler;
                RawGameController.RawGameControllerRemoved -= _controllerHandler;
            }
        }
        catch
        {
            // Gaming input unavailable.
        }
        foreach (var watcher in new[] { _classicWatcher, _leWatcher })
        {
            try
            {
                if (watcher != null && watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
            }
            catch
            {
                // Already stopped.
            }
        }
    }
}
