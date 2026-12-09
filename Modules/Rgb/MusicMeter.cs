using NAudio.Wave;

namespace MultiKeyDashboard.Modules.Rgb;

/// <summary>
/// Listens to what the default output plays (WASAPI loopback) and turns it into a loudness level
/// and beats: a beat is a block clearly louder than the recent average. Runs only while enabled.
/// </summary>
internal sealed class MusicMeter : IDisposable
{
    private readonly object _lock = new();
    private WasapiLoopbackCapture? _capture;
    private bool _running;
    private double _slow;      // ~1.5 s average energy
    private double _peak = 0.02; // slowly decaying peak (automatic gain)
    private long _lastBeat;

    /// <summary>1-100; higher = smaller jumps count as beats.</summary>
    public int Sensitivity { get; set; } = 60;

    /// <summary>Loudness 0-1 of the latest audio block (auto-gained).</summary>
    public double Level { get; private set; }

    /// <summary>Environment.TickCount64 of the latest audio block; no blocks arrive during silence.</summary>
    public long LastData { get; private set; }

    /// <summary>Number of beats so far.</summary>
    public int Beats { get; private set; }

    /// <summary>Environment.TickCount64 of the latest beat.</summary>
    public long LastBeat => _lastBeat;

    public string? Error { get; private set; }

    public void Start()
    {
        lock (_lock)
        {
            if (_running) return;
            _running = true;
        }
        Open();
    }

    public void Stop()
    {
        WasapiLoopbackCapture? capture;
        lock (_lock)
        {
            _running = false;
            capture = _capture;
            _capture = null;
        }
        Close(capture);
        Level = 0;
    }

    private void Open()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            capture.DataAvailable += OnData;
            capture.RecordingStopped += OnStopped;
            lock (_lock)
            {
                if (!_running)
                {
                    capture.Dispose();
                    return;
                }
                _capture = capture;
            }
            capture.StartRecording();
            Error = null;
        }
        catch (Exception ex)
        {
            Error = "Can't listen to the audio output: " + ex.Message;
            RetryLater();
        }
    }

    private static void Close(WasapiLoopbackCapture? capture)
    {
        if (capture == null) return;
        try
        {
            capture.StopRecording();
        }
        catch { }
        try { capture.Dispose(); } catch { }
    }

    /// <summary>The default device changed or was removed: reopen on the new default.</summary>
    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        WasapiLoopbackCapture? old;
        lock (_lock)
        {
            if (!_running || !ReferenceEquals(sender, _capture)) return;
            old = _capture;
            _capture = null;
        }
        _ = Task.Run(() => Close(old));
        RetryLater();
    }

    private void RetryLater()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            bool again;
            lock (_lock) again = _running && _capture == null;
            if (again) Open();
        });
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            if (sender is not WasapiLoopbackCapture capture || e.BytesRecorded <= 0) return;
            var format = capture.WaveFormat;
            double sum = 0;
            int count = 0;
            if (format.Encoding == WaveFormatEncoding.IeeeFloat || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32))
            {
                var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded - e.BytesRecorded % 4));
                for (int i = 0; i < span.Length; i++) sum += span[i] * span[i];
                count = span.Length;
            }
            else if (format.BitsPerSample == 16)
            {
                var span = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded - e.BytesRecorded % 2));
                for (int i = 0; i < span.Length; i++)
                {
                    double v = span[i] / 32768.0;
                    sum += v * v;
                }
                count = span.Length;
            }
            if (count == 0) return;

            double energy = Math.Sqrt(sum / count);
            double blockMs = format.AverageBytesPerSecond > 0 ? e.BytesRecorded * 1000.0 / format.AverageBytesPerSecond : 10;
            double slowAlpha = Math.Min(1, blockMs / 1500.0);
            double peakDecay = Math.Pow(0.5, blockMs / 4000.0); // peak halves every 4 s
            _slow += (energy - _slow) * slowAlpha;
            _peak = Math.Max(Math.Max(_peak * peakDecay, energy), 0.02);

            Level = Math.Clamp(energy / (_peak * 0.85), 0, 1);
            long now = Environment.TickCount64;
            LastData = now;

            double factor = 1.15 + (100 - Math.Clamp(Sensitivity, 1, 100)) / 100.0 * 0.9;
            if (energy > 0.015 && energy > _slow * factor && now - _lastBeat > 150)
            {
                _lastBeat = now;
                Beats++;
            }
        }
        catch
        {
            // Never throw from the capture thread.
        }
    }

    public void Dispose() => Stop();
}
