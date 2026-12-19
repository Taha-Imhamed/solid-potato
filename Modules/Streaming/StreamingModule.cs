using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MultiKeyDashboard.Modules.Media;

namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>
/// Streaming: OBS control over obs-websocket v5, overlays for OBS browser sources (now playing,
/// keys, chat) on a loopback HTTP server, and read-only Twitch chat with an optional viewer count.
/// Page side: wwwroot/modules/streaming.js.
/// </summary>
public sealed class StreamingModule : IAppModule, IOverlayHost
{
    private static readonly Regex HexColor = new("^[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly string[] Positions = { "tl", "tr", "bl", "br", "tc", "bc" };
    private static readonly string[] NpStyles = { "card", "minimal", "bar" };

    private ModuleContext _ctx = null!;
    private StreamingSettings _settings = new();
    private readonly ObsClient _obs = new();
    private readonly TwitchChat _chat = new();
    private OverlayServer? _server;
    private string? _overlayError;

    private readonly object _obsLock = new();
    private ObsModel _model = new();
    private System.Threading.Timer? _pollTimer;
    private System.Threading.Timer? _hookTimer;
    private System.Threading.Timer? _obsPostTimer;
    private bool _visible;
    private long _lastMeterPost;
    private MediaSessionService? _media;

    // Soft dependency on the Capture module's KeyOverlayHub.KeyShown (static event Action<string>).
    private EventInfo? _keyEvent;
    private Delegate? _keyHandler;
    private bool _keysLookedUp;

    public string Id => "streaming";

    private sealed class ObsModel
    {
        public List<string> Scenes = new();
        public string Program = "";
        public string Preview = "";
        public bool Studio;
        public OutputState Record = new();
        public OutputState Stream = new();
        public bool ReplayAvailable;
        public bool ReplayActive;
        public string LastReplay = "";
        public List<AudioInput> Inputs = new();
    }

    private sealed class OutputState
    {
        public bool Active;
        public bool Paused;
        /// <summary>starting, started, stopping, stopped, reconnecting.</summary>
        public string Phase = "stopped";
        public double DurationMs;
        public long SampledAt;
    }

    private sealed class AudioInput
    {
        public string Name = "";
        public string Kind = "";
        public bool Muted;
        public double VolumeDb;
    }

    // ---------- Lifecycle ----------

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<StreamingSettings>();
        Sanitize(_settings);

        _obs.StateChanged += OnObsStateChanged;
        _obs.EventReceived += OnObsEvent;
        _chat.StateChanged += () => PostState();
        _chat.MessageReceived += OnChatMessage;
        _chat.MessagesRemoved += key =>
        {
            _server?.Broadcast("chat", "remove", new { key });
            if (_visible) _ctx.Post("streaming.chatRemove", new { key });
        };

        _obsPostTimer = new System.Threading.Timer(_ => PostObs(), null, Timeout.Infinite, Timeout.Infinite);
        RegisterActions();

        // Everything that touches the network or other modules happens off the UI thread.
        _ = Task.Run(() =>
        {
            try
            {
                _chat.SetCredentials(SecretBox.Unprotect(_settings.TwitchClientId), SecretBox.Unprotect(_settings.TwitchClientSecret));
                if (_settings.OverlayEnabled) StartOverlayServer();
                if (_settings.ObsAutoConnect) _obs.Connect(_settings.ObsHost, _settings.ObsPort, SecretBox.Unprotect(_settings.ObsPassword));
                if (_settings.ChatAutoConnect && _settings.TwitchChannel.Length > 0) _chat.Connect(_settings.TwitchChannel);
            }
            catch
            {
                // Never fail startup over optional features.
            }
        });

        // The media service and the key hub belong to other modules; hook them when they exist.
        _hookTimer = new System.Threading.Timer(_ => HookSources(), null, 1000, 5000);
    }

    private static void Sanitize(StreamingSettings s)
    {
        if (s.OverlayPort is < 1024 or > 65535) s.OverlayPort = 8790;
        if (s.ObsPort is < 1 or > 65535) s.ObsPort = 4455;
        if (!HexColor.IsMatch(s.Accent ?? "")) s.Accent = "6c7bff";
        if (!Positions.Contains(s.NpPosition)) s.NpPosition = "bl";
        if (!Positions.Contains(s.KeysPosition)) s.KeysPosition = "bc";
        if (!NpStyles.Contains(s.NpStyle)) s.NpStyle = "card";
        s.ChatFade = Math.Clamp(s.ChatFade, 0, 600);
        s.TwitchChannel = TwitchChat.NormalizeChannel(s.TwitchChannel ?? "");
    }

