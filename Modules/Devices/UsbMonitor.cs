using Timer = System.Threading.Timer;
using System.Text.RegularExpressions;
using Windows.Devices.Enumeration;
using Windows.Devices.Enumeration.Pnp;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>A connected USB device (one row per physical device, composite children folded in).</summary>
internal sealed class UsbDeviceState
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Kind { get; set; } = "usb";
    public string VidPid { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public Guid ContainerId { get; set; }
    public bool BuiltIn { get; set; }
}

/// <summary>
/// Watches USB device nodes with a DeviceWatcher. Raises a debounced alert when physical
/// devices are plugged in or removed (composite interfaces and hub re-enumeration are folded).
/// </summary>
internal sealed partial class UsbMonitor : IDisposable
{
    private const string ContainerKey = "System.Devices.ContainerId";
    private const string PresentKey = "System.Devices.Present";
    private const string ClassKey = "{a45c254e-df1c-4efd-8020-67d146a850e0} 9";      // DEVPKEY_Device_Class
    private const string ManufacturerKey = "{a45c254e-df1c-4efd-8020-67d146a850e0} 13"; // DEVPKEY_Device_Manufacturer
    private const string LocalMachineKey = "{8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c} 4";  // DEVPKEY_Device_InLocalMachineContainer
    private static readonly string[] Properties = { ContainerKey, PresentKey, ClassKey, ManufacturerKey, LocalMachineKey };

    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "USB Composite Device", "USB Input Device", "USB Device", "Unknown USB Device", "USB Mass Storage Device",
        "USB Serial Device", "USB Audio Device", "USB Video Device", "HID-compliant device"
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, UsbDeviceState> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, string> _containerNames = new();
    private readonly List<(UsbDeviceState Device, bool Added)> _pending = new();
    private DeviceWatcher? _watcher;
    private Timer? _debounce;
    private volatile bool _ready;
    private volatile bool _disposed;

    /// <summary>The list changed.</summary>
    public event Action? Changed;

    /// <summary>Debounced: devices plugged in (true) or removed (false).</summary>
    public event Action<List<(UsbDeviceState Device, bool Added)>>? Alert;

    public bool Ready => _ready;
    public string? Error { get; private set; }

    public void Start()
    {
        try
        {
            // Present device nodes; USB ones are picked in code (AQS prefix matching is unreliable across builds).
            string aqs = "System.Devices.Present:=System.StructuredQueryType.Boolean#True";
            _watcher = DeviceInformation.CreateWatcher(aqs, Properties, DeviceInformationKind.Device);
            _watcher.Added += (_, info) => OnAdded(info);
            _watcher.Updated += (_, update) => OnUpdated(update);
            _watcher.Removed += (_, update) => OnRemoved(update.Id);
            _watcher.EnumerationCompleted += (_, _) =>
            {
                _ready = true;
                RaiseChanged();
            };
            _watcher.Start();
        }
        catch (Exception ex)
        {
            Error = "Could not watch USB devices: " + ex.Message;
            _ready = true;
            RaiseChanged();
        }
    }

