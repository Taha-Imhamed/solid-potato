using System.Text.Json;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// "Boost quiet mic", "Studio voice" and "Duo cam (OmeTV)", plus the read-only setup checks for their
/// "How do I set this up?" guides.
/// <para>Page messages: voiceGet, setBoost, boostAutoSet, boostAutoSetCancel, studioPreset, setStudio,
/// studioAb, duoSettings, duoConnect, duoStart, duoStop, duoFillPassword, setupCheck, openDownload.
/// Host messages: audioplus.voice, audioplus.duo, audioplus.duoLevel, audioplus.autoSet, audioplus.setup
/// (and extra boost fields on audioplus.meter).</para>
/// </summary>
public sealed partial class AudioPlusModule
{
    private const string DiscordExe = "discord.exe";

    private ObsLink? _obs;
    private DuoAudioEngine? _duoAudio;
    private BoostAutoSet? _autoSet;
    private System.Threading.Timer? _duoTimer;
    private volatile bool _duoRunning;
    private volatile bool _duoBusy;
    private volatile string? _duoStep;
    private volatile string? _duoError;
    private volatile string? _duoWarning;
    private volatile bool _virtualCam;
    private string? _duoPrevScene;
    private volatile DuoStatus _duoStatus = new();
    private int _duoRefreshing;
    private List<string> _cameras = new();
    private int _camerasLoaded;

    private sealed record DuoStatus
    {
        public bool CableFound { get; init; }
        public string CableId { get; init; } = "";
        public string CableName { get; init; } = "";
        public bool DiscordRunning { get; init; }
        public bool DiscordSessions { get; init; }
        public bool DiscordOnCable { get; init; }
        public string? DiscordError { get; init; }
    }

    private void StartVoice()
    {
        _obs = new ObsLink();
        _obs.Changed += () =>
        {
            if (_obs.State == "connected") _ = RefreshVirtualCamAsync();
            PostDuo();
        };
        _obs.EventReceived += (type, data) =>
        {
            if (type != "VirtualcamStateChanged") return;
            _virtualCam = ObsWebSocket.Bool(data, "outputActive");
            PostDuo();
        };
        _duoAudio = new DuoAudioEngine(_fx, () => _ctx.Audio?.MicGateOpen ?? true);
        _duoAudio.Changed += QueueDuoRefresh;
        _autoSet = new BoostAutoSet(p => _ctx.Post("audioplus.autoSet", p));
        _duoTimer = new System.Threading.Timer(_ => QueueDuoRefresh(), null, Timeout.Infinite, Timeout.Infinite);
        _ctx.RegisterAction("audioplus.duo", DuoAction);
    }

