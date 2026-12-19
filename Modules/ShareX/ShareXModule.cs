using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using MultiKeyDashboard.Modules.AppsCommon;

namespace MultiKeyDashboard.Modules.ShareX;

/// <summary>Settings of the ShareX tab (config.json, "sharex").</summary>
public sealed class ShareXSettings : ManagedAppSettings
{
    /// <summary>Start ShareX in the tray (its -silent switch) when opened from this tab.</summary>
    public bool Silent { get; set; }
}

/// <summary>
/// The ShareX tab: installs the official portable zip (ShareX/ShareX, GPL-3.0) and runs it unmodified as a separate program.
/// No ShareX code is part of MultiKey: it only starts ShareX.exe with ShareX's documented command-line switches.
///
/// Upstream facts this relies on (develop branch):
/// - The portable zip has a "Portable" file beside ShareX.exe, which keeps ShareX's settings and screenshots in a ShareX\ folder
///   next to it (Infrastructure/AppPaths.cs, PersonalPathManager.cs) and skips file-type registration (FileTypeRegistration.cs).
/// - Any HotkeyType name is a command-line switch (ShareXCLIManager.CheckCLIHotkey): -RectangleRegion, -PrintScreen,
///   -ScreenRecorder, -ScreenRecorderGIF, ... A running ShareX receives them (single instance). -silent starts in the tray.
/// - Plain file paths on the command line are uploaded, so MultiKey never passes any.
/// </summary>
public sealed class ShareXModule : ManagedAppModule<ShareXSettings>
{
    private const string Repo = "ShareX/ShareX";

