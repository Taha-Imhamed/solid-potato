using System.Text.Json;
using System.Windows.Threading;

namespace MultiKeyDashboard.Modules.Rgb;

/// <summary>
/// RGB lighting through OpenRGB's SDK server: device list, colours, app-driven effects, profiles,
/// Game mode sync and music sync.
/// </summary>
public sealed class RgbModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private RgbSettings _settings = new();
    private readonly object _lock = new();
    private RgbService? _service;

    private bool _visible;
    private System.Threading.Timer? _previewTimer;
    private System.Threading.Timer? _saveTimer;
    private DispatcherTimer? _gameTimer;
    private bool? _gameActive;

    public string Id => "rgb";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        Games.GameModeSignal.ActiveChanged += OnGameModeSignal;
        _settings = context.GetSettings<RgbSettings>();
        _settings.Look ??= new();
        _settings.Look.Devices ??= new();
        _settings.Profiles ??= new();
        _settings.GameSync ??= new();
        _settings.MusicSync ??= new();
        if (!IsKnownMode(_settings.Look.Mode)) _settings.Look.Mode = "none";

        _service = new RgbService();
        _service.Changed += () => PostState();
        _service.SetLook(_settings.Look, _settings.MusicSync);
        _service.Start(_settings.Host, _settings.Port, _settings.AutoConnect);

        context.RegisterAction("rgb.profile", ProfileAction);
        context.RegisterAction("rgb.off", OffAction);
        context.RegisterAction("rgb.effect", EffectAction);
        context.RegisterAction("rgb.color", ColorAction);

        UpdateGameWatch();
    }

    public void OnPageReady() => PostState();

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                break;
            case "watch":
                SetVisible(ModuleContext.GetBool(payload, "on"));
                break;
            case "setEndpoint":
            {
                string host = ModuleContext.GetString(payload, "host").Trim();
                int port = ModuleContext.GetInt(payload, "port", 6742);
                if (host.Length == 0) host = "127.0.0.1";
                if (port is < 1 or > 65535)
                {
                    _ctx.Toast("Port must be between 1 and 65535.", "error");
                    break;
                }
                lock (_lock)
                {
                    _settings.Host = host;
                    _settings.Port = port;
                    _settings.AutoConnect = !payload.TryGetProperty("autoConnect", out _) || ModuleContext.GetBool(payload, "autoConnect");
                }
                SaveSoon();
                _service?.SetEndpoint(_settings.Host, _settings.Port, _settings.AutoConnect);
                PostState();
                break;
            }
            case "connect":
                lock (_lock) _settings.AutoConnect = true;
                SaveSoon();
                _service?.SetEndpoint(_settings.Host, _settings.Port, true);
                _service?.ConnectNow();
                PostState();
                break;
            case "disconnect":
                lock (_lock) _settings.AutoConnect = false;
                SaveSoon();
                _service?.SetEndpoint(_settings.Host, _settings.Port, false);
                _service?.Disconnect();
                PostState();
                break;
            case "release":
            {
                string? error = _service?.Release();
                if (error != null)
                {
                    _ctx.Toast(error, "error");
                    break;
                }
                Change(look => look.Mode = "none");
                _ctx.Toast("Lights handed back to OpenRGB's own modes.", "success");
                break;
            }
            case "setColor":
            {
                string? color = RgbColor.Normalize(ModuleContext.GetString(payload, "color"));
                if (color == null) break;
                bool keepDevices = ModuleContext.GetBool(payload, "keepDevices");
                Change(look =>
                {
                    look.Color = color;
                    if (!keepDevices) foreach (var d in look.Devices.Values) d.Color = null;
                    if (look.Mode is "none" or "off" or "rainbow" or "cycle") look.Mode = "static";
                });
                break;
            }
            case "setMode":
            {
                string mode = ModuleContext.GetString(payload, "mode");
                if (IsKnownMode(mode)) Change(look => look.Mode = mode);
                break;
            }
            case "setSpeed":
                Change(look => look.Speed = Math.Clamp(ModuleContext.GetInt(payload, "speed", 50), 1, 100), post: false);
                break;
            case "setBrightness":
                Change(look => look.Brightness = Math.Clamp(ModuleContext.GetInt(payload, "brightness", 100), 0, 100), post: false);
                break;
            case "setDevice":
                SetDevice(payload);
                break;
            case "off":
                Change(look => look.Mode = "off");
                break;
            case "saveProfile":
                SaveProfile(ModuleContext.GetString(payload, "name"));
                break;
            case "applyProfile":
            {
                string? error = ApplyProfile(ModuleContext.GetString(payload, "id"));
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "deleteProfile":
                lock (_lock) _settings.Profiles.RemoveAll(p => p.Id == ModuleContext.GetString(payload, "id"));
                SaveSoon();
                PostState();
                break;
            case "setGameSync":
                lock (_lock)
                {
                    var gs = _settings.GameSync;
                    gs.Enabled = ModuleContext.GetBool(payload, "enabled");
                    string mode = ModuleContext.GetString(payload, "mode");
                    if (mode is "off" || RgbLook.IsEffect(mode)) gs.Mode = mode;
                    gs.Color = RgbColor.Normalize(ModuleContext.GetString(payload, "color")) ?? gs.Color;
                    gs.Speed = Math.Clamp(ModuleContext.GetInt(payload, "speed", gs.Speed), 1, 100);
                }
                SaveSoon();
                UpdateGameWatch();
                PostState();
                break;
            case "setMusic":
                lock (_lock)
                {
                    var ms = _settings.MusicSync;
                    ms.Enabled = ModuleContext.GetBool(payload, "enabled");
                    ms.Sensitivity = Math.Clamp(ModuleContext.GetInt(payload, "sensitivity", ms.Sensitivity), 1, 100);
                    ms.HueOnBeat = ModuleContext.GetBool(payload, "hueOnBeat");
                    if (ms.Enabled && _settings.Look.Mode is "off") _settings.Look.Mode = "none";
                }
                Apply();
                PostState();
                break;
            case "openDownload":
            {
                string? error = UserLauncher.Open("https://openrgb.org/");
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "debugGameMode":
                // Test copies only (MKD_DATA_DIR): simulate the Games module's saved Game mode state.
                if (!ModuleHost.IsTestInstance) break;
                _ctx.Config.Modules["games"] = JsonSerializer.SerializeToElement(new { gameModeState = new { active = ModuleContext.GetBool(payload, "active") } });
                CheckGameMode();
                break;
        }
    }

    private static bool IsKnownMode(string mode) => mode is "none" or "off" || RgbLook.IsEffect(mode);

    // ---------- Look changes ----------

    /// <summary>Changes the current look (any thread), sends it to the lights and saves soon.</summary>
    private void Change(Action<RgbLook> change, bool post = true)
    {
        lock (_lock)
        {
            change(_settings.Look);
            if (_settings.Look.Mode is not ("off" or "none")) _settings.LastLit = _settings.Look.Clone();
        }
        Apply();
        if (post) PostState();
    }

    private void Apply()
    {
        RgbLook look;
        RgbMusicSync music;
        lock (_lock)
        {
            look = _settings.Look.Clone();
            music = _settings.MusicSync;
            _service?.SetLook(look, music);
        }
        SaveSoon();
    }

    private void SetDevice(JsonElement payload)
    {
        string key = ModuleContext.GetString(payload, "key");
        if (key.Length == 0) return;
        Change(look =>
        {
            if (!look.Devices.TryGetValue(key, out var dev)) look.Devices[key] = dev = new RgbDeviceLook();
            if (payload.TryGetProperty("color", out var c))
            {
                dev.Color = c.ValueKind == JsonValueKind.String ? RgbColor.Normalize(c.GetString()) : null;
                if (dev.Color != null && look.Mode is "none" or "off" or "rainbow" or "cycle") look.Mode = "static";
            }
            if (payload.TryGetProperty("brightness", out var b) && b.ValueKind == JsonValueKind.Number) dev.Brightness = Math.Clamp(b.GetInt32(), 0, 100);
            if (payload.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False) dev.Enabled = e.GetBoolean();
        }, post: !payload.TryGetProperty("brightness", out _));
    }

    private void SaveProfile(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            _ctx.Toast("Give the profile a name.", "error");
            return;
        }
        if (name.Length > 40) name = name[..40];
        lock (_lock)
        {
            var existing = _settings.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var look = _settings.Look.Clone();
            if (look.Mode == "none") look.Mode = "static";
            if (existing != null) existing.Look = look;
            else _settings.Profiles.Add(new RgbProfile { Id = Guid.NewGuid().ToString("N")[..10], Name = name, Look = look });
        }
        SaveSoon();
        PostState();
        _ctx.Toast($"Profile \"{name}\" saved.", "success");
    }

    private string? ApplyProfile(string id)
    {
        RgbProfile? profile;
        lock (_lock) profile = _settings.Profiles.FirstOrDefault(p => p.Id == id || p.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (profile == null) return "RGB profile not found.";
        Change(look =>
        {
            var copy = profile.Look.Clone();
            look.Mode = copy.Mode;
            look.Color = copy.Color;
            look.Speed = copy.Speed;
            look.Brightness = copy.Brightness;
            look.Devices = copy.Devices;
        });
        return null;
    }

    // ---------- Macro actions (keyboard thread: no waiting) ----------

    private string? NotReady() => _service?.Connection.Connected == true ? null : "OpenRGB isn't connected.";

    private string? ProfileAction(string target) => ApplyProfile(target) ?? NotReady();

    private string? OffAction(string target)
    {
        if (target.Equals("toggle", StringComparison.OrdinalIgnoreCase))
        {
            bool isOff;
            RgbLook? last;
            lock (_lock)
            {
                isOff = _settings.Look.Mode is "off" or "none";
                last = _settings.LastLit?.Clone();
            }
            if (isOff)
            {
                if (last == null) Change(look => look.Mode = "static");
                else Change(look =>
                {
                    look.Mode = last.Mode;
                    look.Color = last.Color;
                    look.Speed = last.Speed;
                    look.Brightness = last.Brightness;
                    look.Devices = last.Devices;
                });
                return NotReady();
            }
        }
        Change(look => look.Mode = "off");
        return NotReady();
    }

    private string? EffectAction(string target)
    {
        string mode = target.Trim().ToLowerInvariant();
        if (mode == "music")
        {
            lock (_lock)
            {
                _settings.MusicSync.Enabled = !_settings.MusicSync.Enabled;
                if (_settings.MusicSync.Enabled && _settings.Look.Mode == "off") _settings.Look.Mode = "none";
            }
            Apply();
            PostState();
            return NotReady();
        }
        if (!RgbLook.IsEffect(mode)) return $"Unknown effect '{target}'.";
        Change(look => look.Mode = mode);
        return NotReady();
    }

    private string? ColorAction(string target)
    {
        string? color = RgbColor.Normalize(target);
        if (color == null) return $"'{target}' isn't a colour (use #rrggbb).";
        Change(look =>
        {
            look.Color = color;
            foreach (var d in look.Devices.Values) d.Color = null;
            if (look.Mode is "none" or "off" or "rainbow" or "cycle") look.Mode = "static";
        });
        return NotReady();
    }

    // ---------- Game mode sync ----------

    /// <summary>
    /// Game mode changes arrive through GameModeSignal; the settings are also re-read every 15 s
    /// while sync is on, as a fallback (e.g. state restored from config at start-up).
    /// </summary>
    private void UpdateGameWatch()
    {
        _ctx.OnUi(() =>
        {
            bool need;
            lock (_lock) need = _settings.GameSync.Enabled || _settings.GameRestore != null;
            if (need && _gameTimer == null)
            {
                _gameTimer = new DispatcherTimer(DispatcherPriority.Background, _ctx.Dispatcher) { Interval = TimeSpan.FromSeconds(15) };
                _gameTimer.Tick += (_, _) => CheckGameMode();
                _gameTimer.Start();
                CheckGameMode();
            }
            else if (!need && _gameTimer != null)
            {
                _gameTimer.Stop();
                _gameTimer = null;
                _gameActive = null;
            }
        });
    }

    private bool ReadGameModeActive()
    {
        try
        {
            if (_ctx.Config.Modules.TryGetValue("games", out var games)
                && games.ValueKind == JsonValueKind.Object
                && games.TryGetProperty("gameModeState", out var state)
                && state.ValueKind == JsonValueKind.Object
                && state.TryGetProperty("active", out var active))
            {
                return active.ValueKind == JsonValueKind.True;
            }
        }
        catch
        {
            // Unexpected shape: treat as off.
        }
        return false;
    }

    private void CheckGameMode()
    {
        bool active = ReadGameModeActive();
        if (_gameActive == active) return;
        _gameActive = active;

        bool changed = false;
        lock (_lock)
        {
            var gs = _settings.GameSync;
            if (active && gs.Enabled && _settings.GameRestore == null)
            {
                _settings.GameRestore = _settings.Look.Clone();
                var look = _settings.Look;
                look.Mode = gs.Mode;
                look.Color = gs.Color;
                look.Speed = gs.Speed;
                foreach (var d in look.Devices.Values) d.Color = null;
                changed = true;
            }
            else if (!active && _settings.GameRestore != null)
            {
                _settings.Look = _settings.GameRestore;
                _settings.GameRestore = null;
                changed = true;
            }
        }
        if (changed)
        {
            Apply();
            _ctx.OnUi(() => _ctx.SaveSettings(_settings));
            UpdateGameWatch();
        }
        PostState();
    }

    // ---------- Page ----------

    private void SetVisible(bool on)
    {
        _visible = on;
        _service?.SetFastRetry(on);
        _previewTimer?.Dispose();
        _previewTimer = on ? new System.Threading.Timer(_ => PostPreview(), null, 0, 160) : null;
    }

    private void PostPreview()
    {
        try
        {
            var service = _service;
            if (service == null || !_visible || !service.Connection.Connected) return;
            _ctx.Post("rgb.preview", new
            {
                devices = service.Preview(24),
                level = service.MusicLevel,
                musicError = service.Music.Error
            });
        }
        catch
        {
            // Never throw from timers.
        }
    }

    private void PostState()
    {
        var service = _service;
        if (service == null) return;
        var conn = service.Connection;
        object payload;
        lock (_lock)
        {
            var look = _settings.Look;
            payload = new
            {
                connected = conn.Connected,
                connecting = conn.Connecting,
                error = conn.Error,
                protocol = conn.Protocol,
                serverProtocol = conn.ServerProtocol,
                host = _settings.Host,
                port = _settings.Port,
                autoConnect = _settings.AutoConnect,
                devices = service.Controllers.Select(c =>
                {
                    look.Devices.TryGetValue(c.Key, out var d);
                    return new
                    {
                        key = c.Key,
                        index = c.Index,
                        name = c.Name,
                        vendor = c.Vendor,
                        description = c.Description,
                        location = c.Location,
                        type = c.Type,
                        typeName = RgbController.TypeName(c.Type),
                        leds = c.LedCount,
                        zones = c.Zones.Select(z => new { name = z.Name, leds = z.LedsCount, matrix = z.MatrixWidth > 0 ? $"{z.MatrixWidth}x{z.MatrixHeight}" : null }),
                        modes = c.Modes.Count,
                        originalMode = service.OriginalModeName(c.Key),
                        color = d?.Color,
                        brightness = d?.Brightness ?? 100,
                        enabled = d?.Enabled ?? true
                    };
                }).ToList(),
                look = new { look.Mode, look.Color, look.Speed, look.Brightness },
                profiles = _settings.Profiles.Select(p => new { p.Id, p.Name, mode = p.Look.Mode, color = p.Look.Color, colors = new[] { p.Look.Color }.Concat(p.Look.Devices.Values.Where(v => v.Color != null).Select(v => v.Color!)).Distinct().Take(4) }).ToList(),
                gameSync = new { _settings.GameSync.Enabled, _settings.GameSync.Mode, _settings.GameSync.Color, _settings.GameSync.Speed },
                gameActive = _gameActive ?? ReadGameModeActiveSafe(),
                gameApplied = _settings.GameRestore != null,
                music = new { _settings.MusicSync.Enabled, _settings.MusicSync.Sensitivity, _settings.MusicSync.HueOnBeat },
                testInstance = ModuleHost.IsTestInstance
            };
        }
        _ctx.Post("rgb.state", payload);
    }

    private bool ReadGameModeActiveSafe()
    {
        // Config.Modules is only changed on the UI thread; off it, report the last poll result.
        return _ctx.Dispatcher.CheckAccess() && ReadGameModeActive();
    }

    private void SaveSoon()
    {
        _saveTimer?.Dispose();
        _saveTimer = new System.Threading.Timer(_ => _ctx.OnUi(() =>
        {
            lock (_lock) _ctx.SaveSettings(_settings);
        }), null, 600, Timeout.Infinite);
    }

    private void OnGameModeSignal(bool _) => _ctx.OnUi(() =>
    {
        if (_gameTimer != null) CheckGameMode();
    });

    public void Dispose()
    {
        Games.GameModeSignal.ActiveChanged -= OnGameModeSignal;
        _previewTimer?.Dispose();
        _gameTimer?.Stop();
        if (_saveTimer != null)
        {
            _saveTimer.Dispose();
            try { lock (_lock) _ctx.SaveSettings(_settings); } catch { }
        }
        _service?.Dispose();
    }
}
