using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace MultiKeyDashboard.Modules;

/// <summary>
/// A feature module (System, Devices, Network, ...). Modules are discovered by reflection,
/// so adding one means adding files only: a class implementing this interface plus
/// wwwroot/modules/&lt;id&gt;.js (and optionally &lt;id&gt;.css).
/// </summary>
public interface IAppModule : IDisposable
{
    /// <summary>Unique id, lowercase. Page messages "&lt;id&gt;.&lt;name&gt;" are routed to <see cref="Handle"/>.</summary>
    string Id { get; }

    /// <summary>Called once on the UI thread when the app starts, even when it starts hidden in the tray.</summary>
    void Start(ModuleContext context);

    /// <summary>A message from the page (UI thread). <paramref name="type"/> is the part after "&lt;id&gt;.".</summary>
    void Handle(string type, JsonElement payload);

    /// <summary>The dashboard page loaded or reloaded: push any initial state with ModuleContext.Post.</summary>
    void OnPageReady() { }
}

/// <summary>Services the app offers to modules.</summary>
public sealed class ModuleContext
{
    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly ModuleHost _host;

    internal ModuleContext(ModuleHost host, string moduleId)
    {
        _host = host;
        ModuleId = moduleId;
    }

    public string ModuleId { get; }
    public AppConfig Config => _host.Config;
    public Dispatcher Dispatcher => _host.Window.Dispatcher;
    public Window MainWindow => _host.Window;
    public IconService Icons => _host.Icons;
    public AudioService? Audio => _host.Audio;
    public InterceptionService Interception => _host.Interception;

    /// <summary>%APPDATA%\MultiKeyDashboard (config, icons, sounds). Create sub-folders as needed.</summary>
    public string DataDirectory => ModuleHost.DataDirectory;

    /// <summary>Folder served to the page at https://icons.local/ (put images under a sub-folder named after the module).</summary>
    public string IconsDirectory => _host.Icons.RootDirectory;

    public bool IsElevated => ModuleHost.Elevated;

    /// <summary>The host, for the core app module (module list, turning modules on and off).</summary>
    internal ModuleHost Host => _host;

    // ----- Window visibility (performance) -----

    /// <summary>
    /// Raised on the UI thread when the dashboard window is shown (true) or hidden to the tray or
    /// minimized (false). Use it to slow down polling: check <see cref="ShouldThrottle"/>, which is
    /// true only while the window is hidden and the user turned on "Pause background work when the
    /// window is hidden" (Settings &gt; Performance). The event is also raised when that option changes.
    /// </summary>
    public event Action<bool>? WindowVisibleChanged;

    /// <summary>True while the dashboard window is on screen (shown and not minimized).</summary>
    public bool IsWindowVisible => _host.WindowVisible;

    /// <summary>The user's "Pause background work when the window is hidden" option.</summary>
    public bool PauseBackgroundWhenHidden => _host.PauseBackgroundWhenHidden;

    /// <summary>True when the module should do as little background work as it can (window hidden and the option on).</summary>
    public bool ShouldThrottle => _host.PauseBackgroundWhenHidden && !_host.WindowVisible;

    internal void RaiseWindowVisibleChanged(bool visible)
    {
        var handlers = WindowVisibleChanged;
        if (handlers == null) return;
        foreach (Action<bool> handler in handlers.GetInvocationList())
        {
            try { handler(visible); }
            catch { /* A module's handler must never break the others. */ }
        }
    }

    /// <summary>Adds an item to the tray icon's menu (above "Exit"). UI thread.</summary>
    public void AddTrayMenuItem(string text, Action onClick) => _host.AddTrayItem?.Invoke(text, onClick);

    /// <summary>Reads this module's settings (a fresh T if none are stored yet).</summary>
    public T GetSettings<T>() where T : new()
    {
        try
        {
            if (Config.Modules.TryGetValue(ModuleId, out var element))
            {
                return element.Deserialize<T>(SettingsJson) ?? new T();
            }
        }
        catch
        {
            // Settings from an older version that no longer fit: start fresh.
        }
        return new T();
    }

    /// <summary>Stores this module's settings and saves config.json.</summary>
    public void SaveSettings<T>(T settings)
    {
        Config.Modules[ModuleId] = JsonSerializer.SerializeToElement(settings, SettingsJson);
        SaveConfig();
    }

