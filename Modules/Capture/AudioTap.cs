using System.IO;
using System.IO.Pipes;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>
/// System sound (WASAPI loopback) and optionally a microphone, captured with NAudio, mixed to 48 kHz stereo
/// float and streamed to ffmpeg through a named pipe (ffmpeg has no loopback input of its own).
/// <para>Sync: sample 0 of the stream is wall-clock time <see cref="StartMicros"/> (Unix µs). Every source is placed
/// on that timeline by arrival time (silence where Windows sends nothing, late audio dropped), and the stream is
/// written 120 ms behind real time. ffmpeg stamps the video with the same clock
/// (<c>setpts=(RTCTIME-start)/TB</c>), so both start from the same instant without guessing an offset.</para>
/// </summary>
internal sealed class AudioTap : IDisposable
{
    public const int Rate = 48000;
    private const int Channels = 2;
    private const int LagMs = 120;

    private readonly List<Source> _sources = new();
    private readonly NamedPipeServerStream _pipe;
    private readonly CaptureLog _log;
    private Thread? _writer;
    private volatile bool _stopping;
    private bool _disposed;

    public AudioTap(bool systemAudio, string? micId, CaptureLog log)
    {
        _log = log;
        PipePath = @"\\.\pipe\mkd-capture-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(PipePath[9..], PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        StartMicros = NowMicros();
        using var enumerator = new MMDeviceEnumerator();
        if (systemAudio)
        {
            try
            {
                var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _sources.Add(new Source(this, new WasapiLoopbackCapture(device), device, isMic: false));
            }
            catch (Exception ex)
            {
                Warning = "System sound is unavailable: " + ex.Message;
            }
        }
        if (!string.IsNullOrEmpty(micId))
        {
            try
            {
                var device = micId == "default"
                    ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
                    : enumerator.GetDevice(micId);
                _sources.Add(new Source(this, new WasapiCapture(device, true, 20), device, isMic: true));
            }
            catch (Exception ex)
            {
                Warning = "The microphone is unavailable: " + ex.Message;
            }
        }
        foreach (var s in _sources) s.Start();
    }

    /// <summary>\\.\pipe\... for ffmpeg's -i.</summary>
    public string PipePath { get; }

    /// <summary>Wall-clock time of sample 0, Unix microseconds (pass to setpts).</summary>
    public long StartMicros { get; }

    public string? Warning { get; private set; }
    public bool HasSources => _sources.Count > 0;

    /// <summary>Peak levels since the last read (0..1), -1 when the source is not used.</summary>
    public (float System, float Mic) TakePeaks()
    {
        float sys = -1, mic = -1;
        foreach (var s in _sources)
        {
            float p = s.TakePeak();
            if (s.IsMic) mic = Math.Max(mic, p); else sys = Math.Max(sys, p);
        }
        return (sys, mic);
    }

    /// <summary>Raised once if writing stops because ffmpeg went away (any thread).</summary>
    public event Action<string>? Failed;

    public static long NowMicros() => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;

    private long NowFrame() => (NowMicros() - StartMicros) * Rate / 1_000_000;

    /// <summary>Waits for ffmpeg (<paramref name="clientPid"/>) to open the pipe, then streams until stopped.</summary>
    public void BeginWriting(int clientPid)
    {
        _writer = new Thread(() => WriterLoop(clientPid)) { IsBackground = true, Name = "Capture audio pipe", Priority = ThreadPriority.AboveNormal };
        _writer.Start();
    }

