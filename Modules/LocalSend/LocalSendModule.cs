using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiKeyDashboard.Modules.AppsCommon;

namespace MultiKeyDashboard.Modules.LocalSend;

/// <summary>Settings of the LocalSend tab (config.json, "localsend").</summary>
public sealed class LocalSendSettings : ManagedAppSettings
{
    /// <summary>Start LocalSend in the tray (upstream's --hidden flag) when opened from a macro key.</summary>
    public bool StartHidden { get; set; }
}

/// <summary>
/// The LocalSend tab: installs the official portable zip (localsend/localsend, Apache-2.0) and runs it unmodified.
///
/// Upstream facts this relies on (README and app/lib/config/init.dart, v1.19):
/// - Portable mode: a settings.json next to localsend_app.exe makes LocalSend keep its settings there (the release zip ships an
///   empty one). In portable mode LocalSend also skips adding its Explorer context-menu entry on first start.
/// - File paths on the command line are put on the Send page (HandleAppStartArgumentsAction); a running LocalSend gets them
///   handed over (notifyRunningInstance).
/// - --hidden starts it in the tray.
/// - Settings keys (persistence_provider.dart): flutter.ls_destination (receive folder), ls_alias, ls_port.
/// </summary>
public sealed class LocalSendModule : ManagedAppModule<LocalSendSettings>
{
    private const string Repo = "localsend/localsend";
    private const string SettingsFile = "settings.json";
    private const string KeyDestination = "flutter.ls_destination";
    private const string KeyAlias = "flutter.ls_alias";
    private const string KeyPort = "flutter.ls_port";

    public override string Id => "localsend";

    protected override string[] UrlPrefixes => new[] { "https://github.com/localsend/", "https://localsend.org" };

    private static string AssetName(string version) => RuntimeInformation.OSArchitecture == Architecture.Arm64
        ? $"LocalSend-{version}-windows-arm-64.zip"
        : $"LocalSend-{version}-windows-x86-64.zip";

    internal override ManagedAppSpec CreateSpec() => new()
    {
        Id = "localsend",
        Name = "LocalSend",
        Repo = Repo,
        AssetMatch = name => name.StartsWith("LocalSend-", StringComparison.Ordinal)
            && !name.StartsWith("LocalSend-CLI", StringComparison.Ordinal)
            && name.EndsWith(RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "-windows-arm-64.zip" : "-windows-x86-64.zip", StringComparison.Ordinal),
        MainExe = "localsend_app.exe",
        Keep = new[] { SettingsFile },
        ProcessNames = new[] { "localsend_app" },
        MaxBytes = 200L * 1024 * 1024,
        Validate = staged =>
        {
            if (!File.Exists(Path.Combine(staged, "flutter_windows.dll")))
            {
                throw new InvalidOperationException("The download does not look like LocalSend's portable build.");
            }
        },
        BeforeSwap = (staged, _) =>
        {
            // Portable mode needs settings.json beside the exe (upstream README). The zip ships one; make sure.
            string s = Path.Combine(staged, SettingsFile);
            if (!File.Exists(s)) File.WriteAllText(s, "{}");
        }
    };

    private string SettingsPath => Path.Combine(App.InstallDir, SettingsFile);

    protected override void OnStart()
    {
        Ctx.RegisterAction("localsend.open", target =>
        {
            // Keyboard thread: start off it.
            string t = (target ?? "").Trim();
            _ = Task.Run(() =>
            {
                string? error = t.Length == 0 || t.Equals("open", StringComparison.OrdinalIgnoreCase) ? Launch(Settings.StartHidden ? "--hidden" : "")
                    : t.Equals("hidden", StringComparison.OrdinalIgnoreCase) ? Launch("--hidden")
                    : SendPaths(new[] { Environment.ExpandEnvironmentVariables(t.Trim('"')) });
                if (error != null) Ctx.Toast("LocalSend: " + error, "error");
            });
            return null;
        });
    }

