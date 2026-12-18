using System.IO;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Finds the process of an app (Discord) that is playing sound, and checks that capturing its process
/// tree can only ever include that app: a browser launched from a Discord link would be a child of
/// Discord, and capturing it would send the OmeTV strangers back to themselves.
/// </summary>
internal static class AppAudioFinder
{
    public sealed record Session(int Pid, string Exe, bool Active, float Peak, string DeviceId, string DeviceName);

    public sealed record Pick(int CapturePid, bool FromSession, bool Active, string? Error, IReadOnlyList<Session> Sessions);

    /// <summary>Every render audio session of every active output (read-only).</summary>
    public static List<Session> Sessions(List<ProcessTree.Entry>? snapshot = null)
    {
        snapshot ??= ProcessTree.Snapshot();
        var exeOf = snapshot.GroupBy(e => e.Pid).ToDictionary(g => g.Key, g => g.First().Exe);
        var result = new List<Session>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device)
            {
                try
                {
                    var sessions = device.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        int pid = (int)s.GetProcessID;
                        if (pid == 0 || !exeOf.TryGetValue(pid, out var exe)) continue;
                        float peak = 0f;
                        try { peak = s.AudioMeterInformation.MasterPeakValue; } catch { }
                        result.Add(new Session(pid, exe, s.State == AudioSessionState.AudioSessionStateActive, peak, device.ID, device.FriendlyName));
                    }
                }
                catch
                {
                    // A device that went away mid-scan.
                }
            }
        }
        return result;
    }

    /// <summary>
    /// The pid to capture (with its process tree) for <paramref name="exe"/>: the process that owns the
    /// loudest active audio session, else any process of the app with a session, else the app's root
    /// process. Returns an error when the tree contains anything that is not the app itself.
    /// </summary>
    public static Pick Find(string exe, List<ProcessTree.Entry>? snapshot = null, List<Session>? sessions = null)
    {
        exe = exe.ToLowerInvariant();
        snapshot ??= ProcessTree.Snapshot();
        sessions ??= Sessions(snapshot);
        var mine = sessions.Where(s => s.Exe == exe).ToList();
        if (!snapshot.Any(e => e.Exe == exe)) return new Pick(0, false, false, null, mine);

        int pid;
        bool fromSession;
        bool active;
        var best = mine.OrderByDescending(s => s.Active).ThenByDescending(s => s.Peak).FirstOrDefault();
        if (best != null)
        {
            pid = best.Pid;
            fromSession = true;
            active = best.Active;
        }
        else
        {
            var roots = ProcessTree.RootsOfExe(exe, snapshot);
            if (roots.Count == 0) return new Pick(0, false, false, null, mine);
            pid = roots[0];
            fromSession = false;
            active = false;
        }

        string? foreign = ForeignDescendant(pid, exe, snapshot);
        if (foreign != null)
        {
            return new Pick(0, fromSession, active,
                $"{foreign} was started from {Path.GetFileNameWithoutExtension(exe)}, so its sound would be mixed in too. Close it and start it from the Start menu instead.", mine);
        }
        return new Pick(pid, fromSession, active, null, mine);
    }

    /// <summary>The first process under <paramref name="pid"/> that is not the app itself (same exe name family), or null.</summary>
    public static string? ForeignDescendant(int pid, string exe, List<ProcessTree.Entry> snapshot)
    {
        string family = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        var children = snapshot.GroupBy(e => e.ParentPid).ToDictionary(g => g.Key, g => g.Where(c => c.Pid != c.ParentPid).ToList());
        var stack = new Stack<int>();
        var seen = new HashSet<int> { pid };
        stack.Push(pid);
        while (stack.Count > 0)
        {
            int current = stack.Pop();
            if (!children.TryGetValue(current, out var list)) continue;
            foreach (var child in list)
            {
                if (!seen.Add(child.Pid)) continue;
                if (!child.Exe.StartsWith(family, StringComparison.Ordinal)) return child.Exe;
                stack.Push(child.Pid);
            }
        }
        return null;
    }
}

