using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MultiKeyDashboard.Modules.AppsCommon;

namespace MultiKeyDashboard.Modules.FlowLauncher;

/// <summary>Settings of the Flow Launcher tab (config.json, "flowlauncher").</summary>
public sealed class FlowLauncherSettings : ManagedAppSettings
{
    /// <summary>A free note about the hotkey, shown on the tab (for example "Alt+Space, or the macro key G5").</summary>
    public string HotkeyNote { get; set; } = "";
}

/// <summary>
/// The Flow Launcher tab: installs the official portable zip (Flow-Launcher/Flow.Launcher, MIT) and runs it unmodified.
///
/// Upstream facts this relies on (dev branch):
/// - The portable zip is a Squirrel layout: Flow.Launcher.exe (stub), Update.exe and app-x.y.z\ with UserData\ inside it.
///   A UserData folder beside the program turns on portable mode (Infrastructure/UserSettings/DataLocation.cs). Because it
///   sits inside the versioned folder, an update here carries the old app-*\UserData over to the new one.
/// - Starting Flow again while it runs shows its window (App.xaml.cs, OnSecondAppStarted → ShowMainWindow). There is no
///   command-line switch to hide it; its global hotkey (Settings.json "Hotkey", default "Alt + Space") toggles it, so
///   "toggle" sends that hotkey.
/// - Start with Windows and auto-update are off by default (Settings.cs) and are left to Flow's own settings.
/// </summary>
public sealed class FlowLauncherModule : ManagedAppModule<FlowLauncherSettings>
{
    private const string Repo = "Flow-Launcher/Flow.Launcher";
    private const string KeptData = "UserData-kept";

    public override string Id => "flowlauncher";

    protected override string[] UrlPrefixes => new[] { "https://github.com/Flow-Launcher/", "https://www.flowlauncher.com", "https://flowlauncher.com" };

    internal override ManagedAppSpec CreateSpec() => new()
    {
        Id = "flowlauncher",
        Name = "Flow Launcher",
        Repo = Repo,
        AssetMatch = name => name == "Flow-Launcher-Portable.zip",
        MainExe = "Flow.Launcher.exe",
        FlattenSingleFolder = true,
        Keep = new[] { KeptData },
        ProcessNames = new[] { "Flow.Launcher", "Update" },
        MaxBytes = 400L * 1024 * 1024,
        Validate = staged =>
        {
            if (!File.Exists(Path.Combine(staged, "Update.exe")) || AppDir(staged) is not { } app || !File.Exists(Path.Combine(app, "Flow.Launcher.exe")))
            {
                throw new InvalidOperationException("The download does not look like Flow Launcher's portable build.");
            }
        },
        BeforeSwap = CarryUserData,
        BeforeUninstall = (root, keepData) =>
        {
            // UserData lives in app-x.y.z\, which uninstall deletes: park it beside the program to keep it.
            if (!keepData || AppDir(root) is not { } app) return;
            string data = Path.Combine(app, "UserData");
            string kept = Path.Combine(root, KeptData);
            if (!Directory.Exists(data)) return;
            AppsPaths.GuardNoLinks(data, kept);
            if (Directory.Exists(kept)) AppsPaths.DeleteWithRetry(kept);
            Directory.Move(data, kept);
        }
    };