    private void HandleVoice(string type, JsonElement payload)
    {
        switch (type)
        {
            case "voiceGet":
                PostVoice();
                PostDuo();
                QueueDuoRefresh();
                LoadCameras();
                break;

            // ----- Boost quiet mic -----
            case "setBoost":
            {
                var incoming = ModuleContext.Read<BoostSettings>(payload);
                if (incoming == null) return;
                incoming.Sanitize();
                _settings.Boost = incoming;
                _fx.Current = _settings.BuildFxParams();
                if (ModuleContext.GetBool(payload, "preview")) return;
                _ctx.SaveSettings(_settings);
                PostVoice();
                break;
            }
            case "boostAutoSet":
                AutoSetBoost();
                break;
            case "boostAutoSetCancel":
                _autoSet?.Cancel();
                break;

            // ----- Studio voice -----
            case "studioPreset":
            {
                string id = ModuleContext.GetString(payload, "preset");
                if (!StudioPresets.IsKnown(id)) return;
                _settings.Studio = StudioSettings.FromPreset(id);
                _fx.Current = _settings.BuildFxParams();
                _ctx.SaveSettings(_settings);
                PostVoice();
                break;
            }
            case "setStudio":
            {
                var incoming = ModuleContext.Read<StudioSettings>(payload);
                if (incoming == null) return;
                incoming.Preset = _settings.Studio.Preset == "off" ? "off" : _settings.Studio.Preset; // tweaks keep the preset
                incoming.Sanitize();
                _settings.Studio = incoming;
                _fx.Current = _settings.BuildFxParams();
                if (ModuleContext.GetBool(payload, "preview")) return;
                _ctx.SaveSettings(_settings);
                PostVoice();
                break;
            }
            case "studioAb":
                _micTest?.StartAb(ModuleContext.GetString(payload, "micId"), ModuleContext.GetString(payload, "outputId"),
                    ModuleContext.GetInt(payload, "volume", 100));
                break;

            // ----- Duo cam -----
            case "duoSettings":
                SetDuoSettings(payload);
                break;
            case "duoConnect":
                ConnectObs();
                break;
            case "duoStart":
                StartDuo(fromKey: false);
                break;
            case "duoStop":
                StopDuo(fromKey: false);
                break;
            case "duoFillPassword":
                FillObsPassword();
                break;

            // ----- Setup guides -----
            case "setupCheck":
                RunSetupCheck(ModuleContext.GetString(payload, "card"));
                break;
            case "openDownload":
            {
                string target = ModuleContext.GetString(payload, "target") switch
                {
                    "obs" => "https://obsproject.com/download",
                    "vbcable" => "https://vb-audio.com/Cable/",
                    _ => ""
                };
                if (target.Length == 0) return;
                string? error = UserLauncher.Open(target);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
        }
    }

    // ---------- Boost ----------

    private void AutoSetBoost()
    {
        var autoSet = _autoSet;
        if (autoSet == null) return;
        string micId = _ctx.Config.Audio.Soundboard.MicId ?? "";
        double target = _settings.Boost.TargetDb;
        autoSet.Start(micId, target, gain => _ctx.OnUi(() =>
        {
            var boost = _settings.Boost.Clone();
            boost.Enabled = true;
            boost.Mode = "manual";
            boost.GainDb = gain;
            boost.Sanitize();
            _settings.Boost = boost;
            _fx.Current = _settings.BuildFxParams();
            _ctx.SaveSettings(_settings);
            PostVoice();
            _ctx.Toast(gain <= 0 ? "Your mic is already loud enough: no boost needed." : $"Boost set to +{gain:0.#} dB.", "success");
        }));
    }

    // ---------- State ----------

    private void PostVoice()
    {
        if (_disposed) return;
        var duo = _settings.Duo;
        var studio = _settings.Studio;
        _ctx.Post("audioplus.voice", new
        {
            boost = _settings.Boost,
            studio = new
            {
                preset = studio.Preset,
                lowCutHz = studio.LowCutHz,
                warmthDb = studio.WarmthDb,
                warmthHz = studio.WarmthHz,
                presenceDb = studio.PresenceDb,
                presenceHz = studio.PresenceHz,
                airDb = studio.AirDb,
                deEss = studio.DeEss,
                compThresholdDb = studio.CompThresholdDb,
                compRatio = studio.CompRatio,
                makeupDb = studio.MakeupDb,
                modified = studio.Modified
            },
            studioPresets = StudioPresets.All.Select(p => new { id = p.Id, name = p.Name, hint = p.Hint, values = p.Values }).ToList(),
            duo = new
            {
                obsHost = duo.ObsHost,
                obsPort = duo.ObsPort,
                hasPassword = duo.ObsPasswordProtected.Length > 0,
                camera = duo.Camera,
                layout = duo.Layout,
                meLeft = duo.MeLeft,
                restoreScene = duo.RestoreScene,
                meVolume = duo.MeVolume,
                friendVolume = duo.FriendVolume
            },
            cameras = _cameras
        });
    }

    private void LoadCameras()
    {
        if (Interlocked.Exchange(ref _camerasLoaded, 1) == 1) return;
        Task.Run(() =>
        {
            var list = SetupChecks.Webcams();
            _ctx.OnUi(() =>
            {
                _cameras = list;
                PostVoice();
            });
        });
    }

    private void PostDuo()
    {
        if (_disposed) return;
        var st = _duoStatus;
        var obs = _obs;
        var engine = _duoAudio;
        var duo = _settings.Duo;
        bool ruleToCable = st.CableFound && _settings.Routes.Any(r => r.Exe == DiscordExe && r.DeviceId == st.CableId);
        bool running = _duoRunning;
        _ctx.Post("audioplus.duo", new
        {
            running,
            busy = _duoBusy,
            step = _duoStep,
            error = _duoError,
            warning = _duoWarning,
            obs = new
            {
                state = obs?.State ?? "disconnected",
                error = obs?.Error,
                version = obs?.ObsVersion ?? "",
                host = duo.ObsHost,
                port = duo.ObsPort
            },
            virtualCam = _virtualCam && obs?.State == "connected",
            cable = new { found = st.CableFound, name = st.CableName },
            discord = new
            {
                running = st.DiscordRunning,
                audio = running ? engine?.FriendCapturing ?? false : st.DiscordSessions,
                heard = running && (engine?.FriendHeard ?? false),
                error = running ? engine?.FriendError ?? st.DiscordError : st.DiscordError,
                loop = st.DiscordOnCable || ruleToCable
            },
            meMode = running ? (engine?.MicHere == true ? "here" : "soundboard") : null
        });
    }

    private void PostDuoLevels()
    {
        var engine = _duoAudio;
        if (!_duoRunning || engine == null || !_visible || _disposed) return;
        var (me, friend, output) = engine.TakePeaks();
        _ctx.Post("audioplus.duoLevel", new
        {
            me = Math.Round(AudioBits.Db(me), 1),
            friend = Math.Round(AudioBits.Db(friend), 1),
            output = Math.Round(AudioBits.Db(output), 1)
        });
    }

    /// <summary>Cable, Discord and loop check, off the UI thread (Core Audio enumeration).</summary>
    private void QueueDuoRefresh()
    {
        if (_disposed || Interlocked.Exchange(ref _duoRefreshing, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                var cable = SetupChecks.FindCable();
                var snapshot = ProcessTree.Snapshot();
                var sessions = AppAudioFinder.Sessions(snapshot);
                var pick = AppAudioFinder.Find(DiscordExe, snapshot, sessions);
                var discord = sessions.Where(s => s.Exe == DiscordExe).ToList();
                _duoStatus = new DuoStatus
                {
                    CableFound = cable.Found,
                    CableId = cable.Id,
                    CableName = cable.Name,
                    DiscordRunning = snapshot.Any(e => e.Exe == DiscordExe),
                    DiscordSessions = discord.Count > 0,
                    DiscordOnCable = cable.Found && SetupChecks.AppOnDevice(discord, cable.Id),
                    DiscordError = pick.Error
                };
            }
            catch
            {
                // Keep the last status.
            }
            finally
            {
                Interlocked.Exchange(ref _duoRefreshing, 0);
            }
            _ctx.OnUi(PostDuo);
        });
    }

