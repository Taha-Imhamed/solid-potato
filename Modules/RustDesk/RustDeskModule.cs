using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using MultiKeyDashboard.Modules.AppsCommon;

namespace MultiKeyDashboard.Modules.RustDesk;

/// <summary>Settings of the RustDesk tab (config.json, "rustdesk").</summary>
public sealed class RustDeskSettings : ManagedAppSettings
{
    /// <summary>Optional self-hosted ID server (host or host:port). Empty: RustDesk's own servers.</summary>
    public string IdServer { get; set; } = "";

    /// <summary>Recently used remote IDs (only the IDs, never passwords).</summary>
    public List<string> RecentIds { get; set; } = new();
}

/// <summary>
/// The RustDesk tab: installs the official Windows exe (rustdesk/rustdesk, AGPL-3.0) and runs it unmodified as a separate
/// program. No RustDesk code is part of MultiKey: it only starts rustdesk.exe with RustDesk's own command-line switches.
///
/// Upstream facts this relies on (master):
/// - The release exe is a portable wrapper (libs/portable): it unpacks the app to %LOCALAPPDATA%\rustdesk and runs it there,
///   without installing a service. RustDesk keeps its settings and ID in %APPDATA%\RustDesk\config (hbb_common config.rs).
/// - <c>--connect &lt;id&gt;</c> opens a connection window (src/core_main.rs, core_main_invoke_new_connection).
/// - A program named <c>rustdesk-host=&lt;server&gt;,….exe</c> uses that ID/rendezvous server (src/custom_server.rs,
///   platform/windows.rs bootstrap → EXE_RENDEZVOUS_SERVER). The server's key is still set in RustDesk › Settings › Network.
/// - The ID is stored encrypted (enc_id) by current versions; an older plain <c>id</c> is shown when present.
/// </summary>
public sealed class RustDeskModule : ManagedAppModule<RustDeskSettings>
{
    private const string Repo = "rustdesk/rustdesk";
    private const string MainName = "rustdesk.exe";
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9_\-]{3,40}$", RegexOptions.Compiled);
    private static readonly Regex HostPattern = new(@"^[A-Za-z0-9.\-]{1,253}(:[0-9]{1,5})?$", RegexOptions.Compiled);

    public override string Id => "rustdesk";

    protected override string[] UrlPrefixes => new[] { "https://github.com/rustdesk/", "https://rustdesk.com" };

    private static string ArchSuffix => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "-aarch64.exe" : "-x86_64.exe";

    /// <summary>Where the portable wrapper unpacks the app (libs/portable: data_local_dir()\rustdesk).</summary>
    private static string UnpackDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustdesk");

    private static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RustDesk", "config");

    internal override ManagedAppSpec CreateSpec() => new()
    {
        Id = "rustdesk",
        Name = "RustDesk",
        Repo = Repo,
        AssetMatch = name => name.StartsWith("rustdesk-", StringComparison.Ordinal) && name.EndsWith(ArchSuffix, StringComparison.Ordinal) && !name.Contains("sciter", StringComparison.Ordinal),
        TagFilter = tag => !tag.Equals("nightly", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(tag, @"^v?\d+\.\d+"),
        MainExe = MainName,
        SingleExeName = MainName,
        ProcessNames = new[] { "rustdesk" },
        ExtraProcessRoots = () => new[] { UnpackDir },
        MaxBytes = 120L * 1024 * 1024
    };

    /// <summary>A Program Files install of RustDesk (read-only detection).</summary>
    private static string? SystemExe
    {
        get
        {
            if (ModuleHost.IsTestInstance) return null;
            string p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RustDesk", "rustdesk.exe");
            return File.Exists(p) ? p : null;
        }
    }

    /// <summary>A test copy never talks to RustDesk's public servers: it is pointed at an ID server on this PC that does not exist.</summary>
    private string EffectiveServer => ModuleHost.IsTestInstance ? "127.0.0.1" : Settings.IdServer.Trim();

    protected override void OnStart()
    {
        Ctx.RegisterAction("rustdesk.open", target =>
        {
            string t = (target ?? "").Trim();
            if (t.Length > 0 && !IdPattern.IsMatch(t.Replace(" ", ""))) return "Not a RustDesk ID.";
            _ = Task.Run(() =>
            {
                string? error = t.Length == 0 ? Launch("") : Launch("--connect " + t.Replace(" ", ""));
                if (error != null) Ctx.Toast("RustDesk: " + error, "error");
            });
            return null;
        });
    }

    protected override void HandleMore(string type, JsonElement payload)
    {
        switch (type)
        {
            case "open":
                _ = Task.Run(() => { Report(Launch("")); Thread.Sleep(2000); PostState(); });
                break;
            case "connect":
            {
                string id = ModuleContext.GetString(payload, "id").Replace(" ", "");
                if (!IdPattern.IsMatch(id)) { Report("Enter the other computer's RustDesk ID (letters and digits)."); break; }
                Settings.RecentIds.Remove(id);
                Settings.RecentIds.Insert(0, id);
                if (Settings.RecentIds.Count > 6) Settings.RecentIds.RemoveRange(6, Settings.RecentIds.Count - 6);
                SaveSettings();
                _ = Task.Run(() => { Report(Launch("--connect " + id)); PostState(); });
                break;
            }
            case "forgetRecent":
                Settings.RecentIds.Clear();
                SaveSettings();
                PostState();
                break;
            case "setServer":
            {
                string host = ModuleContext.GetString(payload, "host").Trim();
                if (host.Length > 0 && !HostPattern.IsMatch(host)) { Report("Enter a host name or IP address, optionally with :port."); break; }
                Settings.IdServer = host;
                SaveSettings();
                Ctx.Toast(host.Length > 0 ? $"RustDesk will use {host} the next time it starts from here." : "RustDesk uses its own servers again.", "success");
                PostState();
                break;
            }
            case "copyId":
                string? myId = ReadOwnId();
                if (myId != null)
                {
                    try { System.Windows.Clipboard.SetText(myId); Ctx.Toast("ID copied.", "success"); }
                    catch (Exception ex) { Report(ex.Message); }
                }
                break;
        }
    }

    protected override Dictionary<string, object?> Extra()
    {
        string? system = App.Installed ? null : SystemExe;
        return new()
        {
            ["system"] = new { found = system != null, path = system ?? "", version = system != null ? AppsPaths.FileVersion(system) : "" },
            ["canLaunch"] = App.Installed || system != null,
            ["myId"] = ReadOwnId() ?? "",
            ["configDir"] = ConfigDir,
            ["idServer"] = Settings.IdServer,
            ["effectiveServer"] = EffectiveServer,
            ["recent"] = Settings.RecentIds
        };
    }

    // ---------- Launch ----------

    /// <summary>
    /// The program to start. With an ID server set, a copy of the verified exe named the way RustDesk reads its server from
    /// (rustdesk-host=&lt;server&gt;,.exe) is started instead. The copy is checked against the installed hash first.
    /// </summary>
    private string? ResolveExe(out string? error)
    {
        error = null;
        if (!App.Installed)
        {
            if (SystemExe is { } s) return s;
            error = "RustDesk is not installed.";
            return null;
        }
        error = App.CheckIntegrity();
        if (error != null) return null;
        string server = EffectiveServer;
        // Remove stale server copies first (only the files this tab creates).
        foreach (string old in Directory.EnumerateFiles(App.InstallDir, "rustdesk-host=*.exe"))
        {
            if (!Path.GetFileName(old).Equals($"rustdesk-host={server},.exe", StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(old); } catch { /* Running: removed next time. */ }
            }
        }
        if (server.Length == 0) return App.MainExePath;
        if (!HostPattern.IsMatch(server)) { error = "The ID server setting is not valid."; return null; }
        string named = Path.Combine(App.InstallDir, $"rustdesk-host={server},.exe");
        try
        {
            AppsPaths.GuardNoLinks(App.InstallDir);
            string want = App.ReadMarker()?.MainSha256 ?? GitHubReleases.HashFile(App.MainExePath);
            if (!File.Exists(named) || !GitHubReleases.HashFile(named).Equals(want, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(App.MainExePath, named, overwrite: true);
            }
            return named;
        }
        catch (Exception ex)
        {
            error = "Could not prepare RustDesk for the ID server: " + ex.Message;
            return null;
        }
    }

    private string? Launch(string args)
    {
        string? exe = ResolveExe(out string? error);
        if (exe == null) return error;
        return args.Length == 0 ? UserLauncher.Open(exe) : UserLauncher.Start(exe, args);
    }

    /// <summary>This PC's ID when RustDesk stored it in plain text (older versions); null otherwise. Read-only.</summary>
    private static string? ReadOwnId()
    {
        try
        {
            string toml = Path.Combine(ConfigDir, "RustDesk.toml");
            if (!File.Exists(toml)) return null;
            var m = Regex.Match(File.ReadAllText(toml), @"(?m)^\s*id\s*=\s*['""]([A-Za-z0-9_\-]{3,40})['""]");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }
}
