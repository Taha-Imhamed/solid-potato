using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Media.Control;
using Windows.Networking.Connectivity;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>A device offered in the editor's pickers.</summary>
internal sealed record AutoDeviceInfo(string Id, string Name, string Kind, bool Connected);

/// <summary>
/// The sources of trigger events. Each watcher runs only while an enabled rule needs it (see
/// <see cref="Apply"/>), reports changes to the engine and never throws from its callbacks.
/// </summary>
internal sealed class AutoWatchers : IDisposable
{
    /// <summary>
    /// Paired Bluetooth devices, classic and low energy. Windows' own selectors are used because they
    /// read the paired list only; a hand-written one makes Windows scan the air for half a minute.
    /// </summary>
    private static string[] BluetoothSelectors() => new[]
    {
        BluetoothDevice.GetDeviceSelectorFromPairingState(true),
        BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)
    };
    private const string UsbSelector =
        "System.Devices.InterfaceClassGuid:=\"{a5dcbf10-6530-11d2-901f-00c04fb951ed}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";
    private static readonly string[] AepProperties = { "System.Devices.Aep.IsConnected" };

    private readonly AutoEngine _engine;
    private readonly Action<Action> _onUi;
    private readonly object _gate = new();
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private bool _disposed;

    public AutoWatchers(AutoEngine engine, Action<Action> onUi)
    {
        _engine = engine;
        _onUi = onUi;
    }

    public IReadOnlyCollection<string> Active
    {
        get { lock (_gate) return _active.ToList(); }
    }

    /// <summary>Starts the watchers in <paramref name="needed"/> and stops the others.</summary>
    public void Apply(HashSet<string> needed)
    {
        lock (_gate)
        {
            if (_disposed) return;
            // The audio client serves device connect/disconnect and "default output changed".
            foreach (string name in new[] { "app", "game", "device", "audio", "usb", "time", "session", "battery", "network", "idle", "media" })
            {
                bool want = needed.Contains(name);
                bool has = _active.Contains(name);
                if (want == has) continue;
                try
                {
                    if (want) Start(name); else Stop(name);
                }
                catch
                {
                    // A watcher that cannot start leaves its trigger silent; the others still work.
                }
                if (want) _active.Add(name); else _active.Remove(name);
            }
        }
    }

    private void Start(string name)
    {
        switch (name)
        {
            case "app": StartApps(); break;
            case "game": StartGame(); break;
            case "device": StartAudio(); StartBluetooth(); break;
            case "audio": StartAudio(); break;
            case "usb": StartUsb(); break;
            case "time": _timeTimer = new Timer(_ => Safe(() => _engine.Tick()), null, 500, 1000); break;
            case "session": _onUi(StartSession); break;
            case "battery": StartBattery(); break;
            case "network": StartNetwork(); break;
            case "idle": _idleTimer = new Timer(_ => Safe(() => _engine.ObserveIdle(IdleSeconds())), null, 1000, 5000); break;
            case "media": StartMedia(); break;
        }
    }

    private void Stop(string name)
    {
        switch (name)
        {
            case "app": _appTimer?.Dispose(); _appTimer = null; _processes = null; _foreground = null; break;
            case "game": StopGame(); break;
            case "device": StopBluetooth(); if (!_active.Contains("audio")) StopAudio(); break;
            case "audio": if (!_active.Contains("device")) StopAudio(); break;
            case "usb": StopUsb(); break;
            case "time": _timeTimer?.Dispose(); _timeTimer = null; break;
            case "session": _onUi(StopSession); break;
            case "battery": StopBattery(); break;
            case "network": StopNetwork(); break;
            case "idle": _idleTimer?.Dispose(); _idleTimer = null; break;
            case "media": _mediaTimer?.Dispose(); _mediaTimer = null; _mediaManager = null; _mediaPlaying = false; break;
        }
    }

    private static void Safe(Action action)
    {
        try { action(); }
        catch { /* Timers and system callbacks must never throw. */ }
    }

    // ----- Apps: start, close, foreground -----

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    private Timer? _appTimer;
    private HashSet<string>? _processes;
    private string? _foreground;
    private int _appTick;
    private int _appBusy;

    private void StartApps()
    {
        _processes = null;
        _foreground = null;
        _appTimer = new Timer(_ => Safe(PollApps), null, 300, 1000);
    }

    private static HashSet<string> ProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            try { names.Add(process.ProcessName + ".exe"); }
            catch { /* The process ended while we looked. */ }
            finally { process.Dispose(); }
        }
        return names;
    }

    private void PollApps()
    {
        if (Interlocked.Exchange(ref _appBusy, 1) == 1) return;
        try
        {
            // Foreground every second; the process list every two seconds (it costs more).
            string? front = ForegroundExe();
            if (front != null && !string.Equals(front, _foreground, StringComparison.OrdinalIgnoreCase))
            {
                bool first = _foreground == null;
                _foreground = front;
                if (!first) _engine.Publish(new AutoEvent("app.focus", front, $"{front} came to the front"));
            }

            if ((_appTick++ & 1) != 0) return;
            var now = ProcessNames();
            var before = _processes;
            _processes = now;
            if (before == null) return;
            foreach (string name in now.Where(n => !before.Contains(n))) _engine.Publish(new AutoEvent("app.start", name.ToLowerInvariant(), $"{name} started"));
            foreach (string name in before.Where(n => !now.Contains(n))) _engine.Publish(new AutoEvent("app.close", name.ToLowerInvariant(), $"{name} closed"));
        }
        finally
        {
            Interlocked.Exchange(ref _appBusy, 0);
        }
    }

    private static string? ForegroundExe()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.ToLowerInvariant() + ".exe";
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True when a process with this exe name runs now (asked for conditions; no watcher needed).</summary>
    public static bool IsAppRunning(string exe)
    {
        string name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        if (name.Length == 0) return false;
        var found = Process.GetProcessesByName(name);
        foreach (var process in found) process.Dispose();
        return found.Length > 0;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr hwnd);

    /// <summary>Exe names of apps that have a visible, titled window, for the app picker. One pass over the windows.</summary>
    public static List<string> WindowedApps()
    {
        var pids = new HashSet<uint>();
        EnumWindowsProc collect = (hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindowTextLengthW(hwnd) > 0)
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0) pids.Add(pid);
            }
            return true;
        };
        EnumWindows(collect, IntPtr.Zero);
        GC.KeepAlive(collect);

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (uint pid in pids)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                names.Add(process.ProcessName.ToLowerInvariant() + ".exe");
            }
            catch { /* Ended while we looked. */ }
        }
        return names.ToList();
    }

    public static double IdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
    }

    // ----- Game mode: the Games module's public signal, found by reflection (soft dependency) -----

    private const string GameSignalType = "MultiKeyDashboard.Modules.Games.GameModeSignal";
    private Timer? _idleTimer;
    private Timer? _timeTimer;
    private EventInfo? _gameEvent;
    private Action<bool>? _gameHandler;

    private void StartGame()
    {
        var type = Type.GetType(GameSignalType);
        _gameEvent = type?.GetEvent("ActiveChanged", BindingFlags.Public | BindingFlags.Static);
        if (_gameEvent == null || _gameEvent.EventHandlerType != typeof(Action<bool>)) { _gameEvent = null; return; }
        _engine.Observe("game", GameModeActive, null, null);
        _gameHandler = active => Safe(() => _engine.Observe("game", active,
            new AutoEvent("game.on", Reason: "Game mode turned on"),
            new AutoEvent("game.off", Reason: "Game mode turned off")));
        _gameEvent.AddEventHandler(null, _gameHandler);
    }

    private void StopGame()
    {
        if (_gameEvent != null && _gameHandler != null) Safe(() => _gameEvent.RemoveEventHandler(null, _gameHandler));
        _gameEvent = null;
        _gameHandler = null;
    }

    /// <summary>False when the Games module is not part of this build.</summary>
    public static bool GameModeAvailable => Type.GetType(GameSignalType) != null;

    public static bool GameModeActive
    {
        get
        {
            try
            {
                return Type.GetType(GameSignalType)?.GetProperty("IsActive", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is true;
            }
            catch
            {
                return false;
            }
        }
    }

    // ----- Audio endpoints: connect, disconnect, default output -----

    private MMDeviceEnumerator? _audioEnumerator;
    private AudioClient? _audioClient;
    private readonly Dictionary<string, (string Name, bool Active)> _audio = new(StringComparer.OrdinalIgnoreCase);

    private void StartAudio()
    {
        if (_audioEnumerator != null) return;
        var enumerator = new MMDeviceEnumerator();
        _audioEnumerator = enumerator;
        var client = new AudioClient(this);
        _audioClient = client;
        Task.Run(() => Safe(() =>
        {
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Unplugged | DeviceState.Disabled))
            {
                using (device)
                {
                    bool active = device.State == DeviceState.Active;
                    string name = SafeName(device);
                    lock (_audio) _audio[device.ID] = (name, active);
                    _engine.Observe("audio:" + device.ID, active, null, null);
                }
            }
            enumerator.RegisterEndpointNotificationCallback(client);
        }));
    }

    private void StopAudio()
    {
        var enumerator = _audioEnumerator;
        var client = _audioClient;
        _audioEnumerator = null;
        _audioClient = null;
        if (enumerator == null) return;
        Task.Run(() => Safe(() =>
        {
            if (client != null) enumerator.UnregisterEndpointNotificationCallback(client);
            enumerator.Dispose();
        }));
        lock (_audio) _audio.Clear();
    }

    private static string SafeName(MMDevice device)
    {
        try { return device.FriendlyName; }
        catch { return "Audio device"; }
    }

    private static bool IsHeadphones(MMDevice device)
    {
        try
        {
            // EndpointFormFactor: 3 = headphones, 5 = headset.
            if (device.Properties.Contains(PropertyKeys.PKEY_AudioEndpoint_FormFactor)
                && device.Properties[PropertyKeys.PKEY_AudioEndpoint_FormFactor].Value is uint form && form is 3 or 5)
            {
                return true;
            }
        }
        catch { /* Fall back to the name. */ }
        string name = SafeName(device).ToLowerInvariant();
        return name.Contains("headphone") || name.Contains("headset") || name.Contains("earphone") || name.Contains("earbud")
            || name.Contains("buds") || name.Contains("airpods");
    }

    private void AudioStateChanged(string id, DeviceState state)
    {
        var enumerator = _audioEnumerator;
        if (enumerator == null) return;
        bool active = state == DeviceState.Active;
        string name;
        lock (_audio) name = _audio.TryGetValue(id, out var known) ? known.Name : "";
        if (active || name.Length == 0)
        {
            try
            {
                using var device = enumerator.GetDevice(id);
                name = SafeName(device);
            }
            catch { if (name.Length == 0) name = "Audio device"; }
        }
        lock (_audio) _audio[id] = (name, active);
        _engine.Observe("audio:" + id, active,
            new AutoEvent("device.connect", "audio:" + id, $"{name} connected", name),
            new AutoEvent("device.disconnect", "audio:" + id, $"{name} disconnected", name));
    }

    private void AudioDefaultChanged(string id)
    {
        var enumerator = _audioEnumerator;
        if (enumerator == null || string.IsNullOrEmpty(id)) return;
        using var device = enumerator.GetDevice(id);
        string name = SafeName(device);
        _engine.Publish(new AutoEvent("audio.default", "audio:" + id, $"{name} became the sound output", name, IsHeadphones(device) ? 1 : 0));
    }

    /// <summary>COM calls back on its own threads; the work moves to the pool so a callback never blocks Windows audio.</summary>
    private sealed class AudioClient : IMMNotificationClient
    {
        private readonly AutoWatchers _owner;
        public AudioClient(AutoWatchers owner) => _owner = owner;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
            Task.Run(() => Safe(() => _owner.AudioStateChanged(deviceId, newState)));
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) =>
            Task.Run(() => Safe(() => _owner.AudioStateChanged(deviceId, DeviceState.NotPresent)));
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia) Task.Run(() => Safe(() => _owner.AudioDefaultChanged(defaultDeviceId)));
        }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }

    // ----- Bluetooth: paired devices connect and disconnect (WinRT device watcher) -----

    private readonly List<DeviceWatcher> _btWatchers = new();
    private readonly Dictionary<string, (string Name, bool Connected)> _bluetooth = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsConnected(IReadOnlyDictionary<string, object> properties) =>
        properties.TryGetValue("System.Devices.Aep.IsConnected", out object? value) && value is true;

    private void StartBluetooth()
    {
        if (_btWatchers.Count > 0) return;
        foreach (string selector in BluetoothSelectors())
        {
            var watcher = DeviceInformation.CreateWatcher(selector, AepProperties);
            watcher.Added += (_, info) => Safe(() => BluetoothSeen(info.Id, info.Name, IsConnected(info.Properties)));
            watcher.Updated += (_, update) => Safe(() =>
            {
                if (!update.Properties.ContainsKey("System.Devices.Aep.IsConnected")) return;
                string name;
                lock (_bluetooth) name = _bluetooth.TryGetValue(update.Id, out var known) ? known.Name : "Bluetooth device";
                BluetoothSeen(update.Id, name, IsConnected(update.Properties));
            });
            watcher.Removed += (_, update) => Safe(() =>
            {
                lock (_bluetooth) _bluetooth.Remove(update.Id);
            });
            _btWatchers.Add(watcher);
            watcher.Start();
        }
    }

    private void BluetoothSeen(string id, string name, bool connected)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "Bluetooth device";
        lock (_bluetooth) _bluetooth[id] = (name, connected);
        _engine.Observe("bluetooth:" + id, connected,
            new AutoEvent("device.connect", "bluetooth:" + id, $"{name} connected", name),
            new AutoEvent("device.disconnect", "bluetooth:" + id, $"{name} disconnected", name));
    }

    private void StopBluetooth()
    {
        foreach (var watcher in _btWatchers)
        {
            Safe(() => { if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop(); });
        }
        _btWatchers.Clear();
        lock (_bluetooth) _bluetooth.Clear();
    }

    /// <summary>For the "device connected" condition. Uses the watcher's memory (it runs while such a rule is on).</summary>
    public bool IsDeviceConnected(string target, string label)
    {
        if (target.StartsWith("audio:", StringComparison.OrdinalIgnoreCase))
        {
            lock (_audio)
            {
                if (_audio.TryGetValue(target[6..], out var a)) return a.Active;
                return label.Length > 0 && _audio.Values.Any(v => v.Active && string.Equals(v.Name, label, StringComparison.OrdinalIgnoreCase));
            }
        }
        if (target.StartsWith("bluetooth:", StringComparison.OrdinalIgnoreCase))
        {
            lock (_bluetooth)
            {
                // By id, or by name: a headset can be listed twice (classic and low energy) under one name.
                if (_bluetooth.TryGetValue(target[10..], out var b) && b.Connected) return true;
                return label.Length > 0 && _bluetooth.Values.Any(v => v.Connected && string.Equals(v.Name, label, StringComparison.OrdinalIgnoreCase));
            }
        }
        return false;
    }

    // ----- Lists for the editor's pickers. One-off reads: they do not need the watchers. -----

    public static List<AutoDeviceInfo> ListAudio()
    {
        var list = new List<AutoDeviceInfo>();
        Safe(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Unplugged))
            {
                using (device) list.Add(new AutoDeviceInfo("audio:" + device.ID, SafeName(device), device.DataFlow == DataFlow.Render ? "audio" : "mic", device.State == DeviceState.Active));
            }
        });
        return list;
    }

    public static async Task<List<AutoDeviceInfo>> ListBluetoothAsync()
    {
        var list = new List<AutoDeviceInfo>();
        foreach (string selector in BluetoothSelectors())
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(selector, AepProperties);
                foreach (var info in found)
                {
                    // A headset that speaks both kinds of Bluetooth is listed once, by its name.
                    if (string.IsNullOrWhiteSpace(info.Name) || list.Any(d => string.Equals(d.Name, info.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(new AutoDeviceInfo("bluetooth:" + info.Id, info.Name, "bluetooth", IsConnected(info.Properties)));
                }
            }
            catch { /* No Bluetooth radio. */ }
        }
        return list;
    }

    public static async Task<List<AutoDeviceInfo>> ListUsbAsync()
    {
        var list = new List<AutoDeviceInfo>();
        try
        {
            var found = await DeviceInformation.FindAllAsync(UsbSelector, null, DeviceInformationKind.DeviceInterface);
            foreach (var info in found)
            {
                string key = UsbKey(info.Id);
                if (key.Length > 0 && !list.Any(d => d.Id == key)) list.Add(new AutoDeviceInfo(key, string.IsNullOrWhiteSpace(info.Name) ? "USB device" : info.Name, "usb", true));
            }
        }
        catch { /* Listing USB devices is optional. */ }
        return list;
    }

    // ----- USB: plugged and unplugged -----

    private DeviceWatcher? _usbWatcher;
    private bool _usbReady;
    private readonly Dictionary<string, string> _usb = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"VID_046D&amp;PID_C52B" from a device interface path, or "".</summary>
    internal static string UsbKey(string id)
    {
        int vid = id.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        if (vid < 0) return "";
        int end = id.IndexOf('#', vid);
        string key = end > vid ? id[vid..end] : id[vid..];
        return key.ToUpperInvariant();
    }

    private void StartUsb()
    {
        _usbReady = false;
        var watcher = DeviceInformation.CreateWatcher(UsbSelector, null, DeviceInformationKind.DeviceInterface);
        watcher.Added += (_, info) => Safe(() =>
        {
            string name = string.IsNullOrWhiteSpace(info.Name) ? "USB device" : info.Name;
            lock (_usb) _usb[info.Id] = name;
            if (_usbReady) _engine.Publish(new AutoEvent("usb.plug", info.Id, $"{name} plugged in", name));
        });
        watcher.Removed += (_, update) => Safe(() =>
        {
            string name;
            lock (_usb)
            {
                if (!_usb.Remove(update.Id, out name!)) return;
            }
            if (_usbReady) _engine.Publish(new AutoEvent("usb.unplug", update.Id, $"{name} unplugged", name));
        });
        // Devices that were already there are reported first; only later ones are "plugged in".
        watcher.EnumerationCompleted += (_, _) => _usbReady = true;
        _usbWatcher = watcher;
        watcher.Start();
    }

    private void StopUsb()
    {
        var watcher = _usbWatcher;
        _usbWatcher = null;
        _usbReady = false;
        if (watcher != null) Safe(() => { if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop(); });
        lock (_usb) _usb.Clear();
    }

    // ----- Session: lock, unlock, wake -----

    private bool _sessionOn;

    private void StartSession()
    {
        if (_sessionOn) return;
        _sessionOn = true;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeForWake;
    }

    private void StopSession()
    {
        if (!_sessionOn) return;
        _sessionOn = false;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeForWake;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) => Safe(() =>
    {
        if (e.Reason == SessionSwitchReason.SessionLock) _engine.Publish(new AutoEvent("power.lock", Reason: "PC locked"));
        else if (e.Reason == SessionSwitchReason.SessionUnlock) _engine.Publish(new AutoEvent("power.unlock", Reason: "PC unlocked"));
    });

    private void OnPowerModeForWake(object sender, PowerModeChangedEventArgs e) => Safe(() =>
    {
        if (e.Mode == PowerModes.Resume) _engine.Publish(new AutoEvent("power.wake", Reason: "PC woke from sleep"));
    });

    // ----- Battery -----

    private Timer? _batteryTimer;
    private bool _batteryOn;

    private void StartBattery()
    {
        _batteryTimer = new Timer(_ => Safe(ReadBattery), null, 1000, 60000);
        _onUi(() =>
        {
            if (_batteryOn) return;
            _batteryOn = true;
            SystemEvents.PowerModeChanged += OnPowerModeForBattery;
        });
    }

    private void StopBattery()
    {
        _batteryTimer?.Dispose();
        _batteryTimer = null;
        _onUi(() =>
        {
            if (!_batteryOn) return;
            _batteryOn = false;
            SystemEvents.PowerModeChanged -= OnPowerModeForBattery;
        });
    }

    private void OnPowerModeForBattery(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange) Task.Run(() => Safe(ReadBattery));
    }

    private void ReadBattery()
    {
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        bool hasBattery = (power.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0
                          && power.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.Unknown;
        int percent = (int)Math.Round(Math.Clamp(power.BatteryLifePercent, 0f, 1f) * 100);
        _engine.ObserveBattery(percent, power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline, hasBattery);
    }

    public static bool OnBattery => System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;

    // ----- Network: Wi-Fi name, internet -----

    private Timer? _networkTimer;
    private NetworkStatusChangedEventHandler? _networkHandler;
    private string? _wifi;

    private void StartNetwork()
    {
        _wifi = null;
        // Windows reports one change several times, and "offline" for a moment while it switches networks:
        // read the state once things have been quiet for three seconds.
        _networkTimer = new Timer(_ => Safe(ReadNetwork), null, 500, Timeout.Infinite);
        _networkHandler = _ => Safe(() => _networkTimer?.Change(3000, Timeout.Infinite));
        NetworkInformation.NetworkStatusChanged += _networkHandler;
    }

    private void StopNetwork()
    {
        if (_networkHandler != null) Safe(() => NetworkInformation.NetworkStatusChanged -= _networkHandler);
        _networkHandler = null;
        _networkTimer?.Dispose();
        _networkTimer = null;
    }

    /// <summary>The connected Wi-Fi network's name, or "".</summary>
    public static string WifiName()
    {
        try
        {
            foreach (var profile in NetworkInformation.GetConnectionProfiles())
            {
                if (!profile.IsWlanConnectionProfile || profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None) continue;
                string ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? "";
                return ssid.Length > 0 ? ssid : profile.ProfileName ?? "";
            }
        }
        catch { /* No Wi-Fi adapter or the service is off. */ }
        return "";
    }

    private static bool HasInternet()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch
        {
            return false;
        }
    }

    private void ReadNetwork()
    {
        _engine.Observe("net.internet", HasInternet(),
            new AutoEvent("net.online", Reason: "Internet is back"),
            new AutoEvent("net.offline", Reason: "Internet lost"));

        string now = WifiName();
        string? before = _wifi;
        _wifi = now;
        if (before == null || string.Equals(before, now, StringComparison.Ordinal)) return;
        if (before.Length > 0) _engine.Publish(new AutoEvent("net.wifi.leave", before, $"Left Wi-Fi \"{before}\""));
        if (now.Length > 0) _engine.Publish(new AutoEvent("net.wifi.connect", now, $"Connected to Wi-Fi \"{now}\""));
    }

    // ----- Media: something starts or stops playing -----

    private Timer? _mediaTimer;
    private GlobalSystemMediaTransportControlsSessionManager? _mediaManager;
    private volatile bool _mediaPlaying;
    private int _mediaQuiet;
    private int _mediaBusy;

    public bool MediaPlaying => _mediaPlaying;

    private void StartMedia()
    {
        _mediaQuiet = 0;
        _mediaTimer = new Timer(_ => _ = PollMediaAsync(), null, 500, 2000);
    }

    private async Task PollMediaAsync()
    {
        if (Interlocked.Exchange(ref _mediaBusy, 1) == 1) return;
        try
        {
            _mediaManager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            bool playing = false;
            foreach (var session in _mediaManager.GetSessions())
            {
                try
                {
                    if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) { playing = true; break; }
                }
                catch { /* The session closed. */ }
            }

            // Between two tracks players report "stopped" for a moment: wait for two quiet reads.
            if (playing) _mediaQuiet = 0;
            else if (++_mediaQuiet < 2 && _mediaPlaying) return;
            _mediaPlaying = playing;
            _engine.Observe("media", playing,
                new AutoEvent("media.play", Reason: "Media started playing"),
                new AutoEvent("media.stop", Reason: "Media stopped"));
        }
        catch
        {
            _mediaManager = null;
        }
        finally
        {
            Interlocked.Exchange(ref _mediaBusy, 0);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (string name in _active.ToList())
            {
                _active.Remove(name);
                try { Stop(name); } catch { }
            }
        }
    }
}