    private async Task RefreshVirtualCamAsync()
    {
        try
        {
            var client = _obs?.Client;
            if (client == null) return;
            _virtualCam = await DuoVideo.VirtualCamActiveAsync(client).ConfigureAwait(false);
            PostDuo();
        }
        catch
        {
            // Shown as off.
        }
    }

    private void VoiceVisibilityChanged(bool visible)
    {
        _duoTimer?.Change(visible ? 0 : Timeout.Infinite, visible ? 2500 : Timeout.Infinite);
        var obs = _obs;
        if (obs == null) return;
        if (visible)
        {
            var duo = _settings.Duo;
            if (duo.ObsKnown && !obs.Wanted) obs.Connect(duo.ObsHost, duo.ObsPort, SecretStore.Unprotect(duo.ObsPasswordProtected));
        }
        else if (!_duoRunning && !_duoBusy)
        {
            obs.Disconnect(); // Only stay connected while needed.
        }
    }

    // ---------- Duo settings ----------

    private void SetDuoSettings(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        var d = _settings.Duo.Clone();
        bool linkChanged = false;
        if (payload.TryGetProperty("obsHost", out _))
        {
            string host = ModuleContext.GetString(payload, "obsHost");
            linkChanged |= host != d.ObsHost;
            d.ObsHost = host;
        }
        if (payload.TryGetProperty("obsPort", out _))
        {
            int port = ModuleContext.GetInt(payload, "obsPort", 4455);
            linkChanged |= port != d.ObsPort;
            d.ObsPort = port;
        }
        if (payload.TryGetProperty("password", out var pw) && pw.ValueKind == JsonValueKind.String)
        {
            d.ObsPasswordProtected = SecretStore.Protect(pw.GetString() ?? "");
            linkChanged = true;
        }
        if (ModuleContext.GetBool(payload, "clearPassword"))
        {
            d.ObsPasswordProtected = "";
            linkChanged = true;
        }
        if (payload.TryGetProperty("camera", out _)) d.Camera = ModuleContext.GetString(payload, "camera");
        if (payload.TryGetProperty("layout", out _)) d.Layout = ModuleContext.GetString(payload, "layout");
        if (payload.TryGetProperty("meLeft", out _)) d.MeLeft = ModuleContext.GetBool(payload, "meLeft");
        if (payload.TryGetProperty("restoreScene", out _)) d.RestoreScene = ModuleContext.GetBool(payload, "restoreScene");
        if (payload.TryGetProperty("meVolume", out _)) d.MeVolume = ModuleContext.GetInt(payload, "meVolume", 100);
        if (payload.TryGetProperty("friendVolume", out _)) d.FriendVolume = ModuleContext.GetInt(payload, "friendVolume", 100);
        d.Sanitize();
        _settings.Duo = d;
        _duoAudio?.SetVolumes(d.MeVolume, d.FriendVolume);
        if (ModuleContext.GetBool(payload, "preview")) return;
        _ctx.SaveSettings(_settings);
        if (linkChanged && _obs is { Wanted: true }) _obs.Connect(d.ObsHost, d.ObsPort, SecretStore.Unprotect(d.ObsPasswordProtected));
        PostVoice();
        PostDuo();
    }

