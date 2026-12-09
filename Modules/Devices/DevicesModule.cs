using Timer = System.Threading.Timer;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>
/// Devices view: paired Bluetooth devices with battery levels and one-key connect/disconnect for
/// audio devices, game controller batteries, and connected USB devices with plug/unplug alerts.
/// DevicesModule.Tools.cs adds mouse settings and speed presets, webcam settings and snapshots,
/// printers and their queues, and safe eject for USB drives.
/// Page side: wwwroot/modules/devices.js.
/// </summary>
public sealed partial class DevicesModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private readonly BluetoothManager _bt = new();
    private readonly UsbMonitor _usb = new();
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _lowAlerted = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _batteryTimer;
    private Timer? _postTimer;
    private DateTime _lastBatteryRead = DateTime.MinValue;
    private volatile bool _visible;
    private int _batteryBusy;
    private bool _disposed;

    public string Id => "devices";

    public sealed class Settings
    {
        public bool LowBatteryAlert { get; set; } = true;
        public int LowBatteryLevel { get; set; } = 20;
        public bool UsbPageAlerts { get; set; } = true;
        public bool UsbTrayAlerts { get; set; }
        public bool SetDefaultOnConnect { get; set; }
        /// <summary>Pointer-speed presets that stand in for a DPI switch (devices.mousespeed).</summary>
        public List<SpeedPreset> SpeedPresets { get; set; } = DefaultPresets();
        /// <summary>Tray notification when a key changes the pointer speed.</summary>
        public bool PresetNotify { get; set; } = true;
    }

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();
        _settings.LowBatteryLevel = Math.Clamp(_settings.LowBatteryLevel, 5, 50);

        _bt.Changed += SchedulePost;
        _bt.ConnectionChanged += OnConnectionChanged;
        _usb.Changed += SchedulePost;
        _usb.Alert += OnUsbAlert;

        context.RegisterAction("devices.btconnect", target => StartConnect(target, true));
        context.RegisterAction("devices.btdisconnect", target => StartConnect(target, false));
        context.RegisterAction("devices.bttoggle", target => StartConnect(target, null));
        StartTools();

        _ = Task.Run(() =>
        {
            try
            {
                _bt.Start();
                _usb.Start();
            }
            catch
            {
                // Each part reports its own errors.
            }
        });

        // Battery poll: every 20 s while the view is open, every 2 minutes otherwise (sidebar + low-battery alerts).
        _batteryTimer = new Timer(_ => BatteryTick(), null, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(20));
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "watch":
                _visible = ModuleContext.GetBool(payload, "on");
                OnVisibilityChangedTools();
                if (_visible)
                {
                    PostAll();
                    _ = Task.Run(async () =>
                    {
                        _bt.RefreshAudioEndpoints();
                        await ReadBatteriesAsync(forceGatt: false);
                    });
                }
                break;
            case "get":
                PostAll();
                break;
            case "refresh":
                _ = Task.Run(async () =>
                {
                    _bt.RefreshAudioEndpoints();
                    await ReadBatteriesAsync(forceGatt: true);
                    _ctx.Toast("Device list refreshed.", "success");
                });
                break;
            case "connect":
                ReportError(StartConnect(ModuleContext.GetString(payload, "id"), true));
                break;
            case "disconnect":
                ReportError(StartConnect(ModuleContext.GetString(payload, "id"), false));
                break;
            case "openSettings":
                ReportError(UserLauncher.Open("ms-settings:bluetooth"));
                break;
            case "openDeviceManager":
                ReportError(UserLauncher.Open("devmgmt.msc"));
                break;
            case "setSettings":
                ApplySettings(payload);
                break;
            case "diag":
                // Read-only diagnostics: audio endpoints, their KS filters and the paired devices.
                _ = Task.Run(() => _ctx.Post("devices.diag", new
                {
                    endpoints = BtAudioControl.Diagnose(),
                    devices = _bt.Snapshot().Select(d => new { d.Name, d.ContainerId, d.Connected, d.HasAudio, d.Address })
                        .ToList()
                }));
                break;
            default:
                HandleTools(type, payload);
                break;
        }
    }

    public void OnPageReady() => PostAll();

    private void ReportError(string? error)
    {
        if (error != null) _ctx.Toast(error, "error");
    }

    // ---------- settings ----------

    private void ApplySettings(JsonElement payload)
    {
        var incoming = ModuleContext.Read<Settings>(payload);
        if (incoming == null) return;
        incoming.LowBatteryLevel = Math.Clamp(incoming.LowBatteryLevel, 5, 50);
        // The alerts form does not carry the speed presets: keep them.
        incoming.SpeedPresets = _settings.SpeedPresets;
        incoming.PresetNotify = _settings.PresetNotify;
        _settings = incoming;
        lock (_lowAlerted) _lowAlerted.Clear();
        _ctx.SaveSettings(_settings);
        PostSettings();
    }

    private void PostSettings() => _ctx.Post("devices.settings", new
    {
        _settings.LowBatteryAlert,
        _settings.LowBatteryLevel,
        _settings.UsbPageAlerts,
        _settings.UsbTrayAlerts,
        _settings.SetDefaultOnConnect,
        _settings.SpeedPresets,
        _settings.PresetNotify,
        audioAvailable = _ctx.Audio != null,
        elevated = _ctx.IsElevated
    });

    // ---------- posting ----------

    /// <summary>Coalesces bursts of watcher events into one post.</summary>
    private void SchedulePost()
    {
        if (_disposed) return;
        lock (_busy)
        {
            _postTimer ??= new Timer(_ => PostAll(), null, Timeout.Infinite, Timeout.Infinite);
            _postTimer.Change(250, Timeout.Infinite);
        }
    }

    private void PostAll()
    {
        if (_disposed) return;
        PostSettings();
        PostBluetooth();
        PostUsb();
    }

    private void PostBluetooth()
    {
        List<string> busy;
        lock (_busy) busy = _busy.ToList();
        var devices = _bt.Snapshot().Select(d => new
        {
            d.Id,
            d.Name,
            d.Kind,
            d.IsLe,
            d.Connected,
            d.Battery,
            d.BatterySource,
            d.HasAudio,
            d.Address,
            busy = busy.Contains(d.Id)
        }).ToList();
        _ctx.Post("devices.bt", new
        {
            ready = _bt.Ready,
            error = _bt.Error,
            devices,
            controllers = _bt.Controllers
        });
    }

    private void PostUsb()
    {
        var devices = _usb.Snapshot().Select(d => new
        {
            d.Id,
            d.Name,
            d.DeviceName,
            d.ClassName,
            d.Kind,
            d.VidPid,
            d.Manufacturer,
            d.BuiltIn
        }).ToList();
        _ctx.Post("devices.usb", new { ready = _usb.Ready, error = _usb.Error, devices });
    }

    // ---------- batteries ----------

    private void BatteryTick()
    {
        if (_disposed) return;
        var age = DateTime.UtcNow - _lastBatteryRead;
        if (age < TimeSpan.FromSeconds(_visible ? 18 : 115)) return;
        _ = ReadBatteriesAsync(forceGatt: false);
    }

    private async Task ReadBatteriesAsync(bool forceGatt)
    {
        if (Interlocked.Exchange(ref _batteryBusy, 1) == 1) return;
        try
        {
            _lastBatteryRead = DateTime.UtcNow;
            await _bt.RefreshBatteriesAsync(forceGatt);
            CheckLowBattery();
        }
        catch
        {
            // Never throw from the timer.
        }
        finally
        {
            Interlocked.Exchange(ref _batteryBusy, 0);
        }
    }

    private void CheckLowBattery()
    {
        if (!_settings.LowBatteryAlert) return;
        int threshold = _settings.LowBatteryLevel;
        var items = _bt.Snapshot().Where(d => d.Connected && d.Battery.HasValue)
            .Select(d => (d.Id, d.Name, Level: d.Battery!.Value))
            .Concat(_bt.Controllers.Where(c => !c.Charging).Select(c => ("pad:" + c.Id, c.Name, Level: c.Percent)));
        foreach (var (id, name, level) in items.ToList())
        {
            bool alert = false;
            lock (_lowAlerted)
            {
                if (level <= threshold) alert = _lowAlerted.Add(id);
                else if (level >= threshold + 5) _lowAlerted.Remove(id);
            }
            if (alert)
            {
                _ctx.Notify("Low battery", $"{name} is at {level}%.");
                _ctx.Toast($"{name} battery is low ({level}%).", "error");
            }
        }
    }

    private void OnConnectionChanged(BtDeviceState device, bool connected)
    {
        if (!connected)
        {
            lock (_lowAlerted) _lowAlerted.Remove(device.Id);
            return;
        }
        // Battery values appear a few seconds after the hands-free link comes up.
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000);
            _bt.RefreshAudioEndpoints();
            await ReadBatteriesAsync(forceGatt: true);
        });
    }

    // ---------- connect / disconnect ----------

    /// <summary>Starts a connect (true), disconnect (false) or toggle (null). Returns quickly; safe on the keyboard thread.</summary>
    private string? StartConnect(string target, bool? connect)
    {
        var device = _bt.Find(target);
        if (device == null) return "That Bluetooth device is not paired (any more).";
        lock (_busy)
        {
            if (!_busy.Add(device.Id)) return null; // Already working on it.
        }
        SchedulePost();
        _ = Task.Run(async () =>
        {
            try
            {
                await ConnectAsync(device, connect ?? !device.Connected);
            }
            catch (Exception ex)
            {
                _ctx.Toast($"{device.Name}: {ex.Message}", "error");
            }
            finally
            {
                lock (_busy) _busy.Remove(device.Id);
                SchedulePost();
            }
        });
        return null;
    }

    private async Task ConnectAsync(BtDeviceState device, bool connect)
    {
        _bt.RefreshAudioEndpoints();
        var endpoints = _bt.EndpointsFor(device);
        if (endpoints.Count == 0)
        {
            string message = device.IsLe
                ? $"{device.Name} connects by itself when used. Windows offers no direct control for it."
                : $"Windows has no audio connection control for {device.Name}. Use Bluetooth settings.";
            _ctx.Toast(message, "error");
            _ctx.Post("devices.connectFailed", new { id = device.Id, message });
            return;
        }

        if (connect == device.Connected)
        {
            if (connect) await AnnounceConnectedAsync(device, quick: true);
            else _ctx.Toast($"{device.Name} is already disconnected.", "info");
            return;
        }

        string? error = BtAudioControl.Send(endpoints.Select(e => e.FilterId), connect);
        if (error != null)
        {
            _ctx.Toast($"{device.Name}: {error}", "error");
            _ctx.Post("devices.connectFailed", new { id = device.Id, message = error });
            return;
        }
        _ctx.Toast(connect ? $"Connecting {device.Name}…" : $"Disconnecting {device.Name}…", "info");

        // Wait for Windows to report the new state (the watcher updates device.Connected).
        var deadline = DateTime.UtcNow.AddSeconds(connect ? 15 : 8);
        while (DateTime.UtcNow < deadline && device.Connected != connect && !_disposed)
            await Task.Delay(400);

        if (device.Connected != connect)
        {
            string message = connect
                ? $"{device.Name} did not connect. Is it switched on and in range?"
                : $"{device.Name} is still connected.";
            _ctx.Toast(message, "error");
            _ctx.Notify("Bluetooth", message);
            return;
        }

        if (!connect)
        {
            _ctx.Toast($"{device.Name} disconnected.", "success");
            _ctx.Notify(device.Name, "Disconnected");
            return;
        }

        await AnnounceConnectedAsync(device, quick: false);
        if (_settings.SetDefaultOnConnect) await MakeDefaultOutputAsync(device);
    }

    /// <summary>"PhoneStop connected · Battery 80%" as a toast and tray notification.</summary>
    private async Task AnnounceConnectedAsync(BtDeviceState device, bool quick)
    {
        int? battery = null;
        for (int attempt = 0; attempt < (quick ? 1 : 6) && !_disposed; attempt++)
        {
            if (attempt > 0) await Task.Delay(1500);
            try { battery = await BluetoothManager.ReadPnpBatteryAsync(device.ContainerId); } catch { }
            if (battery.HasValue) break;
        }
        if (battery.HasValue)
        {
            device.Battery = battery;
            device.BatterySource = "pnp";
            SchedulePost();
        }
        string text = battery.HasValue ? $"Connected · Battery {battery}%" : "Connected";
        _ctx.Toast($"{device.Name}: {text}", "success");
        _ctx.Notify(device.Name, text);
    }

    /// <summary>Makes the headset's stereo output the Windows default once its endpoint is active.</summary>
    private async Task MakeDefaultOutputAsync(BtDeviceState device)
    {
        var audio = _ctx.Audio;
        if (audio == null) return;
        for (int attempt = 0; attempt < 12 && !_disposed; attempt++)
        {
            var endpoint = BtAudioControl.Enumerate()
                .Where(e => e.IsRender && e.IsActive)
                .Where(e => BluetoothManager.MatchEndpoints(device, new List<BtAudioEndpoint> { e }).Count > 0)
                .OrderBy(e => e.HandsFree)
                .FirstOrDefault();

            string? endpointId = endpoint?.EndpointId;
            if (endpointId == null)
            {
                // Fall back to a name match in the app's own device list.
                endpointId = await _ctx.Dispatcher.InvokeAsync(() => audio.GetDevices(DataFlow.Render)
                    .Where(d => d.Name.Contains(device.Name, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy(d => d.Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .Select(d => d.Id)
                    .FirstOrDefault());
            }

            if (endpointId != null)
            {
                string? error = await _ctx.Dispatcher.InvokeAsync(() => audio.SetDefaultDevice(endpointId));
                if (error != null) _ctx.Toast("Could not make it the default output: " + error, "error");
                else _ctx.Toast($"{device.Name} is now the default output.", "success");
                return;
            }
            await Task.Delay(1000);
        }
        _ctx.Toast($"{device.Name}'s audio output did not appear, so the default output was left as it was.", "error");
    }

    // ---------- USB alerts ----------

    private void OnUsbAlert(List<(UsbDeviceState Device, bool Added)> changes)
    {
        if (_settings.UsbPageAlerts)
        {
            foreach (var (device, added) in changes)
                _ctx.Toast((added ? "Plugged in: " : "Removed: ") + device.Name, added ? "success" : "info");
        }
        if (_settings.UsbTrayAlerts)
        {
            string text = string.Join("\n", changes.Select(c => (c.Added ? "Plugged in: " : "Removed: ") + c.Device.Name));
            _ctx.Notify("USB devices", text);
        }
        _ctx.Post("devices.usbChange", changes.Select(c => new { c.Device.Id, c.Device.Name, c.Added }).ToList());
    }

    public void Dispose()
    {
        _disposed = true;
        _batteryTimer?.Dispose();
        DisposeTools();
        lock (_busy) _postTimer?.Dispose();
        _bt.Dispose();
        _usb.Dispose();
    }
}