/// <summary>
/// A real-time FIFO between a capture thread and an output: never blocks, fills with silence on
/// underrun (and waits for a little audio before resuming), and drops the oldest audio when it grows
/// past <c>maxLatencyMs</c>, so latency stays bounded.
/// </summary>
internal sealed class LiveFifo : ISampleProvider
{
    private readonly object _lock = new();
    private readonly float[] _ring;
    private readonly int _channels;
    private readonly int _maxSamples;
    private readonly int _resumeSamples;
    private int _read;
    private int _count;
    private bool _starved = true;

    public LiveFifo(int sampleRate, int channels, int maxLatencyMs = 120)
    {
        _channels = Math.Max(1, channels);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, _channels);
        _maxSamples = Math.Max(_channels * 64, sampleRate * _channels * maxLatencyMs / 1000);
        _resumeSamples = sampleRate * _channels * 20 / 1000;
        _ring = new float[_maxSamples * 2];
    }

    public WaveFormat WaveFormat { get; }

    public void Write(float[] data, int samples)
    {
        samples -= samples % _channels;
        lock (_lock)
        {
            int start = 0;
            if (samples > _ring.Length) start = samples - _ring.Length;
            for (int i = start; i < samples; i++)
            {
                _ring[(_read + _count) % _ring.Length] = data[i];
                if (_count < _ring.Length) _count++;
                else _read = (_read + 1) % _ring.Length;
            }
            if (_count > _maxSamples)
            {
                int drop = _count - _maxSamples / 2;
                drop -= drop % _channels;
                _read = (_read + drop) % _ring.Length;
                _count -= drop;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            if (_starved && _count >= _resumeSamples) _starved = false;
            int n = _starved ? 0 : Math.Min(count, _count);
            n -= n % _channels;
            for (int i = 0; i < n; i++) buffer[offset + i] = _ring[(_read + i) % _ring.Length];
            _read = (_read + n) % _ring.Length;
            _count -= n;
            if (n < count)
            {
                Array.Clear(buffer, offset + n, count - n);
                if (n == 0 || _count == 0) _starved = true;
            }
        }
        return count;
    }
}

/// <summary>
/// "Me" + "Friend" mix for the virtual cable (48 kHz stereo float): per-source volume with smoothing,
/// per-source meters, and a soft ceiling so two loud voices never clip.
/// </summary>
internal sealed class DuoMixer : ISampleProvider
{
    private readonly ISampleProvider? _me;
    private readonly ISampleProvider _friend;
    private float[] _scratch = new float[4096];
    private volatile float _meTarget = 1f;
    private volatile float _friendTarget = 1f;
    private float _meGain = 1f;
    private float _friendGain = 1f;
    private float _mePeak;
    private float _friendPeak;
    private float _outPeak;

    public DuoMixer(ISampleProvider? me, ISampleProvider friend)
    {
        if (me != null && (me.WaveFormat.SampleRate != 48000 || me.WaveFormat.Channels != 2)) throw new ArgumentException("me must be 48 kHz stereo");
        if (friend.WaveFormat.SampleRate != 48000 || friend.WaveFormat.Channels != 2) throw new ArgumentException("friend must be 48 kHz stereo");
        _me = me;
        _friend = friend;
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public void SetVolumes(int mePercent, int friendPercent)
    {
        _meTarget = Math.Clamp(mePercent, 0, 150) / 100f;
        _friendTarget = Math.Clamp(friendPercent, 0, 150) / 100f;
    }

    /// <summary>Peaks since the last call (0..1, after volume): me, friend, output.</summary>
    public (float Me, float Friend, float Out) TakePeaks()
    {
        var r = (_mePeak, _friendPeak, _outPeak);
        _mePeak = 0f;
        _friendPeak = 0f;
        _outPeak = 0f;
        return r;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (_scratch.Length < count) _scratch = new float[count];
        const float step = 1f / 2400f; // 50 ms volume glide

        int got = _friend.Read(_scratch, 0, count);
        if (got < count) Array.Clear(_scratch, got, count - got);
        float fp = _friendPeak;
        float ft = _friendTarget;
        for (int i = 0; i < count; i++)
        {
            if (_friendGain < ft) _friendGain = Math.Min(ft, _friendGain + step);
            else if (_friendGain > ft) _friendGain = Math.Max(ft, _friendGain - step);
            float v = _scratch[i] * _friendGain;
            buffer[offset + i] = v;
            float a = Math.Abs(v);
            if (a > fp) fp = a;
        }
        _friendPeak = fp;

        if (_me != null)
        {
            got = _me.Read(_scratch, 0, count);
            if (got < count) Array.Clear(_scratch, got, count - got);
            float mp = _mePeak;
            float mt = _meTarget;
            for (int i = 0; i < count; i++)
            {
                if (_meGain < mt) _meGain = Math.Min(mt, _meGain + step);
                else if (_meGain > mt) _meGain = Math.Max(mt, _meGain - step);
                float v = _scratch[i] * _meGain;
                buffer[offset + i] += v;
                float a = Math.Abs(v);
                if (a > mp) mp = a;
            }
            _mePeak = mp;
        }

        float op = _outPeak;
        for (int i = 0; i < count; i++)
        {
            float v = buffer[offset + i];
            if (!float.IsFinite(v)) v = 0f;
            float a = Math.Abs(v);
            if (a > 0.9f) v = MathF.CopySign(0.9f + 0.09f * MathF.Tanh((a - 0.9f) / 0.09f), v);
            buffer[offset + i] = v;
            if (a > op) op = a;
        }
        _outPeak = op;
        return count;
    }
}

/// <summary>48 kHz stereo silence, or whatever source is plugged in at the moment (swapped when Discord restarts).</summary>
internal sealed class SwitchSource : ISampleProvider
{
    private volatile ISampleProvider? _current;