    private void ConnectObs()
    {
        var d = _settings.Duo;
        var obs = _obs;
        if (obs == null) return;
        obs.Disconnect();
        obs.Connect(d.ObsHost, d.ObsPort, SecretStore.Unprotect(d.ObsPasswordProtected));
        Task.Run(async () =>
        {
            try
            {
                await obs.WaitConnectedAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                _ctx.OnUi(() =>
                {
                    MarkObsKnown();
                    _ctx.Toast("Connected to OBS" + (obs.ObsVersion.Length > 0 ? " " + obs.ObsVersion : "") + ".", "success");
                });
            }
            catch (Exception ex)
            {
                _ctx.Toast(ex.Message, "error");
            }
        });
    }

    private void MarkObsKnown()
    {
        if (_settings.Duo.ObsKnown) return;
        var d = _settings.Duo.Clone();
        d.ObsKnown = true;
        _settings.Duo = d;
        _ctx.SaveSettings(_settings);
    }

    /// <summary>Copies the password from OBS's own WebSocket settings file on this PC (user-triggered, read-only).</summary>
    private void FillObsPassword()
    {
        Task.Run(() =>
        {
            var cfg = SetupChecks.ReadWebSocketConfig();
            _ctx.OnUi(() =>
            {
                if (!cfg.Found)
                {
                    _ctx.Toast("OBS's WebSocket settings were not found on this PC. Open OBS once, then Tools > WebSocket Server Settings.", "error");
                    return;
                }
                var d = _settings.Duo.Clone();
                d.ObsPort = cfg.Port;
                d.ObsPasswordProtected = cfg.AuthRequired ? SecretStore.Protect(cfg.Password) : "";
                if (d.ObsHost is not ("127.0.0.1" or "localhost")) d.ObsHost = "127.0.0.1";
                d.Sanitize();
                _settings.Duo = d;
                _ctx.SaveSettings(_settings);
                PostVoice();
                _ctx.Toast(cfg.Enabled
                    ? "Filled in from OBS." + (cfg.AuthRequired ? "" : " OBS doesn't ask for a password.")
                    : "Filled in, but the WebSocket server is off in OBS: Tools > WebSocket Server Settings > Enable WebSocket server.", cfg.Enabled ? "success" : "info");
            });
        });
    }

