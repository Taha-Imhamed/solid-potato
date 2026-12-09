using System.Runtime.InteropServices;

namespace MultiKeyDashboard;

/// <summary>
/// Owns the Interception driver context and runs a dedicated high-priority
/// thread that receives every keyboard stroke, decides whether it belongs to
/// the main keyboard (pass through) or a macro device (swallow + run action).
/// </summary>
public sealed class InterceptionService : IDisposable
{
    private static readonly NativeMethods.InterceptionPredicate IsKeyboardPredicate =
        NativeMethods.interception_is_keyboard;

    private sealed record BindingRuntime(ActionConfig Action, bool Block);

    private readonly object _knownDevicesLock = new();
    private readonly HashSet<string> _knownDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _hardwareIds = new();

    private Thread? _thread;
    private volatile bool _running;
    private IntPtr _context = IntPtr.Zero;

    private volatile bool _paused;
    private volatile bool _detectMode;
    private volatile string? _recordDevice;
    private long _detectDeadline;
    private long _recordDeadline;

    private volatile IReadOnlyDictionary<BindingKey, BindingRuntime> _bindings =
        new Dictionary<BindingKey, BindingRuntime>();

    private volatile IReadOnlyDictionary<string, string> _roles =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // Emergency-hotkey state; only touched on the service thread.
    private bool _ctrlDown;
    private bool _altDown;
    private bool _escDown;
    private (int Device, int Code)? _swallowUp;
    private readonly HashSet<(int Device, int Code)> _pressedKeys = new();

    public event Action<DeviceInfo>? DeviceDetected;
    public event Action<KeyCapture>? KeyCaptured;
    public event Action<bool, string?>? StatusChanged;
    public event Action<bool>? PausedChanged;

    public bool IsPaused => _paused;
    public bool DriverReady { get; private set; }
    public string? LastError { get; private set; }

