using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Push-to-talk and mic toggle. The key handlers run on the keyboard thread and only flip state:
/// the soundboard gate (<see cref="AudioService.MicGateOpen"/>) changes at once, and the endpoint
/// mute is applied in order on a dedicated work queue, so key presses never wait for Windows audio.
/// </summary>
internal sealed class PushToTalk : IDisposable
{
    private readonly WorkQueue _queue = new("AudioPlus push-to-talk");
    private readonly AudioService? _audio;
    private readonly Action<object> _postState;
    private readonly object _lock = new();
    private readonly System.Threading.Timer _releaseTimer;

    // Guarded by _lock
    private PttSettings _settings = new();
    private int _held;
    private int _generation;
    private int _pendingGeneration = -1;
    private string _pendingTarget = "default";
    private bool _live = true;
    private bool _known;

    // Work queue only
    private MMDeviceEnumerator? _enumerator;
    private string _deviceName = "";
    private string? _error;
    private bool _mutedByPtt;
    private readonly List<WasapiOut> _clicks = new();

    private bool _disposed;

    public PushToTalk(AudioService? audio, Action<object> postState)
    {
        _audio = audio;
        _postState = postState;
        _releaseTimer = new System.Threading.Timer(_ => OnReleaseTimer(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>UI thread. Turning PTT mode on mutes the mic (unless a key is held); turning it off unmutes it.</summary>
    public void Configure(PttSettings settings, bool startup)
    {
        PttSettings old;
        bool held;
        lock (_lock)
        {
            old = _settings;
            _settings = Copy(settings);
            held = _held > 0;
        }

        bool targetChanged = !string.Equals(old.Target, settings.Target, StringComparison.OrdinalIgnoreCase);
        if (settings.PttMode)
        {
            if (startup || !old.PttMode || targetChanged)
            {
                if (!startup && old.PttMode && targetChanged) SetLive(true, old.Target, click: false); // release the old mic
                if (!held) SetLive(false, settings.Target, click: false);
            }
            else
            {
                PostState();
            }
        }
        else if (old.PttMode && !startup)
        {
            SetLive(true, old.Target, click: false);
        }
        else
        {
            PostState();
        }
    }

    // ---------- Key handlers (keyboard thread: return at once) ----------

    public string? Press(string target)
    {
        lock (_lock)
        {
            _held++;
            _generation++;
            _pendingGeneration = -1;
        }
        _releaseTimer.Change(Timeout.Infinite, Timeout.Infinite);
        SetLive(true, Normalize(target), click: true);
        return null;
    }

    public string? Release(string target)
    {
        int delay;
        lock (_lock)
        {
            if (_held > 0) _held--;
            if (_held > 0) return null; // Another push-to-talk key is still down.
            _generation++;
            delay = _settings.ReleaseDelayMs;
            if (delay > 0)
            {
                _pendingGeneration = _generation;
                _pendingTarget = Normalize(target);
            }
        }

        if (delay > 0) _releaseTimer.Change(delay, Timeout.Infinite);
        else SetLive(false, Normalize(target), click: true);
        return null;
    }

    private void OnReleaseTimer()
    {
        string target;
        lock (_lock)
        {
            if (_pendingGeneration != _generation || _held > 0) return; // Pressed again meanwhile.
            _pendingGeneration = -1;
            target = _pendingTarget;
        }
        SetLive(false, target, click: true);
    }

    /// <summary>Mutes or unmutes the mic, based on its real current state.</summary>
    public string? Toggle(string target)
    {
        string t = Normalize(target);
        _queue.Post(() =>
        {
            using var device = Resolve(t);
            if (device == null)
            {
                _error = NoDeviceMessage(t);
                PostState();
                return;
            }
            bool live;
            try
            {
                live = device.AudioEndpointVolume.Mute; // muted now -> make it live
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                PostState();
                return;
            }
            lock (_lock)
            {
                _live = live;
                _known = true;
            }
            if (_audio != null) _audio.MicGateOpen = live;
            ApplyMute(device, live, click: true);
        });
        return null;
    }

    private void SetLive(bool live, string target, bool click)
    {
        lock (_lock)
        {
            _live = live;
            _known = true;
        }
        if (_audio != null) _audio.MicGateOpen = live; // The cable mix reacts within a few ms.
        PostState();
        _queue.Post(() =>
        {
            using var device = Resolve(target);
            if (device == null)
            {
                _error = NoDeviceMessage(target);
                PostState();
                return;
            }
            ApplyMute(device, live, click);
        });
    }

    // ---------- Work queue ----------

    private void ApplyMute(MMDevice device, bool live, bool click)
    {
        try
        {
            var volume = device.AudioEndpointVolume;
            if (volume.Mute != !live) volume.Mute = !live;
            _deviceName = device.FriendlyName;
            _error = null;
            bool pttMode;
            lock (_lock) pttMode = _settings.PttMode;
            _mutedByPtt = !live && pttMode;
        }
        catch (Exception ex)
        {
            _error = "Could not change the microphone: " + ex.Message;
        }

        bool clickWanted;
        lock (_lock) clickWanted = _settings.ClickSound;
        if (click && clickWanted) PlayClick(live);
        PostState();
    }

    private MMDevice? Resolve(string target)
    {
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            if (target == "default")
            {
                return _enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                    ? _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                    : null;
            }
            var device = _enumerator.GetDevice(target);
            if (device.State == DeviceState.Active && device.DataFlow == DataFlow.Capture) return device;
            device.Dispose();
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string NoDeviceMessage(string target) =>
        target == "default" ? "No microphone is connected." : "The push-to-talk microphone is not connected.";

    /// <summary>A short, quiet blip in the default output: higher when the mic opens, lower when it closes.</summary>
    private void PlayClick(bool open)
    {
        try
        {
            _clicks.RemoveAll(c =>
            {
                if (c.PlaybackState != PlaybackState.Stopped) return false;
                c.Dispose();
                return true;
            });
            if (_clicks.Count > 4) return;

            using var device = _enumerator!.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            WaveFormat format = device.AudioClient.MixFormat;
            var tone = new ClickProvider(format.SampleRate, Math.Max(1, format.Channels), open ? 1320f : 880f);
            var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 30);
            output.Init(AudioService.IsFloat(format) && format.BitsPerSample == 32
                ? new ExactFloatProvider(tone, format)
                : new SampleToWaveProvider(tone));
            output.Play();
            _clicks.Add(output);
        }
        catch
        {
            // A missing click is harmless.
        }
    }

    private void PostState()
    {
        bool live, held, known, pttMode;
        string target;
        lock (_lock)
        {
            live = _live;
            held = _held > 0;
            known = _known;
            pttMode = _settings.PttMode;
            target = _settings.Target;
        }
        _postState(new { live, held, known, pttMode, target, deviceName = _deviceName, error = _error });
    }

    private static string Normalize(string? target) => string.IsNullOrWhiteSpace(target) ? "default" : target.Trim();

    private static PttSettings Copy(PttSettings s) => new()
    {
        PttMode = s.PttMode,
        Target = Normalize(s.Target),
        ReleaseDelayMs = Math.Clamp(s.ReleaseDelayMs, 0, 1000),
        ClickSound = s.ClickSound
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _releaseTimer.Dispose();
        if (_audio != null) _audio.MicGateOpen = true;

        string target;
        lock (_lock) target = _settings.Target;
        _queue.Invoke(() =>
        {
            // Don't leave the mic muted after the app exits because push-to-talk mode had muted it.
            if (_mutedByPtt)
            {
                using var device = Resolve(target);
                try { if (device != null) device.AudioEndpointVolume.Mute = false; } catch { }
            }
            foreach (var click in _clicks)
            {
                try { click.Dispose(); } catch { }
            }
            _clicks.Clear();
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 1500);
        _queue.Dispose();
    }

    /// <summary>A decaying sine blip, about 35 ms.</summary>
    private sealed class ClickProvider : ISampleProvider
    {
        private readonly int _length;
        private readonly float _step;
        private readonly float _decay;
        private int _position;
        private float _phase;
        private float _envelope = 0.12f;

        public ClickProvider(int sampleRate, int channels, float frequency)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _length = sampleRate * 35 / 1000;
            _step = 2f * MathF.PI * frequency / sampleRate;
            _decay = MathF.Pow(0.01f, 1f / _length);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int channels = WaveFormat.Channels;
            int frames = Math.Min(count / channels, _length - _position);
            for (int f = 0; f < frames; f++)
            {
                float v = MathF.Sin(_phase) * _envelope;
                _phase += _step;
                _envelope *= _decay;
                for (int c = 0; c < channels; c++) buffer[offset + f * channels + c] = v;
            }
            _position += frames;
            return frames * channels;
        }
    }

    /// <summary>Float samples as bytes in the device's exact mix format (WAVEFORMATEXTENSIBLE float).</summary>
    private sealed class ExactFloatProvider : IWaveProvider
    {
        private readonly ISampleProvider _source;
        private float[] _scratch = Array.Empty<float>();

        public ExactFloatProvider(ISampleProvider source, WaveFormat format)
        {
            _source = source;
            WaveFormat = format;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            int samples = count / 4;
            if (_scratch.Length < samples) _scratch = new float[samples];
            int read = _source.Read(_scratch, 0, samples);
            Buffer.BlockCopy(_scratch, 0, buffer, offset, read * 4);
            return read * 4;
        }
    }
}