    // ---------- Start / stop ----------

    /// <summary>Keyboard thread: returns at once.</summary>
    private string? DuoAction(string target)
    {
        string mode = (target ?? "").Trim().ToLowerInvariant();
        if (mode.Length == 0) mode = "toggle";
        if (mode is not ("toggle" or "start" or "stop")) return $"Unknown Duo action '{target}'.";
        _ctx.OnUi(() =>
        {
            if (_duoBusy) return;
            bool start = mode == "start" || (mode == "toggle" && !_duoRunning);
            if (start) StartDuo(fromKey: true);
            else StopDuo(fromKey: true);
        });
        return null;
    }

    private void StartDuo(bool fromKey)
    {
        var obs = _obs;
        var engine = _duoAudio;
        if (obs == null || engine == null || _duoBusy) return;
        _duoBusy = true;
        _duoError = null;
        _duoWarning = null;
        _duoStep = "Connecting to OBS…";
        PostDuo();

        var d = _settings.Duo.Clone();
        string password = SecretStore.Unprotect(d.ObsPasswordProtected);
        var board = _ctx.Config.Audio.Soundboard;
        string boardMic = board.MicId ?? "";
        string boardCable = board.CableId ?? "";
        bool boardRunning = _ctx.Audio?.IsRunning("soundboard") ?? false;

        Task.Run(async () =>
        {
            try
            {
                obs.Connect(d.ObsHost, d.ObsPort, password);
                var client = await obs.WaitConnectedAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
                _ctx.OnUi(MarkObsKnown);

                _duoStep = "Setting up the Duo scene…";
                PostDuo();
                string window = DuoVideo.DiscordWindowString(DiscordExe);
                var result = await DuoVideo.StartAsync(client, new DuoVideo.Options(d.Camera, d.Layout, d.MeLeft, window)).ConfigureAwait(false);
                if (result.PreviousScene != null || !_duoRunning) _duoPrevScene = result.PreviousScene; // a restart keeps the original
                _virtualCam = true;

                _duoStep = "Mixing you and your friend into VB-Cable…";
                PostDuo();
                var warnings = new List<string>();
                if (result.Warning != null) warnings.Add(result.Warning);
                var cable = SetupChecks.FindCable();
                if (!cable.Found)
                {
                    warnings.Add("VB-Cable is not installed, so OmeTV can't hear you or your friend. Install it, restart the PC, then press Start Duo again.");
                }
                else
                {
                    // The soundboard already sends my mic into this cable: then only Discord is added here.
                    bool boardHasMe = boardRunning && boardMic.Length > 0 && string.Equals(boardCable, cable.Id, StringComparison.OrdinalIgnoreCase);
                    string? audioError = engine.Start(new DuoAudioEngine.Options
                    {
                        CableId = cable.Id,
                        MicId = boardHasMe ? null : boardMic,
                        AppExe = DiscordExe,
                        MeVolume = d.MeVolume,
                        FriendVolume = d.FriendVolume
                    });
                    if (audioError != null) warnings.Add("Audio: " + audioError);
                }
                _duoWarning = warnings.Count > 0 ? string.Join(" ", warnings) : null;
                _duoRunning = true;
                _ctx.Toast("Duo is live. In OmeTV pick \"OBS Virtual Camera\" and \"CABLE Output\".", "success");
                if (fromKey) _ctx.Notify("Duo cam is live", "OmeTV: camera \"OBS Virtual Camera\", mic \"CABLE Output\".");
                _ctx.SetTrayText("MultiKey Dashboard - Duo cam live");
            }
            catch (Exception ex)
            {
                _duoError = ex.Message;
                try { engine.Stop(); } catch { }
                _ctx.Toast("Duo didn't start: " + ex.Message, "error");
                if (fromKey) _ctx.Notify("Duo didn't start", ex.Message);
                if (!_visible) obs.Disconnect();
            }
            finally
            {
                _duoBusy = false;
                _duoStep = null;
                PostDuo();
                QueueDuoRefresh();
            }
        });
    }

