using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// "Test my mic": records up to 10 s from a chosen mic into memory with a live level meter, then plays it
/// back on a chosen output, optionally through the current mic effects. Nothing is written to disk; the
/// take is dropped on the next test, on <see cref="Clear"/> and when the app closes.
/// All Core Audio work runs on one MTA work queue.
/// <para>A/B ("Studio voice"): records 5 s, then plays the take through the mic effects, a short pause,
/// and the raw take, so the two can be compared.</para>
/// </summary>
internal sealed class MicTester : IDisposable
{
    public const int MaxSeconds = 10;

    private readonly WorkQueue _queue = new("AudioPlus mic test");
    private readonly MicFxShared _fx;
    private readonly Action<object> _post;
    private readonly object _lock = new();

    // Guarded by _lock
    private float[] _take = Array.Empty<float>();
    private int _length;
    private int _limit;
    private WaveFormat? _format;
    private float _livePeak;
    private float _liveRmsSum;
    private int _liveRmsCount;

    // Work queue
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _micDevice;
    private WasapiCapture? _capture;
    private MMDevice? _outDevice;
    private WasapiOut? _player;
    private IPlayPosition? _position;
    private int _limitSeconds = MaxSeconds;
    private (string OutputId, int Volume)? _abPending;
    private string _state = "idle"; // idle | recording | ready | playing
    private string? _error;
    private Stats? _stats;
    private readonly System.Threading.Timer _ticker;
    private float[] _scratch = Array.Empty<float>();
    private volatile bool _disposed;

    public MicTester(MicFxShared fx, Action<object> post)
    {
        _fx = fx;
        _post = post;
        _ticker = new System.Threading.Timer(_ => _queue.Post(Tick), null, Timeout.Infinite, Timeout.Infinite);
    }

    public sealed record Stats(double Seconds, double PeakDb, double AverageDb, string Verdict, string Hint);

    // ================= Commands (any thread) =================

    public void StartRecording(string micId) => _queue.Post(() => { _abPending = null; DoStartRecording(micId, MaxSeconds); });

    /// <summary>A/B: records <paramref name="seconds"/> s, then plays processed, a pause, and raw.</summary>
    public void StartAb(string micId, string outputId, int volume, int seconds = 5) => _queue.Post(() =>
    {
        _abPending = null;
        DoStopRecording(post: false);
        DoStopPlayback(post: false);
        _abPending = (outputId, volume);
        DoStartRecording(micId, Math.Clamp(seconds, 1, MaxSeconds));
        if (_state != "recording") _abPending = null;
    });
    public void StopRecording() => _queue.Post(() => DoStopRecording(post: true));
    public void Play(string outputId, bool withEffects, int volume) => _queue.Post(() => DoPlay(outputId, withEffects, volume));
    public void StopPlayback() => _queue.Post(() => DoStopPlayback(post: true));

    /// <summary>Drops the take (frees the memory).</summary>
    public void Clear() => _queue.Post(() =>
    {
        DoStopRecording(post: false);
        DoStopPlayback(post: false);
        lock (_lock)
        {
            _take = Array.Empty<float>();
            _length = 0;
            _format = null;
        }
        _stats = null;
        _error = null;
        _state = "idle";
        PostState();
    });

    public void RequestState() => _queue.Post(PostState);

    // ================= Work queue =================

