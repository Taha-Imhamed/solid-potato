using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MultiKeyDashboard;

/// <summary>An active audio endpoint as shown in the dashboard.</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault, bool Muted, int Volume);

/// <summary>
/// In-place processing for the soundboard mic (noise suppression, voice effects), installed by a
/// module through <see cref="AudioService.MicProcessorFactory"/>. <see cref="Process"/> runs on the
/// audio thread for every buffer: it must not block or allocate.
/// </summary>
public interface IMicProcessor
{
    /// <summary>Processes interleaved float samples in place.</summary>
    void Process(float[] buffer, int offset, int count, int channels);
}

/// <summary>
/// Audio features built on Windows Core Audio (WASAPI via NAudio):
/// <list type="bullet">
/// <item>choose the Windows default output device;</item>
/// <item>dual output: mirror the default output into a second device;</item>
/// <item>mic monitoring: hear one headset's mic in another headset;</item>
/// <item>soundboard: mix the real mic plus sound files into a virtual cable
/// (e.g. VB-Audio "CABLE Input"), which voice apps then use as their mic. The mic path
/// can be processed (<see cref="MicProcessorFactory"/>) and gated for push-to-talk
/// (<see cref="MicGateOpen"/>);</item>
/// <item>hear myself: the processed mic in my own headphones (<see cref="SetHearMyself"/>).</item>
/// </list>
/// Apply() and the device queries must be called on the UI thread; PlaySound and
/// StopSounds are safe from any thread (keyboard macros call them).
/// </summary>
public sealed class AudioService : IDisposable
{
    /// <summary>All engines mix internally at this format before adapting to each device.</summary>
    private static readonly WaveFormat MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    /// <summary>
    /// File types the soundboard accepts. MP3, WAV and AIFF decode with NAudio itself; the rest go through
    /// Windows Media Foundation (M4A/AAC, WMA and FLAC are built in; OGG and Opus need Microsoft's free
    /// "Web Media Extensions", which most Windows 10/11 PCs have). Every file is test-decoded on import.
    /// </summary>
    public static readonly string[] SoundExtensions = { ".mp3", ".wav", ".m4a", ".aac", ".wma", ".flac", ".aiff", ".aif", ".ogg", ".opus", ".mp4" };
    public const long MaxSoundBytes = 50L * 1024 * 1024;

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly DeviceNotifier _notifier;
    private readonly Dictionary<string, string> _errors = new();
    private readonly object _soundLock = new();
    private readonly List<StoppableProvider> _activeSounds = new();

    private AudioConfig _config = new();

    private Engine? _mirror;
    private Engine? _route2To1;
    private Engine? _route1To2;
    private Engine? _board;
    private Engine? _monitor;
    private Engine? _selfMonitor;

    private VolumeSampleProvider? _route2To1Volume;
    private VolumeSampleProvider? _route1To2Volume;
    private VolumeSampleProvider? _boardMicVolume;
    private VolumeSampleProvider? _selfMicVolume;
    private MixingSampleProvider? _boardMixer;
    private MixingSampleProvider? _monitorMixer;

    private bool _disposed;
    private bool _boardHasMic;
    private bool _hearMyself;
    private int _soundsChangedQueued;

    // Read on audio threads.
    private volatile Func<int, IMicProcessor>? _micProcessorFactory;
    private volatile bool _micGateOpen = true;
    private volatile CaptureBuffer? _selfFifo;
    private volatile float _micDuckGain = 1f;
    private volatile float _micDuckStep = 1f / 4800f;

    /// <summary>Raised (debounced, background thread) when devices are added, removed or the default changes.</summary>
    public event Action? DevicesChanged;

    /// <summary>
    /// A soundboard sound started or finished (background thread, coalesced). Read <see cref="GetPlayingSoundIds"/>
    /// for the current list. Used for the soundboard's "playing" state and for ducking other apps.
    /// </summary>
    public event Action? SoundsChanged;

    public AudioService()
    {
        SoundsDirectory = Path.Combine(Modules.ModuleHost.DataDirectory, "sounds");
        Directory.CreateDirectory(SoundsDirectory);

        _notifier = new DeviceNotifier(() => DevicesChanged?.Invoke());
        try
        {
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
        }
        catch
        {
            // Hot-plug refresh is a convenience; everything else still works.
        }
    }

    public string SoundsDirectory { get; }

    public bool IsRunning(string engine) => engine switch
    {
        "dual" => _mirror != null,
        "route2to1" => _route2To1 != null,
        "route1to2" => _route1To2 != null,
        "soundboard" => _board != null,
        "selfmonitor" => _selfMonitor != null,
        _ => false
    };

    /// <summary>
    /// Creates the processor for a mic path (the argument is its sample rate). Null means no processing.
    /// Any thread: running mic paths swap to a new processor on their next buffer, so no restart is needed.
    /// </summary>
    public Func<int, IMicProcessor>? MicProcessorFactory
    {
        get => _micProcessorFactory;
        set => _micProcessorFactory = value;
    }

    /// <summary>
    /// Push-to-talk gate for the soundboard mic path (and "hear myself"): false fades the mic out of the
    /// cable mix within a few milliseconds, while soundboard sounds keep playing. Any thread.
    /// </summary>
    public bool MicGateOpen
    {
        get => _micGateOpen;
        set => _micGateOpen = value;
    }

    /// <summary>
    /// Ducks the real mic in the soundboard's cable mix (1 = normal, 0 = silent), fading over <paramref name="fadeMs"/>.
    /// Soundboard sounds are not affected. Any thread.
    /// </summary>
    public void SetMicDuck(float gain, int fadeMs)
    {
        _micDuckStep = 1f / Math.Max(1f, MixFormat.SampleRate * Math.Clamp(fadeMs, 5, 5000) / 1000f);
        _micDuckGain = Math.Clamp(gain, 0f, 1f);
    }