    public void Start()
    {
        if (_thread is { IsAlive: true }) return;

        _running = true;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "InterceptionService",
            Priority = ThreadPriority.Highest
        };
        _thread.Start();
    }

    public void Restart()
    {
        Stop();
        Start();
    }

    private void Stop()
    {
        _running = false;
        var thread = _thread;
        if (thread != null && thread != Thread.CurrentThread)
        {
            thread.Join(2000);
        }
        _thread = null;
    }

    public void Dispose() => Stop();

    private void Run()
    {
        try
        {
            _context = NativeMethods.interception_create_context();
            if (_context == IntPtr.Zero)
            {
                ReportStatus(false,
                    "The Interception driver is not installed (or access was denied). Install it, reboot, then retry.");
                return;
            }

            NativeMethods.interception_set_filter(_context, IsKeyboardPredicate, NativeMethods.FilterKeyAll);
            ReportStatus(true, null);

            while (_running)
            {
                ExpirePendingModes();

                int device = NativeMethods.interception_wait_with_timeout(_context, 100);
                if (!_running) break;
                if (device <= 0) continue;
                if (NativeMethods.interception_is_keyboard(device) == 0) continue;

                var stroke = default(NativeMethods.InterceptionStroke);
                if (NativeMethods.interception_receive(_context, device, ref stroke, 1) == 0) continue;

                bool forward = HandleStroke(device, stroke);
                if (forward)
                {
                    NativeMethods.interception_send(_context, device, ref stroke, 1);
                }
            }
        }
        catch (DllNotFoundException)
        {
            ReportStatus(false,
                "interception.dll was not found next to the application. Copy the 64-bit interception.dll into the app folder.");
        }
        catch (BadImageFormatException)
        {
            ReportStatus(false,
                "interception.dll has the wrong architecture. Use the 64-bit build of the Interception driver.");
        }
        catch (Exception ex)
        {
            ReportStatus(false, "Interception failed: " + ex.Message);
        }
        finally
        {
            if (_context != IntPtr.Zero)
            {
                NativeMethods.interception_destroy_context(_context);
                _context = IntPtr.Zero;
            }
            DriverReady = false;
        }
    }

    private void ReportStatus(bool ready, string? error)
    {
        DriverReady = ready;
        LastError = error;
        StatusChanged?.Invoke(ready, error);
    }

    public void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        PausedChanged?.Invoke(paused);
    }

    private void TogglePause() => SetPaused(!_paused);

    public void BeginDetect()
    {
        _detectDeadline = Environment.TickCount64 + 30_000;
        _detectMode = true;
    }

    public void CancelDetect() => _detectMode = false;

    public void BeginRecord(string hardwareId)
    {
        _recordDeadline = Environment.TickCount64 + 30_000;
        _recordDevice = hardwareId;
    }

    public void CancelRecord() => _recordDevice = null;

    /// <summary>Stops listening automatically if the UI never completes the flow.</summary>
    private void ExpirePendingModes()
    {
        long now = Environment.TickCount64;
        if (_detectMode && now > _detectDeadline) _detectMode = false;
        if (_recordDevice != null && now > _recordDeadline) _recordDevice = null;
    }

    /// <summary>Publishes a fresh immutable configuration snapshot to the service thread.</summary>
    public void UpdateConfiguration(AppConfig config)
    {
        var bindings = new Dictionary<BindingKey, BindingRuntime>();
        foreach (var binding in config.Bindings)
        {
            bindings[new BindingKey(binding.HardwareId, binding.ScanCode, binding.E0)] =
                new BindingRuntime(binding.Action, binding.Block);
        }

        var roles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in config.Devices)
        {
            roles[device.HardwareId] = device.Role;
        }

        _bindings = bindings;
        _roles = roles;
        _paused = config.Paused;
    }

    public IReadOnlyCollection<string> GetKnownDevices()
    {
        lock (_knownDevicesLock)
        {
            return _knownDevices.ToArray();
        }
    }

    /// <summary>
    /// Decides what happens to one keyboard stroke. Returns true when the
    /// stroke must be forwarded to Windows, false when it is swallowed.
    /// </summary>
    private bool HandleStroke(int device, NativeMethods.InterceptionStroke stroke)
    {
        bool isDown = (stroke.state & NativeMethods.KeyStateUp) == 0;
        bool isE0 = (stroke.state & NativeMethods.KeyStateE0) != 0;
        int code = stroke.code;
        string hardwareId = GetHardwareId(device);
        if (!isDown) _pressedKeys.Remove((device, code));

        // Track modifiers for the global emergency hotkey (any keyboard).
        if (code == 0x1D) _ctrlDown = isDown;
        if (code == 0x38) _altDown = isDown;

        // Ctrl + Alt + Esc: instantly pause or resume interception.
        if (code == 0x01 && _ctrlDown && _altDown)
        {
            if (isDown)
            {
                if (!_escDown)
                {
                    TogglePause();
                    _escDown = true;
                }
            }
            else
            {
                _escDown = false;
            }
            return false;
        }

        // "Detect device" mode: the next key press identifies the device.
        if (_detectMode)
        {
            if (!isDown) return true;

            _detectMode = false;
            _swallowUp = (device, code);
            DeviceDetected?.Invoke(new DeviceInfo
            {
                HardwareId = hardwareId,
                Role = ResolveRole(hardwareId)
            });
            return false;
        }

        if (_swallowUp is { } pending && pending.Device == device && pending.Code == code)
        {
            if (!isDown) _swallowUp = null;
            return false;
        }

        // "Record key" mode: capture the next key press on the chosen device.
        if (_recordDevice is { } recordDevice &&
            string.Equals(recordDevice, hardwareId, StringComparison.OrdinalIgnoreCase))
        {
            if (!isDown) return true;

            _recordDevice = null;
            _swallowUp = (device, code);
            KeyCaptured?.Invoke(new KeyCapture
            {
                HardwareId = hardwareId,
                ScanCode = code,
                E0 = isE0,
                KeyName = KeyCatalog.Describe(code, isE0)
            });
            return false;
        }

        // Master pause: everything types normally.
        if (_paused) return true;

        // Main keyboards always pass keys through untouched.
        if (string.Equals(ResolveRole(hardwareId), "main", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var key = new BindingKey(hardwareId, code, isE0);
        if (!_bindings.TryGetValue(key, out var binding))
        {
            return true; // Unmapped keys on macro devices still type normally.
        }

        if (isDown)
        {
            // Ignore Windows auto-repeat: run the action once per physical press.
            if (_pressedKeys.Add((device, code)))
            {
                ActionExecutor.Run(binding.Action);
            }
        }
        else
        {
            // Hold-style actions (push-to-talk) react to the key being let go.
            ActionExecutor.Release(binding.Action);
        }
        // "Block original key" swallows both the press and the release.
        return !binding.Block;
    }

    /// <summary>Resolves (and caches) the stable hardware ID of a device.</summary>
    private string GetHardwareId(int device)
    {
        if (_hardwareIds.TryGetValue(device, out var cached))
        {
            return cached;
        }

        string hardwareId;
        try
        {
            const int charCapacity = 1024;
            IntPtr buffer = Marshal.AllocHGlobal(charCapacity * 2);
            try
            {
                // The driver returns the size in bytes, not characters.
                uint byteCount = NativeMethods.interception_get_hardware_id(
                    _context, device, buffer, (uint)(charCapacity * 2));
                hardwareId = byteCount > 0
                    ? Marshal.PtrToStringUni(buffer) ?? ""
                    : "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            hardwareId = "";
        }

        if (string.IsNullOrWhiteSpace(hardwareId))
        {
            hardwareId = $"HID\\UNKNOWN_{device}";
        }

        _hardwareIds[device] = hardwareId;
        lock (_knownDevicesLock)
        {
            _knownDevices.Add(hardwareId);
        }
        return hardwareId;
    }

    private string ResolveRole(string hardwareId) =>
        _roles.TryGetValue(hardwareId, out var role) ? role : "macro";
}