    /// <summary>Saves config.json (and reloads key bindings).</summary>
    public void SaveConfig() => _host.SaveConfig();

    /// <summary>Sends a message to the page. Safe from any thread; dropped if the page isn't loaded.</summary>
    public void Post(string type, object? payload) => _host.Post(type, payload);

    /// <summary>Shows a toast in the dashboard (if open). Safe from any thread.</summary>
    public void Toast(string message, string kind = "info") => _host.Post("toast", new { message, kind });

    /// <summary>Windows notification from the tray icon; works while the dashboard is hidden.</summary>
    public void Notify(string title, string message) => _host.Notify(title, message);

    /// <summary>Opens the dashboard window, optionally on a view (e.g. "launcher").</summary>
    public void ShowDashboard(string? view = null) => _host.ShowDashboard(view);

    /// <summary>
    /// Adds a macro-key action type. Handlers run on the keyboard thread: return quickly and
    /// offload slow work with Task.Run. Return null on success or an error message.
    /// </summary>
    public void RegisterAction(string type, Func<string, string?> press, Func<string, string?>? release = null)
    {
        // A module the user turns off (Settings > Performance) keeps its registrations, but its
        // actions do nothing until it is turned on again.
        string id = ModuleId;
        ModuleHost host = _host;
        ActionExecutor.Register(type,
            target => host.IsRunning(id) ? press(target) : $"This feature is turned off (Settings > Performance > {id}).",
            release == null ? null : target => host.IsRunning(id) ? release(target) : null);
    }

    /// <summary>Runs a saved shortcut by id, as if its key had been pressed.</summary>
    public string? RunBinding(string bindingId)
    {
        var binding = Config.Bindings.FirstOrDefault(b => b.Id == bindingId);
        if (binding == null) return "Shortcut not found.";
        return ActionExecutor.Run(binding.Action, out string? error) ? null : error;
    }

    /// <summary>Runs any action (built-in or module) as a macro key would. Returns null or an error.</summary>
    public string? RunAction(string type, string target, string label = "") =>
        ActionExecutor.Run(new ActionConfig { Type = type, Target = target, Label = label }, out string? error) ? null : error;

    /// <summary>Sets the tray icon tooltip (Windows cuts it at 127 characters). Safe from any thread.</summary>
    public void SetTrayText(string text) => _host.SetTrayText?.Invoke(text);