    public ISampleProvider? Current
    {
        get => _current;
        set => _current = value;
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public int Read(float[] buffer, int offset, int count)
    {
        var source = _current;
        int n = source == null ? 0 : source.Read(buffer, offset, count);
        if (n < count) Array.Clear(buffer, offset + Math.Max(0, n), count - Math.Max(0, n));
        return count;
    }
}

/// <summary>Runs the mic effects (booster, studio voice, ...) over a 48 kHz stereo stream, plus the push-to-talk gate.</summary>
internal sealed class ProcessedMic : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly IMicProcessor _processor;
    private readonly Func<bool> _gateOpen;
    private float _gate = 1f;

    public ProcessedMic(ISampleProvider source, IMicProcessor processor, Func<bool> gateOpen)
    {
        _source = source;
        _processor = processor;
        _gateOpen = gateOpen;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read <= 0) return read;
        try { _processor.Process(buffer, offset, read, WaveFormat.Channels); } catch { }
        float target = _gateOpen() ? 1f : 0f;
        if (target == 1f && _gate >= 1f) return read;
        const float step = 1f / 480f; // 10 ms
        for (int i = 0; i < read; i++)
        {
            if (i % WaveFormat.Channels == 0) _gate = target > _gate ? Math.Min(1f, _gate + step) : Math.Max(0f, _gate - step);
            buffer[offset + i] *= _gate;
        }
        return read;
    }
}

/// <summary>
/// The audio side of "Duo cam": my processed mic plus Discord's sound (process loopback on Discord's
/// process tree only, never the browser), mixed into VB-Cable's "CABLE Input". OmeTV then uses
/// "CABLE Output" as its microphone. When the soundboard already sends my mic into the same cable, only
/// Discord is added (Windows mixes both streams on the cable).
/// All Core Audio objects live on one MTA work queue.
/// </summary>
internal sealed class DuoAudioEngine : IDisposable
{
    public sealed class Options
    {
        public string CableId { get; init; } = "";
        /// <summary>Mic device id; null = don't capture a mic here (the soundboard already sends it).</summary>
        public string? MicId { get; init; }
        public string AppExe { get; init; } = "discord.exe";
        public int MeVolume { get; init; } = 100;
        public int FriendVolume { get; init; } = 100;
    }

    private readonly WorkQueue _queue = new("AudioPlus duo audio");
    private readonly MicFxShared _fx;
    private readonly Func<bool> _gateOpen;
    private readonly System.Threading.Timer _watch;
    private Options? _options;
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _cable;
    private MMDevice? _micDevice;
    private WasapiCapture? _mic;
    private WasapiOut? _out;
    private ProcessLoopbackCapture? _friendCapture;
    private SwitchSource? _friendSource;
    private DuoMixer? _mixer;
    private float[] _friendScratch = Array.Empty<float>();
    private float[] _micScratch = Array.Empty<float>();
    private volatile int _friendPid;
    private long _friendHeardTicks;
    private volatile string? _friendError;
    private volatile bool _running;
    private volatile bool _disposed;