    private void WriterLoop(int clientPid)
    {
        try
        {
            var connect = _pipe.WaitForConnectionAsync();
            if (!connect.Wait(TimeSpan.FromSeconds(20)) || _stopping)
            {
                if (!_stopping) Failed?.Invoke("ffmpeg did not open the audio pipe.");
                return;
            }
            // Only the ffmpeg we started may read the audio.
            if (!CaptureNative.GetNamedPipeClientProcessId(_pipe.SafePipeHandle.DangerousGetHandle(), out uint pid) || pid != clientPid)
            {
                _log.Write($"Audio pipe opened by an unexpected process ({pid}); closed.");
                Failed?.Invoke("Another program opened the audio pipe; recording stopped.");
                return;
            }

            long written = 0;
            long lagFrames = Rate * LagMs / 1000;
            var mix = new float[Rate * Channels];
            var temp = new float[Rate * Channels];
            var bytes = new byte[Rate * Channels * 4];
            while (!_stopping)
            {
                long due = NowFrame() - lagFrames - written;
                if (due <= 0)
                {
                    Thread.Sleep(10);
                    continue;
                }
                int frames = (int)Math.Min(due, Rate); // at most 1 s per write
                int samples = frames * Channels;
                Array.Clear(mix, 0, samples);
                foreach (var s in _sources)
                {
                    s.Fifo.Read(written, temp, frames);
                    for (int i = 0; i < samples; i++) mix[i] += temp[i];
                }
                for (int i = 0; i < samples; i++) mix[i] = Math.Clamp(mix[i], -1f, 1f);
                Buffer.BlockCopy(mix, 0, bytes, 0, samples * 4);
                _pipe.Write(bytes, 0, samples * 4);
                written += frames;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or AggregateException)
        {
            if (!_stopping) Failed?.Invoke("The audio stream to ffmpeg closed.");
        }
        catch (Exception ex)
        {
            if (!_stopping) Failed?.Invoke("Audio capture failed: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        foreach (var s in _sources) s.Dispose();
        try { _pipe.Dispose(); } catch { }
        _writer?.Join(1500);
    }

    /// <summary>One WASAPI capture, converted to 48 kHz stereo float on the shared timeline.</summary>
    private sealed class Source : IDisposable
    {
        private readonly AudioTap _owner;
        private readonly IWaveIn _capture;
        private readonly MMDevice _device;
        private readonly WaveFormat _format;
        private readonly bool _float;
        private readonly double _step;
        private double _pos;          // resampler position within the pending input
        private float _lastL, _lastR; // previous input frame for linear interpolation
        private float[] _out = new float[8192];
        private float _peak;

        public Source(AudioTap owner, IWaveIn capture, MMDevice device, bool isMic)
        {
            _owner = owner;
            _capture = capture;
            _device = device;
            IsMic = isMic;
            _format = capture.WaveFormat;
            _float = _format.Encoding == WaveFormatEncoding.IeeeFloat ||
                     (_format.Encoding == WaveFormatEncoding.Extensible && _format.BitsPerSample == 32 &&
                      ((WaveFormatExtensible)_format).SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
            _step = _format.SampleRate / (double)Rate;
            Fifo = new TimelineRing(owner);
            capture.DataAvailable += OnData;
        }

        public bool IsMic { get; }
        public TimelineRing Fifo { get; }

        public void Start() => _capture.StartRecording();

        public float TakePeak()
        {
            float p = _peak;
            _peak = 0;
            return p;
        }

        private float Sample(byte[] b, int offset)
        {
            if (_float) return BitConverter.ToSingle(b, offset);
            return _format.BitsPerSample switch
            {
                16 => BitConverter.ToInt16(b, offset) / 32768f,
                24 => ((b[offset] << 8 | b[offset + 1] << 16 | b[offset + 2] << 24) >> 8) / 8388608f,
                32 => BitConverter.ToInt32(b, offset) / 2147483648f,
                _ => 0
            };
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            try
            {
                int ch = Math.Max(1, _format.Channels);
                int bytesPerSample = _format.BitsPerSample / 8;
                int frameBytes = bytesPerSample * ch;
                int inFrames = e.BytesRecorded / frameBytes;
                if (inFrames <= 0) return;
                int maxOut = (int)(inFrames / _step) + 4;
                if (_out.Length < maxOut * 2) _out = new float[maxOut * 2];

                int n = 0;
                float peak = _peak;
                // Linear resampling to 48 kHz (a no-op path when the device already runs at 48 kHz).
                for (int i = 0; i < inFrames; i++)
                {
                    int o = i * frameBytes;
                    float l = Sample(e.Buffer, o);
                    float r = ch > 1 ? Sample(e.Buffer, o + bytesPerSample) : l;
                    if (_step == 1.0)
                    {
                        _out[n++] = l;
                        _out[n++] = r;
                    }
                    else
                    {
                        while (_pos <= 1.0)
                        {
                            float t = (float)_pos;
                            _out[n++] = _lastL + (l - _lastL) * t;
                            _out[n++] = _lastR + (r - _lastR) * t;
                            _pos += _step;
                        }
                        _pos -= 1.0;
                    }
                    _lastL = l;
                    _lastR = r;
                    float a = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (a > peak) peak = a;
                }
                _peak = peak;
                Fifo.Write(_out, n / 2);
            }
            catch
            {
                // Never throw on the capture thread.
            }
        }

        public void Dispose()
        {
            try { _capture.DataAvailable -= OnData; } catch { }
            try { _capture.StopRecording(); } catch { }
            try { _capture.Dispose(); } catch { }
            try { _device.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// 10 s of stereo audio indexed by timeline frame. Packets land where they arrived on the wall clock
    /// (gaps become silence), and reads by absolute frame never block.
    /// </summary>
    private sealed class TimelineRing
    {
        private const int Capacity = Rate * 10;
        private const long Tolerance = Rate * 40 / 1000;
        private readonly AudioTap _owner;
        private readonly float[] _ring = new float[Capacity * Channels];
        private readonly object _lock = new();
        private long _writeFrame;
        private long _readFrame;

        public TimelineRing(AudioTap owner) => _owner = owner;

        public void Write(float[] data, int frames)
        {
            if (frames <= 0) return;
            long arrivalStart = _owner.NowFrame() - frames;
            lock (_lock)
            {
                if (_writeFrame < arrivalStart - Tolerance)
                {
                    long gap = Math.Min(arrivalStart - _writeFrame, Capacity);
                    for (long f = 0; f < gap; f++) Array.Clear(_ring, (int)((_writeFrame + f) % Capacity) * Channels, Channels);
                    _writeFrame = arrivalStart;
                }
                int skip = 0;
                if (_writeFrame < _readFrame)
                {
                    skip = (int)Math.Min(frames, _readFrame - _writeFrame); // too late: already streamed
                    _writeFrame += skip;
                }
                for (int f = skip; f < frames; f++)
                {
                    int slot = (int)(_writeFrame % Capacity) * Channels;
                    _ring[slot] = data[f * 2];
                    _ring[slot + 1] = data[f * 2 + 1];
                    _writeFrame++;
                }
            }
        }

        /// <summary>Copies <paramref name="frames"/> frames starting at timeline frame <paramref name="start"/> (silence where none).</summary>
        public void Read(long start, float[] buffer, int frames)
        {
            lock (_lock)
            {
                for (int f = 0; f < frames; f++)
                {
                    long frame = start + f;
                    bool have = frame < _writeFrame && frame >= _writeFrame - Capacity;
                    int o = f * Channels;
                    if (have)
                    {
                        int slot = (int)(frame % Capacity) * Channels;
                        buffer[o] = _ring[slot];
                        buffer[o + 1] = _ring[slot + 1];
                    }
                    else
                    {
                        buffer[o] = 0;
                        buffer[o + 1] = 0;
                    }
                }
                _readFrame = Math.Max(_readFrame, start + frames);
            }
        }
    }
}
