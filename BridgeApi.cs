using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using MultiKeyDashboard.Modules;
using Forms = System.Windows.Forms;

namespace MultiKeyDashboard;

/// <summary>
/// C# &lt;-&gt; JavaScript bridge for the WebView2 dashboard. Receives JSON
/// messages from the page and pushes state and events back with
/// PostWebMessageAsJson.
/// </summary>
public sealed class BridgeApi : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly CoreWebView2 _webView;
    private readonly InterceptionService _service;
    private readonly ConfigStore _configStore;
    private readonly AppConfig _config;
    private readonly Window _window;
    private readonly Action _hideToTray;
    private readonly IconService _icons;
    private readonly AudioService? _audio;
    private readonly ModuleHost _modules;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private bool _disposed;

    /// <summary>Raised on the UI thread whenever the pause state changes.</summary>
    public event Action<bool>? PausedStateChanged;

    public BridgeApi(
        CoreWebView2 webView,
        InterceptionService service,
        ConfigStore configStore,
        AppConfig config,
        Window window,
        Action hideToTray,
        IconService icons,
        AudioService? audio,
        ModuleHost modules)
    {
        _modules = modules;
        _webView = webView;
        _service = service;
        _configStore = configStore;
        _config = config;
        _window = window;
        _hideToTray = hideToTray;
        _icons = icons;
        _audio = audio;

        _icons.FaviconReady += OnFaviconReady;
        _service.DeviceDetected += OnDeviceDetected;
        _service.KeyCaptured += OnKeyCaptured;
        _service.StatusChanged += OnStatusChanged;
        _service.PausedChanged += OnPausedChanged;
        _webView.WebMessageReceived += OnWebMessageReceived;
        if (_audio != null) _audio.SoundsChanged += OnSoundsChanged;
    }

    public bool IsPaused => _service.IsPaused;

    /// <summary>True once the page has sent "ready".</summary>
    public bool IsPageReady { get; private set; }

    /// <summary>Raised on the UI thread each time the page (re)loads.</summary>
    public event Action? PageReady;

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            string type = root.TryGetProperty("type", out var typeElement)
                          && typeElement.ValueKind == JsonValueKind.String
                ? typeElement.GetString() ?? ""
                : "";
            JsonElement payload = root.TryGetProperty("payload", out var payloadElement)
                ? payloadElement
                : default;

            switch (type)
            {
                case "ready":
                    IsPageReady = true;
                    SendModuleList();
                    SendState();
                    _modules.PageReady();
                    PageReady?.Invoke();
                    break;
                case "getState":
                    SendState();
                    break;
                case "detect":
                    _service.BeginDetect();
                    break;
                case "cancelDetect":
                    _service.CancelDetect();
                    break;
                case "recordKey":
                    _service.BeginRecord(GetString(payload, "hardwareId"));
                    break;
                case "cancelRecord":
                    _service.CancelRecord();
                    break;
                case "saveDevice":
                    SaveDevice(payload);
                    break;
                case "removeDevice":
                    RemoveDevice(GetString(payload, "hardwareId"));
                    break;
                case "saveBinding":
                    SaveBinding(payload);
                    break;
                case "deleteBinding":
                    DeleteBinding(GetString(payload, "id"));
                    break;
                case "setPaused":
                    SetPaused(payload.ValueKind == JsonValueKind.Object
                              && payload.TryGetProperty("paused", out var pausedElement)
                              && pausedElement.ValueKind == JsonValueKind.True
                              && pausedElement.GetBoolean());
                    break;
                case "testAction":
                    TestAction(payload);
                    break;
                case "runAction":
                    TestAction(payload, quiet: true);
                    break;
                case "pickFile":
                    PickFile(GetString(payload, "kind"));
                    break;
                case "resolveApp":
                    ResolveApp(GetString(payload, "app"));
                    break;
                case "retryDriver":
                    _service.Restart();
                    SendState();
                    break;
                case "minimize":
                    _hideToTray();
                    break;

                // ----- Icons -----
                case "resolveIcon":
                    ResolveIcon(GetString(payload, "type"), GetString(payload, "target"));
                    break;
                case "pickIcon":
                    PickIcon();
                    break;

                // ----- Audio -----
                case "getAudio":
                    SendAudioState();
                    break;
                case "setDefaultOutput":
                    AudioCall(a => a.SetDefaultDevice(GetString(payload, "id")), "Sound output changed.");
                    break;
                case "setDefaultInput":
                    // Same Windows call: the endpoint id says whether it is a speaker or a microphone.
                    AudioCall(a => a.SetDefaultDevice(GetString(payload, "id")), "Microphone changed.");
                    break;
                case "setMute":
                    AudioCall(a => a.SetMute(GetString(payload, "id"), GetBool(payload, "mute")), null);
                    break;
                case "setDeviceVolume":
                    AudioCall(a => a.SetVolume(GetString(payload, "id"), GetInt(payload, "volume", 100)), null, sendState: false);
                    break;
                case "saveAudio":
                    SaveAudio(payload);
                    break;
                case "addSounds":
                {
                    // Show the file dialog after this WebView2 event returns: a modal loop inside the
                    // handler would hold up the page's other messages until the dialog closes.
                    string category = GetString(payload, "category");
                    Dispatch(() => AddSounds(category));
                    break;
                }
                case "dropSounds":
                    DropSounds(GetString(payload, "category"), e.AdditionalObjects);
                    break;
                case "importSoundData":
                    ImportSoundData(payload);
                    break;
                case "updateSound":
                    UpdateSound(payload);
                    break;
                case "removeSound":
                    RemoveSound(GetString(payload, "id"));
                    break;
                case "reorderSounds":
                    ReorderSounds(payload);
                    break;
                case "playSound":
                    PlaySound(GetString(payload, "id"));
                    break;
                case "stopSound":
                    _audio?.StopSound(GetString(payload, "id"));
                    break;
                case "stopSounds":
                    _audio?.StopSounds();
                    break;
                case "addSoundCategory":
                    AddSoundCategory(GetString(payload, "name"));
                    break;
                case "renameSoundCategory":
                    RenameSoundCategory(GetString(payload, "id"), GetString(payload, "name"));
                    break;
                case "deleteSoundCategory":
                    DeleteSoundCategory(GetString(payload, "id"));
                    break;
                case "reorderSoundCategories":
                    ReorderSoundCategories(payload);
                    break;

                default:
                    // "<module>.<message>" goes to the feature module that owns the prefix.
                    _modules.Route(type, payload);
                    break;
            }
        }
        catch (Exception ex)
        {
            PostToast("Bridge error: " + ex.Message, "error");
        }
    }

    private static string GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool GetBool(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement element, string property, int fallback) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out double number)
            ? (int)Math.Round(number)
            : fallback;

    public void SendState() => Post("state", BuildState());

    private object BuildState()
    {
        var known = _service.GetKnownDevices();

        var devices = _config.Devices.Select(device => new
        {
            hardwareId = device.HardwareId,
            name = device.Name,
            role = device.Role,
            connected = known.Contains(device.HardwareId, StringComparer.OrdinalIgnoreCase),
            displayId = ShortId(device.HardwareId),
            bindingCount = _config.Bindings.Count(b =>
                string.Equals(b.HardwareId, device.HardwareId, StringComparison.OrdinalIgnoreCase))
        }).ToList();

        var bindings = _config.Bindings.Select(binding => new
        {
            id = binding.Id,
            hardwareId = binding.HardwareId,
            scanCode = binding.ScanCode,
            e0 = binding.E0,
            keyName = KeyCatalog.Describe(binding.ScanCode, binding.E0),
            block = binding.Block,
            name = binding.Name,
            icon = binding.Icon,
            customIconUrl = _icons.GetCustomIconUrl(binding.Icon),
            autoIconUrl = _icons.GetAutoIconUrl(binding.Action.Type, binding.Action.Target),
            category = binding.Category,
            action = new
            {
                type = binding.Action.Type,
                target = binding.Action.Target,
                label = binding.Action.Label
            }
        }).ToList();

        return new
        {
            paused = _service.IsPaused,
            driverReady = _service.DriverReady,
            driverMessage = _service.LastError,
            configPath = _configStore.FilePath,
            devices,
            bindings
        };
    }

    /// <summary>
    /// The module scripts in wwwroot/modules, so the page can load them, plus what lazy loading needs:
    /// optional per-module manifests (modules/&lt;id&gt;.manifest.json), the modules the user turned off
    /// and the performance setting.
    /// </summary>
    private void SendModuleList()
    {
        string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "wwwroot", "modules");
        bool exists = System.IO.Directory.Exists(dir);
        var scripts = exists
            ? System.IO.Directory.GetFiles(dir, "*.js").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToArray()
            : Array.Empty<string>();
        var styles = exists
            ? System.IO.Directory.GetFiles(dir, "*.css").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)).OrderBy(n => n).ToArray()
            : Array.Empty<string>();
        var manifests = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (exists)
        {
            foreach (string file in System.IO.Directory.GetFiles(dir, "*.manifest.json"))
            {
                try
                {
                    string id = System.IO.Path.GetFileName(file)[..^".manifest.json".Length];
                    using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object) manifests[id] = doc.RootElement.Clone();
                }
                catch
                {
                    // A broken manifest falls back to the built-in defaults (load at start).
                }
            }
        }
        Post("modules", new
        {
            scripts,
            styles,
            manifests,
            running = _modules.ModuleIds.ToArray(),
            disabled = _modules.DisabledModules,
            lazy = _modules.LazyLoad,
            version = typeof(BridgeApi).Assembly.GetName().Version?.ToString() ?? "1",
            elevated = ModuleHost.Elevated,
            errors = _modules.StartErrors
        });
    }

    /// <summary>Sends a message to the page (UI thread).</summary>
    public void PostMessage(string type, object? payload) => Post(type, payload);

    private void Post(string type, object? payload)
    {
        if (_disposed) return;
        try
        {
            string json = JsonSerializer.Serialize(new { type, payload }, JsonOptions);
            _webView.PostWebMessageAsJson(json);
        }
        catch
        {
            // The page may not have finished loading; the next state push catches up.
        }
    }

    private void PostToast(string message, string kind = "info") =>
        Post("toast", new { message, kind });

    private void Dispatch(Action action)
    {
        try
        {
            _window.Dispatcher.BeginInvoke(action);
        }
        catch
        {
            // The window is shutting down.
        }
    }

    private static string ShortId(string hardwareId)
    {
        var match = Regex.Match(hardwareId, @"VID_([0-9A-Fa-f]{4}).*?PID_([0-9A-Fa-f]{4})");
        if (match.Success)
        {
            return $"VID {match.Groups[1].Value.ToUpperInvariant()} · PID {match.Groups[2].Value.ToUpperInvariant()}";
        }
        return hardwareId.Length <= 24 ? hardwareId : "…" + hardwareId[^22..];
    }

    // ---------- Device management ----------

    private void SaveDevice(JsonElement payload)
    {
        string hardwareId = GetString(payload, "hardwareId");
        string name = GetString(payload, "name").Trim();
        string role = GetString(payload, "role");

        if (string.IsNullOrWhiteSpace(hardwareId))
        {
            PostToast("Missing device ID.", "error");
            return;
        }

        if (name.Length == 0) name = "Unnamed device";
        if (role != "main" && role != "macro") role = "macro";

        var device = _config.Devices.FirstOrDefault(d =>
            string.Equals(d.HardwareId, hardwareId, StringComparison.OrdinalIgnoreCase));

        if (device == null)
        {
            device = new DeviceConfig { HardwareId = hardwareId };
            _config.Devices.Add(device);
        }

        device.Name = name;
        device.Role = role;

        Persist();
        SendState();
        PostToast($"Saved \"{name}\" as {(role == "main" ? "main keyboard" : "macro device")}.");
    }

    private void RemoveDevice(string hardwareId)
    {
        if (string.IsNullOrWhiteSpace(hardwareId)) return;

        _config.Devices.RemoveAll(d =>
            string.Equals(d.HardwareId, hardwareId, StringComparison.OrdinalIgnoreCase));
        _config.Bindings.RemoveAll(b =>
            string.Equals(b.HardwareId, hardwareId, StringComparison.OrdinalIgnoreCase));

        Persist();
        SendState();
        PostToast("Device removed.");
    }

    // ---------- Bindings ----------

    private void SaveBinding(JsonElement payload)
    {
        string id = GetString(payload, "id");
        string hardwareId = GetString(payload, "hardwareId");
        int scanCode = payload.ValueKind == JsonValueKind.Object
                       && payload.TryGetProperty("scanCode", out var scanElement)
                       && scanElement.ValueKind == JsonValueKind.Number
                       && scanElement.TryGetInt32(out int parsedScan)
            ? parsedScan
            : -1;
        bool e0 = payload.ValueKind == JsonValueKind.Object
                  && payload.TryGetProperty("e0", out var e0Element)
                  && (e0Element.ValueKind == JsonValueKind.True || e0Element.ValueKind == JsonValueKind.False)
                  && e0Element.GetBoolean();
        bool block = payload.ValueKind != JsonValueKind.Object
                     || !payload.TryGetProperty("block", out var blockElement)
                     || (blockElement.ValueKind != JsonValueKind.True && blockElement.ValueKind != JsonValueKind.False)
                     || blockElement.GetBoolean();
        string name = GetString(payload, "name").Trim();
        string icon = GetString(payload, "icon");
        string category = GetString(payload, "category");

        string actionType = "launch";
        string actionTarget = "";
        string actionLabel = "";

        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("action", out var actionElement)
            && actionElement.ValueKind == JsonValueKind.Object)
        {
            actionType = GetString(actionElement, "type");
            actionTarget = GetString(actionElement, "target");
            actionLabel = GetString(actionElement, "label");
        }

        if (string.IsNullOrWhiteSpace(hardwareId) || scanCode < 0)
        {
            PostToast("Press a key before saving the shortcut.", "error");
            return;
        }

        if (string.IsNullOrWhiteSpace(actionTarget))
        {
            PostToast("Choose what the key should do.", "error");
            return;
        }

        var binding = !string.IsNullOrEmpty(id)
            ? _config.Bindings.FirstOrDefault(b => b.Id == id)
            : null;

        bool isNew = binding == null;
        if (binding == null)
        {
            binding = new BindingConfig();
            _config.Bindings.Add(binding);
        }

        binding.HardwareId = hardwareId;
        binding.ScanCode = scanCode;
        binding.E0 = e0;
        binding.Block = block;
        binding.Name = string.IsNullOrWhiteSpace(name) ? actionLabel : name;
        if (icon.StartsWith("img:", StringComparison.Ordinal) && !IconService.IsSafeFileName(icon[4..])) icon = "auto";
        binding.Icon = string.IsNullOrWhiteSpace(icon) || icon.Length > 64 ? "auto" : icon;
        binding.Category = category == "games" ? "games" : "general";
        binding.Action = new ActionConfig
        {
            Type = actionType,
            Target = actionTarget,
            Label = string.IsNullOrWhiteSpace(actionLabel) ? actionTarget : actionLabel
        };

        // One action per physical key per device.
        _config.Bindings.RemoveAll(b =>
            !ReferenceEquals(b, binding)
            && string.Equals(b.HardwareId, binding.HardwareId, StringComparison.OrdinalIgnoreCase)
            && b.ScanCode == binding.ScanCode
            && b.E0 == binding.E0);

        Persist();
        SendState();
        PostToast(isNew ? "Shortcut saved." : "Shortcut updated.");
    }

    private void DeleteBinding(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;

        int removed = _config.Bindings.RemoveAll(b => b.Id == id);
        if (removed == 0) return;

        Persist();
        SendState();
        PostToast("Shortcut deleted.");
    }

    // ---------- State and actions ----------

    private bool _settingPause;

    public void SetPaused(bool paused)
    {
        if (_service.IsPaused == paused)
        {
            SendState();
            return;
        }

        _settingPause = true;
        try
        {
            _config.Paused = paused;
            _service.SetPaused(paused);
            Persist();
            PausedStateChanged?.Invoke(paused);
        }
        finally
        {
            _settingPause = false;
        }

        SendState();
    }

    private void Persist()
    {
        _configStore.Save(_config);
        _service.UpdateConfiguration(_config);
    }

    /// <summary>Runs an action as a key tap. "quiet" (the command palette) only reports failures.</summary>
    private void TestAction(JsonElement payload, bool quiet = false)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            PostToast("Invalid action.", "error");
            return;
        }

        var action = new ActionConfig
        {
            Type = GetString(payload, "type"),
            Target = GetString(payload, "target"),
            Label = GetString(payload, "label")
        };

        bool ok = ActionExecutor.Run(action, out string? error);
        if (quiet)
        {
            if (!ok) PostToast((string.IsNullOrEmpty(action.Label) ? "Action" : action.Label) + " failed: " + error, "error");
        }
        else
        {
            PostToast(ok ? "Test executed." : "Test failed: " + error, ok ? "success" : "error");
        }

        // A test is a short key tap: let go after a moment, so hold actions
        // (push-to-talk, Discord PTT) don't stay held down.
        if (ok)
        {
            _ = Task.Delay(800).ContinueWith(_ =>
            {
                try { ActionExecutor.Release(action); } catch { }
            });
        }
    }

    private void PickFile(string kind)
    {
        if (kind == "folder")
        {
            using var dialog = new Forms.FolderBrowserDialog
            {
                Description = "Select a folder to open",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (dialog.ShowDialog() == Forms.DialogResult.OK)
            {
                Post("filePicked", new { kind, path = dialog.SelectedPath });
            }
            return;
        }

        var fileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select an application",
            Filter = "Applications (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (fileDialog.ShowDialog(_window) == true)
        {
            Post("filePicked", new { kind, path = fileDialog.FileName });
        }
    }

    private void ResolveApp(string app)
    {
        string? path = ActionExecutor.ResolveCommonApp(app);
        if (path == null)
        {
            Post("appResolved", new { app, path = (string?)null });
            PostToast($"Could not find {app} automatically. Browse for its .exe instead.", "error");
            return;
        }
        Post("appResolved", new { app, path });
    }

    // ---------- Icons ----------

    private void ResolveIcon(string type, string target)
    {
        // Favicons download in the background; OnFaviconReady follows up.
        string? url = _icons.GetAutoIconUrl(type, target);
        Post("iconResolved", new { type, target, url });
    }

    private void OnFaviconReady(string host, string url)
    {
        Dispatch(() =>
        {
            SendState();
            Post("faviconReady", new { host, url });
        });
    }

    private void PickIcon()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture for this shortcut",
            Filter = "Pictures (*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.ico;*.svg)|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.ico;*.svg",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_window) != true) return;

        string? icon = _icons.ImportCustomIcon(dialog.FileName, out string? error);
        if (icon == null)
        {
            PostToast("Could not use that picture: " + error, "error");
            return;
        }
        Post("iconPicked", new { icon, url = _icons.GetCustomIconUrl(icon) });
    }

    // ---------- Audio ----------

    public void SendAudioState()
    {
        if (_audio == null)
        {
            Post("audio", new { available = false });
            return;
        }

        var outputs = _audio.GetDevices(NAudio.CoreAudioApi.DataFlow.Render);
        var inputs = _audio.GetDevices(NAudio.CoreAudioApi.DataFlow.Capture);
        _config.Audio.Soundboard.Normalize();
        MeasureMissingDurations();
        Post("audio", new
        {
            available = true,
            outputs,
            inputs,
            config = _config.Audio,
            running = new
            {
                dual = _audio.IsRunning("dual"),
                route2to1 = _audio.IsRunning("route2to1"),
                route1to2 = _audio.IsRunning("route1to2"),
                soundboard = _audio.IsRunning("soundboard")
            },
            errors = _audio.GetErrors(),
            cableFound = outputs.Any(d => IsVirtualCable(d.Name)),
            playing = _audio.GetPlayingSoundIds(),
            soundFormats = AudioService.SoundExtensions
        });
    }

    private void OnSoundsChanged()
    {
        var audio = _audio;
        if (audio == null) return;
        Dispatch(() => Post("soundsPlaying", new { ids = audio.GetPlayingSoundIds() }));
    }

    private bool _measuring;

    /// <summary>Sounds from older configs have no length yet (needed for trimming): measure them once in the background.</summary>
    private void MeasureMissingDurations()
    {
        var audio = _audio;
        if (audio == null || _measuring) return;
        var missing = _config.Audio.Soundboard.Sounds.Where(s => s.DurationMs <= 0).ToList();
        if (missing.Count == 0) return;
        _measuring = true;
        Task.Run(() =>
        {
            var measured = missing.Select(s => (Sound: s, Ms: audio.MeasureDurationMs(s))).ToList();
            Dispatch(() =>
            {
                _measuring = false;
                bool changed = false;
                foreach (var (sound, ms) in measured)
                {
                    if (ms > 0 && sound.DurationMs <= 0)
                    {
                        sound.DurationMs = ms;
                        changed = true;
                    }
                }
                if (!changed) return;
                _configStore.Save(_config);
                SendAudioState();
            });
        });
    }

    private static bool IsVirtualCable(string name) =>
        name.Contains("CABLE", StringComparison.OrdinalIgnoreCase)
        || name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase);

    private void AudioCall(Func<AudioService, string?> call, string? successMessage, bool sendState = true)
    {
        if (_audio == null)
        {
            PostToast("Audio is not available on this PC.", "error");
            return;
        }
        string? error = call(_audio);
        if (error != null) PostToast(error, "error");
        else if (successMessage != null) PostToast(successMessage, "success");
        if (sendState) SendAudioState();
    }

    private void SaveAudio(JsonElement payload)
    {
        if (_audio == null || payload.ValueKind != JsonValueKind.Object) return;

        var incoming = JsonSerializer.Deserialize<AudioConfig>(payload.GetRawText(), ReadOptions);
        if (incoming == null) return;

        var audio = _config.Audio;
        audio.DualOutputEnabled = incoming.DualOutputEnabled;
        audio.SecondaryOutputId = incoming.SecondaryOutputId ?? "";
        audio.Headset1 = incoming.Headset1 ?? new HeadsetConfig();
        audio.Headset2 = incoming.Headset2 ?? new HeadsetConfig();
        audio.Route2To1 = Clamp(incoming.Route2To1);
        audio.Route1To2 = Clamp(incoming.Route1To2);

        var board = incoming.Soundboard ?? new SoundboardConfig();
        audio.Soundboard.Enabled = board.Enabled;
        audio.Soundboard.MicId = board.MicId ?? "";
        audio.Soundboard.CableId = board.CableId ?? "";
        audio.Soundboard.MicVolume = Math.Clamp(board.MicVolume, 0, 150);
        audio.Soundboard.Volume = Math.Clamp(board.Volume, 0, 150);
        audio.Soundboard.MonitorEnabled = board.MonitorEnabled;
        audio.Soundboard.MonitorId = board.MonitorId ?? "";
        // The sound list is only changed through add/update/remove.

        _configStore.Save(_config);
        _audio.Apply(audio);
        SendAudioState();
    }

    private static MicRouteConfig Clamp(MicRouteConfig? route) => new()
    {
        Enabled = route?.Enabled ?? false,
        Volume = Math.Clamp(route?.Volume ?? 80, 0, 150)
    };

    private const int MaxSoundsPerImport = 200;

    /// <summary>The page the user is on; unknown ids fall back to the first page.</summary>
    private string SoundCategoryOrDefault(string category)
    {
        var board = _config.Audio.Soundboard;
        board.Normalize();
        return board.Categories.Any(c => c.Id == category) ? category : board.Categories[0].Id;
    }

    private void AddSounds(string category)
    {
        if (_audio == null) return;
        string exts = string.Join(";", AudioService.SoundExtensions.Select(x => "*" + x));
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add sounds to the soundboard",
            Filter = $"Audio files ({exts})|{exts}|All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
        };
        if (dialog.ShowDialog(_window) != true) return;
        ImportSoundFiles(dialog.FileNames, category);
    }

    /// <summary>Files dropped on the soundboard, passed with postMessageWithAdditionalObjects (real paths, no size copy).</summary>
    private void DropSounds(string category, System.Collections.IEnumerable? objects)
    {
        if (_audio == null) return;
        var paths = new List<string>();
        if (objects != null)
        {
            foreach (object item in objects)
            {
                if (item is CoreWebView2File file && !string.IsNullOrEmpty(file.Path)) paths.Add(file.Path);
            }
        }
        if (paths.Count == 0)
        {
            PostToast("Drop audio files from File Explorer to add them.", "error");
            return;
        }
        ImportSoundFiles(paths, category);
    }

    private void ImportSoundFiles(IEnumerable<string> paths, string category)
    {
        if (_audio == null) return;
        var list = paths.Where(p => !System.IO.Directory.Exists(p)).Take(MaxSoundsPerImport).ToList();
        string target = SoundCategoryOrDefault(category);
        var errors = new List<string>();
        var added = _audio.ImportSounds(list, errors, target);
        FinishImport(added, errors);
    }

    /// <summary>Fallback for drops when the page can't pass file handles: one file's bytes as base64.</summary>
    private void ImportSoundData(JsonElement payload)
    {
        if (_audio == null) return;
        string name = GetString(payload, "name");
        string data = GetString(payload, "data");
        int comma = data.IndexOf(',');
        if (data.StartsWith("data:", StringComparison.Ordinal) && comma > 0) data = data[(comma + 1)..];

        var errors = new List<string>();
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            PostToast($"{name}: the file could not be read.", "error");
            return;
        }
        var item = _audio.ImportSoundData(name, bytes, errors, SoundCategoryOrDefault(GetString(payload, "category")));
        FinishImport(item == null ? new List<SoundItem>() : new List<SoundItem> { item }, errors);
    }

    private void FinishImport(List<SoundItem> added, List<string> errors)
    {
        if (_audio == null) return;
        _config.Audio.Soundboard.Sounds.AddRange(added);
        if (added.Count > 0)
        {
            _configStore.Save(_config);
            _audio.Apply(_config.Audio);
        }
        SendAudioState();

        if (added.Count > 0)
        {
            PostToast(added.Count == 1 ? $"Added \"{added[0].Name}\"." : $"Added {added.Count} sounds.", "success");
            Post("soundsAdded", new { ids = added.Select(a => a.Id).ToList() });
        }
        foreach (string error in errors.Take(3)) PostToast(error, "error");
        if (errors.Count > 3) PostToast($"{errors.Count - 3} more files could not be added.", "error");
    }

    private static readonly Regex ColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly Regex IconPattern = new("^[a-z0-9-]{1,40}$", RegexOptions.Compiled);

    /// <summary>Updates the properties present in the payload (older pages send only id, name and volume).</summary>
    private void UpdateSound(JsonElement payload)
    {
        var board = _config.Audio.Soundboard;
        var sound = board.Sounds.FirstOrDefault(s => s.Id == GetString(payload, "id"));
        if (sound == null) return;

        string name = GetString(payload, "name").Trim();
        if (name.Length > 0) sound.Name = name.Length > 40 ? name[..40] : name;
        sound.Volume = Math.Clamp(GetInt(payload, "volume", sound.Volume), 0, 150);

        if (Has(payload, "icon"))
        {
            string icon = GetString(payload, "icon");
            sound.Icon = icon.Length == 0 || IconPattern.IsMatch(icon) ? icon : sound.Icon;
        }
        if (Has(payload, "color"))
        {
            string color = GetString(payload, "color");
            sound.Color = color.Length == 0 || ColorPattern.IsMatch(color) ? color.ToLowerInvariant() : sound.Color;
        }
        if (Has(payload, "loop")) sound.Loop = GetBool(payload, "loop");
        if (Has(payload, "trimStartMs") || Has(payload, "trimEndMs"))
        {
            int length = sound.DurationMs > 0 ? sound.DurationMs : int.MaxValue;
            int start = Math.Clamp(GetInt(payload, "trimStartMs", sound.TrimStartMs), 0, length);
            int end = Math.Clamp(GetInt(payload, "trimEndMs", sound.TrimEndMs), 0, length);
            if (end >= length) end = 0;              // "to the end"
            if (end > 0 && end - start < 50) end = 0; // nothing left to play: keep the rest of the file
            if (start >= length - 50) start = 0;
            sound.TrimStartMs = start;
            sound.TrimEndMs = end;
        }
        if (Has(payload, "category"))
        {
            string category = GetString(payload, "category");
            if (board.Categories.Any(c => c.Id == category) && sound.Category != category)
            {
                // Moved to another page: put it at the end of that page.
                sound.Category = category;
                board.Sounds.Remove(sound);
                board.Sounds.Add(sound);
            }
        }

        // Keep shortcut labels in sync with the sound's name.
        foreach (var binding in _config.Bindings.Where(b => b.Action.Type == "sound" && b.Action.Target == sound.Id))
        {
            binding.Action.Label = sound.Name;
        }

        Persist();
        SendState();
        SendAudioState();
    }

    private static bool Has(JsonElement payload, string property) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(property, out _);

    private static List<string> GetIds(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString() ?? "").ToList()
            : new List<string>();

    /// <summary>New order of sounds: ids in display order (one page or all). Sounds not listed keep their places.</summary>
    private void ReorderSounds(JsonElement payload)
    {
        var board = _config.Audio.Soundboard;
        var ids = GetIds(payload).Distinct().ToList();
        string category = GetString(payload, "category");
        var ordered = ids.Select(id => board.Sounds.FirstOrDefault(s => s.Id == id)).Where(s => s != null).Cast<SoundItem>().ToList();
        if (ordered.Count == 0) return;
        if (board.Categories.Any(c => c.Id == category))
        {
            foreach (var sound in ordered) sound.Category = category;
        }

        // Fill the slots the listed sounds occupied, in the new order, so other pages are untouched.
        var slots = board.Sounds.Select((s, i) => (s, i)).Where(x => ordered.Contains(x.s)).Select(x => x.i).ToList();
        for (int i = 0; i < slots.Count; i++) board.Sounds[slots[i]] = ordered[i];

        _configStore.Save(_config);
        SendAudioState();
    }

    private void AddSoundCategory(string name)
    {
        var board = _config.Audio.Soundboard;
        board.Normalize();
        if (board.Categories.Count >= 30)
        {
            PostToast("A soundboard can have up to 30 pages.", "error");
            return;
        }
        name = name.Trim();
        if (name.Length == 0) name = $"Page {board.Categories.Count + 1}";
        var category = new SoundCategory { Name = name.Length > 32 ? name[..32] : name };
        board.Categories.Add(category);
        _configStore.Save(_config);
        SendAudioState();
        Post("soundCategoryAdded", new { id = category.Id });
    }

    private void RenameSoundCategory(string id, string name)
    {
        var category = _config.Audio.Soundboard.Categories.FirstOrDefault(c => c.Id == id);
        name = name.Trim();
        if (category == null || name.Length == 0) return;
        category.Name = name.Length > 32 ? name[..32] : name;
        _configStore.Save(_config);
        SendAudioState();
    }

    /// <summary>Deletes a page; its sounds move to the first remaining page (sounds are never deleted with a page).</summary>
    private void DeleteSoundCategory(string id)
    {
        var board = _config.Audio.Soundboard;
        board.Normalize();
        var category = board.Categories.FirstOrDefault(c => c.Id == id);
        if (category == null) return;
        if (board.Categories.Count == 1)
        {
            PostToast("The soundboard needs at least one page.", "error");
            return;
        }
        board.Categories.Remove(category);
        var target = board.Categories[0];
        int moved = 0;
        foreach (var sound in board.Sounds.Where(s => s.Category == id))
        {
            sound.Category = target.Id;
            moved++;
        }
        _configStore.Save(_config);
        SendAudioState();
        PostToast(moved > 0
            ? $"Deleted \"{category.Name}\". Its {moved} {(moved == 1 ? "sound moved" : "sounds moved")} to \"{target.Name}\"."
            : $"Deleted \"{category.Name}\".");
    }

    private void ReorderSoundCategories(JsonElement payload)
    {
        var board = _config.Audio.Soundboard;
        var ids = GetIds(payload);
        var ordered = ids.Select(id => board.Categories.FirstOrDefault(c => c.Id == id)).Where(c => c != null).Cast<SoundCategory>().Distinct().ToList();
        ordered.AddRange(board.Categories.Where(c => !ordered.Contains(c)));
        board.Categories = ordered;
        _configStore.Save(_config);
        SendAudioState();
    }

    private void RemoveSound(string id)
    {
        var sound = _config.Audio.Soundboard.Sounds.FirstOrDefault(s => s.Id == id);
        if (sound == null) return;

        _audio?.StopSound(id);
        _config.Audio.Soundboard.Sounds.Remove(sound);
        int removedKeys = _config.Bindings.RemoveAll(b => b.Action.Type == "sound" && b.Action.Target == id);
        _audio?.DeleteSoundFile(sound);

        Persist();
        _audio?.Apply(_config.Audio);
        SendState();
        SendAudioState();
        PostToast(removedKeys > 0
            ? $"Removed \"{sound.Name}\" and its {removedKeys} key {(removedKeys == 1 ? "binding" : "bindings")}."
            : $"Removed \"{sound.Name}\".");
    }

    private void PlaySound(string id)
    {
        if (_audio == null) return;
        string? error = _audio.PlaySound(id);
        if (error != null) PostToast(error, "error");
    }

    // ---------- Service events (background thread) ----------

    private void OnDeviceDetected(DeviceInfo info)
    {
        Dispatch(() =>
        {
            var device = _config.Devices.FirstOrDefault(d =>
                string.Equals(d.HardwareId, info.HardwareId, StringComparison.OrdinalIgnoreCase));

            Post("deviceDetected", new
            {
                hardwareId = info.HardwareId,
                displayId = ShortId(info.HardwareId),
                existingName = device?.Name,
                existingRole = device?.Role ?? "macro",
                suggestedName = device?.Name ?? SuggestDeviceName()
            });
        });
    }

    private string SuggestDeviceName()
    {
        int macroCount = _config.Devices.Count(d => d.Role == "macro") + 1;
        return $"Macro Keyboard {macroCount}";
    }

    private void OnKeyCaptured(KeyCapture capture)
    {
        Dispatch(() => Post("keyCaptured", new
        {
            hardwareId = capture.HardwareId,
            scanCode = capture.ScanCode,
            e0 = capture.E0,
            keyName = capture.KeyName
        }));
    }

    private void OnStatusChanged(bool ready, string? message) => Dispatch(SendState);

    private void OnPausedChanged(bool paused)
    {
        if (_settingPause) return;

        Dispatch(() =>
        {
            _config.Paused = paused;
            _configStore.Save(_config);
            PausedStateChanged?.Invoke(paused);
            SendState();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _icons.FaviconReady -= OnFaviconReady;
        _service.DeviceDetected -= OnDeviceDetected;
        _service.KeyCaptured -= OnKeyCaptured;
        _service.StatusChanged -= OnStatusChanged;
        _service.PausedChanged -= OnPausedChanged;
        _webView.WebMessageReceived -= OnWebMessageReceived;
        if (_audio != null) _audio.SoundsChanged -= OnSoundsChanged;
    }
}