    public DuoAudioEngine(MicFxShared fx, Func<bool> gateOpen)
    {
        _fx = fx;
        _gateOpen = gateOpen;
        _watch = new System.Threading.Timer(_ => _queue.Post(Watch), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool Running => _running;
    public int FriendPid => _friendPid;
    public string? FriendError => _friendError;
    public bool MicHere => _mic != null;
    /// <summary>Discord's process is being captured.</summary>
    public bool FriendCapturing => _friendCapture != null;
    /// <summary>Discord played something in the last 4 s.</summary>
    public bool FriendHeard => Environment.TickCount64 - Interlocked.Read(ref _friendHeardTicks) < 4000;

    /// <summary>Something changed (Discord found or lost). Work-queue thread.</summary>
    public event Action? Changed;

    public (float Me, float Friend, float Out) TakePeaks() => _mixer?.TakePeaks() ?? (0f, 0f, 0f);

    public void SetVolumes(int me, int friend) => _mixer?.SetVolumes(me, friend);

    /// <summary>Starts (blocks up to a few seconds). Returns an error or null.</summary>
    public string? Start(Options options)
    {
        string? error = "Windows audio did not answer in time.";
        _queue.Invoke(() => error = DoStart(options), 8000);
        return error;
    }

    public void Stop() => _queue.Invoke(DoStop, 4000);

    /// <summary>
    /// The mix without an output device (tests): the friend comes from process loopback of
    /// <see cref="Options.AppExe"/>, "me" from <paramref name="me"/> (48 kHz stereo) run through the mic effects.
    /// </summary>
    internal DuoMixer BuildForTest(Options options, ISampleProvider? me)
    {
        DuoMixer? mixer = null;
        _queue.Invoke(() =>
        {
            _options = options;
            StartFriend();
            var meChain = me == null ? null : new ProcessedMic(me, new MicFxProcessor(_fx, 48000), _gateOpen);
            mixer = new DuoMixer(meChain, _friendSource!);
            mixer.SetVolumes(options.MeVolume, options.FriendVolume);
            _mixer = mixer;
            _running = true;
        }, 8000);
        return mixer ?? throw new InvalidOperationException("Could not build the mix.");
    }

    private string? DoStart(Options options)
    {
        DoStop();
        _options = options;
        try
        {
            _enumerator ??= new MMDeviceEnumerator();
            _cable = Open(options.CableId, DataFlow.Render) ?? throw new InvalidOperationException("VB-Cable (CABLE Input) is not installed or not connected.");

            ISampleProvider? me = null;
            if (options.MicId != null)
            {
                _micDevice = options.MicId.Length > 0 ? Open(options.MicId, DataFlow.Capture) : null;
                if (_micDevice == null && _enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
                    _micDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                if (_micDevice == null) throw new InvalidOperationException("No microphone is connected.");
                var capture = new WasapiCapture(_micDevice, true, 20);
                var format = capture.WaveFormat;
                var fifo = new LiveFifo(format.SampleRate, format.Channels, 100);
                capture.DataAvailable += (_, e) =>
                {
                    int n = AudioBits.ToFloat(e.Buffer, e.BytesRecorded, format, ref _micScratch);
                    fifo.Write(_micScratch, n);
                };
                _mic = capture;
                me = new ProcessedMic(AudioBits.Adapt(fifo, 48000, 2), new MicFxProcessor(_fx, 48000), _gateOpen);
            }

            StartFriend();
            var mixer = new DuoMixer(me, _friendSource!);
            mixer.SetVolumes(options.MeVolume, options.FriendVolume);
            _mixer = mixer;

            _out = AudioBits.CreateOutput(_cable, mixer, 40);
            _out.PlaybackStopped += (_, e) =>
            {
                if (e.Exception != null) _queue.Post(() => { _friendError = "The cable output stopped: " + e.Exception.Message; Changed?.Invoke(); });
            };
            _mic?.StartRecording();
            _out.Play();
            _running = true;
            _watch.Change(3000, 3000);
            return null;
        }
        catch (Exception ex)
        {
            DoStop();
            return ex.Message;
        }
    }

    /// <summary>Starts capturing the app (if it is running); a missing app is retried by <see cref="Watch"/>.</summary>
    private void StartFriend()
    {
        _friendSource ??= new SwitchSource();
        StopFriend();
        var options = _options;
        if (options == null) return;
        var pick = AppAudioFinder.Find(options.AppExe);
        _friendError = pick.Error;
        if (pick.CapturePid == 0) return;
        try
        {
            var capture = new ProcessLoopbackCapture(pick.CapturePid, includeTree: true);
            capture.Start();
            var format = capture.WaveFormat;
            var fifo = new LiveFifo(format.SampleRate, format.Channels, 150);
            _friendSource.Current = AudioBits.Adapt(fifo, 48000, 2);
            capture.DataAvailable += (data, bytes) =>
            {
                int n = AudioBits.ToFloat(data, bytes, format, ref _friendScratch);
                fifo.Write(_friendScratch, n);
                for (int i = 0; i < n; i++)
                {
                    if (Math.Abs(_friendScratch[i]) > 1e-4f)
                    {
                        Interlocked.Exchange(ref _friendHeardTicks, Environment.TickCount64);
                        break;
                    }
                }
            };
            capture.Stopped += _ => _queue.Post(() =>
            {
                if (!ReferenceEquals(_friendCapture, capture)) return;
                StopFriend();
                Changed?.Invoke();
            });
            _friendCapture = capture;
            _friendPid = pick.CapturePid;
        }
        catch (Exception ex)
        {
            _friendError = ex.Message;
        }
    }

    private void StopFriend()
    {
        var c = _friendCapture;
        _friendCapture = null;
        _friendPid = 0;
        if (_friendSource != null) _friendSource.Current = null;
        try { c?.Dispose(); } catch { }
    }

    /// <summary>Every 3 s while running: (re)attach to Discord when it starts, restarts or moves its audio to another process.</summary>
    private void Watch()
    {
        if (!_running || _disposed || _options == null) return;
        bool changed = false;
        try
        {
            var pick = AppAudioFinder.Find(_options.AppExe);
            if (pick.Error != _friendError)
            {
                _friendError = pick.Error;
                changed = true;
            }
            if (pick.Error != null && _friendCapture != null)
            {
                StopFriend(); // Something foreign joined Discord's tree: stop listening at once.
                changed = true;
            }
            else if (pick.CapturePid != 0 && pick.CapturePid != _friendPid && (_friendCapture == null || (pick.FromSession && pick.Active)))
            {
                StartFriend();
                changed = true;
            }
            else if (pick.CapturePid == 0 && _friendCapture != null)
            {
                StopFriend();
                changed = true;
            }
        }
        catch
        {
            // Try again next time.
        }
        if (changed) Changed?.Invoke();
    }

    private MMDevice? Open(string id, DataFlow flow)
    {
        if (string.IsNullOrEmpty(id) || _enumerator == null) return null;
        try
        {
            var device = _enumerator.GetDevice(id);
            if (device.State == DeviceState.Active && device.DataFlow == flow) return device;
            device.Dispose();
        }
        catch
        {
            // Unplugged.
        }
        return null;
    }

    private void DoStop()
    {
        _running = false;
        _watch.Change(Timeout.Infinite, Timeout.Infinite);
        try { _out?.Stop(); } catch { }
        try { _out?.Dispose(); } catch { }
        _out = null;
        try { _mic?.StopRecording(); } catch { }
        try { _mic?.Dispose(); } catch { }
        _mic = null;
        StopFriend();
        _mixer = null;
        _friendSource = null;
        try { _micDevice?.Dispose(); } catch { }
        _micDevice = null;
        try { _cable?.Dispose(); } catch { }
        _cable = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watch.Dispose();
        _queue.Invoke(() =>
        {
            DoStop();
            try { _enumerator?.Dispose(); } catch { }
            _enumerator = null;
        }, 3000);
        _queue.Dispose();
    }
}