    /// <summary>True while "hear myself" is wanted (it may still have failed: see GetErrors()["selfmonitor"]).</summary>
    public bool HearMyself => _hearMyself;

    /// <summary>Where "hear myself" listens: "soundboard" (the live cable mix's mic), "mic" (the mic alone) or "".</summary>
    public string SelfMonitorSource =>
        _selfMonitor == null ? "" : _selfMonitor.Signature.StartsWith("tee|", StringComparison.Ordinal) ? "soundboard" : "mic";

    /// <summary>Plays the processed mic in my own headphones (the soundboard's monitor device). UI thread.</summary>
    public void SetHearMyself(bool on)
    {
        if (_disposed) return;
        _hearMyself = on;
        Apply(_config);
    }

    // ---------- Devices ----------

    public List<AudioDeviceInfo> GetDevices(DataFlow flow)
    {
        var result = new List<AudioDeviceInfo>();
        string? defaultId = GetDefaultId(flow);
        try
        {
            foreach (var device in _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    bool muted = false;
                    int volume = 100;
                    try
                    {
                        muted = device.AudioEndpointVolume.Mute;
                        volume = (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                    }
                    catch
                    {
                        // Some virtual devices expose no endpoint volume.
                    }
                    result.Add(new AudioDeviceInfo(device.ID, device.FriendlyName, device.ID == defaultId, muted, volume));
                }
            }
        }
        catch
        {
            // Audio service unavailable: show an empty list.
        }
        return result.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public string? GetDefaultId(DataFlow flow)
    {
        try
        {
            if (!_enumerator.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return null;
            using var device = _enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return device.ID;
        }
        catch
        {
            return null;
        }
    }

    private MMDevice? OpenDevice(string? id, DataFlow flow)
    {
        try
        {
            if (string.IsNullOrEmpty(id)) return null;
            var device = _enumerator.GetDevice(id);
            if (device.State != DeviceState.Active || device.DataFlow != flow)
            {
                device.Dispose();
                return null;
            }
            return device;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Makes a device the Windows default for all roles. Returns an error or null.</summary>
    public string? SetDefaultDevice(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                for (int role = 0; role <= 2; role++)
                {
                    int hr = policy.SetDefaultEndpoint(id, role);
                    if (hr != 0) return $"Windows refused the change (0x{hr:X8}).";
                }
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? SetMute(string id, bool mute)
    {
        try
        {
            using var device = _enumerator.GetDevice(id);
            device.AudioEndpointVolume.Mute = mute;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public string? SetVolume(string id, int volume)
    {
        try
        {
            using var device = _enumerator.GetDevice(id);
            device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume, 0, 100) / 100f;
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // ---------- Applying settings ----------

    /// <summary>Starts, restarts or stops each engine so it matches the settings. UI thread.</summary>
    public void Apply(AudioConfig config)
    {
        if (_disposed) return;
        config.Soundboard.Normalize();
        _config = config;
        string? defaultOut = GetDefaultId(DataFlow.Render);

        // Dual output: mirror the default output into a second device.
        string mirrorSig = config.DualOutputEnabled ? $"{defaultOut}|{config.SecondaryOutputId}" : "";
        SyncEngine(ref _mirror, "dual", mirrorSig, () => StartMirror(defaultOut, config.SecondaryOutputId));

        // Mic monitoring between headsets.
        string r21Sig = config.Route2To1.Enabled ? $"{config.Headset2.InputId}|{config.Headset1.OutputId}" : "";
        SyncEngine(ref _route2To1, "route2to1", r21Sig,
            () => StartMicRoute(config.Headset2.InputId, config.Headset1.OutputId, config.Route2To1.Volume, v => _route2To1Volume = v,
                "Headset 2's mic", "Headset 1's headphones"));
        string r12Sig = config.Route1To2.Enabled ? $"{config.Headset1.InputId}|{config.Headset2.OutputId}" : "";
        SyncEngine(ref _route1To2, "route1to2", r12Sig,
            () => StartMicRoute(config.Headset1.InputId, config.Headset2.OutputId, config.Route1To2.Volume, v => _route1To2Volume = v,
                "Headset 1's mic", "Headset 2's headphones"));
        if (_route2To1Volume != null) _route2To1Volume.Volume = config.Route2To1.Volume / 100f;
        if (_route1To2Volume != null) _route1To2Volume.Volume = config.Route1To2.Volume / 100f;

        // Soundboard into the virtual cable.
        var board = config.Soundboard;
        string boardSig = board.Enabled ? $"{board.MicId}|{board.CableId}" : "";
        SyncEngine(ref _board, "soundboard", boardSig, () => StartSoundboard(board));
        if (_boardMicVolume != null) _boardMicVolume.Volume = board.MicVolume / 100f;

        // Local playback of sounds (my own headphones).
        bool needMonitor = board.Sounds.Count > 0 && (!board.Enabled || board.MonitorEnabled || _board == null);
        string monitorTarget = string.IsNullOrEmpty(board.MonitorId) ? defaultOut ?? "" : board.MonitorId;
        string monitorSig = needMonitor ? monitorTarget : "";
        SyncEngine(ref _monitor, "monitor", monitorSig, () => StartMonitor(monitorTarget));

        // Hear myself: listen to the soundboard's processed mic, or (soundboard off) to the mic on its own.
        bool tee = _board != null && _boardHasMic;
        string selfMic = !_hearMyself ? ""
            : !string.IsNullOrEmpty(board.MicId) ? board.MicId : GetDefaultId(DataFlow.Capture) ?? "";
        string selfSig = !_hearMyself ? "" : tee ? $"tee|{monitorTarget}" : $"mic|{selfMic}|{monitorTarget}";
        SyncEngine(ref _selfMonitor, "selfmonitor", selfSig,
            () => tee ? StartSelfMonitorTee(monitorTarget) : StartSelfMonitorMic(selfMic, monitorTarget, board.MicVolume));
        if (_selfMicVolume != null) _selfMicVolume.Volume = board.MicVolume / 100f;
    }

    private void SyncEngine(ref Engine? engine, string name, string signature, Func<Engine> start)
    {
        if (engine != null && engine.Signature == signature && !engine.IsFaulted) return;

        string? faultMessage = null;
        if (engine?.IsFaulted == true) lock (_errors) _errors.TryGetValue(name, out faultMessage);

        engine?.Dispose();
        engine = null;
        lock (_errors) _errors.Remove(name);
        if (signature.Length == 0) return;

        try
        {
            engine = start();
            engine.Signature = signature;
            engine.Name = name;
            engine.Faulted += OnEngineFaulted;
        }
        catch (Exception ex)
        {
            lock (_errors) _errors[name] = faultMessage ?? ex.Message;
            engine = null;
        }
    }

    /// <summary>A device vanished mid-stream; the next refresh restarts or reports the engine.</summary>
    private void OnEngineFaulted(Engine engine, string message)
    {
        lock (_errors) _errors[engine.Name] = message;
        DevicesChanged?.Invoke();
    }

    public Dictionary<string, string> GetErrors()
    {
        lock (_errors) return new Dictionary<string, string>(_errors);
    }

    private Engine StartMirror(string? defaultOutId, string secondaryId)
    {
        if (string.IsNullOrEmpty(secondaryId)) throw new InvalidOperationException("Pick the second output device.");
        if (secondaryId == defaultOutId) throw new InvalidOperationException("The second device is already the main output. Pick a different one.");

        var source = OpenDevice(defaultOutId, DataFlow.Render) ?? throw new InvalidOperationException("No default output device.");
        var target = OpenDevice(secondaryId, DataFlow.Render);
        if (target == null)
        {
            source.Dispose();
            throw new InvalidOperationException("The second output device is not connected.");
        }

        var engine = new Engine();
        engine.Own(source, target);
        var capture = new WasapiLoopbackCapture(source);
        var buffer = new CaptureBuffer(capture.WaveFormat, maxLatencyMs: 120);
        capture.DataAvailable += (_, e) => buffer.AddBytes(e.Buffer, e.BytesRecorded);
        engine.AddCapture(capture);
        engine.AddOutput(CreateOutput(target, buffer));
        engine.Start();
        return engine;
    }

    private Engine StartMicRoute(string inputId, string outputId, int volume, Action<VolumeSampleProvider> setVolume,
        string inputLabel, string outputLabel)
    {
        var input = OpenDevice(inputId, DataFlow.Capture) ?? throw new InvalidOperationException($"Pick {inputLabel}.");
        var output = OpenDevice(outputId, DataFlow.Render);
        if (output == null)
        {
            input.Dispose();
            throw new InvalidOperationException($"Pick {outputLabel}.");
        }

        var engine = new Engine();
        engine.Own(input, output);
        var capture = new WasapiCapture(input, true, 20);
        var buffer = new CaptureBuffer(capture.WaveFormat, maxLatencyMs: 80);
        capture.DataAvailable += (_, e) => buffer.AddBytes(e.Buffer, e.BytesRecorded);
        var vol = new VolumeSampleProvider(buffer) { Volume = volume / 100f };
        setVolume(vol);
        engine.AddCapture(capture);
        engine.AddOutput(CreateOutput(output, vol));
        engine.Start();
        return engine;
    }

    private Engine StartSoundboard(SoundboardConfig board)
    {
        var cable = OpenDevice(board.CableId, DataFlow.Render)
                    ?? throw new InvalidOperationException("Pick the virtual cable to send to (e.g. \"CABLE Input\").");
        var engine = new Engine();
        engine.Own(cable);

        var mixer = new MixingSampleProvider(MixFormat) { ReadFully = true };

        var mic = OpenDevice(board.MicId, DataFlow.Capture);
        if (mic != null)
        {
            engine.Own(mic);
            var capture = new WasapiCapture(mic, true, 20);
            var buffer = new CaptureBuffer(capture.WaveFormat, maxLatencyMs: 80);
            capture.DataAvailable += (_, e) => buffer.AddBytes(e.Buffer, e.BytesRecorded);
            // Mic -> effects + push-to-talk gate -> volume -> (copy for "hear myself") -> mix.
            var micVolume = new VolumeSampleProvider(new MicDuck(this, new MicInsert(this, Adapt(buffer, MixFormat.SampleRate, 2))))
            {
                Volume = board.MicVolume / 100f
            };
            _boardMicVolume = micVolume;
            mixer.AddMixerInput(new SelfMonitorTee(this, micVolume));
            engine.AddCapture(capture);
            _boardHasMic = true;
        }
        else
        {
            _boardMicVolume = null;
            _boardHasMic = false;
        }

        engine.AddOutput(CreateOutput(cable, mixer));
        engine.OnDispose = () =>
        {
            if (ReferenceEquals(_boardMixer, mixer))
            {
                _boardMixer = null;
                _boardHasMic = false;
            }
            CloseSoundsOf(mixer);
        };
        _boardMixer = mixer;
        engine.Start();
        return engine;
    }

    private Engine StartMonitor(string outputId)
    {
        var output = OpenDevice(outputId, DataFlow.Render) ?? throw new InvalidOperationException("No output device to play sounds on.");
        var engine = new Engine();
        engine.Own(output);
        var mixer = new MixingSampleProvider(MixFormat) { ReadFully = true };
        engine.AddOutput(CreateOutput(output, mixer));
        engine.OnDispose = () =>
        {
            if (ReferenceEquals(_monitorMixer, mixer)) _monitorMixer = null;
            CloseSoundsOf(mixer);
        };
        _monitorMixer = mixer;
        engine.Start();
        return engine;
    }

    /// <summary>"Hear myself" fed by the running soundboard: plays a copy of its processed mic.</summary>
    private Engine StartSelfMonitorTee(string outputId)
    {
        var output = OpenDevice(outputId, DataFlow.Render) ?? throw new InvalidOperationException("No output device to hear yourself on.");
        var engine = new Engine();
        engine.Own(output);
        var fifo = new CaptureBuffer(MixFormat, maxLatencyMs: 80);
        engine.AddOutput(CreateOutput(output, fifo));
        engine.OnDispose = () =>
        {
            if (ReferenceEquals(_selfFifo, fifo)) _selfFifo = null;
        };
        _selfFifo = fifo;
        engine.Start();
        return engine;
    }

    /// <summary>"Hear myself" with the soundboard off: the mic, processed the same way, straight to my headphones.</summary>
    private Engine StartSelfMonitorMic(string micId, string outputId, int volume)
    {
        var input = OpenDevice(micId, DataFlow.Capture) ?? throw new InvalidOperationException("No microphone to listen to. Pick one in the soundboard settings.");
        var output = OpenDevice(outputId, DataFlow.Render);
        if (output == null)
        {
            input.Dispose();
            throw new InvalidOperationException("No output device to hear yourself on.");
        }

        var engine = new Engine();
        engine.Own(input, output);
        var capture = new WasapiCapture(input, true, 20);
        var buffer = new CaptureBuffer(capture.WaveFormat, maxLatencyMs: 80);
        capture.DataAvailable += (_, e) => buffer.AddBytes(e.Buffer, e.BytesRecorded);
        var vol = new VolumeSampleProvider(new MicInsert(this, Adapt(buffer, MixFormat.SampleRate, 2))) { Volume = volume / 100f };
        _selfMicVolume = vol;
        engine.AddCapture(capture);
        engine.AddOutput(CreateOutput(output, vol));
        engine.OnDispose = () =>
        {
            if (ReferenceEquals(_selfMicVolume, vol)) _selfMicVolume = null;
        };
        engine.Start();
        return engine;
    }

    /// <summary>A shared-mode output that plays the source converted to the device's own mix format.</summary>
    private static WasapiOut CreateOutput(MMDevice device, ISampleProvider source)
    {
        WaveFormat deviceFormat = device.AudioClient.MixFormat;
        var output = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);

        if (deviceFormat.BitsPerSample == 32 && IsFloat(deviceFormat))
        {
            output.Init(new FloatWaveProvider(Adapt(source, deviceFormat.SampleRate, deviceFormat.Channels), deviceFormat));
        }
        else
        {
            // Unusual mix format: hand NAudio float stereo and let it convert.
            output.Init(new SampleToWaveProvider(Adapt(source, deviceFormat.SampleRate, Math.Min(2, deviceFormat.Channels))));
        }
        return output;
    }

    internal static bool IsFloat(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
        || (format is WaveFormatExtensible ext && ext.SubFormat == FloatSubFormat);

    internal static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>Converts channel layout and sample rate.</summary>
    private static ISampleProvider Adapt(ISampleProvider source, int sampleRate, int channels)
    {
        ISampleProvider result = source;
        int inChannels = result.WaveFormat.Channels;
        int midChannels = Math.Min(Math.Max(channels, 1), 2);
        if (inChannels != midChannels) result = new ChannelMapper(result, midChannels);
        if (result.WaveFormat.SampleRate != sampleRate) result = new WdlResamplingSampleProvider(result, sampleRate);
        if (channels > midChannels) result = new ChannelMapper(result, channels);
        return result;
    }

    // ---------- Soundboard ----------

    /// <summary>Copies sound files into the app's sounds folder. Returns the new items and any errors.</summary>
    public List<SoundItem> ImportSounds(IEnumerable<string> paths, List<string> errors, string category = "")
    {
        var added = new List<SoundItem>();
        foreach (string path in paths)
        {
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (!SoundExtensions.Contains(ext))
                {
                    errors.Add($"{Path.GetFileName(path)}: unsupported file type.");
                    continue;
                }
                if (new FileInfo(path).Length > MaxSoundBytes)
                {
                    errors.Add($"{Path.GetFileName(path)}: larger than 50 MB.");
                    continue;
                }

                int durationMs = TestDecode(path); // Make sure Windows can decode it.

                string file = Guid.NewGuid().ToString("N")[..12] + ext;
                File.Copy(path, Path.Combine(SoundsDirectory, file));
                added.Add(new SoundItem
                {
                    Name = CleanName(Path.GetFileNameWithoutExtension(path)),
                    File = file,
                    Category = category ?? "",
                    DurationMs = durationMs
                });
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(path)}: {DecodeError(path, ex)}");
            }
        }
        return added;
    }

    /// <summary>Imports a sound from bytes (a file dropped on the page). Returns null and adds an error if it can't be used.</summary>
    public SoundItem? ImportSoundData(string fileName, byte[] data, List<string> errors, string category = "")
    {
        string display = Path.GetFileName(fileName ?? "");
        string ext = Path.GetExtension(display).ToLowerInvariant();
        if (!SoundExtensions.Contains(ext))
        {
            errors.Add($"{display}: unsupported file type.");
            return null;
        }
        if (data.Length == 0 || data.Length > MaxSoundBytes)
        {
            errors.Add($"{display}: {(data.Length == 0 ? "the file is empty." : "larger than 50 MB.")}");
            return null;
        }

        string file = Guid.NewGuid().ToString("N")[..12] + ext;
        string target = Path.Combine(SoundsDirectory, file);
        try
        {
            File.WriteAllBytes(target, data);
            int durationMs = TestDecode(target);
            return new SoundItem
            {
                Name = CleanName(Path.GetFileNameWithoutExtension(display)),
                File = file,
                Category = category ?? "",
                DurationMs = durationMs
            };
        }
        catch (Exception ex)
        {
            try { File.Delete(target); } catch { }
            errors.Add($"{display}: {DecodeError(display, ex)}");
            return null;
        }
    }

    private static string CleanName(string name)
    {
        name = (name ?? "").Replace('_', ' ').Trim();
        if (name.Length == 0) name = "Sound";
        return name.Length > 40 ? name[..40] : name;
    }

    /// <summary>Opens the file with the decoder playback uses and returns its length in ms. Throws if it can't be decoded.</summary>
    private static int TestDecode(string path)
    {
        using var reader = new AudioFileReader(path);
        var buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels / 10];
        reader.Read(buffer, 0, buffer.Length); // Some decoders only fail on the first read.
        return (int)Math.Min(int.MaxValue, Math.Max(0, reader.TotalTime.TotalMilliseconds));
    }

    private static string DecodeError(string path, Exception ex)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".ogg" or ".opus")
            return "Windows can't decode this file. Install the free \"Web Media Extensions\" from the Microsoft Store, or convert it to MP3.";
        if (ex is COMException) return "Windows can't decode this file. Convert it to MP3 or WAV.";
        return ex.Message;
    }

    /// <summary>The length of a sound file in the sounds folder, in ms (0 if it can't be read).</summary>
    public int MeasureDurationMs(SoundItem item)
    {
        try
        {
            if (!IconService.IsSafeFileName(item.File)) return 0;
            string path = Path.Combine(SoundsDirectory, item.File);
            if (!File.Exists(path)) return 0;
            using var reader = new AudioFileReader(path);
            return (int)Math.Min(int.MaxValue, Math.Max(0, reader.TotalTime.TotalMilliseconds));
        }
        catch
        {
            return 0;
        }
    }

    public void DeleteSoundFile(SoundItem item)
    {
        try
        {
            if (IconService.IsSafeFileName(item.File)) File.Delete(Path.Combine(SoundsDirectory, item.File));
        }
        catch
        {
            // A file still in use is left behind; it is harmless.
        }
    }

    /// <summary>
    /// Plays a soundboard sound into the mic mix and/or my headphones. A looping sound that is already
    /// playing is stopped instead (so the same key starts and stops it). Any thread.
    /// </summary>
    public string? PlaySound(string soundId)
    {
        var config = _config;
        var sound = config.Soundboard.Sounds.FirstOrDefault(s => s.Id == soundId);
        if (sound == null) return "That sound was removed from the soundboard.";
        if (!IconService.IsSafeFileName(sound.File)) return "Invalid sound file.";

        if (sound.Loop && StopSound(soundId)) return null;

        string path = Path.Combine(SoundsDirectory, sound.File);
        if (!File.Exists(path)) return "The sound file is missing: " + sound.File;

        float volume = sound.Volume / 100f * (config.Soundboard.Volume / 100f);
        var boardMixer = _boardMixer;
        var monitorMixer = _monitorMixer;
        bool toBoard = boardMixer != null;
        bool toMonitor = monitorMixer != null && (!toBoard || config.Soundboard.MonitorEnabled);

        if (!toBoard && !toMonitor) return "No audio output is ready for the soundboard.";

        try
        {
            var clip = new ClipSettings(sound.TrimStartMs, sound.TrimEndMs, sound.Loop);
            if (toBoard) boardMixer!.AddMixerInput(CreateSoundChain(sound.Id, path, volume, clip, boardMixer));
            if (toMonitor) monitorMixer!.AddMixerInput(CreateSoundChain(sound.Id, path, volume, clip, monitorMixer));
            RaiseSoundsChanged();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private ISampleProvider CreateSoundChain(string soundId, string path, float volume, ClipSettings clip, MixingSampleProvider mixer)
    {
        var reader = new AudioFileReader(path) { Volume = volume };
        ISampleProvider source = clip.IsPlain ? reader : new ClipProvider(reader, clip);
        var chain = new StoppableProvider(soundId, mixer, new ReadFullyProvider(Adapt(source, MixFormat.SampleRate, 2)), reader, RaiseSoundsChanged);
        lock (_soundLock)
        {
            _activeSounds.RemoveAll(s => s.Finished);
            _activeSounds.Add(chain);
        }
        return chain;
    }

    /// <summary>Ids of the soundboard sounds playing right now (each listed once).</summary>
    public List<string> GetPlayingSoundIds()
    {
        lock (_soundLock)
        {
            _activeSounds.RemoveAll(s => s.Finished);
            return _activeSounds.Where(s => !s.Stopped).Select(s => s.SoundId).Distinct().ToList();
        }
    }

    /// <summary>True while any soundboard sound is playing. Any thread.</summary>
    public bool AnySoundPlaying
    {
        get
        {
            lock (_soundLock) return _activeSounds.Any(s => !s.Finished && !s.Stopped);
        }
    }

    /// <summary>Stops every playing copy of one sound. Returns true if it was playing. Any thread.</summary>
    public bool StopSound(string soundId)
    {
        bool any = false;
        lock (_soundLock)
        {
            foreach (var sound in _activeSounds.Where(s => s.SoundId == soundId && !s.Finished && !s.Stopped))
            {
                sound.Stop();
                any = true;
            }
        }
        if (any) RaiseSoundsChanged();
        return any;
    }

    public void StopSounds()
    {
        bool any;
        lock (_soundLock)
        {
            any = _activeSounds.Count > 0;
            foreach (var sound in _activeSounds) sound.Stop();
            _activeSounds.Clear();
        }
        if (any) RaiseSoundsChanged();
    }

    /// <summary>An engine stopped: its mixer is no longer read, so close the sounds that were playing in it.</summary>
    private void CloseSoundsOf(MixingSampleProvider mixer)
    {
        List<StoppableProvider> orphans;
        lock (_soundLock)
        {
            orphans = _activeSounds.Where(s => ReferenceEquals(s.Mixer, mixer)).ToList();
            _activeSounds.RemoveAll(s => ReferenceEquals(s.Mixer, mixer));
        }
        foreach (var sound in orphans) sound.Close();
        if (orphans.Count > 0) RaiseSoundsChanged();
    }

    /// <summary>Coalesces start/stop notifications and raises them off the audio thread.</summary>
    private void RaiseSoundsChanged()
    {
        if (SoundsChanged == null || Interlocked.Exchange(ref _soundsChangedQueued, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(15);
            Interlocked.Exchange(ref _soundsChangedQueued, 0);
            try { SoundsChanged?.Invoke(); } catch { }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopSounds();
        foreach (var engine in new[] { _mirror, _route2To1, _route1To2, _board, _monitor, _selfMonitor }) engine?.Dispose();
        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(_notifier);
        }
        catch
        {
            // Ignore during shutdown.
        }
        _notifier.Dispose();
        _enumerator.Dispose();
    }

    // ================= Building blocks =================

    /// <summary>A set of captures and outputs that start and stop together.</summary>
    private sealed class Engine : IDisposable
    {
        private readonly List<IWaveIn> _captures = new();
        private readonly List<IWavePlayer> _outputs = new();
        private readonly List<IDisposable> _owned = new();
        private bool _disposed;
        private bool _faulted;

        public string Signature { get; set; } = "";
        public string Name { get; set; } = "";
        public Action? OnDispose { get; set; }

        public event Action<Engine, string>? Faulted;

        public bool IsFaulted => _faulted;

        public void Own(params IDisposable[] items) => _owned.AddRange(items);

        public void AddCapture(IWaveIn capture)
        {
            _captures.Add(capture);
            capture.RecordingStopped += (_, e) =>
            {
                if (!_disposed && e.Exception != null) Fault(e.Exception.Message);
            };
        }

        public void AddOutput(IWavePlayer output)
        {
            _outputs.Add(output);
            output.PlaybackStopped += (_, e) =>
            {
                if (!_disposed && e.Exception != null) Fault(e.Exception.Message);
            };
        }

        private void Fault(string message)
        {
            if (_faulted) return;
            _faulted = true;
            Faulted?.Invoke(this, message);
        }

        public void Start()
        {
            try
            {
                foreach (var capture in _captures) capture.StartRecording();
                foreach (var output in _outputs) output.Play();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var output in _outputs)
            {
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
            }
            foreach (var capture in _captures)
            {
                try { capture.StopRecording(); } catch { }
                try { capture.Dispose(); } catch { }
            }
            foreach (var item in _owned)
            {
                try { item.Dispose(); } catch { }
            }
            OnDispose?.Invoke();
        }
    }

    /// <summary>
    /// Thread-safe FIFO of captured audio as float samples. Reads never block: missing
    /// audio is silence, and if the writer gets ahead the oldest audio is dropped so
    /// latency stays low.
    /// </summary>
    private sealed class CaptureBuffer : ISampleProvider
    {
        private readonly object _lock = new();
        private readonly WaveFormat _source;
        private readonly bool _isFloat;
        private readonly int _maxSamples;
        private readonly int _trimTo;
        private float[] _buffer;
        private int _start;
        private int _count;

        public CaptureBuffer(WaveFormat source, int maxLatencyMs)
        {
            _source = source;
            _isFloat = IsFloat(source);
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.SampleRate, source.Channels);
            _maxSamples = source.SampleRate * source.Channels * maxLatencyMs / 1000;
            _trimTo = _maxSamples / 3;
            _buffer = new float[Math.Max(_maxSamples * 2, 4096)];
        }

        public WaveFormat WaveFormat { get; }

        public void AddBytes(byte[] data, int bytes)
        {
            int bytesPerSample = _source.BitsPerSample / 8;
            if (bytesPerSample == 0) return;
            int samples = bytes / bytesPerSample;

            lock (_lock)
            {
                EnsureCapacity(_count + samples);
                for (int i = 0; i < samples; i++)
                {
                    int o = i * bytesPerSample;
                    float value = _isFloat && bytesPerSample == 4 ? BitConverter.ToSingle(data, o)
                        : bytesPerSample switch
                        {
                            2 => BitConverter.ToInt16(data, o) / 32768f,
                            3 => ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608f,
                            4 => BitConverter.ToInt32(data, o) / 2147483648f,
                            1 => (data[o] - 128) / 128f,
                            _ => 0f
                        };
                    _buffer[(_start + _count) % _buffer.Length] = value;
                    _count++;
                }

                if (_count > _maxSamples)
                {
                    int drop = _count - _trimTo;
                    drop -= drop % _source.Channels; // Keep channels aligned.
                    _start = (_start + drop) % _buffer.Length;
                    _count -= drop;
                }
            }
        }

        /// <summary>Adds float samples already in this buffer's format (used to copy a processed mic).</summary>
        public void AddSamples(float[] data, int offset, int count)
        {
            lock (_lock)
            {
                EnsureCapacity(_count + count);
                for (int i = 0; i < count; i++)
                {
                    _buffer[(_start + _count) % _buffer.Length] = data[offset + i];
                    _count++;
                }

                if (_count > _maxSamples)
                {
                    int drop = _count - _trimTo;
                    drop -= drop % _source.Channels;
                    _start = (_start + drop) % _buffer.Length;
                    _count -= drop;
                }
            }
        }

        private void EnsureCapacity(int needed)
        {
            if (needed <= _buffer.Length) return;
            var bigger = new float[Math.Max(needed, _buffer.Length * 2)];
            for (int i = 0; i < _count; i++) bigger[i] = _buffer[(_start + i) % _buffer.Length];
            _buffer = bigger;
            _start = 0;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int copied;
            lock (_lock)
            {
                copied = Math.Min(count, _count);
                copied -= copied % WaveFormat.Channels;
                for (int i = 0; i < copied; i++) buffer[offset + i] = _buffer[(_start + i) % _buffer.Length];
                _start = (_start + copied) % _buffer.Length;
                _count -= copied;
            }
            Array.Clear(buffer, offset + copied, count - copied);
            return count;
        }
    }

    /// <summary>
    /// The soundboard mic's insert point: runs the module's mic processor (if any), then the
    /// push-to-talk gate with a short ramp so muting never clicks. Allocation-free per buffer.
    /// </summary>
    private sealed class MicInsert : ISampleProvider
    {
        private const float RampMs = 6f;
        private readonly AudioService _owner;
        private readonly ISampleProvider _source;
        private readonly float _step;
        private Func<int, IMicProcessor>? _factory;
        private IMicProcessor? _processor;
        private float _gain;

        public MicInsert(AudioService owner, ISampleProvider source)
        {
            _owner = owner;
            _source = source;
            _step = 1f / Math.Max(1f, source.WaveFormat.SampleRate * RampMs / 1000f);
            _gain = owner._micGateOpen ? 1f : 0f;

            // Built here (engine start, UI thread) so the audio thread never allocates its buffers.
            _factory = owner._micProcessorFactory;
            try { _processor = _factory?.Invoke(source.WaveFormat.SampleRate); } catch { _processor = null; }
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            int channels = WaveFormat.Channels;

            var factory = _owner._micProcessorFactory;
            if (!ReferenceEquals(factory, _factory))
            {
                // Only when a module installs or removes its processor, not per buffer.
                _factory = factory;
                _processor = null;
                try { _processor = factory?.Invoke(WaveFormat.SampleRate); } catch { _processor = null; }
            }
            if (_processor != null)
            {
                try
                {
                    _processor.Process(buffer, offset, read, channels);
                }
                catch
                {
                    _processor = null; // A failing effect must never take the mic down: carry on unprocessed.
                }
            }

            float target = _owner._micGateOpen ? 1f : 0f;
            if (_gain != 1f || target != 1f)
            {
                for (int i = 0; i + channels <= read; i += channels)
                {
                    if (_gain < target) _gain = Math.Min(target, _gain + _step);
                    else if (_gain > target) _gain = Math.Max(target, _gain - _step);
                    for (int c = 0; c < channels; c++) buffer[offset + i + c] *= _gain;
                }
            }
            return read;
        }
    }

    /// <summary>Passes audio through and copies it to the "hear myself" buffer while that is on.</summary>
    private sealed class SelfMonitorTee : ISampleProvider
    {
        private readonly AudioService _owner;
        private readonly ISampleProvider _source;

        public SelfMonitorTee(AudioService owner, ISampleProvider source)
        {
            _owner = owner;
            _source = source;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            _owner._selfFifo?.AddSamples(buffer, offset, read);
            return read;
        }
    }

    /// <summary>Converts between channel layouts (mono, stereo, surround).</summary>
    private sealed class ChannelMapper : ISampleProvider
    {
        private const float Mix = 0.7071f;
        private readonly ISampleProvider _source;
        private readonly int _in;
        private readonly int _out;
        private float[] _scratch = Array.Empty<float>();

        public ChannelMapper(ISampleProvider source, int outChannels)
        {
            _source = source;
            _in = source.WaveFormat.Channels;
            _out = outChannels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, outChannels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / _out;
            int needed = frames * _in;
            if (_scratch.Length < needed) _scratch = new float[needed];
            int readFrames = _source.Read(_scratch, 0, needed) / _in;

            for (int f = 0; f < readFrames; f++)
            {
                int i = f * _in;
                int o = offset + f * _out;
                float left = _scratch[i];
                float right = _in > 1 ? _scratch[i + 1] : left;
                if (_in >= 3)
                {
                    // Fold centre and surrounds (FL FR C LFE BL BR SL SR) into stereo.
                    float centre = _scratch[i + 2] * Mix;
                    left += centre + (_in > 4 ? _scratch[i + 4] * Mix : 0) + (_in > 6 ? _scratch[i + 6] * Mix : 0);
                    right += centre + (_in > 5 ? _scratch[i + 5] * Mix : 0) + (_in > 7 ? _scratch[i + 7] * Mix : 0);
                    left = Math.Clamp(left, -1f, 1f);
                    right = Math.Clamp(right, -1f, 1f);
                }

                if (_out == 1)
                {
                    buffer[o] = (left + right) * 0.5f;
                    continue;
                }
                buffer[o] = left;
                buffer[o + 1] = right;
                for (int c = 2; c < _out; c++) buffer[o + c] = 0f;
            }
            return readFrames * _out;
        }
    }

    /// <summary>Exposes float samples as bytes in the device's exact mix format.</summary>
    private sealed class FloatWaveProvider : IWaveProvider
    {
        private readonly ISampleProvider _source;
        private float[] _scratch = Array.Empty<float>();

        public FloatWaveProvider(ISampleProvider source, WaveFormat format)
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
            if (read < samples) Array.Clear(_scratch, read, samples - read);
            Buffer.BlockCopy(_scratch, 0, buffer, offset, samples * 4);
            return samples * 4;
        }
    }

    /// <summary>Keeps reading until the request is filled, so a mixer only drops the sound at its real end.</summary>
    private sealed class ReadFullyProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;

        public ReadFullyProvider(ISampleProvider source) => _source = source;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = _source.Read(buffer, offset + total, count - total);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }
    }

    /// <summary>A playing sound that can be stopped, and that closes its file when done.</summary>
    private sealed class StoppableProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly IDisposable _reader;
        private readonly Action _closed;
        private volatile bool _stopped;
        private int _isClosed;

        public StoppableProvider(string soundId, MixingSampleProvider mixer, ISampleProvider source, IDisposable reader, Action closed)
        {
            SoundId = soundId;
            Mixer = mixer;
            _source = source;
            _reader = reader;
            _closed = closed;
        }

        public string SoundId { get; }
        public MixingSampleProvider Mixer { get; }
        public WaveFormat WaveFormat => _source.WaveFormat;

        public bool Finished => _isClosed != 0;
        public bool Stopped => _stopped;

        public void Stop() => _stopped = true;

        public int Read(float[] buffer, int offset, int count)
        {
            if (_stopped)
            {
                Close();
                return 0;
            }
            int read = _source.Read(buffer, offset, count);
            if (read < count) Close();
            return read;
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _isClosed, 1) == 0)
            {
                try { _reader.Dispose(); } catch { }
                _closed();
            }
        }
    }

    private readonly record struct ClipSettings(int StartMs, int EndMs, bool Loop)
    {
        public bool IsPlain => StartMs <= 0 && EndMs <= 0 && !Loop;
    }

    /// <summary>
    /// Plays part of a file (trim start/end) and optionally loops it. Short fades at the cut points
    /// stop trims and loop seams from clicking.
    /// </summary>
    private sealed class ClipProvider : ISampleProvider
    {
        private const int FadeMs = 6;
        private readonly AudioFileReader _reader;
        private readonly long _start;
        private readonly long _end;
        private readonly bool _loop;
        private readonly int _channels;
        private readonly int _fadeSamples;
        private long _sinceStart; // samples played since the last (re)start

        public ClipProvider(AudioFileReader reader, ClipSettings clip)
        {
            _reader = reader;
            _loop = clip.Loop;
            _channels = reader.WaveFormat.Channels;
            int block = reader.WaveFormat.BlockAlign;
            double bytesPerMs = reader.WaveFormat.AverageBytesPerSecond / 1000.0;
            long length = reader.Length;
            _start = Math.Clamp((long)(clip.StartMs * bytesPerMs) / block * block, 0, Math.Max(0, length - block));
            _end = clip.EndMs > 0 ? Math.Clamp((long)(clip.EndMs * bytesPerMs) / block * block, _start + block, length) : length;
            _fadeSamples = reader.WaveFormat.SampleRate * FadeMs / 1000 * _channels;
            if (_start > 0) _reader.Position = _start;
        }

        public WaveFormat WaveFormat => _reader.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int total = 0;
            int emptyPasses = 0;
            while (total < count)
            {
                long remainingBytes = _end - _reader.Position;
                int want = (int)Math.Min(count - total, Math.Max(0, remainingBytes / 4));
                want -= want % _channels;
                int read = want > 0 ? _reader.Read(buffer, offset + total, want) : 0;
                if (read > 0)
                {
                    ApplyFades(buffer, offset + total, read);
                    total += read;
                    emptyPasses = 0;
                    continue;
                }
                if (!_loop || ++emptyPasses > 1) break; // End of the clip (or a file that yields nothing).
                _reader.Position = _start;
                _sinceStart = 0;
            }
            return total;
        }

        private void ApplyFades(float[] buffer, int offset, int count)
        {
            if (_fadeSamples <= 0) return;
            bool fadeIn = _start > 0 || _loop;
            long endSamples = (_end - _reader.Position) / 4; // samples left after this block
            bool fadeOut = _end < _reader.Length || _loop;
            for (int i = 0; i < count; i++)
            {
                long fromStart = _sinceStart + i;
                long toEnd = endSamples + (count - i);
                float gain = 1f;
                if (fadeIn && fromStart < _fadeSamples) gain = fromStart / (float)_fadeSamples;
                if (fadeOut && toEnd < _fadeSamples) gain = Math.Min(gain, toEnd / (float)_fadeSamples);
                if (gain < 1f) buffer[offset + i] *= gain;
            }
            _sinceStart += count;
        }
    }

    /// <summary>Ducks the soundboard mic with a smooth ramp (see <see cref="SetMicDuck"/>). Allocation-free.</summary>
    private sealed class MicDuck : ISampleProvider
    {
        private readonly AudioService _owner;
        private readonly ISampleProvider _source;
        private float _gain = 1f;

        public MicDuck(AudioService owner, ISampleProvider source)
        {
            _owner = owner;
            _source = source;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            int read = _source.Read(buffer, offset, count);
            float target = _owner._micDuckGain;
            if (_gain == 1f && target == 1f) return read;
            float step = _owner._micDuckStep * (48000f / WaveFormat.SampleRate);
            int channels = WaveFormat.Channels;
            for (int i = 0; i + channels <= read; i += channels)
            {
                if (_gain < target) _gain = Math.Min(target, _gain + step);
                else if (_gain > target) _gain = Math.Max(target, _gain - step);
                for (int c = 0; c < channels; c++) buffer[offset + i + c] *= _gain;
            }
            return read;
        }
    }

    /// <summary>Debounces Windows device notifications into a single event.</summary>
    private sealed class DeviceNotifier : IMMNotificationClient, IDisposable
    {
        private readonly System.Threading.Timer _timer;

        public DeviceNotifier(Action onChange)
        {
            _timer = new System.Threading.Timer(_ => onChange(), null, Timeout.Infinite, Timeout.Infinite);
        }

        private void Changed() => _timer.Change(600, Timeout.Infinite);

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Changed();
        public void OnDeviceAdded(string pwstrDeviceId) => Changed();
        public void OnDeviceRemoved(string deviceId) => Changed();
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => Changed();
        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

        public void Dispose() => _timer.Dispose();
    }

    // ---------- Undocumented but long-stable Windows API for changing the default device ----------

    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient
    {
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool useDefault, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool useDefault, IntPtr defaultPeriod, IntPtr minimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }
}
