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
    public void RegisterAction(string type, Func<string, string?> press, Func<string, string?>? release = null) =>
        ActionExecutor.Register(type, press, release);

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

    public void StartAll()
    {
        var types = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => typeof(IAppModule).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

        foreach (var type in types)
        {
            IAppModule? module = null;
            try
            {
                module = (IAppModule)Activator.CreateInstance(type)!;
                if (_modules.ContainsKey(module.Id)) throw new InvalidOperationException($"Duplicate module id '{module.Id}'.");
                module.Start(new ModuleContext(this, module.Id));
                _modules[module.Id] = module;
            }
            catch (Exception ex)
            {
                StartErrors.Add($"{module?.Id ?? type.Name}: {ex.Message}");
                try { module?.Dispose(); } catch { }
            }
        }
    }

    /// <summary>Routes "&lt;id&gt;.&lt;name&gt;" messages. Returns false if no module owns the prefix.</summary>
    public bool Route(string fullType, JsonElement payload)
    {
        int dot = fullType.IndexOf('.');
        if (dot <= 0) return false;
        if (!_modules.TryGetValue(fullType[..dot], out var module)) return false;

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
        foreach (var module in _modules.Values)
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
    }
}