    public List<UsbDeviceState> Snapshot()
    {
        lock (_lock)
        {
            return _devices.Values
                .OrderBy(d => d.BuiltIn)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Top-level USB devices only: no composite interfaces (&amp;MI_xx), no root hubs or hubs.</summary>
    public static bool IsInteresting(string id, string className, string name)
    {
        if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return false;
        if (id.Contains("&MI_", StringComparison.OrdinalIgnoreCase)) return false;
        if (id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase)) return false;
        if (className.Equals("USB", StringComparison.OrdinalIgnoreCase) && name.Contains("Hub", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private void OnAdded(DeviceInformation info)
    {
        if (_disposed) return;
        string className = GetString(info.Properties, ClassKey);
        if (!IsInteresting(info.Id, className, info.Name)) return;
        if (info.Properties.TryGetValue(PresentKey, out var present) && present is bool p && !p) return;

        var device = new UsbDeviceState
        {
            Id = info.Id,
            DeviceName = info.Name,
            Name = info.Name,
            ClassName = className,
            Manufacturer = GetString(info.Properties, ManufacturerKey),
            ContainerId = info.Properties.TryGetValue(ContainerKey, out var c) && c is Guid g ? g : Guid.Empty,
            BuiltIn = info.Properties.TryGetValue(LocalMachineKey, out var lm) && lm is bool b && b,
            VidPid = VidPidText(info.Id)
        };
        device.Kind = KindFromClass(className, device.Name);

        bool isNew;
        lock (_lock)
        {
            isNew = !_devices.ContainsKey(device.Id);
            _devices[device.Id] = device;
        }
        if (isNew && _ready) Queue(device, true);
        RaiseChanged();
        _ = EnrichAsync(device);
    }

    private void OnUpdated(DeviceInformationUpdate update)
    {
        if (_disposed) return;
        if (!update.Id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) return;
        if (update.Properties.TryGetValue(PresentKey, out var present) && present is bool p && !p) OnRemoved(update.Id);
    }

    private void OnRemoved(string id)
    {
        if (_disposed) return;
        UsbDeviceState? device;
        lock (_lock)
        {
            if (!_devices.Remove(id, out device)) return;
        }
        if (_ready) Queue(device, false);
        RaiseChanged();
    }

    /// <summary>Better name and icon from the device container (product string, child classes).</summary>
    private async Task EnrichAsync(UsbDeviceState device)
    {
        try
        {
            if (device.ContainerId == Guid.Empty) return;
            var nodes = await PnpObject.FindAllAsync(PnpObjectType.Device, new[] { ClassKey },
                $"System.Devices.ContainerId:=\"{{{device.ContainerId}}}\"").AsTask().WaitAsync(TimeSpan.FromSeconds(8));
            var classes = nodes
                .Where(n => !device.BuiltIn || n.Id.StartsWith(device.Id, StringComparison.OrdinalIgnoreCase) || IsChildOf(n.Id, device.Id))
                .Select(n => n.Properties.TryGetValue(ClassKey, out var v) ? v as string ?? "" : "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!device.BuiltIn)
            {
                string? kind = KindFromClasses(classes);
                if (kind != null) device.Kind = kind;
            }

            if (!device.BuiltIn)
            {
                string? containerName = await GetContainerNameAsync(device.ContainerId);
                if (!string.IsNullOrWhiteSpace(containerName) &&
                    (GenericNames.Contains(device.DeviceName) || !containerName.Equals(device.DeviceName, StringComparison.CurrentCultureIgnoreCase)))
                {
                    device.Name = containerName;
                }
            }
            RaiseChanged();
        }
        catch
        {
            // Keep the device node's own name.
        }
    }

    private static bool IsChildOf(string childId, string parentId)
    {
        // Composite interfaces share VID/PID with the parent: USB\VID_x&PID_y&MI_00.
        string vidPid = VidPidKey(parentId);
        return vidPid.Length > 0 && childId.Contains(vidPid, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> GetContainerNameAsync(Guid container)
    {
        lock (_lock)
        {
            if (_containerNames.TryGetValue(container, out var cached)) return cached;
        }
        var info = await DeviceInformation.CreateFromIdAsync("{" + container + "}", Array.Empty<string>(),
            DeviceInformationKind.DeviceContainer).AsTask().WaitAsync(TimeSpan.FromSeconds(8));
        string? name = info?.Name;
        if (!string.IsNullOrWhiteSpace(name))
        {
            lock (_lock) _containerNames[container] = name;
        }
        return name;
    }

    // ---------- alerts ----------

    private void Queue(UsbDeviceState device, bool added)
    {
        lock (_lock)
        {
            _pending.Add((device, added));
            _debounce ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            _debounce.Change(1800, Timeout.Infinite); // Let names resolve and composite children settle.
        }
    }

    private void Flush()
    {
        List<(UsbDeviceState Device, bool Added)> batch;
        lock (_lock)
        {
            batch = _pending.ToList();
            _pending.Clear();
        }
        if (_disposed || batch.Count == 0) return;

        // One entry per physical device (container); a remove+add of the same device in one batch is a re-enumeration.
        var result = new List<(UsbDeviceState Device, bool Added)>();
        foreach (var group in batch.GroupBy(e => e.Device.ContainerId != Guid.Empty ? e.Device.ContainerId.ToString() : e.Device.Id))
        {
            bool anyAdded = group.Any(e => e.Added);
            bool anyRemoved = group.Any(e => !e.Added);
            if (anyAdded && anyRemoved) continue;
            var pick = group.OrderBy(e => GenericNames.Contains(e.Device.Name) ? 1 : 0).First();
            result.Add(pick);
        }
        if (result.Count == 0) return;
        try { Alert?.Invoke(result); } catch { }
    }

    private void RaiseChanged()
    {
        if (_disposed || !_ready) return;
        try { Changed?.Invoke(); } catch { }
    }

    // ---------- helpers ----------

    public static string KindFromClass(string className, string name)
    {
        string n = name.ToLowerInvariant();
        switch (className.ToLowerInvariant())
        {
            case "keyboard": return "keyboard";
            case "mouse": return "mouse";
            case "camera":
            case "image": return "camera";
            case "media":
            case "audioendpoint": return "headphones";
            case "diskdrive":
            case "wpd":
            case "volume":
            case "cdrom": return "hard-drive";
            case "bluetooth": return "bluetooth";
            case "net": return "network";
            case "printer": return "printer";
            case "ports": return "plug";
            case "xnacomposite":
            case "xboxcomposite": return "gamepad";
            case "smartcardreader":
            case "biometric": return "key";
        }
        if (n.Contains("keyboard")) return "keyboard";
        if (n.Contains("mouse")) return "mouse";
        if (n.Contains("controller") || n.Contains("gamepad")) return "gamepad";
        if (n.Contains("camera") || n.Contains("webcam")) return "camera";
        if (n.Contains("audio") || n.Contains("headset")) return "headphones";
        return "usb";
    }

    private static string? KindFromClasses(HashSet<string> classes)
    {
        string[] order = { "XnaComposite", "XboxComposite", "Keyboard", "Mouse", "Camera", "Image", "AudioEndpoint", "MEDIA", "DiskDrive", "WPD", "Bluetooth", "Net", "Printer", "Ports" };
        foreach (string c in order)
        {
            if (classes.Contains(c)) return KindFromClass(c, "");
        }
        return null;
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    private static string VidPidText(string id)
    {
        var m = VidPidRegex().Match(id);
        return m.Success ? $"{m.Groups[1].Value.ToUpperInvariant()}:{m.Groups[2].Value.ToUpperInvariant()}" : "";
    }

    private static string VidPidKey(string id)
    {
        var m = VidPidRegex().Match(id);
        return m.Success ? m.Value : "";
    }

    private static string GetString(IReadOnlyDictionary<string, object> props, string key) =>
        props.TryGetValue(key, out var value) && value is string s ? s : "";

    public void Dispose()
    {
        _disposed = true;
        try
        {
            if (_watcher != null && _watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                _watcher.Stop();
        }
        catch
        {
            // Already stopped.
        }
        lock (_lock) _debounce?.Dispose();
    }
}
