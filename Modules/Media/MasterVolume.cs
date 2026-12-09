using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>
/// Volume and mute of the Windows default output, with change notifications (no polling).
/// Follows the default device when it changes. Shared by the Media and Remote modules.
/// All COM work runs on thread-pool (MTA) threads.
/// </summary>
public sealed class MasterVolume : IDisposable
{
    public static MasterVolume? Instance { get; private set; }

    private readonly object _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private Notifier? _notifier;
    private MMDevice? _device;
    private volatile bool _disposed;

    public event Action? Changed;

    public bool Available { get; private set; }
    public int Volume { get; private set; }
    public bool Muted { get; private set; }
    public string DeviceName { get; private set; } = "";
    public string? Error { get; private set; }

    public static MasterVolume Start()
    {
        var volume = new MasterVolume();
        Instance = volume;
        _ = Task.Run(volume.Init);
        return volume;
    }

    private void Init()
    {
        try
        {
            _enumerator = new MMDeviceEnumerator();
            _notifier = new Notifier(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
        }
        catch (Exception ex)
        {
            // Without notifications the slider still works for the device found now.
            Error = ex.Message;
        }
        Attach();
    }

    private void Attach()
    {
        if (_disposed) return;
        lock (_lock)
        {
            Detach();
            try
            {
                if (_enumerator != null && _enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    var endpoint = _device.AudioEndpointVolume;
                    endpoint.OnVolumeNotification += OnVolumeNotification;
                    Volume = (int)Math.Round(endpoint.MasterVolumeLevelScalar * 100);
                    Muted = endpoint.Mute;
                    DeviceName = _device.FriendlyName;
                    Available = true;
                }
                else
                {
                    Available = false;
                    DeviceName = "";
                }
            }
            catch (Exception ex)
            {
                Detach();
                Available = false;
                Error = ex.Message;
            }
        }
        Raise();
    }

    private void Detach()
    {
        if (_device == null) return;
        try { _device.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification; } catch { }
        try { _device.Dispose(); } catch { }
        _device = null;
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        Volume = (int)Math.Round(data.MasterVolume * 100);
        Muted = data.Muted;
        Raise();
    }

    private void Raise()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); }
        catch { /* Listeners must not break notifications. */ }
    }

    /// <summary>0-100. Returns null or an error.</summary>
    public Task<string?> SetVolumeAsync(int volume) => Task.Run<string?>(() =>
    {
        lock (_lock)
        {
            if (_device == null) return "No output device.";
            try
            {
                var endpoint = _device.AudioEndpointVolume;
                endpoint.MasterVolumeLevelScalar = Math.Clamp(volume, 0, 100) / 100f;
                if (volume > 0 && endpoint.Mute) endpoint.Mute = false;
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    });

    public Task<string?> SetMuteAsync(bool mute) => Task.Run<string?>(() =>
    {
        lock (_lock)
        {
            if (_device == null) return "No output device.";
            try
            {
                _device.AudioEndpointVolume.Mute = mute;
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    });

    public object ToPayload() => new { available = Available, volume = Volume, muted = Muted, device = DeviceName, error = Error };

    public void Dispose()
    {
        _disposed = true;
        if (Instance == this) Instance = null;
        lock (_lock)
        {
            Detach();
            try
            {
                if (_enumerator != null && _notifier != null) _enumerator.UnregisterEndpointNotificationCallback(_notifier);
            }
            catch
            {
                // Ignore.
            }
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }
    }

    private sealed class Notifier : IMMNotificationClient
    {
        private readonly MasterVolume _owner;

        public Notifier(MasterVolume owner) => _owner = owner;

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia) _ = Task.Run(_owner.Attach);
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}
