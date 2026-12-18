using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Audio extras, shown as sections of the existing Audio view:
/// <list type="bullet">
/// <item>per-app volume mixer with live meters, grouped by output device;</item>
/// <item>per-app output routing ("Discord to my headset"), stored by exe and re-applied when the app plays;</item>
/// <item>push-to-talk / mic toggle macro actions (endpoint mute + soundboard mic gate);</item>
/// <item>mic noise suppression and voice effects in the soundboard mic path, plus "hear myself";</item>
/// <item>app audio recorder: one app (process loopback) or the whole PC, optionally with the mic;</item>
/// <item>soundboard ducking: other apps get quieter while a clip plays;</item>
/// <item>mic test: record up to 10 s in memory and play it back.</item>
/// </list>
/// Action types: audioplus.ptt (target: capture device id or "default"), audioplus.mictoggle (same targets),
/// audioplus.voicefx (target: preset id or "off"), audioplus.record (target: "toggle", "start" or "stop"),
/// audioplus.duck (target: "toggle", "on" or "off": turns soundboard ducking on/off),
/// audioplus.duo (target: "toggle", "start" or "stop": Duo cam for OmeTV, see AudioPlusModule.Voice.cs).
/// </summary>
public sealed partial class AudioPlusModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private AudioPlusSettings _settings = new();
    private readonly MicFxShared _fx = new();
    private MixerService? _mixer;
    private PushToTalk? _ptt;
    private System.Threading.Timer? _meterTimer;
    private AppRecorder? _recorder;
    private Ducker? _ducker;
    private MicTester? _micTest;
    private int _recStarting;
    private bool _visible;
    private bool _disposed;

    public string Id => "audioplus";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<AudioPlusSettings>();
        _settings.Sanitize();

        _fx.Current = _settings.BuildFxParams();
        var audio = context.Audio;
        if (audio != null)
        {
            // Running soundboard engines pick the processor up on their next buffer: no restart.
            audio.MicProcessorFactory = rate => new MicFxProcessor(_fx, rate);
            audio.DevicesChanged += OnDevicesChanged;
        }

        _ptt = new PushToTalk(audio, state => _ctx.Post("audioplus.ptt", state));
        _ptt.Configure(_settings.Ptt, startup: true);

        _mixer = new MixerService(context);
        _mixer.Start(RulesSnapshot());

        _meterTimer = new System.Threading.Timer(_ => PostMeter(), null, Timeout.Infinite, Timeout.Infinite);

        _recorder = new AppRecorder();
        _recorder.Levels += OnRecorderLevels;
        _recorder.Finished += OnRecordingFinished;

        _ducker = new Ducker(audio, context.DataDirectory);
        _ducker.Configure(_settings.Duck);

        _micTest = new MicTester(_fx, state => _ctx.Post("audioplus.mictest", state));

        context.RegisterAction("audioplus.ptt", target => _ptt.Press(target), target => _ptt.Release(target));
        context.RegisterAction("audioplus.mictoggle", target => _ptt.Toggle(target));
        context.RegisterAction("audioplus.voicefx", VoiceFxAction);
        context.RegisterAction("audioplus.record", RecordAction);
        context.RegisterAction("audioplus.duck", DuckAction);

        StartVoice();
    }

    public void OnPageReady()
    {
        PostState();
        PostRecorder(withList: true);
        _micTest?.RequestState();
        _mixer?.RequestRefresh();
        PostVoice();
        PostDuo();
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                _mixer?.RequestRefresh();
                break;

            case "watch":
                SetVisible(ModuleContext.GetBool(payload, "on"));
                break;

            case "refresh":
                _mixer?.RequestRefresh(applyRules: true);
                break;

            case "setVolume":
                _mixer?.SetVolume(ModuleContext.GetString(payload, "key"), ModuleContext.GetInt(payload, "volume", 100));
                break;

            case "setMute":
                _mixer?.SetMute(ModuleContext.GetString(payload, "key"), ModuleContext.GetBool(payload, "mute"));
                break;

            case "setRoute":
                SetRoute(payload);
                break;

            case "resetRoutes":
                _settings.Routes.Clear();
                _ctx.SaveSettings(_settings);
                _mixer?.SetRules(RulesSnapshot());
                _mixer?.ResetAll();
                PostState();
                break;

            case "setPtt":
                SetPtt(payload);
                break;

            case "micToggle":
                _ptt?.Toggle(_settings.Ptt.Target);
                break;

            case "setFx":
                SetFx(payload);
                break;

            case "setPreset":
                SetPreset(ModuleContext.GetString(payload, "preset"));
                break;

            case "hearMyself":
                SetHearMyself(ModuleContext.GetBool(payload, "on"));
                break;

            // ----- App recorder -----
            case "recGet":
                PostRecorder(withList: true);
                break;
            case "recSettings":
                SetRecorderSettings(payload);
                break;
            case "recStart":
                SetRecorderSettings(payload);
                StartRecording(fromKey: false);
                break;
            case "recStop":
                _recorder?.Stop();
                break;
            case "recPickFolder":
                _ctx.Dispatcher.BeginInvoke(PickRecordFolder); // after the WebView2 event returns
                break;
            case "recResetFolder":
                _settings.Recorder.Folder = "";
                _ctx.SaveSettings(_settings);
                PostRecorder(withList: true);
                break;
            case "recOpenFolder":
                OpenRecordFolder();
                break;
            case "recPlay":
                PlayRecording(ModuleContext.GetString(payload, "id"));
                break;
            case "recDelete":
                DeleteRecording(ModuleContext.GetString(payload, "id"));
                break;

            // ----- Ducking -----
            case "duckSet":
                SetDuck(payload);
                break;
            case "duckPreview":
                _ducker?.Preview();
                break;

            // ----- Mic test -----
            case "micTestGet":
                _micTest?.RequestState();
                break;
            case "micTestStart":
                _micTest?.StartRecording(ModuleContext.GetString(payload, "micId"));
                break;
            case "micTestStop":
                _micTest?.StopRecording();
                break;
            case "micTestPlay":
                _micTest?.Play(ModuleContext.GetString(payload, "outputId"), ModuleContext.GetBool(payload, "effects"),
                    ModuleContext.GetInt(payload, "volume", 100));
                break;
            case "micTestStopPlay":
                _micTest?.StopPlayback();
                break;
            case "micTestClear":
                _micTest?.Clear();
                break;

            default:
                HandleVoice(type, payload);
                break;
        }
    }

    // ---------- App recorder ----------

    private void SetRecorderSettings(JsonElement payload)
    {
        var r = _settings.Recorder;
        if (payload.ValueKind != JsonValueKind.Object) return;
        if (payload.TryGetProperty("source", out _)) r.Source = ModuleContext.GetString(payload, "source");
        if (payload.TryGetProperty("appExe", out _))
        {
            r.AppExe = ModuleContext.GetString(payload, "appExe");
            r.AppName = ModuleContext.GetString(payload, "appName");
        }
        if (payload.TryGetProperty("includeMic", out _)) r.IncludeMic = ModuleContext.GetBool(payload, "includeMic");
        if (payload.TryGetProperty("micId", out _)) r.MicId = ModuleContext.GetString(payload, "micId");
        if (payload.TryGetProperty("micSeparate", out _)) r.MicSeparate = ModuleContext.GetBool(payload, "micSeparate");
        if (payload.TryGetProperty("mp3", out _)) r.Mp3 = ModuleContext.GetBool(payload, "mp3");
        r.Sanitize();
        _ctx.SaveSettings(_settings);
        PostRecorder(withList: false);
    }

    /// <summary>Starts with the saved choices. Slow parts (finding the app, Windows setting up the capture) run off the calling thread.</summary>
    private void StartRecording(bool fromKey)
    {
        var recorder = _recorder;
        if (recorder == null || recorder.IsRecording) return;
        if (Interlocked.Exchange(ref _recStarting, 1) == 1) return;
        var s = _settings.Recorder;
        var settings = new RecorderSettings
        {
            Folder = s.Folder, Source = s.Source, AppExe = s.AppExe, AppName = s.AppName,
            IncludeMic = s.IncludeMic, MicId = s.MicId, MicSeparate = s.MicSeparate, Mp3 = s.Mp3
        };
        _ctx.Post("audioplus.recorder", new { starting = true });

        Task.Run(() =>
        {
            string? error = null;
            string label = "PC sound";
            try
            {
                int pid = 0;
                if (settings.Source == "app")
                {
                    if (settings.AppExe.Length == 0) throw new InvalidOperationException("Choose an app to record first.");
                    label = settings.AppName.Length > 0 ? settings.AppName : Path.GetFileNameWithoutExtension(settings.AppExe);
                    pid = FindAppProcess(settings.AppExe);
                    if (pid == 0) throw new InvalidOperationException($"{label} is not running.");
                }
                error = recorder.Start(new AppRecorder.Request
                {
                    Source = settings.Source,
                    ProcessId = pid,
                    Label = label,
                    IncludeMic = settings.IncludeMic,
                    MicId = settings.MicId,
                    MicSeparate = settings.MicSeparate,
                    Folder = settings.EffectiveFolder,
                    Mp3 = settings.Mp3
                });
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                Interlocked.Exchange(ref _recStarting, 0);
            }

            if (error != null)
            {
                _ctx.Toast("Recording didn't start: " + error, "error");
                if (fromKey) _ctx.Notify("Recording didn't start", error);
            }
            else
            {
                _ctx.Toast($"Recording {label}.", "success");
                if (fromKey) _ctx.Notify("Recording", $"Recording {label}. Press the key again to stop.");
                _ctx.SetTrayText($"MultiKey Dashboard - recording {label}");
            }
            _ctx.OnUi(() => PostRecorder(withList: false));
        });
    }

    /// <summary>The process to record: the root of the app's process tree that plays sound (Discord, browsers use child processes).</summary>
    private int FindAppProcess(string exe)
    {
        var snapshot = ProcessTree.Snapshot();
        var sessionPids = _mixer?.SessionPids(exe) ?? new List<int>();
        foreach (int pid in sessionPids)
        {
            if (snapshot.Any(e => e.Pid == pid)) return ProcessTree.RootOf(pid, snapshot);
        }
        var roots = ProcessTree.RootsOfExe(exe, snapshot);
        return roots.Count > 0 ? roots[0] : 0;
    }

    /// <summary>Keyboard thread: returns at once.</summary>
    private string? RecordAction(string target)
    {
        string mode = (target ?? "").Trim().ToLowerInvariant();
        if (mode.Length == 0) mode = "toggle";
        if (mode is not ("toggle" or "start" or "stop")) return $"Unknown record action '{target}'.";
        var recorder = _recorder;
        if (recorder == null) return "The recorder is not available.";
        bool recording = recorder.IsRecording;
        if (mode == "stop" || (mode == "toggle" && recording))
        {
            if (recording) recorder.Stop();
            return null;
        }
        if (!recording) _ctx.OnUi(() => StartRecording(fromKey: true));
        return null;
    }

    private void OnRecorderLevels(float app, float mic, double seconds)
    {
        if (!_visible || _disposed) return;
        _ctx.Post("audioplus.recLevel", new
        {
            app = Math.Round(AudioBits.Db(app), 1),
            mic = mic < 0 ? (double?)null : Math.Round(AudioBits.Db(mic), 1),
            seconds = Math.Round(seconds, 1)
        });
    }

    private void OnRecordingFinished(AppRecorder.Result result)
    {
        if (_disposed) return;
        _ctx.SetTrayText("");
        if (result.Error != null) _ctx.Toast(result.Error, "error");
        if (result.Warning != null) _ctx.Toast(result.Warning, "info");
        if (result.Files.Count > 0)
        {
            var span = TimeSpan.FromSeconds(result.Seconds);
            string length = span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss");
            _ctx.Toast($"Saved {result.Label} ({length}).", "success");
            if (!_visible) _ctx.Notify("Recording saved", $"{result.Label} ({length}) is in {_settings.Recorder.EffectiveFolder}.");
        }
        _ctx.OnUi(() => PostRecorder(withList: true));
    }

    private void PostRecorder(bool withList)
    {
        if (_disposed) return;
        var s = _settings.Recorder;
        var current = _recorder?.Current;
        object? list = null;
        if (withList)
        {
            string folder = s.EffectiveFolder;
            list = RecordingLibrary.List(folder).Select(i => new
            {
                id = i.Id,
                name = i.Name,
                created = i.Created.ToString("o"),
                seconds = Math.Round(i.Seconds, 1),
                bytes = i.Bytes,
                files = i.Files.Select(f => new { kind = f.Kind, name = f.Name, bytes = f.Bytes }).ToList(),
                recording = current != null && i.Files.Any(f => f.Name == current.Value.File)
            }).ToList();
        }
        _ctx.Post("audioplus.recorder", new
        {
            settings = s,
            folder = s.EffectiveFolder,
            defaultFolder = RecorderSettings.DefaultFolder,
            supported = ProcessLoopbackCapture.IsSupported,
            mp3Available = AppRecorder.Mp3Available,
            starting = _recStarting == 1,
            recording = current == null ? null : new
            {
                label = current.Value.Label,
                seconds = Math.Round(current.Value.Seconds, 1),
                file = current.Value.File,
                mic = current.Value.Mic,
                micSeparate = current.Value.MicSeparate,
                source = current.Value.Source
            },
            list
        });
    }

    private void PickRecordFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Choose where recordings are saved",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(_settings.Recorder.EffectiveFolder) ? _settings.Recorder.EffectiveFolder : ""
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _settings.Recorder.Folder = dialog.SelectedPath;
        _settings.Recorder.Sanitize();
        _ctx.SaveSettings(_settings);
        PostRecorder(withList: true);
    }

    private void OpenRecordFolder()
    {
        string folder = _settings.Recorder.EffectiveFolder;
        try { Directory.CreateDirectory(folder); } catch { }
        string? error = UserLauncher.Open(folder);
        if (error != null) _ctx.Toast(error, "error");
    }

    private void PlayRecording(string id)
    {
        string? file = RecordingLibrary.PlayableOf(_settings.Recorder.EffectiveFolder, id);
        if (file == null)
        {
            _ctx.Toast("That recording is gone.", "error");
            PostRecorder(withList: true);
            return;
        }
        string? error = UserLauncher.Open(file);
        if (error != null) _ctx.Toast(error, "error");
    }

    /// <summary>Sends the recording's files (WAV, MP3, mic track) to the Recycle Bin.</summary>
    private void DeleteRecording(string id)
    {
        var current = _recorder?.Current;
        var files = RecordingLibrary.FilesOf(_settings.Recorder.EffectiveFolder, id);
        if (current != null && files.Any(f => Path.GetFileName(f) == current.Value.File))
        {
            _ctx.Toast("Stop the recording before deleting it.", "error");
            return;
        }
        string? error = null;
        foreach (string file in files)
        {
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (Exception ex)
            {
                error ??= ex.Message;
            }
        }
        if (error != null) _ctx.Toast("Could not delete: " + error, "error");
        else if (files.Count > 0) _ctx.Toast("Recording moved to the Recycle Bin.", "success");
        PostRecorder(withList: true);
    }

    // ---------- Ducking ----------

    private void SetDuck(JsonElement payload)
    {
        var incoming = ModuleContext.Read<DuckSettings>(payload);
        if (incoming == null) return;
        incoming.Sanitize();
        _settings.Duck = incoming;
        _ctx.SaveSettings(_settings);
        _ducker?.Configure(incoming);
        PostState();
    }

    /// <summary>Keyboard thread.</summary>
    private string? DuckAction(string target)
    {
        string mode = (target ?? "").Trim().ToLowerInvariant();
        if (mode is not ("toggle" or "on" or "off" or "")) return $"Unknown ducking action '{target}'.";
        _ctx.OnUi(() =>
        {
            var duck = _settings.Duck.Clone();
            duck.Enabled = mode switch { "on" => true, "off" => false, _ => !duck.Enabled };
            _settings.Duck = duck;
            _ctx.SaveSettings(_settings);
            _ducker?.Configure(duck);
            _ctx.Toast(duck.Enabled ? "Ducking on: other apps get quieter while sounds play." : "Ducking off.", "info");
            PostState();
        });
        return null;
    }

    // ---------- Mixer + routing ----------

    private void SetVisible(bool visible)
    {
        _visible = visible;
        _mixer?.SetVisible(visible);
        _meterTimer?.Change(visible ? 0 : Timeout.Infinite, visible ? 100 : Timeout.Infinite);
        if (visible) PostState();
        VoiceVisibilityChanged(visible);
    }

    private void OnDevicesChanged()
    {
        _mixer?.DevicesChanged();
        // The soundboard may have restarted: refresh "hear myself" status.
        _ctx.OnUi(PostState);
    }

    private void SetRoute(JsonElement payload)
    {
        string exe = RouteRule.NormalizeExe(ModuleContext.GetString(payload, "exe"));
        if (exe.Length == 0) return;
        string deviceId = ModuleContext.GetString(payload, "deviceId");

        _settings.Routes.RemoveAll(r => r.Exe == exe);
        if (deviceId.Length > 0)
        {
            _settings.Routes.Add(new RouteRule
            {
                Exe = exe,
                DeviceId = deviceId,
                DeviceName = ModuleContext.GetString(payload, "deviceName"),
                AppName = ModuleContext.GetString(payload, "appName")
            });
        }
        _ctx.SaveSettings(_settings);
        _mixer?.SetRules(RulesSnapshot());
        _mixer?.Route(exe, deviceId);
        PostState();
    }

    private IReadOnlyList<RouteRule> RulesSnapshot() => _settings.Routes
        .Select(r => new RouteRule { Exe = r.Exe, DeviceId = r.DeviceId, DeviceName = r.DeviceName, AppName = r.AppName })
        .ToList();

    // ---------- Push-to-talk ----------

    private void SetPtt(JsonElement payload)
    {
        var incoming = ModuleContext.Read<PttSettings>(payload) ?? new PttSettings();
        _settings.Ptt = incoming;
        _settings.Sanitize();
        _ctx.SaveSettings(_settings);
        _ptt?.Configure(_settings.Ptt, startup: false);
        PostState();
    }

    // ---------- Mic effects ----------

    private void SetFx(JsonElement payload)
    {
        var incoming = ModuleContext.Read<MicFxSettings>(payload);
        if (incoming == null) return;
        incoming.Sanitize();
        _settings.Fx = incoming;
        _fx.Current = _settings.BuildFxParams(); // Audible at once.
        if (ModuleContext.GetBool(payload, "preview")) return; // Slider still moving: save when released.
        _ctx.SaveSettings(_settings);
        PostState();
    }

    private void SetPreset(string preset)
    {
        if (!VoicePresets.IsKnown(preset)) return;
        var fx = _settings.Fx.Clone();
        fx.Preset = preset;
        _settings.Fx = fx;
        _fx.Current = _settings.BuildFxParams();
        _ctx.SaveSettings(_settings);
        PostState();
    }

    /// <summary>Keyboard thread. Pressing the key of the active voice turns effects off again.</summary>
    private string? VoiceFxAction(string target)
    {
        string preset = (target ?? "").Trim().ToLowerInvariant();
        if (preset.Length == 0) preset = "off";
        if (!VoicePresets.IsKnown(preset)) return $"Unknown voice effect '{target}'.";
        _ctx.OnUi(() =>
        {
            string next = _settings.Fx.Preset == preset ? "off" : preset;
            SetPreset(next);
            _ctx.Toast(next == "off" ? "Voice effect off" : "Voice: " + VoicePresets.NameOf(next), "info");
        });
        return null;
    }

    private void SetHearMyself(bool on)
    {
        var audio = _ctx.Audio;
        if (audio == null)
        {
            _ctx.Toast("Audio is not available on this PC.", "error");
            return;
        }
        audio.SetHearMyself(on);
        PostState();
    }

    private void PostMeter()
    {
        if (!_visible || _disposed) return;
        _ctx.Post("audioplus.meter", new
        {
            active = _fx.Active,
            level = Math.Round(_fx.LevelDb, 1),
            gate = Math.Round(_fx.GateGain, 3),
            threshold = Math.Round(_fx.EffectiveThresholdDb, 1),
            outLevel = Math.Round(_fx.OutLevelDb, 1),
            boostGain = Math.Round(_fx.BoostGainDb, 1),
            limiter = Math.Round(_fx.LimiterDb, 1),
            comp = Math.Round(_fx.CompressorDb, 1),
            deEss = Math.Round(_fx.DeEssDb, 1),
            learning = _fx.AutoLearning
        });
        PostDuoLevels();
    }

    // ---------- State ----------

    private void PostState()
    {
        if (_disposed) return;
        var audio = _ctx.Audio;
        string? selfError = null;
        audio?.GetErrors().TryGetValue("selfmonitor", out selfError);

        List<object> inputs = new();
        List<object> outputs = new();
        if (audio != null)
        {
            try
            {
                foreach (var d in audio.GetDevices(DataFlow.Capture)) inputs.Add(new { id = d.Id, name = d.Name, isDefault = d.IsDefault });
                foreach (var d in audio.GetDevices(DataFlow.Render)) outputs.Add(new { id = d.Id, name = d.Name, isDefault = d.IsDefault });
            }
            catch
            {
                // Listed as none.
            }
        }

        _ctx.Post("audioplus.state", new
        {
            audioAvailable = audio != null,
            elevated = _ctx.IsElevated,
            inputs,
            outputs,
            duck = _settings.Duck,
            ducking = _ducker?.IsDucking ?? false,
            ptt = _settings.Ptt,
            fx = _settings.Fx,
            presets = VoicePresets.All.Select(p => new { id = p.Id, name = p.Name }).ToList(),
            routes = _settings.Routes,
            soundboard = new
            {
                enabled = _ctx.Config.Audio.Soundboard.Enabled,
                running = audio?.IsRunning("soundboard") ?? false,
                hasMic = !string.IsNullOrEmpty(_ctx.Config.Audio.Soundboard.MicId)
            },
            hearMyself = new
            {
                on = audio?.HearMyself ?? false,
                running = audio?.IsRunning("selfmonitor") ?? false,
                source = audio?.SelfMonitorSource ?? "",
                error = selfError
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _meterTimer?.Dispose();
        var audio = _ctx?.Audio;
        if (audio != null)
        {
            audio.DevicesChanged -= OnDevicesChanged;
            audio.MicProcessorFactory = null;
        }
        _ptt?.Dispose();
        _recorder?.Dispose();
        _ducker?.Dispose();
        _micTest?.Dispose();
        DisposeVoice();
        _mixer?.Dispose();
    }
}