    /// <summary>The newest app-x.y.z folder in a Flow Launcher folder.</summary>
    private static string? AppDir(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            return Directory.GetDirectories(root, "app-*")
                .OrderByDescending(d => Path.GetFileName(d)[4..], Comparer<string>.Create(AppsPaths.CompareVersions))
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Copies the user's settings and plugins (old app-*\UserData, or a kept copy) into the new copy before the swap.</summary>
    private static void CarryUserData(string staged, string root)
    {
        string? newApp = AppDir(staged);
        if (newApp == null) return;
        string? from = AppDir(root) is { } oldApp && Directory.Exists(Path.Combine(oldApp, "UserData")) && Directory.EnumerateFileSystemEntries(Path.Combine(oldApp, "UserData")).Any()
            ? Path.Combine(oldApp, "UserData")
            : Directory.Exists(Path.Combine(root, KeptData)) ? Path.Combine(root, KeptData) : null;
        string to = Path.Combine(newApp, "UserData");
        if (from == null)
        {
            Directory.CreateDirectory(to); // Portable mode needs the folder.
            return;
        }
        AppsPaths.GuardNoLinks(from, to);
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
        CopyTree(from, to);
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private string? UserDataDir => AppDir(App.InstallDir) is { } app ? Path.Combine(app, "UserData") : null;
    private string? SettingsJson => UserDataDir is { } d ? Path.Combine(d, "Settings", "Settings.json") : null;

    protected override void OnStart()
    {
        Ctx.RegisterAction("flowlauncher.toggle", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            _ = Task.Run(() =>
            {
                string? error = t == "show" ? Show() : Toggle();
                if (error != null) Ctx.Toast("Flow Launcher: " + error, "error");
            });
            return null;
        });
    }

    private protected override void OnInstalled(GitHubRelease release)
    {
        // The kept settings are now inside the new copy.
        string kept = Path.Combine(App.InstallDir, KeptData);
        try { if (Directory.Exists(kept)) AppsPaths.DeleteWithRetry(kept); } catch { }
    }

    protected override void HandleMore(string type, JsonElement payload)
    {
        switch (type)
        {
            case "open":
                _ = Task.Run(() => { Report(Show()); Thread.Sleep(1500); PostState(); });
                break;
            case "toggle":
                _ = Task.Run(() => Report(Toggle()));
                break;
            case "openData":
                if (UserDataDir is { } d && Directory.Exists(d)) Report(UserLauncher.Open(d));
                break;
            case "setNote":
                string note = ModuleContext.GetString(payload, "note");
                Settings.HotkeyNote = note.Length > 200 ? note[..200] : note;
                SaveSettings();
                PostState();
                break;
        }
    }

    protected override Dictionary<string, object?> Extra()
    {
        var settings = ReadFlowSettings();
        string hotkey = settings?["Hotkey"] is JsonValue h && h.TryGetValue(out string? hk) ? hk ?? "" : "";
        bool startup = settings?["StartFlowLauncherOnSystemStartup"]?.GetValueKind() == JsonValueKind.True;
        bool autoUpdate = settings?["AutoUpdates"]?.GetValueKind() == JsonValueKind.True;
        return new()
        {
            ["hotkey"] = hotkey.Length > 0 ? hotkey : (App.Installed ? "Alt + Space" : ""),
            ["hotkeyNote"] = Settings.HotkeyNote,
            ["startWithWindows"] = startup,
            ["autoUpdate"] = autoUpdate,
            ["portable"] = UserDataDir is { } d && Directory.Exists(d),
            ["dataDir"] = UserDataDir ?? "",
            ["plugins"] = Visible ? Plugins(settings) : null
        };
    }

    // ---------- Show / toggle ----------

    private string? Show()
    {
        string? bad = App.CheckIntegrity();
        if (bad != null) return bad;
        if (ModuleHost.IsTestInstance) SeedTestSettings();
        // Running: a second start hands over to it and it shows its window.
        return UserLauncher.Open(App.MainExePath);
    }

    /// <summary>Not running: start it. Running: press its own hotkey, which shows or hides its window.</summary>
    private string? Toggle()
    {
        if (!App.Installed) return "Flow Launcher is not installed.";
        if (!App.IsRunning()) return Show();
        var settings = ReadFlowSettings();
        string hotkey = settings?["Hotkey"] is JsonValue h && h.TryGetValue(out string? hk) && !string.IsNullOrWhiteSpace(hk) ? hk! : "Alt + Space";
        return FlowHotkey.Send(hotkey) ? null : Show();
    }

    private JsonObject? ReadFlowSettings()
    {
        try
        {
            string? path = SettingsJson;
            if (path == null || !File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Installed plugins: bundled ones (app-*\Plugins) and the user's (UserData\Plugins), from each plugin.json.</summary>
    private List<object> Plugins(JsonObject? settings)
    {
        var list = new List<object>();
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (settings?["PluginSettings"]?["Plugins"] is JsonObject ps)
        {
            foreach (var (id, node) in ps)
            {
                if (node?["Disabled"]?.GetValueKind() == JsonValueKind.True) disabled.Add(id);
            }
        }
        void Scan(string? dir, bool bundled)
        {
            if (dir == null || !Directory.Exists(dir)) return;
            foreach (string pluginDir in Directory.EnumerateDirectories(dir).Take(200))
            {
                try
                {
                    string manifest = Path.Combine(pluginDir, "plugin.json");
                    if (!File.Exists(manifest)) continue;
                    if (JsonNode.Parse(File.ReadAllText(manifest), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) is not JsonObject p) continue;
                    string Get(string k) => p[k] is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";
                    string keyword = p["ActionKeywords"] is JsonArray kws ? string.Join(" ", kws.Select(k => k?.ToString()).Where(k => !string.IsNullOrEmpty(k))) : Get("ActionKeyword");
                    string id = Get("ID");
                    list.Add(new
                    {
                        id,
                        name = Get("Name"),
                        description = Get("Description"),
                        author = Get("Author"),
                        version = Get("Version"),
                        language = Get("Language"),
                        keyword = keyword == "*" ? "" : keyword,
                        website = Get("Website").StartsWith("https://github.com/", StringComparison.Ordinal) ? Get("Website") : "",
                        bundled,
                        disabled = disabled.Contains(id)
                    });
                }
                catch
                {
                    // A broken plugin.json: skip it.
                }
            }
        }
        Scan(AppDir(App.InstallDir) is { } app ? Path.Combine(app, "Plugins") : null, true);
        Scan(UserDataDir is { } d ? Path.Combine(d, "Plugins") : null, false);
        return list;
    }

    /// <summary>A test copy skips Flow's first-run welcome window.</summary>
    private void SeedTestSettings()
    {
        string? path = SettingsJson;
        if (path == null || File.Exists(path)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\n  \"FirstLaunch\": false\n}\n");
        }
        catch
        {
            // Flow starts with its defaults.
        }
    }
}

/// <summary>Presses a Flow Launcher hotkey string ("Alt + Space", "Ctrl + Shift + K") with SendInput.</summary>
internal static class FlowHotkey
{
    public static bool Send(string hotkey)
    {
        var vks = new List<ushort>();
        foreach (string raw in Regex.Split(hotkey, @"\s*\+\s*"))
        {
            string part = raw.Trim();
            if (part.Length == 0) continue;
            ushort vk = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => 0x11,
                "alt" => 0x12,
                "shift" => 0x10,
                "win" or "lwin" or "windows" => 0x5B,
                _ => Enum.TryParse<System.Windows.Input.Key>(part, ignoreCase: true, out var key)
                    ? (ushort)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key)
                    : (ushort)0
            };
            if (vk == 0) return false;
            vks.Add(vk);
        }
        if (vks.Count == 0) return false;
        var inputs = new List<INPUT>();
        foreach (ushort vk in vks) inputs.Add(Key(vk, up: false));
        for (int i = vks.Count - 1; i >= 0; i--) inputs.Add(Key(vks[i], up: true));
        var array = inputs.ToArray();
        return SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>()) == array.Length;
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        type = 1,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 0x0002u : 0u } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