    private void StopDuo(bool fromKey)
    {
        var obs = _obs;
        var engine = _duoAudio;
        if (obs == null || engine == null || _duoBusy) return;
        _duoBusy = true;
        _duoStep = "Stopping…";
        PostDuo();
        string? restore = _settings.Duo.RestoreScene ? _duoPrevScene : null;

        Task.Run(async () =>
        {
            string? problem = null;
            try { engine.Stop(); } catch { }
            try
            {
                var client = obs.Client ?? await obs.WaitConnectedAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                await DuoVideo.StopAsync(client, restore).ConfigureAwait(false);
                _virtualCam = false;
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }
            _duoRunning = false;
            _duoWarning = null;
            _duoError = problem == null ? null : "OBS: " + problem;
            _duoBusy = false;
            _duoStep = null;
            _ctx.SetTrayText("");
            _ctx.Toast(problem == null ? "Duo stopped." : "Duo audio stopped, but OBS said: " + problem, problem == null ? "info" : "error");
            if (fromKey) _ctx.Notify("Duo cam stopped", problem ?? "The virtual camera is off.");
            if (!_visible) obs.Disconnect();
            PostDuo();
        });
    }

    // ---------- Setup guides ----------

    private void RunSetupCheck(string card)
    {
        var d = _settings.Duo;
        var board = _ctx.Config.Audio.Soundboard;
        string boardCable = board.CableId ?? "";
        bool boardEnabled = board.Enabled;
        bool boardRunning = _ctx.Audio?.IsRunning("soundboard") ?? false;
        bool boardMic = !string.IsNullOrEmpty(board.MicId);
        string host = d.ObsHost;
        string obsState = _obs?.State ?? "disconnected";
        bool vcam = _virtualCam;

        Task.Run(() =>
        {
            var cable = SetupChecks.FindCable();
            bool obsInstalled = SetupChecks.ObsInstalled(out _);
            var ws = SetupChecks.ReadWebSocketConfig();
            int port = d.ObsPort;
            bool reachable = obsState == "connected" || SetupChecks.PortOpen(host, port);
            bool discordOnCable = false;
            try
            {
                var sessions = AppAudioFinder.Sessions();
                discordOnCable = cable.Found && SetupChecks.AppOnDevice(sessions.Where(s => s.Exe == DiscordExe).ToList(), cable.Id);
            }
            catch
            {
                // Unknown: no warning.
            }
            _ctx.Post("audioplus.setup", new
            {
                card,
                obsInstalled,
                obsRunning = SetupChecks.ObsRunning(),
                ws = new { found = ws.Found, enabled = ws.Enabled, port = ws.Port, auth = ws.AuthRequired },
                wsReachable = reachable,
                obsConnected = obsState == "connected",
                vbCable = cable.Found,
                cableName = cable.Name,
                discordRunning = SetupChecks.DiscordRunning(),
                discordOnCable,
                virtualCam = vcam || SetupChecks.VirtualCamInstalled(),
                cameras = SetupChecks.Webcams(),
                soundboard = new
                {
                    enabled = boardEnabled,
                    running = boardRunning,
                    hasMic = boardMic,
                    onCable = cable.Found && string.Equals(boardCable, cable.Id, StringComparison.OrdinalIgnoreCase)
                }
            });
        });
    }

    private void DisposeVoice()
    {
        _duoTimer?.Dispose();
        _autoSet?.Dispose();
        _duoAudio?.Dispose();
        _obs?.Dispose();
    }
}