    public void OnPageReady()
    {
        PostState();
        PostObs();
    }

    public void Dispose()
    {
        try { _hookTimer?.Dispose(); } catch { }
        try { _pollTimer?.Dispose(); } catch { }
        try { _obsPostTimer?.Dispose(); } catch { }
        try
        {
            if (_media != null) _media.Changed -= OnMediaChanged;
        }
        catch { }
        UnhookKeys();
        try { _server?.Dispose(); } catch { }
        try { _obs.Dispose(); } catch { }
        try { _chat.Dispose(); } catch { }
    }

    // ---------- Page messages ----------

    public void Handle(string type, JsonElement payload)
    {
        // Several handlers read the payload inside Task.Run: keep a copy that outlives this call.
        payload = payload.Clone();
        switch (type)
        {
            case "get":
                PostState();
                PostObs();
                if (_visible) _ctx.Post("streaming.chatBacklog", _chat.Recent());
                break;
            case "watch":
                SetVisible(ModuleContext.GetBool(payload, "on"));
                break;

            // OBS
            case "obsSave":
                SaveObs(payload);
                break;
            case "obsConnect":
                _settings.ObsAutoConnect = true;
                _ctx.SaveSettings(_settings);
                _obs.Connect(_settings.ObsHost, _settings.ObsPort, SecretBox.Unprotect(_settings.ObsPassword));
                break;
            case "obsDisconnect":
                _settings.ObsAutoConnect = false;
                _ctx.SaveSettings(_settings);
                _obs.Disconnect();
                ResetModel();
                break;
            case "scene":
                RunObs(() => SwitchSceneAsync(ModuleContext.GetString(payload, "name")));
                break;
            case "record":
                RunObs(() => OutputAsync("Record", ModuleContext.GetString(payload, "mode")));
                break;
            case "stream":
                RunObs(() => OutputAsync("Stream", ModuleContext.GetString(payload, "mode")));
                break;
            case "replay":
                RunObs(() => ReplayAsync(ModuleContext.GetString(payload, "mode")));
                break;
            case "mute":
                RunObs(() => MuteAsync(ModuleContext.GetString(payload, "name"),
                    payload.TryGetProperty("muted", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False ? m.GetBoolean() : null));
                break;
            case "volume":
                RunObs(() => VolumeAsync(ModuleContext.GetString(payload, "name"), ModuleContext.GetDouble(payload, "db", 0)));
                break;
            case "studio":
                RunObs(() => SimpleAsync("SetStudioModeEnabled", new JsonObject { ["studioModeEnabled"] = ModuleContext.GetBool(payload, "on") }));
                break;
            case "transition":
                RunObs(() => SimpleAsync("TriggerStudioModeTransition", null));
                break;
            case "refresh":
                _ = Task.Run(RefreshAllAsync);
                break;

            // Overlays
            case "overlaySave":
                SaveOverlay(payload);
                break;

            // Twitch
            case "chatConnect":
                {
                    string channel = TwitchChat.NormalizeChannel(ModuleContext.GetString(payload, "channel"));
                    string? error = _chat.Connect(channel);
                    if (error != null)
                    {
                        _ctx.Toast(error, "error");
                        break;
                    }
                    _settings.TwitchChannel = channel;
                    _settings.ChatAutoConnect = true;
                    _ctx.SaveSettings(_settings);
                    _ctx.Post("streaming.chatBacklog", Array.Empty<object>());
                    PostState();
                    break;
                }
            case "chatDisconnect":
                _chat.Disconnect();
                _settings.ChatAutoConnect = false;
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            case "twitchSave":
                SaveTwitch(payload);
                break;
        }
    }

    private void SetVisible(bool on)
    {
        _visible = on;
        _obs.SetMeters(on);
        if (on)
        {
            _pollTimer ??= new System.Threading.Timer(_ => _ = PollOutputsAsync(), null, 0, 2000);
            _ctx.Post("streaming.chatBacklog", _chat.Recent());
            PostState();
            PostObs();
        }
        else
        {
            try { _pollTimer?.Dispose(); } catch { }
            _pollTimer = null;
        }
    }

    private void SaveObs(JsonElement payload)
    {
        string host = ModuleContext.GetString(payload, "host").Trim();
        if (host.Length == 0) host = "127.0.0.1";
        if (host.Length > 253 || host.Any(c => char.IsWhiteSpace(c) || c is '/' or '?' or '#' or '@'))
        {
            _ctx.Toast("Enter a host name or IP address, like 127.0.0.1.", "error");
            return;
        }
        int port = ModuleContext.GetInt(payload, "port", 4455);
        if (port is < 1 or > 65535)
        {
            _ctx.Toast("The OBS port must be between 1 and 65535.", "error");
            return;
        }
        _settings.ObsHost = host;
        _settings.ObsPort = port;
        if (ModuleContext.GetBool(payload, "clearPassword")) _settings.ObsPassword = "";
        string password = ModuleContext.GetString(payload, "password");
        if (password.Length > 0) _settings.ObsPassword = SecretBox.Protect(password);
        _settings.ObsAutoConnect = true;
        _ctx.SaveSettings(_settings);
        _obs.Connect(host, port, SecretBox.Unprotect(_settings.ObsPassword));
        PostState();
    }

    private void SaveOverlay(JsonElement payload)
    {
        bool enabled = ModuleContext.GetBool(payload, "enabled");
        int port = ModuleContext.GetInt(payload, "port", _settings.OverlayPort);
        if (port is < 1024 or > 65535)
        {
            _ctx.Toast("Pick an overlay port between 1024 and 65535.", "error");
            PostState();
            return;
        }
        string accent = ModuleContext.GetString(payload, "accent").TrimStart('#');
        if (HexColor.IsMatch(accent)) _settings.Accent = accent.ToLowerInvariant();
        string style = ModuleContext.GetString(payload, "npStyle");
        if (NpStyles.Contains(style)) _settings.NpStyle = style;
        string pos = ModuleContext.GetString(payload, "npPosition");
        if (Positions.Contains(pos)) _settings.NpPosition = pos;
        string keysPos = ModuleContext.GetString(payload, "keysPosition");
        if (Positions.Contains(keysPos)) _settings.KeysPosition = keysPos;
        if (payload.TryGetProperty("npHidePaused", out var hp) && hp.ValueKind is JsonValueKind.True or JsonValueKind.False) _settings.NpHidePaused = hp.GetBoolean();
        if (payload.TryGetProperty("chatBubbles", out var cb) && cb.ValueKind is JsonValueKind.True or JsonValueKind.False) _settings.ChatBubbles = cb.GetBoolean();
        if (payload.TryGetProperty("chatFade", out var cf) && cf.ValueKind == JsonValueKind.Number) _settings.ChatFade = Math.Clamp(cf.GetInt32(), 0, 600);

        bool restart = enabled != _settings.OverlayEnabled || port != _settings.OverlayPort || (enabled && _server?.Running != true);
        _settings.OverlayEnabled = enabled;
        _settings.OverlayPort = port;
        _ctx.SaveSettings(_settings);
        if (restart)
        {
            if (enabled) StartOverlayServer();
            else
            {
                _server?.Stop();
                _overlayError = null;
            }
        }
        PostState();
    }

    private void StartOverlayServer()
    {
        _server ??= new OverlayServer(this);
        _overlayError = _server.Start(_settings.OverlayPort);
        if (_overlayError != null) _ctx.Toast("Overlay server: " + _overlayError, "error");
        PostState();
    }

    private void SaveTwitch(JsonElement payload)
    {
        if (ModuleContext.GetBool(payload, "clear"))
        {
            _settings.TwitchClientId = "";
            _settings.TwitchClientSecret = "";
        }
        else
        {
            string id = ModuleContext.GetString(payload, "clientId").Trim();
            string secret = ModuleContext.GetString(payload, "clientSecret").Trim();
            if (!Regex.IsMatch(id, "^[a-z0-9]{10,64}$"))
            {
                _ctx.Toast("That doesn't look like a Twitch client ID (letters and digits from dev.twitch.tv/console).", "error");
                return;
            }
            _settings.TwitchClientId = SecretBox.Protect(id);
            if (secret.Length > 0) _settings.TwitchClientSecret = SecretBox.Protect(secret);
            if (_settings.TwitchClientSecret.Length == 0)
            {
                _ctx.Toast("Also enter the client secret.", "error");
                return;
            }
        }
        _ctx.SaveSettings(_settings);
        _chat.SetCredentials(SecretBox.Unprotect(_settings.TwitchClientId), SecretBox.Unprotect(_settings.TwitchClientSecret));
        _ctx.Toast(_chat.HasCredentials ? "Twitch API credentials saved (encrypted)." : "Twitch API credentials removed.", "success");
        PostState();
    }

    // ---------- State to the page ----------

    private void PostState()
    {
        string clientId = SecretBox.Unprotect(_settings.TwitchClientId);
        _ctx.Post("streaming.state", new
        {
            obs = new
            {
                state = _obs.State,
                error = _obs.LastError,
                host = _settings.ObsHost,
                port = _settings.ObsPort,
                hasPassword = _settings.ObsPassword.Length > 0,
                autoConnect = _settings.ObsAutoConnect,
                obsVersion = _obs.ObsVersion,
                wsVersion = _obs.WebSocketVersion
            },
            overlay = new
            {
                enabled = _settings.OverlayEnabled,
                running = _server?.Running == true,
                port = _server?.Running == true ? _server.Port : _settings.OverlayPort,
                error = _overlayError,
                clients = _server?.ClientCount ?? 0,
                keysAvailable = _keyEvent != null,
                mediaAvailable = _media != null,
                accent = _settings.Accent,
                npStyle = _settings.NpStyle,
                npPosition = _settings.NpPosition,
                npHidePaused = _settings.NpHidePaused,
                keysPosition = _settings.KeysPosition,
                chatFade = _settings.ChatFade,
                chatBubbles = _settings.ChatBubbles
            },
            chat = new
            {
                state = _chat.State,
                error = _chat.Error,
                channel = _chat.Channel.Length > 0 ? _chat.Channel : _settings.TwitchChannel,
                viewers = _chat.Viewers,
                live = _chat.Live,
                title = _chat.StreamTitle,
                hasCredentials = _chat.HasCredentials,
                clientIdHint = clientId.Length > 6 ? clientId[..4] + "…" + clientId[^2..] : "",
                helixError = _chat.HelixError
            }
        });
    }

    private void OnObsStateChanged()
    {
        PostState();
        if (_obs.IsConnected) _ = Task.Run(RefreshAllAsync);
        else if (_obs.State != "connecting") ResetModel();
    }

    private void ResetModel()
    {
        lock (_obsLock) _model = new ObsModel();
        SchedulePostObs();
    }

    private void SchedulePostObs() => _obsPostTimer?.Change(60, Timeout.Infinite);

    private void PostObs()
    {
        object payload;
        lock (_obsLock)
        {
            var m = _model;
            payload = new
            {
                connected = _obs.IsConnected,
                scenes = m.Scenes.ToList(),
                program = m.Program,
                preview = m.Preview,
                studio = m.Studio,
                record = Output(m.Record),
                stream = Output(m.Stream),
                replay = new { available = m.ReplayAvailable, active = m.ReplayActive, last = m.LastReplay },
                inputs = m.Inputs.Select(i => new { name = i.Name, kind = i.Kind, muted = i.Muted, volumeDb = Math.Round(i.VolumeDb, 1) }).ToList()
            };
        }
        _ctx.Post("streaming.obs", payload);
    }

    private static object Output(OutputState o) => new
    {
        active = o.Active,
        paused = o.Paused,
        phase = o.Phase,
        durationMs = Math.Round(o.DurationMs),
        sampledAt = o.SampledAt
    };

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---------- OBS ----------

    private void RunObs(Func<Task<string?>> work)
    {
        if (!_obs.IsConnected)
        {
            _ctx.Toast("OBS is not connected.", "error");
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                string? error = await work();
                if (error != null) _ctx.Toast("OBS: " + error, "error");
            }
            catch (Exception ex)
            {
                _ctx.Toast("OBS: " + ex.Message, "error");
            }
        });
    }

    private static string? Fail(ObsClient.ObsResponse r) => r.Ok ? null : (string.IsNullOrWhiteSpace(r.Comment) ? $"request failed (code {r.Code})." : r.Comment);

    private async Task<string?> SimpleAsync(string request, JsonObject? data) => Fail(await _obs.RequestAsync(request, data));

    private async Task<string?> SwitchSceneAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "No scene given.";
        bool studio;
        lock (_obsLock) studio = _model.Studio;
        // In studio mode a click picks the preview scene; "Transition" sends it live.
        return Fail(await _obs.RequestAsync(studio ? "SetCurrentPreviewScene" : "SetCurrentProgramScene",
            new JsonObject { ["sceneName"] = name }));
    }

    /// <summary>Record or Stream: toggle, start or stop.</summary>
    private async Task<string?> OutputAsync(string output, string mode)
    {
        mode = string.IsNullOrEmpty(mode) ? "toggle" : mode.ToLowerInvariant();
        string request = mode switch
        {
            "start" => "Start" + output,
            "stop" => "Stop" + output,
            "toggle" => "Toggle" + output,
            "pause" when output == "Record" => "PauseRecord",
            "resume" when output == "Record" => "ResumeRecord",
            _ => ""
        };
        if (request.Length == 0) return $"Unknown mode '{mode}' (use toggle, start or stop).";
        var r = await _obs.RequestAsync(request);
        if (!r.Ok && r.Code == 500) return mode == "start" ? $"{output.ToLowerInvariant()} is already running." : $"{output.ToLowerInvariant()} is not running.";
        _ = PollOutputsAsync();
        return Fail(r);
    }

    private async Task<string?> ReplayAsync(string mode)
    {
        mode = string.IsNullOrEmpty(mode) ? "save" : mode.ToLowerInvariant();
        string request = mode switch
        {
            "save" => "SaveReplayBuffer",
            "start" => "StartReplayBuffer",
            "stop" => "StopReplayBuffer",
            "toggle" => "ToggleReplayBuffer",
            _ => ""
        };
        if (request.Length == 0) return $"Unknown replay mode '{mode}' (use save, start or stop).";
        var r = await _obs.RequestAsync(request);
        if (!r.Ok && mode == "save" && r.Code is 501 or 604) return "the replay buffer is not running (start it first).";
        if (r.Ok && mode == "save") _ctx.Toast("Replay saved.", "success");
        return Fail(r);
    }

    private async Task<string?> MuteAsync(string name, bool? muted)
    {
        if (string.IsNullOrWhiteSpace(name)) return "No audio input given.";
        var r = muted == null
            ? await _obs.RequestAsync("ToggleInputMute", new JsonObject { ["inputName"] = name })
            : await _obs.RequestAsync("SetInputMute", new JsonObject { ["inputName"] = name, ["inputMuted"] = muted.Value });
        return Fail(r);
    }

    private async Task<string?> VolumeAsync(string name, double db)
    {
        if (string.IsNullOrWhiteSpace(name)) return "No audio input given.";
        db = Math.Clamp(db, -100, 26);
        return Fail(await _obs.RequestAsync("SetInputVolume", new JsonObject { ["inputName"] = name, ["inputVolumeDb"] = db }));
    }

    private async Task RefreshAllAsync()
    {
        if (!_obs.IsConnected) return;
        try
        {
            await RefreshScenesAsync();
            var studio = await _obs.RequestAsync("GetStudioModeEnabled");
            lock (_obsLock) _model.Studio = studio.Ok && ObsClient.Bool(studio.Data, "studioModeEnabled");
            await PollOutputsAsync();
            var replay = await _obs.RequestAsync("GetReplayBufferStatus");
            lock (_obsLock)
            {
                _model.ReplayAvailable = replay.Ok;
                _model.ReplayActive = replay.Ok && ObsClient.Bool(replay.Data, "outputActive");
            }
            await RefreshInputsAsync();
        }
        catch
        {
            // Partial state is fine; events keep it current.
        }
        SchedulePostObs();
    }

    private async Task RefreshScenesAsync()
    {
        var r = await _obs.RequestAsync("GetSceneList");
        if (!r.Ok) return;
        var scenes = new List<(string Name, int Index)>();
        if (r.Data.TryGetProperty("scenes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in list.EnumerateArray())
            {
                string name = ObsClient.Str(s, "sceneName");
                int index = s.TryGetProperty("sceneIndex", out var i) && i.TryGetInt32(out int iv) ? iv : 0;
                if (name.Length > 0) scenes.Add((name, index));
            }
        }
        lock (_obsLock)
        {
            // OBS lists scenes bottom-up; show them in the order of OBS's Scenes dock.
            _model.Scenes = scenes.OrderByDescending(s => s.Index).Select(s => s.Name).ToList();
            _model.Program = ObsClient.Str(r.Data, "currentProgramSceneName");
            _model.Preview = ObsClient.Str(r.Data, "currentPreviewSceneName");
        }
        SchedulePostObs();
    }

    private async Task RefreshInputsAsync()
    {
        var r = await _obs.RequestAsync("GetInputList");
        if (!r.Ok || !r.Data.TryGetProperty("inputs", out var list) || list.ValueKind != JsonValueKind.Array) return;
        var inputs = new List<AudioInput>();
        foreach (var input in list.EnumerateArray().Take(60))
        {
            string name = ObsClient.Str(input, "inputName");
            if (name.Length == 0) continue;
            // Only inputs with audio answer GetInputMute.
            var mute = await _obs.RequestAsync("GetInputMute", new JsonObject { ["inputName"] = name });
            if (!mute.Ok) continue;
            var volume = await _obs.RequestAsync("GetInputVolume", new JsonObject { ["inputName"] = name });
            inputs.Add(new AudioInput
            {
                Name = name,
                Kind = ObsClient.Str(input, "unversionedInputKind"),
                Muted = ObsClient.Bool(mute.Data, "inputMuted"),
                VolumeDb = volume.Ok ? ObsClient.Num(volume.Data, "inputVolumeDb") : 0
            });
        }
        lock (_obsLock) _model.Inputs = inputs;
        SchedulePostObs();
    }

    private async Task PollOutputsAsync()
    {
        if (!_obs.IsConnected) return;
        try
        {
            var rec = await _obs.RequestAsync("GetRecordStatus");
            var str = await _obs.RequestAsync("GetStreamStatus");
            long now = Now;
            lock (_obsLock)
            {
                if (rec.Ok)
                {
                    var o = _model.Record;
                    o.Active = ObsClient.Bool(rec.Data, "outputActive");
                    o.Paused = ObsClient.Bool(rec.Data, "outputPaused");
                    o.DurationMs = ObsClient.Num(rec.Data, "outputDuration");
                    o.SampledAt = now;
                    if (o.Phase is "started" or "stopped" or "paused") o.Phase = o.Active ? (o.Paused ? "paused" : "started") : "stopped";
                }
                if (str.Ok)
                {
                    var o = _model.Stream;
                    o.Active = ObsClient.Bool(str.Data, "outputActive");
                    o.DurationMs = ObsClient.Num(str.Data, "outputDuration");
                    o.SampledAt = now;
                    bool reconnecting = ObsClient.Bool(str.Data, "outputReconnecting");
                    if (reconnecting) o.Phase = "reconnecting";
                    else if (o.Phase is "started" or "stopped" or "reconnecting") o.Phase = o.Active ? "started" : "stopped";
                }
            }
            SchedulePostObs();
        }
        catch
        {
            // Next poll.
        }
    }

    private void OnObsEvent(string type, JsonElement data)
    {
        switch (type)
        {
            case "CurrentProgramSceneChanged":
                lock (_obsLock) _model.Program = ObsClient.Str(data, "sceneName");
                break;
            case "CurrentPreviewSceneChanged":
                lock (_obsLock) _model.Preview = ObsClient.Str(data, "sceneName");
                break;
            case "SceneListChanged":
            case "SceneCreated":
            case "SceneRemoved":
            case "SceneNameChanged":
                _ = Task.Run(RefreshScenesAsync);
                return;
            case "StudioModeStateChanged":
                lock (_obsLock) _model.Studio = ObsClient.Bool(data, "studioModeEnabled");
                if (!ObsClient.Bool(data, "studioModeEnabled")) lock (_obsLock) _model.Preview = "";
                else _ = Task.Run(RefreshScenesAsync);
                break;
            case "RecordStateChanged":
                lock (_obsLock) ApplyOutputEvent(_model.Record, data);
                _ = Task.Run(PollOutputsAsync);
                break;
            case "StreamStateChanged":
                lock (_obsLock) ApplyOutputEvent(_model.Stream, data);
                _ = Task.Run(PollOutputsAsync);
                break;
            case "ReplayBufferStateChanged":
                lock (_obsLock)
                {
                    _model.ReplayAvailable = true;
                    _model.ReplayActive = ObsClient.Bool(data, "outputActive");
                }
                break;
            case "ReplayBufferSaved":
                lock (_obsLock) _model.LastReplay = ObsClient.Str(data, "savedReplayPath");
                break;
            case "InputMuteStateChanged":
                lock (_obsLock)
                {
                    var input = _model.Inputs.FirstOrDefault(i => i.Name == ObsClient.Str(data, "inputName"));
                    if (input != null) input.Muted = ObsClient.Bool(data, "inputMuted");
                }
                break;
            case "InputVolumeChanged":
                lock (_obsLock)
                {
                    var input = _model.Inputs.FirstOrDefault(i => i.Name == ObsClient.Str(data, "inputName"));
                    if (input != null) input.VolumeDb = ObsClient.Num(data, "inputVolumeDb");
                }
                break;
            case "InputCreated":
            case "InputRemoved":
            case "InputNameChanged":
                _ = Task.Run(RefreshInputsAsync);
                return;
            case "InputVolumeMeters":
                PostMeters(data);
                return;
            case "ExitStarted":
                // OBS is closing; the socket drops next and the client retries in the background.
                ResetModel();
                return;
            default:
                return;
        }
        SchedulePostObs();
    }

    private static void ApplyOutputEvent(OutputState o, JsonElement data)
    {
        string state = ObsClient.Str(data, "outputState");
        o.Active = ObsClient.Bool(data, "outputActive");
        switch (state)
        {
            case "OBS_WEBSOCKET_OUTPUT_STARTING": o.Phase = "starting"; break;
            case "OBS_WEBSOCKET_OUTPUT_STARTED":
                o.Phase = "started";
                o.Paused = false;
                o.DurationMs = 0;
                o.SampledAt = Now;
                break;
            case "OBS_WEBSOCKET_OUTPUT_STOPPING": o.Phase = "stopping"; break;
            case "OBS_WEBSOCKET_OUTPUT_STOPPED":
                o.Phase = "stopped";
                o.Paused = false;
                o.DurationMs = 0;
                break;
            case "OBS_WEBSOCKET_OUTPUT_PAUSED": o.Phase = "paused"; o.Paused = true; break;
            case "OBS_WEBSOCKET_OUTPUT_RESUMED": o.Phase = "started"; o.Paused = false; break;
            case "OBS_WEBSOCKET_OUTPUT_RECONNECTING": o.Phase = "reconnecting"; break;
            case "OBS_WEBSOCKET_OUTPUT_RECONNECTED": o.Phase = "started"; break;
        }
    }

    private void PostMeters(JsonElement data)
    {
        if (!_visible) return;
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastMeterPost) < 90) return; // About 10 updates a second is plenty.
        Interlocked.Exchange(ref _lastMeterPost, now);
        if (!data.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array) return;
        var levels = new Dictionary<string, double[]>();
        foreach (var input in inputs.EnumerateArray())
        {
            string name = ObsClient.Str(input, "inputName");
            if (name.Length == 0 || !input.TryGetProperty("inputLevelsMul", out var channels) || channels.ValueKind != JsonValueKind.Array) continue;
            var values = new List<double>();
            foreach (var channel in channels.EnumerateArray().Take(2))
            {
                // [magnitude, peak, input peak] as multipliers; show the peak.
                double peak = channel.ValueKind == JsonValueKind.Array && channel.GetArrayLength() > 1 && channel[1].ValueKind == JsonValueKind.Number
                    ? channel[1].GetDouble() : 0;
                values.Add(Math.Round(Math.Clamp(peak, 0, 1), 4));
            }
            levels[name] = values.ToArray();
        }
        _ctx.Post("streaming.meters", levels);
    }

    // ---------- Macro actions ----------

    private void RegisterActions()
    {
        _ctx.RegisterAction("streaming.scene", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "Choose a scene name.";
            return Background(() => SwitchSceneAsync(target.Trim()));
        });
        _ctx.RegisterAction("streaming.record", target => Background(() => OutputAsync("Record", (target ?? "").Trim())));
        _ctx.RegisterAction("streaming.stream", target => Background(() => OutputAsync("Stream", (target ?? "").Trim())));
        _ctx.RegisterAction("streaming.mute", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "Choose an audio input.";
            return Background(() => MuteAsync(target.Trim(), null));
        });
        _ctx.RegisterAction("streaming.replay", target => Background(() => ReplayAsync((target ?? "").Trim())));
    }

    /// <summary>Key handlers must return in milliseconds: check the connection, then do the work in the background.</summary>
    private string? Background(Func<Task<string?>> work)
    {
        if (!_obs.IsConnected) return "OBS is not connected (Streaming tab).";
        _ = Task.Run(async () =>
        {
            try
            {
                string? error = await work();
                if (error != null) _ctx.Toast("OBS: " + error, "error");
            }
            catch
            {
                // Ignore.
            }
        });
        return null;
    }

    // ---------- Twitch chat ----------

    private void OnChatMessage(ChatMessage message)
    {
        _server?.Broadcast("chat", "message", message);
        if (_visible) _ctx.Post("streaming.chatMessage", message);
    }

    // ---------- Now playing + keys sources ----------

    private void HookSources()
    {
        try
        {
            var media = MediaSessionService.Instance;
            if (media != _media)
            {
                if (_media != null) _media.Changed -= OnMediaChanged;
                _media = media;
                if (media != null)
                {
                    media.Changed += OnMediaChanged;
                    OnMediaChanged();
                }
                PostState();
            }
            // Types never appear later in the same assembly, so one lookup is enough.
            if (!_keysLookedUp)
            {
                _keysLookedUp = true;
                if (HookKeys()) PostState();
            }
        }
        catch
        {
            // Try again on the next tick.
        }
    }

    private void OnMediaChanged()
    {
        var server = _server;
        if (server == null || !server.Running) return;
        server.Broadcast("nowplaying", "nowplaying", NowPlaying() ?? new { title = "" });
    }

    private bool HookKeys()
    {
        try
        {
            var hub = typeof(StreamingModule).Assembly.GetTypes().FirstOrDefault(t => t.Name == "KeyOverlayHub");
            var evt = hub?.GetEvent("KeyShown", BindingFlags.Public | BindingFlags.Static);
            if (evt?.EventHandlerType == null) return false;
            var method = typeof(StreamingModule).GetMethod(nameof(OnKeyShown), BindingFlags.NonPublic | BindingFlags.Instance)!;
            var handler = Delegate.CreateDelegate(evt.EventHandlerType, this, method, throwOnBindFailure: false);
            if (handler == null) return false;
            evt.AddEventHandler(null, handler);
            _keyEvent = evt;
            _keyHandler = handler;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void UnhookKeys()
    {
        try
        {
            if (_keyEvent != null && _keyHandler != null) _keyEvent.RemoveEventHandler(null, _keyHandler);
        }
        catch { }
        _keyEvent = null;
        _keyHandler = null;
    }

    private void OnKeyShown(string text)
    {
        var server = _server;
        if (server == null || !server.Running || string.IsNullOrWhiteSpace(text)) return;
        server.Broadcast("keys", "key", new { text = text.Length > 64 ? text[..64] : text });
    }

    // ---------- IOverlayHost ----------

    public object? NowPlaying()
    {
        var current = _media?.Current;
        if (current == null || string.IsNullOrWhiteSpace(current.Title) || current.Status is "closed" or "stopped") return null;
        return new
        {
            title = current.Title,
            artist = current.Artist,
            album = current.Album,
            appName = current.AppName,
            playing = current.IsPlaying,
            positionMs = Math.Round(current.PositionMs),
            durationMs = Math.Round(current.DurationMs),
            cover = current.CoverFile == null ? null : "/cover/" + Uri.EscapeDataString(current.CoverFile)
        };
    }

    IReadOnlyList<ChatMessage> IOverlayHost.RecentChat() => _chat.Recent();

    public string? CoverPath(string file)
    {
        var media = _media;
        if (media == null || !IconService.IsSafeFileName(file)) return null;
        string dir = media.CoverDirectory;
        string full = Path.GetFullPath(Path.Combine(dir, file));
        return full.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