    /// <summary>Marshals work to the UI thread.</summary>
    public void OnUi(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    // ----- JSON payload helpers -----

    public static string GetString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    public static bool GetBool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static double GetDouble(JsonElement e, string name, double fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble() : fallback;

    public static int GetInt(JsonElement e, string name, int fallback = 0) =>
        (int)Math.Round(GetDouble(e, name, fallback));

    /// <summary>Deserializes a payload (camelCase) into T.</summary>
    public static T? Read<T>(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? default : e.Deserialize<T>(SettingsJson);
}

/// <summary>Creates every module, routes page messages to them and owns their lifetime.</summary>
public sealed class ModuleHost : IDisposable
{
    /// <summary>
    /// %APPDATA%\MultiKeyDashboard, or MKD_DATA_DIR when set. Test copies set MKD_DATA_DIR so they never
    /// touch the real config, can run next to the real app, and leave the keyboards alone (no interception).
    /// </summary>
    public static readonly string DataDirectory = Environment.GetEnvironmentVariable("MKD_DATA_DIR") is { Length: > 0 } dir
        ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiKeyDashboard");

    /// <summary>True when running as an isolated test copy (MKD_DATA_DIR set).</summary>
    public static readonly bool IsTestInstance = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MKD_DATA_DIR"));

    public static readonly bool Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent())
        .IsInRole(WindowsBuiltInRole.Administrator);

    private readonly Dictionary<string, IAppModule> _modules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action _saveConfig;
    private readonly Action<string, object?> _post;
    private readonly Action<string, string> _notify;
    private readonly Action<string?> _showDashboard;

    public ModuleHost(Window window, AppConfig config, IconService icons, AudioService? audio,
        InterceptionService interception, Action saveConfig, Action<string, object?> post,
        Action<string, string> notify, Action<string?> showDashboard)
    {
        Window = window;
        Config = config;
        Icons = icons;
        Audio = audio;
        Interception = interception;
        _saveConfig = saveConfig;
        _post = post;
        _notify = notify;
        _showDashboard = showDashboard;

        window.IsVisibleChanged += (_, _) => UpdateWindowVisible();
        window.StateChanged += (_, _) => UpdateWindowVisible();
    }

    internal Window Window { get; }
    internal AppConfig Config { get; }
    internal IconService Icons { get; }
    internal AudioService? Audio { get; }
    internal InterceptionService Interception { get; }

    /// <summary>Set by the main window: updates the tray tooltip.</summary>
    public Action<string>? SetTrayText { get; set; }

    /// <summary>Errors from modules that failed to start, shown in the dashboard.</summary>
    public List<string> StartErrors { get; } = new();

    public IEnumerable<string> ModuleIds => _modules.Keys;

    // ----- Turning modules on and off (Settings > Performance) -----

    /// <summary>Modules the user cannot turn off.</summary>
    public static readonly IReadOnlySet<string> LockedModules = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "app" };

    /// <summary>What the host knows about one module, for Settings &gt; Performance.</summary>
    public sealed class ModuleInfo
    {
        public string Id { get; init; } = "";
        /// <summary>"running", "off" (turned off by the user) or "failed".</summary>
        public string State { get; set; } = "off";
        public bool Locked { get; init; }
        /// <summary>Time Start() took on the UI thread, in milliseconds.</summary>
        public double StartMs { get; set; }
        /// <summary>Bytes allocated on the UI thread during Start() (a cheap memory hint).</summary>
        public long StartAllocBytes { get; set; }
        public string? Error { get; set; }
    }

    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModuleInfo> _info = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModuleContext> _contexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Running module ids, readable from the keyboard thread (replaced, never mutated).</summary>
    private volatile HashSet<string> _runningIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every module found, in a stable order, with its state.</summary>
    public IReadOnlyList<ModuleInfo> ModuleList => _info.Values.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();

    /// <summary>Ids of modules the user turned off.</summary>
    public IReadOnlyCollection<string> DisabledModules => _disabled.ToList();

    /// <summary>True when the module is started (thread-safe; used by action handlers on the keyboard thread).</summary>
    public bool IsRunning(string id) => _runningIds.Contains(id);

    /// <summary>Page loads module scripts only when their tab is first opened (Settings &gt; Performance).</summary>
    public bool LazyLoad { get; set; } = true;

    /// <summary>True once the page has loaded (modules started later get OnPageReady at once).</summary>
    public bool PageIsReady { get; private set; }

    /// <summary>Set by the main window: adds a tray menu item.</summary>
    public Action<string, Action>? AddTrayItem { get; set; }

    /// <summary>Set by the main window: exits the app cleanly (tray icon, modules, interception).</summary>
    public Action? ExitApp { get; set; }

    // ----- Window visibility -----

    private bool _windowVisible;
    private bool _pauseWhenHidden;

    /// <summary>True while the window is shown and not minimized.</summary>
    public bool WindowVisible => _windowVisible;

    /// <summary>The "Pause background work when the window is hidden" option. Setting it notifies modules.</summary>
    public bool PauseBackgroundWhenHidden
    {
        get => _pauseWhenHidden;
        set
        {
            if (_pauseWhenHidden == value) return;
            _pauseWhenHidden = value;
            RaiseWindowVisible();
        }
    }

    private void UpdateWindowVisible()
    {
        bool visible = Window.IsVisible && Window.WindowState != WindowState.Minimized;
        if (visible == _windowVisible) return;
        _windowVisible = visible;
        RaiseWindowVisible();
    }

    private void RaiseWindowVisible()
    {
        foreach (var context in _contexts.Values.ToList()) context.RaiseWindowVisibleChanged(_windowVisible);
    }

    /// <summary>Reads app.disabledModules from config.json before any module starts.</summary>
    private void ReadDisabledModules()
    {
        _disabled.Clear();
        try
        {
            if (Config.Modules.TryGetValue("app", out var app) && app.ValueKind == JsonValueKind.Object
                && app.TryGetProperty("disabledModules", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } id && !LockedModules.Contains(id)) _disabled.Add(id);
                }
            }
        }
        catch
        {
            // A damaged setting starts everything.
        }
    }

    public void StartAll()
    {
        ReadDisabledModules();
        var types = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => typeof(IAppModule).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

        foreach (var type in types)
        {
            IAppModule? module = null;
            try
            {
                module = (IAppModule)Activator.CreateInstance(type)!;
                if (_types.ContainsKey(module.Id)) throw new InvalidOperationException($"Duplicate module id '{module.Id}'.");
                _types[module.Id] = type;
                if (_disabled.Contains(module.Id))
                {
                    // Turned off by the user: never started. Nothing was started, so nothing to dispose.
                    _info[module.Id] = new ModuleInfo { Id = module.Id, State = "off" };
                    continue;
                }
                StartModule(module);
            }
            catch (Exception ex)
            {
                StartErrors.Add($"{module?.Id ?? type.Name}: {ex.Message}");
                try { module?.Dispose(); } catch { }
            }
        }
        PublishRunning();
    }

    /// <summary>Starts one module instance, timing it. Throws what Start throws (after recording it).</summary>
    private void StartModule(IAppModule module)
    {
        string id = module.Id;
        var context = new ModuleContext(this, id);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        try
        {
            module.Start(context);
        }
        catch (Exception ex)
        {
            _info[id] = new ModuleInfo { Id = id, State = "failed", Locked = LockedModules.Contains(id), Error = ex.Message };
            throw;
        }
        watch.Stop();
        _modules[id] = module;
        _contexts[id] = context;
        _info[id] = new ModuleInfo
        {
            Id = id,
            State = "running",
            Locked = LockedModules.Contains(id),
            StartMs = Math.Round(watch.Elapsed.TotalMilliseconds, 1),
            StartAllocBytes = Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - allocBefore)
        };
    }

    private void PublishRunning() => _runningIds = new HashSet<string>(_modules.Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Turns a module on (starts a fresh instance now) or off (disposes it now; its macro actions
    /// do nothing until it is turned on). Returns null or an error. The caller saves the setting.
    /// </summary>
    public string? SetModuleEnabled(string id, bool enabled)
    {
        if (!_types.TryGetValue(id, out var type)) return $"Unknown module '{id}'.";
        if (LockedModules.Contains(id)) return enabled ? null : "This part of the app can't be turned off.";

        if (enabled)
        {
            _disabled.Remove(id);
            if (_modules.ContainsKey(id)) return null;
            IAppModule? module = null;
            try
            {
                module = (IAppModule)Activator.CreateInstance(type)!;
                StartModule(module);
                PublishRunning();
                if (PageIsReady) module.OnPageReady();
                return null;
            }
            catch (Exception ex)
            {
                try { module?.Dispose(); } catch { }
                PublishRunning();
                return ex.Message;
            }
        }

        _disabled.Add(id);
        if (_modules.Remove(id, out var running))
        {
            _contexts.Remove(id);
            PublishRunning();
            try { running.Dispose(); } catch { }
        }
        if (_info.TryGetValue(id, out var info)) { info.State = "off"; info.Error = null; }
        else _info[id] = new ModuleInfo { Id = id, State = "off" };
        return null;
    }

    /// <summary>Routes "&lt;id&gt;.&lt;name&gt;" messages. Returns false if no module owns the prefix.</summary>
    public bool Route(string fullType, JsonElement payload)
    {
        int dot = fullType.IndexOf('.');
        if (dot <= 0) return false;
        if (!_modules.TryGetValue(fullType[..dot], out var module)) return false;

        // The page message's JSON document is disposed when this call returns, but modules often read
        // the payload later on a background thread. Hand them a copy that outlives the document.
        if (payload.ValueKind != JsonValueKind.Undefined) payload = payload.Clone();

        try
        {
            module.Handle(fullType[(dot + 1)..], payload);
        }
        catch (Exception ex)
        {
            Post("toast", new { message = $"{module.Id}: {ex.Message}", kind = "error" });
        }
        return true;
    }

    public void PageReady()
    {
        PageIsReady = true;
        foreach (var module in _modules.Values.ToList())
        {
            try { module.OnPageReady(); }
            catch (Exception ex) { Post("toast", new { message = $"{module.Id}: {ex.Message}", kind = "error" }); }
        }
    }

    internal void SaveConfig() => _saveConfig();

    internal void Post(string type, object? payload) => _post(type, payload);

    internal void Notify(string title, string message) => _notify(title, message);

    internal void ShowDashboard(string? view) => _showDashboard(view);

    public void Dispose()
    {
        foreach (var module in _modules.Values)
        {
            try { module.Dispose(); } catch { }
        }
        _modules.Clear();
        _contexts.Clear();
        PublishRunning();
    }
}
