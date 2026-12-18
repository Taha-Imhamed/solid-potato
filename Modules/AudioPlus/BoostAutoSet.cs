using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// "Auto-set" for the mic booster: only when the user presses the button, listens to the mic for 5 s
/// (nothing is stored or played back) and picks the boost that brings the speaking level to the target.
/// Core Audio work runs on its own MTA queue.
/// </summary>
internal sealed class BoostAutoSet : IDisposable
{
    public const int Seconds = 5;

    private readonly WorkQueue _queue = new("AudioPlus boost auto-set");
    private readonly Action<object> _post;
    private readonly object _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private WasapiCapture? _capture;
    private float[] _take = Array.Empty<float>();
    private int _length;
    private WaveFormat? _format;
    private float[] _scratch = Array.Empty<float>();
    private double _target;
    private Action<double>? _done;
    private System.Threading.Timer? _ticker;
    private volatile bool _disposed;

    public BoostAutoSet(Action<object> post) => _post = post;

    public bool Listening => _capture != null;

    /// <summary>The result of listening: the boost to use (0–24 dB, 0.5 dB steps) or why there is none.</summary>
    public sealed record Pick(double? GainDb, double SpeechDb, string? Error);

    /// <summary>
    /// Speaking level = power average of the 50 ms windows within 30 dB of the loudest one (pauses don't
    /// count); boost = target - speaking level, clamped to 0–24 dB.
    /// </summary>
    public static Pick Choose(float[] samples, int count, int sampleRate, int channels, double targetDb)
    {
        channels = Math.Max(1, channels);
        int window = Math.Max(1, sampleRate / 20) * channels;
        var levels = new List<double>();
        for (int start = 0; start + window <= count; start += window)
        {
            double sum = 0;
            for (int i = start; i < start + window; i += channels)
            {
                double m = 0;
                for (int c = 0; c < channels; c++) m += samples[i + c];
                m /= channels;
                sum += m * m;
            }
            levels.Add(Math.Sqrt(sum / (window / channels)));
        }
        if (levels.Count == 0) return new Pick(null, -120, "Nothing was heard.");
        double loudest = levels.Max();
        double loudestDb = 20 * Math.Log10(Math.Max(loudest, 1e-9));
        var voiced = levels.Where(l => l > 0 && 20 * Math.Log10(l) > loudestDb - 30 && 20 * Math.Log10(l) > -70).ToList();
        if (voiced.Count < 10 || loudestDb < -65) return new Pick(null, loudestDb, "I didn't hear you talk. Check the mic isn't muted and talk for the whole 5 seconds.");
        double speech = Math.Sqrt(voiced.Average(l => l * l));
        double speechDb = 20 * Math.Log10(Math.Max(speech, 1e-9));
        double gain = Math.Round(Math.Clamp(targetDb - speechDb, 0, 24) * 2) / 2;
        return new Pick(gain, Math.Round(speechDb, 1), null);
    }

    /// <summary>Starts listening on <paramref name="micId"/> (empty = Windows default communications mic).</summary>
    public void Start(string micId, double targetDb, Action<double> done) => _queue.Post(() =>
    {
        DoStop();
        _target = targetDb;
        _done = done;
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
            }
            if (device == null)
            {
                if (!_enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)) throw new InvalidOperationException("No microphone is connected.");
                device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            var capture = new WasapiCapture(device, true, 20);
            var format = capture.WaveFormat;
            lock (_lock)
            {
                _format = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels);
                _take = new float[format.SampleRate * format.Channels * Seconds];
                _length = 0;
            }
            capture.DataAvailable += (_, e) =>
            {
                int n = AudioBits.ToFloat(e.Buffer, e.BytesRecorded, format, ref _scratch);
                bool full;
                lock (_lock)
                {
                    int take = Math.Min(n, _take.Length - _length);
                    Array.Copy(_scratch, 0, _take, _length, take);
                    _length += take;
                    full = _length >= _take.Length;
                }
                if (full) _queue.Post(Finish);
            };
            _device = device;
            _capture = capture;
            capture.StartRecording();
            _ticker ??= new System.Threading.Timer(_ => _queue.Post(Tick), null, Timeout.Infinite, Timeout.Infinite);
            _ticker.Change(0, 200);
            _post(new { state = "listening", progress = 0.0 });
        }
        catch (Exception ex)
        {
            DoStop();
            _post(new { state = "error", error = ex.Message });
        }
    });

    public void Cancel() => _queue.Post(() =>
    {
        if (_capture == null) return;
        DoStop();
        _post(new { state = "idle" });
    });

    private void Tick()
    {
        if (_capture == null || _disposed) return;
        double progress;
        lock (_lock) progress = _take.Length == 0 ? 0 : _length / (double)_take.Length;
        _post(new { state = "listening", progress = Math.Round(progress, 2) });
    }

    private void Finish()
    {
        if (_capture == null) return;
        float[] take;
        int length;
        WaveFormat? format;
        lock (_lock)
        {
            take = _take;
            length = _length;
            format = _format;
        }
        DoStop();
        if (format == null) return;
        var pick = Choose(take, length, format.SampleRate, format.Channels, _target);
        lock (_lock)
        {
            _take = Array.Empty<float>(); // drop the audio at once
            _length = 0;
        }
        if (pick.GainDb is double gain)
        {
            _post(new { state = "done", gainDb = gain, speechDb = pick.SpeechDb });
            try { _done?.Invoke(gain); } catch { }
        }
        else
        {
            _post(new { state = "error", error = pick.Error });
        }
    }

    private void DoStop()
    {
        _ticker?.Change(Timeout.Infinite, Timeout.Infinite);
        try { _capture?.StopRecording(); } catch { }
        try { _capture?.Dispose(); } catch { }
        _capture = null;
        try { _device?.Dispose(); } catch { }
        _device = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.Invoke(() =>
        {
            DoStop();
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 1500);
        _ticker?.Dispose();
        _queue.Dispose();
        lock (_lock) _take = Array.Empty<float>();
    }
}