    /// <summary>Capture targets for the macro action and the tab, mapped to ShareX's HotkeyType names (Enums.cs).</summary>
    internal static readonly Dictionary<string, string> Captures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["region"] = "RectangleRegion",
        ["fullscreen"] = "PrintScreen",
        ["window"] = "ActiveWindow",
        ["monitor"] = "ActiveMonitor",
        ["last-region"] = "LastRegion",
        ["scrolling"] = "ScrollingCapture",
        ["record"] = "ScreenRecorder",
        ["record-gif"] = "ScreenRecorderGIF",
        ["record-window"] = "ScreenRecorderActiveWindow",
        ["stop-recording"] = "StopScreenRecording",
        ["abort-recording"] = "AbortScreenRecording",
        ["color-picker"] = "ScreenColorPicker",
        ["ocr"] = "OCR",
        ["ruler"] = "Ruler",
        ["pin"] = "PinToScreenFromScreen",
        ["qr-scan"] = "QRCodeDecodeFromScreen"
    };

    public override string Id => "sharex";

    protected override string[] UrlPrefixes => new[] { "https://github.com/ShareX/", "https://getsharex.com" };

    internal override ManagedAppSpec CreateSpec() => new()
    {
        Id = "sharex",
        Name = "ShareX",
        Repo = Repo,
        AssetMatch = name => name.StartsWith("ShareX-", StringComparison.Ordinal) && name.EndsWith("-portable-x64.zip", StringComparison.Ordinal),
        MainExe = "ShareX.exe",
        Keep = new[] { "ShareX" },
        ProcessNames = new[] { "ShareX", "ShareX_NativeMessagingHost", "ffmpeg" },
        MaxBytes = 400L * 1024 * 1024,
        Validate = staged =>
        {
            if (!File.Exists(Path.Combine(staged, "ShareX.dll")) && !File.Exists(Path.Combine(staged, "ShareX.deps.json")))
            {
                throw new InvalidOperationException("The download does not look like ShareX's portable build.");
            }
        },
        BeforeSwap = (staged, _) =>
        {
            // Portable mode: the "Portable" file beside ShareX.exe (the zip has it; make sure).
            string marker = Path.Combine(staged, "Portable");
            if (!File.Exists(marker)) File.WriteAllText(marker, "");
        }
    };

    /// <summary>A ShareX installed with its own setup (read-only detection): the uninstall entry's folder, else Program Files.</summary>
    private static string? SystemExe
    {
        get
        {
            if (ModuleHost.IsTestInstance) return null;
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\ShareX_is1");
                    if (key?.GetValue("InstallLocation") is string dir && File.Exists(Path.Combine(dir, "ShareX.exe"))) return Path.Combine(dir, "ShareX.exe");
                }
                catch
                {
                    // Unreadable: try the next place.
                }
            }
            string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ShareX", "ShareX.exe");
            return File.Exists(pf) ? pf : null;
        }
    }

    private string? LaunchExe => App.Installed ? App.MainExePath : SystemExe;

    /// <summary>ShareX's personal folder for the copy we start: ShareX\ beside a portable copy, else Documents\ShareX.</summary>
    private string? PersonalFolder => App.Installed ? Path.Combine(App.InstallDir, "ShareX")
        : SystemExe != null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ShareX") : null;

    protected override void OnStart()
    {
        Ctx.RegisterAction("sharex.capture", target =>
        {
            string t = (target ?? "").Trim();
            if (t.Length > 0 && !Captures.ContainsKey(t)) return "Unknown ShareX capture.";
            _ = Task.Run(() =>
            {
                string? error = t.Length == 0 ? Launch("") : Launch("-" + Captures[t]);
                if (error != null) Ctx.Toast("ShareX: " + error, "error");
            });
            return null;
        });
        Ctx.RegisterAction("sharex.open", target =>
        {
            _ = Task.Run(() =>
            {
                string? error = (target ?? "").Trim().Equals("screenshots", StringComparison.OrdinalIgnoreCase) ? OpenScreenshots() : Launch(Settings.Silent ? "-silent" : "");
                if (error != null) Ctx.Toast("ShareX: " + error, "error");
            });
            return null;
        });
    }

    protected override void HandleMore(string type, JsonElement payload)
    {
        switch (type)
        {
            case "open":
                _ = Task.Run(() => { Report(Launch(Settings.Silent ? "-silent" : "")); Thread.Sleep(1500); PostState(); });
                break;
            case "capture":
                string target = ModuleContext.GetString(payload, "target");
                if (Captures.TryGetValue(target, out string? flag)) _ = Task.Run(() => Report(Launch("-" + flag)));
                break;
            case "screenshots":
                Report(OpenScreenshots());
                break;
            case "setSilent":
                Settings.Silent = ModuleContext.GetBool(payload, "on");
                SaveSettings();
                PostState();
                break;
        }
    }

    protected override Dictionary<string, object?> Extra()
    {
        string? system = App.Installed ? null : SystemExe;
        return new()
        {
            ["system"] = new { found = system != null, path = system ?? "", version = system != null ? AppsPaths.FileVersion(system) : "" },
            ["canLaunch"] = LaunchExe != null,
            ["screenshots"] = ScreenshotsFolder() ?? "",
            ["portable"] = App.Installed && File.Exists(Path.Combine(App.InstallDir, "Portable")),
            ["silent"] = Settings.Silent,
            ["captures"] = Captures.Select(c => new { id = c.Key, flag = c.Value }),
            ["otherRunning"] = OtherRunning() ?? ""
        };
    }

    /// <summary>
    /// A ShareX that runs from somewhere else (for example the Microsoft Store version). ShareX is single-instance per user:
    /// a second start hands its switches to the running one and exits, so captures then run in that ShareX.
    /// </summary>
    private string? OtherRunning()
    {
        string ours = Path.GetFullPath(App.InstallDir).TrimEnd('\\') + "\\";
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("ShareX"))
        {
            using (p)
            {
                string? path = AppsPaths.ImagePath(p);
                if (path != null && !path.StartsWith(ours, StringComparison.OrdinalIgnoreCase)) return path;
            }
        }
        return null;
    }

    private string? Launch(string args)
    {
        string? exe = LaunchExe;
        if (exe == null) return "ShareX is not installed.";
        if (App.Installed)
        {
            string? bad = App.CheckIntegrity();
            if (bad != null) return bad;
        }
        return args.Length == 0 ? UserLauncher.Open(exe) : UserLauncher.Start(exe, args);
    }

    /// <summary>Where ShareX saves screenshots: its custom path when set in ApplicationConfig.json, else &lt;personal&gt;\Screenshots.</summary>
    private string? ScreenshotsFolder()
    {
        string? personal = PersonalFolder;
        if (personal == null) return null;
        try
        {
            string config = Path.Combine(personal, "ApplicationConfig.json");
            if (File.Exists(config) && JsonNode.Parse(File.ReadAllText(config)) is JsonObject o
                && o["UseCustomScreenshotsPath"]?.GetValueKind() == JsonValueKind.True
                && o["CustomScreenshotsPath"] is JsonValue v && v.TryGetValue(out string? custom) && !string.IsNullOrWhiteSpace(custom))
            {
                return Environment.ExpandEnvironmentVariables(custom);
            }
        }
        catch
        {
            // Fall back to the default.
        }
        return Path.Combine(personal, "Screenshots");
    }

    private string? OpenScreenshots()
    {
        string? folder = ScreenshotsFolder();
        if (folder == null) return "ShareX is not installed.";
        if (!Directory.Exists(folder)) return "No screenshots yet: ShareX creates the folder with the first capture.";
        return UserLauncher.Open(folder);
    }
}