    private void DoStartRecording(string micId, int seconds)
    {
        DoStopRecording(post: false);
        DoStopPlayback(post: false);
        _error = null;
        _stats = null;
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            MMDevice? device = null;
            if (!string.IsNullOrEmpty(micId))
            {
                try
                {
                    device = _enumerator.GetDevice(micId);
                    if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Capture) { device.Dispose(); device = null; }
                }
                catch
                {
                    device = null;
                }
                if (device == null) throw new InvalidOperationException("That microphone is not connected.");
            }
            else
            {
                if (!_enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
                    throw new InvalidOperationException("No microphone is connected.");
                device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }

            var capture = new WasapiCapture(device, true, 20);
            var format = capture.WaveFormat;
            lock (_lock)
            {
                _format = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
                int size = format.SampleRate * format.Channels * MaxSeconds;
                if (_take.Length != size) _take = new float[size];
                _limitSeconds = seconds;
                _limit = format.SampleRate * format.Channels * seconds;
                _length = 0;
                _livePeak = 0;
                _liveRmsSum = 0;
                _liveRmsCount = 0;
            }
            capture.DataAvailable += (_, e) => OnData(e.Buffer, e.BytesRecorded, format);
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) _queue.Post(() => { _error = "The microphone stopped: " + e.Exception.Message; DoStopRecording(post: true); });
            };
            _micDevice = device;
            _capture = capture;
            capture.StartRecording();
            _state = "recording";
            _ticker.Change(0, 66);
        }
        catch (Exception ex)
        {
            DoStopRecording(post: false);
            _error = ex.Message;
            _state = HasTake() ? "ready" : "idle";
        }
        PostState();
    }

    /// <summary>Capture thread: appends to the take and feeds the live meter.</summary>
    private void OnData(byte[] data, int bytes, WaveFormat format)
    {
        int samples = AudioBits.ToFloat(data, bytes, format, ref _scratch);
        bool full;
        lock (_lock)
        {
            int room = Math.Min(_take.Length, _limit) - _length;
            int n = Math.Min(room, samples);
            Array.Copy(_scratch, 0, _take, _length, n);
            _length += n;
            for (int i = 0; i < n; i++)
            {
                float v = Math.Abs(_scratch[i]);
                if (v > _livePeak) _livePeak = v;
                _liveRmsSum += _scratch[i] * _scratch[i];
            }
            _liveRmsCount += n;
            full = _length >= Math.Min(_take.Length, _limit);
        }
        if (full) _queue.Post(() => { if (_state == "recording") DoStopRecording(post: true); });
    }

    private void DoStopRecording(bool post)
    {
        if (_capture == null) return;
        try { _capture.StopRecording(); } catch { }
        try { _capture.Dispose(); } catch { }
        _capture = null;
        try { _micDevice?.Dispose(); } catch { }
        _micDevice = null;
        if (_state == "recording")
        {
            _stats = Analyse();
            _state = HasTake() ? "ready" : "idle";
            if (!HasTake()) _error ??= "Nothing was recorded. Check that the microphone is not muted.";
        }
        if (_state != "playing") _ticker.Change(Timeout.Infinite, Timeout.Infinite);
        if (_abPending is { } ab && _state == "ready")
        {
            _abPending = null;
            DoPlay(ab.OutputId, withEffects: true, ab.Volume, abCompare: true);
            return;
        }
        _abPending = null;
        if (post) PostState();
    }

    private bool HasTake()
    {
        lock (_lock) return _length > 0 && _format != null;
    }

    private void DoPlay(string outputId, bool withEffects, int volume, bool abCompare = false)
    {
        if (_state == "recording") DoStopRecording(post: false);
        DoStopPlayback(post: false);
        float[] take;
        int length;
        WaveFormat? format;
        lock (_lock)
        {
            take = _take;
            length = _length;
            format = _format;
        }
        if (length == 0 || format == null)
        {
            _error = "Record a test first.";
            PostState();
            return;
        }

        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            MMDevice? device = null;
            if (!string.IsNullOrEmpty(outputId))
            {
                try
                {
                    device = _enumerator.GetDevice(outputId);
                    if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render) { device.Dispose(); device = null; }
                }
                catch
                {
                    device = null;
                }
                if (device == null) throw new InvalidOperationException("That output is not connected.");
            }
            else
            {
                if (!_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                    throw new InvalidOperationException("No sound output is connected.");
                device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }

            // A copy: a new recording can't change what is playing.
            var copy = new float[length];
            Array.Copy(take, copy, length);
            ISampleProvider chain;
            IPlayPosition position;
            if (abCompare)
            {
                var ab = new AbPlayback(copy, format, new MicFxProcessor(_fx, format.SampleRate));
                position = ab;
                chain = ab;
            }
            else
            {
                var plain = new PlaybackPosition(copy, format);
                position = plain;
                chain = plain;
                if (withEffects) chain = new EffectsProvider(chain, new MicFxProcessor(_fx, format.SampleRate));
            }
            chain = new VolumeSampleProvider(chain) { Volume = Math.Clamp(volume, 0, 150) / 100f };

            var player = AudioBits.CreateOutput(device, chain);
            player.PlaybackStopped += (_, e) => _queue.Post(() =>
            {
                if (!ReferenceEquals(_player, player)) return;
                if (e.Exception != null) _error = "Playback stopped: " + e.Exception.Message;
                DoStopPlayback(post: true);
            });
            _outDevice = device;
            _player = player;
            _position = position;
            player.Play();
            _state = "playing";
            _error = null;
            _ticker.Change(0, 66);
        }
        catch (Exception ex)
        {
            DoStopPlayback(post: false);
            _error = ex.Message;
        }
        PostState();
    }

    private void DoStopPlayback(bool post)
    {
        if (_player == null) return;
        var player = _player;
        _player = null;
        try { player.Stop(); } catch { }
        try { player.Dispose(); } catch { }
        try { _outDevice?.Dispose(); } catch { }
        _outDevice = null;
        _position = null;
        if (_state == "playing") _state = HasTake() ? "ready" : "idle";
        _ticker.Change(Timeout.Infinite, Timeout.Infinite);
        if (post) PostState();
    }

    /// <summary>Peak and speech level of the take, and a plain-language verdict.</summary>
    private Stats Analyse()
    {
        float[] take;
        int length;
        WaveFormat? format;
        lock (_lock)
        {
            take = _take;
            length = _length;
            format = _format;
        }
        if (format == null || length == 0) return new Stats(0, -120, -120, "none", "Nothing was recorded.");

        float peak = 0f;
        for (int i = 0; i < length; i++) peak = Math.Max(peak, Math.Abs(take[i]));

        // Average over the 50 ms windows where you were talking (louder than 30 dB below the loudest window),
        // so pauses don't drag the number down.
        int window = format.SampleRate * format.Channels / 20;
        var levels = new List<double>();
        for (int start = 0; start + window <= length; start += window)
        {
            double sum = 0;
            for (int i = start; i < start + window; i++) sum += take[i] * (double)take[i];
            levels.Add(Math.Sqrt(sum / window));
        }
        double loudest = levels.Count > 0 ? levels.Max() : 0;
        var voiced = levels.Where(l => l > 0 && 20 * Math.Log10(l) > 20 * Math.Log10(Math.Max(loudest, 1e-9)) - 30 && 20 * Math.Log10(l) > -65).ToList();
        double average = voiced.Count > 0 ? Math.Sqrt(voiced.Average(l => l * l)) : (levels.Count > 0 ? Math.Sqrt(levels.Average(l => l * l)) : 0);

        double peakDb = Math.Round(AudioBits.Db(peak), 1);
        double avgDb = Math.Round(AudioBits.Db((float)average), 1);
        double seconds = Math.Round(length / (double)(format.SampleRate * format.Channels), 1);

        string verdict;
        string hint;
        if (peakDb >= -0.5)
        {
            verdict = "clipping";
            hint = "Too loud: the loudest parts are cut off and sound distorted. Lower the mic level in Windows Sound settings or move back a little.";
        }
        else if (avgDb < -42 || peakDb < -24)
        {
            verdict = "quiet";
            hint = "Too quiet: people will struggle to hear you. Raise the mic level in Windows Sound settings or move closer.";
        }
        else if (avgDb > -12)
        {
            verdict = "loud";
            hint = "Very loud: close to clipping. Lower the mic level a little for some headroom.";
        }
        else
        {
            verdict = "good";
            hint = "Good level: clear, with room to spare.";
        }
        return new Stats(seconds, peakDb, avgDb, verdict, hint);
    }

    private void Tick()
    {
        if (_disposed) return;
        if (_state == "recording")
        {
            float peak;
            float rms;
            double seconds;
            lock (_lock)
            {
                peak = _livePeak;
                rms = _liveRmsCount > 0 ? MathF.Sqrt(_liveRmsSum / _liveRmsCount) : 0f;
                _livePeak = 0;
                _liveRmsSum = 0;
                _liveRmsCount = 0;
                seconds = _format == null ? 0 : _length / (double)(_format.SampleRate * _format.Channels);
            }
            _post(new { kind = "level", state = _state, seconds = Math.Round(seconds, 2), peak = Math.Round(AudioBits.Db(peak), 1), rms = Math.Round(AudioBits.Db(rms), 1) });
        }
        else if (_state == "playing" && _position != null)
        {
            _post(new { kind = "level", state = _state, seconds = Math.Round(_position.Seconds, 2), peak = Math.Round(AudioBits.Db(_position.Peak()), 1), rms = -120.0, ab = _position.Segment });
        }
    }

    private void PostState()
    {
        if (_disposed) return;
        double seconds;
        lock (_lock) seconds = _format == null ? 0 : _length / (double)(_format.SampleRate * _format.Channels);
        _post(new
        {
            kind = "state",
            state = _state,
            seconds = Math.Round(seconds, 2),
            maxSeconds = _state == "recording" ? _limitSeconds : MaxSeconds,
            error = _error,
            stats = _stats,
            ab = _abPending != null ? "recording" : (_state == "playing" ? _position?.Segment : null)
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _ticker.Dispose();
        _queue.Invoke(() =>
        {
            DoStopRecording(post: false);
            DoStopPlayback(post: false);
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 1500);
        _disposed = true;
        _queue.Dispose();
        lock (_lock) _take = Array.Empty<float>();
    }

    private interface IPlayPosition
    {
        double Seconds { get; }
        float Peak();
        /// <summary>"processed" / "raw" during an A/B playback, else null.</summary>
        string? Segment { get; }
    }

    /// <summary>
    /// A/B playback of one take: through the mic effects, 0.6 s of silence, then the raw take.
    /// The effects run on their own copy, so the raw half is untouched.
    /// </summary>
    private sealed class AbPlayback : ISampleProvider, IPlayPosition
    {
        private readonly float[] _processed;
        private readonly float[] _raw;
        private readonly int _gap;
        private int _pos;
        private float _peak;

        public AbPlayback(float[] take, WaveFormat format, IMicProcessor processor)
        {
            WaveFormat = format;
            _raw = take;
            _processed = (float[])take.Clone();
            int block = format.SampleRate / 50 * format.Channels;
            for (int i = 0; i < _processed.Length; i += block)
            {
                int n = Math.Min(block, _processed.Length - i);
                n -= n % format.Channels;
                if (n <= 0) break;
                try { processor.Process(_processed, i, n, format.Channels); } catch { }
            }
            _gap = (int)(format.SampleRate * 0.6) * format.Channels;
        }

        public WaveFormat WaveFormat { get; }
        private int Total => _processed.Length + _gap + _raw.Length;
        public double Seconds => Volatile.Read(ref _pos) / (double)(WaveFormat.SampleRate * WaveFormat.Channels);
        public string? Segment => Volatile.Read(ref _pos) < _processed.Length + _gap / 2 ? "processed" : "raw";

        public float Peak()
        {
            float p = _peak;
            _peak = 0;
            return p;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, Total - _pos);
            if (n <= 0) return 0;
            float peak = _peak;
            for (int i = 0; i < n; i++)
            {
                int p = _pos + i;
                float v = p < _processed.Length ? _processed[p]
                    : p < _processed.Length + _gap ? 0f
                    : _raw[p - _processed.Length - _gap];
                buffer[offset + i] = v;
                peak = Math.Max(peak, Math.Abs(v));
            }
            _peak = peak;
            Volatile.Write(ref _pos, _pos + n);
            return n;
        }
    }

    /// <summary>Plays the take once (ends with 0 so WasapiOut stops) and tracks where it is.</summary>
    private sealed class PlaybackPosition : ISampleProvider, IPlayPosition
    {
        private readonly float[] _data;
        private int _pos;
        private float _peak;

        public PlaybackPosition(float[] data, WaveFormat format)
        {
            _data = data;
            WaveFormat = format;
        }

        public WaveFormat WaveFormat { get; }
        public double Seconds => Volatile.Read(ref _pos) / (double)(WaveFormat.SampleRate * WaveFormat.Channels);
        public string? Segment => null;

        public float Peak()
        {
            float p = _peak;
            _peak = 0;
            return p;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _data.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(_data, _pos, buffer, offset, n);
            float peak = _peak;
            for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buffer[offset + i]));
            _peak = peak;
            Volatile.Write(ref _pos, _pos + n);
            return n;
        }
    }

    /// <summary>Runs the mic effects (the same processor as the soundboard mic) over the take.</summary>
    private sealed class EffectsProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly IMicProcessor _processor;

        public EffectsProvider(ISampleProvider source, IMicProcessor processor)
        {
            _source = source;
            _processor = processor;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            if (read > 0)
            {
                try { _processor.Process(buffer, offset, read, WaveFormat.Channels); } catch { }
            }
            return read;
        }
    }
}