    protected override void HandleMore(string type, JsonElement payload)
    {
        switch (type)
        {
            case "open":
                bool hidden = ModuleContext.GetBool(payload, "hidden");
                _ = Task.Run(() => { Report(Launch(hidden ? "--hidden" : "")); Thread.Sleep(1500); PostState(); });
                break;
            case "pickFiles":
                // After this WebView2 event returns: a modal dialog inside the handler would hold up the page's messages.
                bool pickFolder = ModuleContext.GetBool(payload, "folder");
                Ctx.Dispatcher.BeginInvoke(new Action(() => PickAndSend(folder: pickFolder)));
                break;
            case "sendPaths":
            case "sendDropped": // Files dropped on the tab, once the app passes their real paths in "paths".
                var paths = payload.TryGetProperty("paths", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList()
                    : new List<string>();
                _ = Task.Run(() => { Report(SendPaths(paths)); PostState(); });
                break;
            case "pickReceiveFolder":
                Ctx.Dispatcher.BeginInvoke(new Action(PickReceiveFolder));
                break;
            case "resetReceiveFolder":
                _ = Task.Run(() => { Report(SetSetting(KeyDestination, null)); PostState(); });
                break;
            case "openReceiveFolder":
                string dest = ReceiveFolder();
                Report(Directory.Exists(dest) ? UserLauncher.Open(dest) : "The receive folder does not exist yet.");
                break;
            case "setStartHidden":
                Settings.StartHidden = ModuleContext.GetBool(payload, "on");
                SaveSettings();
                PostState();
                break;
        }
    }

    protected override Dictionary<string, object?> Extra()
    {
        var values = ReadSettings();
        string custom = values?[KeyDestination]?.GetValueKind() == JsonValueKind.String ? values[KeyDestination]!.GetValue<string>() : "";
        string alias = values?[KeyAlias]?.GetValueKind() == JsonValueKind.String ? values[KeyAlias]!.GetValue<string>() : "";
        int port = values?[KeyPort]?.GetValueKind() == JsonValueKind.Number ? values[KeyPort]!.GetValue<int>() : 53317;
        return new()
        {
            ["portable"] = App.Installed && File.Exists(SettingsPath),
            ["receiveFolder"] = ReceiveFolder(),
            ["receiveCustom"] = custom.Length > 0,
            ["alias"] = alias,
            ["port"] = port,
            ["startHidden"] = Settings.StartHidden,
            ["settingsPath"] = App.Installed ? SettingsPath : ""
        };
    }

    // ---------- Launch and send ----------

    private string? Launch(string args)
    {
        string? bad = App.CheckIntegrity();
        if (bad != null) return bad;
        if (ModuleHost.IsTestInstance) SeedTestSettings();
        return args.Length == 0 ? UserLauncher.Open(App.MainExePath) : UserLauncher.Start(App.MainExePath, args);
    }

    /// <summary>Starts LocalSend with the files on its command line: they land on its Send page (or in the running LocalSend).</summary>
    private string? SendPaths(IEnumerable<string> paths)
    {
        var list = paths.Select(p => p.Trim().Trim('"'))
            .Where(p => p.Length > 0 && Path.IsPathFullyQualified(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (list.Count == 0) return "Pick existing files or folders to send.";
        var args = new List<string>();
        int length = 0;
        foreach (string p in list)
        {
            string a = AppsPaths.PathArg(p);
            if (length + a.Length + 1 > 7000) break; // Windows command lines stop at 32k; runas at less. Plenty for a hand-picked set.
            args.Add(a);
            length += a.Length + 1;
        }
        if (args.Count < list.Count) Ctx.Toast($"LocalSend: sending the first {args.Count} of {list.Count} items. Add the rest in LocalSend.", "info");
        return Launch(string.Join(' ', args));
    }

    private void PickAndSend(bool folder)
    {
        try
        {
            string[] picked;
            if (folder)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose folders to send with LocalSend", Multiselect = true };
                if (dialog.ShowDialog(Ctx.MainWindow) != true) return;
                picked = dialog.FolderNames;
            }
            else
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose files to send with LocalSend", Multiselect = true, CheckFileExists = true, Filter = "All files (*.*)|*.*" };
                if (dialog.ShowDialog(Ctx.MainWindow) != true) return;
                picked = dialog.FileNames;
            }
            _ = Task.Run(() => { Report(SendPaths(picked)); PostState(); });
        }
        catch (Exception ex)
        {
            Report(ex.Message);
        }
    }

    // ---------- Receive folder (settings.json, portable mode) ----------

    /// <summary>LocalSend's default receive folder is the user's Downloads folder; ls_destination overrides it.</summary>
    private string ReceiveFolder()
    {
        var values = ReadSettings();
        if (values?[KeyDestination]?.GetValueKind() == JsonValueKind.String && values[KeyDestination]!.GetValue<string>() is { Length: > 0 } d) return d;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private JsonObject? ReadSettings()
    {
        try
        {
            if (!App.Installed || !File.Exists(SettingsPath)) return null;
            string text = File.ReadAllText(SettingsPath);
            return string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Writes one value into LocalSend's portable settings.json. LocalSend rewrites that file while running, so it must be closed.</summary>
    private string? SetSetting(string key, JsonNode? value)
    {
        if (!App.Installed) return "Install LocalSend first.";
        if (App.IsRunning()) return "Close LocalSend first: it rewrites its settings while it runs.";
        try
        {
            AppsPaths.GuardNoLinks(App.InstallDir);
            var values = ReadSettings() ?? new JsonObject();
            if (value == null) values.Remove(key);
            else values[key] = value;
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, values.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, SettingsPath, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return "Could not save LocalSend's settings: " + ex.Message;
        }
    }

    private void PickReceiveFolder()
    {
        try
        {
            if (App.IsRunning())
            {
                Report("Close LocalSend first: it rewrites its settings while it runs.");
                return;
            }
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for files LocalSend receives", InitialDirectory = ReceiveFolder() };
            if (dialog.ShowDialog(Ctx.MainWindow) != true) return;
            string folder = dialog.FolderName;
            _ = Task.Run(() =>
            {
                string? error = SetSetting(KeyDestination, JsonValue.Create(folder));
                if (error == null) Ctx.Toast("LocalSend saves received files to " + folder + ".", "success");
                else Report(error);
                PostState();
            });
        }
        catch (Exception ex)
        {
            Report(ex.Message);
        }
    }

    /// <summary>
    /// A test copy runs on its own port with its own device name, so it does not clash with a real LocalSend on 53317.
    /// LocalSend still listens on the network (it has no localhost-only switch): Windows may ask about the firewall.
    /// </summary>
    private void SeedTestSettings()
    {
        var values = ReadSettings();
        if (values == null || values.ContainsKey(KeyPort)) return;
        values[KeyPort] = 53399;
        values[KeyAlias] = "MultiKey test";
        try { File.WriteAllText(SettingsPath, values.ToJsonString()); } catch { }
    }
}
