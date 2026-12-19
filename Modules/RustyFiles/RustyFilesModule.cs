using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>Settings of the RustyFiles tab (config.json, "rustyfiles").</summary>
public sealed class RustyFilesSettings
{
    /// <summary>Offer pre-releases (upstream's -beta tags) as updates.</summary>
    public bool Beta { get; set; }

    /// <summary>Folders opened from the Launcher tab go to RustyFiles (read by other modules through RustyFilesHub).</summary>
    public bool UseForLauncher { get; set; }

    /// <summary>Folders opened from the Files tab go to RustyFiles.</summary>
    public bool UseForFiles { get; set; }

    /// <summary>What we installed: "release" or "source", and from which tag.</summary>
    public string InstalledKind { get; set; } = "";
    public string InstalledTag { get; set; } = "";
    public string InstalledSha256 { get; set; } = "";
    public string InstalledSignature { get; set; } = "";
}

/// <summary>
/// The RustyFiles tab: installs, updates and starts RustyFiles (gelenmedya/rustyfiles, MIT), the official portable build from its
/// GitHub releases or a build from its source, opens folders in it, and offers the author's add-ons.
/// </summary>
public sealed class RustyFilesModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private RustyFilesSettings _settings = new();
    private readonly RustyFilesSourceBuild _build = new();
    private readonly object _jobLock = new();

    private RustyRelease? _latest;
    private string _checkError = "";
    private bool _checking;
    private DateTime _lastCheck = DateTime.MinValue;

    // Install/update job.
    private string _job = "idle"; // idle, downloading, verifying, installing, done, error
    private double _jobProgress;
    private string _jobMessage = "";
    private CancellationTokenSource? _jobCts;

    // Add-ons.
    private List<RustyFilesAddons.Addon>? _addons;
    private string _addonsError = "";
    private readonly Dictionary<string, (string state, double progress, string message)> _addonJobs = new();

    private RustyFilesSourceBuild.Toolchain? _tools;
    private bool _visible;
    private System.Threading.Timer? _poll;
    private bool _wasRunning;

    public string Id => "rustyfiles";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = _ctx.GetSettings<RustyFilesSettings>();
        RustyFilesHub.Configure(_settings.UseForLauncher, _settings.UseForFiles);

        _ctx.RegisterAction("rustyfiles.open", target =>
        {
            // Keyboard thread: resolve and start off it.
            _ = Task.Run(() =>
            {
                string? path = RustyFilesApp.ResolveTarget(target);
                string? error = RustyFilesApp.LaunchExe == null
                    ? (string.IsNullOrEmpty(path) ? "RustyFiles is not installed." : UserLauncher.Open(path))
                    : RustyFilesApp.Open(path);
                if (error != null) _ctx.Toast("RustyFiles: " + error, "error");
            });
            return null;
        });
        _ctx.RegisterAction("rustyfiles.command", target =>
        {
            string flag = target switch
            {
                "new-window" => "--new-window",
                "quick-search" => "--quick-search",
                "downloads" => "--downloads",
                _ => ""
            };
            if (flag.Length == 0) return "Unknown RustyFiles command.";
            _ = Task.Run(() =>
            {
                string? error = RustyFilesApp.StartWithFlag(flag);
                if (error != null) _ctx.Toast("RustyFiles: " + error, "error");
            });
            return null;
        });

        _build.Changed += PostState;
        _build.Lines += lines => _ctx.Post("rustyfiles.buildLog", new { lines });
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
            case "check":
                _ = CheckAsync(force: true);
                break;
            case "places":
                _ = Task.Run(PostPlaces);
                break;
            case "install":
                StartInstall();
                break;
            case "cancel":
                _jobCts?.Cancel();
                break;
            case "uninstall":
                Uninstall(ModuleContext.GetBool(payload, "keepData"));
                break;
            case "open":
                OpenTarget(ModuleContext.GetString(payload, "target"));
                break;
            case "command":
                // Upstream's real flags only (crates/rf-app/src/lib.rs main()).
                string flag = ModuleContext.GetString(payload, "flag") switch
                {
                    "new-window" => "--new-window",
                    "quick-search" => "--quick-search",
                    _ => ""
                };
                if (flag.Length > 0) _ = Task.Run(() => Report(RustyFilesApp.StartWithFlag(flag)));
                break;
            case "close":
                _ = Task.Run(() =>
                {
                    int forced = RustyFilesApp.CloseManaged();
                    _ctx.Toast(forced > 0 ? $"RustyFiles closed ({forced} process(es) ended)." : "RustyFiles closed.", "success");
                    PostState();
                });
                break;
            case "openFolder":
                if (Directory.Exists(RustyFilesApp.InstallDir)) Report(UserLauncher.Open(RustyFilesApp.InstallDir));
                break;
            case "openUrl":
                OpenUrl(ModuleContext.GetString(payload, "url"));
                break;
            case "setBeta":
                _settings.Beta = ModuleContext.GetBool(payload, "on");
                Save();
                _ = CheckAsync(force: true);
                break;
            case "setUse":
                string key = ModuleContext.GetString(payload, "key");
                bool on = ModuleContext.GetBool(payload, "on");
                if (key == RustyFilesHub.SourceLauncher) _settings.UseForLauncher = on;
                else if (key == RustyFilesHub.SourceFiles) _settings.UseForFiles = on;
                Save();
                RustyFilesHub.Configure(_settings.UseForLauncher, _settings.UseForFiles);
                PostState();
                break;
            case "theme":
                bool apply = ModuleContext.GetBool(payload, "on");
                string? err = RustyFilesData.ApplyTheme(apply);
                if (err != null) _ctx.Toast(err, "error");
                else _ctx.Toast(apply
                    ? (IsRunning() ? "MultiKey theme set. Restart RustyFiles to see it." : "MultiKey theme set for RustyFiles.")
                    : "RustyFiles uses its own colours again.", "success");
                PostState();
                break;
            case "tools":
                _ = Task.Run(() => { _tools = RustyFilesSourceBuild.Detect(); PostState(); });
                break;
            case "buildStart":
                StartBuild();
                break;
            case "buildCancel":
                _build.Cancel();
                break;
            case "buildInstall":
                InstallBuild();
                break;
            case "addons":
                _ = LoadAddonsAsync();
                break;
            case "addonInstall":
                _ = InstallAddonAsync(ModuleContext.GetString(payload, "id"));
                break;
            case "addonUninstall":
                UninstallAddon(ModuleContext.GetString(payload, "id"));
                break;
            case "addonOpen":
                OpenAddon(ModuleContext.GetString(payload, "id"));
                break;
        }
    }

    // ---------- State ----------

    private bool IsRunning() => RustyFilesApp.ManagedInstalled ? RustyFilesApp.IsRunning(RustyFilesApp.InstallDir) : RustyFilesApp.IsSystemRunning();

    private void PostState()
    {
        try
        {
            bool managed = RustyFilesApp.ManagedInstalled;
            string version = managed ? RustyFilesApp.ReadVersion(RustyFilesApp.ManagedAppExe) : "";
            bool system = RustyFilesApp.SystemInstalled;
            string systemVersion = system ? RustyFilesApp.ReadVersion(RustyFilesApp.SystemExe) : "";
            bool running = IsRunning();
            _wasRunning = running;
            string kind = managed ? (File.Exists(Path.Combine(RustyFilesApp.InstallDir, "Update.exe")) ? "release" : "source") : "";
            bool updateAvailable = managed && kind == "release" && _latest != null && version.Length > 0
                && RustyFilesApp.CompareVersions(_latest.Version, version) > 0;
            var tools = _tools;
            _ctx.Post("rustyfiles.state", new
            {
                elevated = _ctx.IsElevated,
                testInstance = ModuleHost.IsTestInstance,
                installed = managed,
                version,
                kind,
                installDir = RustyFilesApp.InstallDir,
                running,
                system = new { found = system, version = systemVersion, path = system ? RustyFilesApp.SystemExe : "" },
                canLaunch = RustyFilesApp.LaunchExe != null,
                latest = _latest == null ? null : new
                {
                    tag = _latest.Tag,
                    version = _latest.Version,
                    prerelease = _latest.Prerelease,
                    published = _latest.Published,
                    url = _latest.HtmlUrl,
                    asset = _latest.AssetName,
                    size = _latest.Size,
                    sha256 = _latest.Sha256
                },
                checking = _checking,
                checkError = _checkError,
                updateAvailable,
                job = new { state = _job, progress = _jobProgress, message = _jobMessage },
                verified = new { tag = _settings.InstalledTag, sha256 = _settings.InstalledSha256, signature = _settings.InstalledSignature },
                beta = _settings.Beta,
                useForLauncher = _settings.UseForLauncher,
                useForFiles = _settings.UseForFiles,
                theme = new { installed = RustyFilesData.ThemeInstalled, selected = RustyFilesData.ThemeSelected(), available = RustyFilesApp.SettingsDir != null },
                tools = tools == null ? null : new
                {
                    cargo = tools.Cargo,
                    cargoPath = tools.CargoPath,
                    cargoVersion = tools.CargoVersion,
                    rustcVersion = tools.RustcVersion,
                    git = tools.Git,
                    msvc = tools.Msvc
                },
                build = new
                {
                    state = _build.State,
                    progress = _build.Progress,
                    tag = _build.Tag,
                    error = _build.Error,
                    log = _build.LogTail(200)
                },
                addons = AddonsPayload(),
                addonsError = _addonsError
            });
        }
        catch (Exception ex)
        {
            _ctx.Toast("RustyFiles: " + ex.Message, "error");
        }
    }

    private void PostPlaces()
    {
        try
        {
            var pinned = RustyFilesData.Pinned();
            _ctx.Post("rustyfiles.places", new
            {
                known = RustyFilesData.KnownPlaces(),
                drives = RustyFilesData.Drives(),
                pinned = (pinned ?? new List<string>()).Select(p => new { path = p, name = RustyFilesData.DisplayName(p) }),
                pinnedDefault = pinned == null,
                recent = RustyFilesData.RecentFolders(10),
                canLaunch = RustyFilesApp.LaunchExe != null
            });
        }
        catch (Exception ex)
        {
            _ctx.Toast("RustyFiles: " + ex.Message, "error");
        }
    }

    private void SetVisible(bool on)
    {
        _visible = on;
        if (on)
        {
            PostState();
            _ = Task.Run(PostPlaces);
            if (DateTime.UtcNow - _lastCheck > TimeSpan.FromMinutes(30)) _ = CheckAsync(force: false);
            if (_tools == null) _ = Task.Run(() => { _tools = RustyFilesSourceBuild.Detect(); PostState(); });
            if (_addons == null) _ = LoadAddonsAsync();
            // Only while the tab is shown: notice RustyFiles starting or closing.
            _poll ??= new System.Threading.Timer(_ =>
            {
                try
                {
                    if (!_visible) return;
                    if (IsRunning() != _wasRunning) PostState();
                }
                catch
                {
                    // Never throw from a timer.
                }
            }, null, 3000, 3000);
        }
        else
        {
            _poll?.Dispose();
            _poll = null;
        }
    }

    private void Save() => _ctx.SaveSettings(_settings);

    private void Report(string? error)
    {
        if (error != null) _ctx.Toast("RustyFiles: " + error, "error");
    }

    // ---------- Update check ----------

    private async Task CheckAsync(bool force)
    {
        if (_checking || (!force && DateTime.UtcNow - _lastCheck < TimeSpan.FromMinutes(30))) return;
        _checking = true;
        _checkError = "";
        PostState();
        try
        {
            _latest = await RustyFilesInstaller.GetLatestAsync(_settings.Beta, CancellationToken.None);
            _lastCheck = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _checkError = "Could not check for updates: " + ex.Message;
        }
        finally
        {
            _checking = false;
            PostState();
        }
    }

    // ---------- Install / update / uninstall ----------

    private void SetJob(string state, double progress, string message)
    {
        _job = state;
        _jobProgress = progress;
        _jobMessage = message;
        PostState();
    }

    private void StartInstall()
    {
        lock (_jobLock)
        {
            if (_job is "downloading" or "verifying" or "installing") return;
            _job = "downloading";
        }
        _jobCts = new CancellationTokenSource();
        var ct = _jobCts.Token;
        _ = Task.Run(async () =>
        {
            string work = Path.Combine(RustyFilesApp.AppsRoot, "rustyfiles.download");
            try
            {
                SetJob("downloading", 0, "Looking up the latest release");
                var release = _latest ?? await RustyFilesInstaller.GetLatestAsync(_settings.Beta, ct);
                if (release.Sha256.Length != 64) throw new InvalidOperationException("GitHub lists no SHA-256 digest for this release asset. Not installed.");
                Directory.CreateDirectory(work);
                string zip = Path.Combine(work, release.AssetName);
                SetJob("downloading", 0, $"Downloading {release.AssetName} ({release.Tag})");
                var lastPost = DateTime.MinValue;
                string sha = await RustyFilesInstaller.DownloadAsync(release.DownloadUrl, zip, release.Size + 1024, p =>
                {
                    _jobProgress = p;
                    if (DateTime.UtcNow - lastPost > TimeSpan.FromMilliseconds(400))
                    {
                        lastPost = DateTime.UtcNow;
                        PostState();
                    }
                }, ct);

                SetJob("verifying", 1, "Checking the SHA-256 against GitHub's digest");
                if (!sha.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"SHA-256 mismatch (got {sha[..12]}…, GitHub lists {release.Sha256[..12]}…). Not installed.");
                }
                string staged = Path.Combine(work, "staged");
                SetJob("verifying", 1, "Unpacking");
                RustyFilesInstaller.Extract(zip, staged);
                RustyFilesInstaller.CheckLayout(staged);
                SetJob("verifying", 1, "Checking code signatures");
                var signatures = RustyFilesInstaller.CheckSignatures(staged);

                if (RustyFilesApp.IsRunning(RustyFilesApp.InstallDir))
                {
                    throw new InvalidOperationException("RustyFiles is running. Close it, then install again.");
                }
                SetJob("installing", 1, "Installing");
                RustyFilesInstaller.SwapIn(staged);
                File.WriteAllText(RustyFilesApp.ManagedMarker, JsonSerializer.Serialize(new
                {
                    source = RustyFilesApp.RepoUrl,
                    tag = release.Tag,
                    asset = release.AssetName,
                    sha256 = sha,
                    signature = signatures.Summary,
                    installedAt = DateTime.UtcNow
                }));
                _settings.InstalledKind = "release";
                _settings.InstalledTag = release.Tag;
                _settings.InstalledSha256 = sha;
                _settings.InstalledSignature = signatures.Summary;
                _ctx.OnUi(Save);
                SetJob("done", 1, $"RustyFiles {release.Version} installed. SHA-256 verified. {signatures.Summary}.");
                _ctx.Toast($"RustyFiles {release.Version} installed.", "success");
                _ = Task.Run(PostPlaces);
            }
            catch (OperationCanceledException)
            {
                SetJob("error", 0, "Cancelled.");
            }
            catch (Exception ex)
            {
                SetJob("error", 0, ex.Message);
            }
            finally
            {
                try { RustyFilesApp.GuardNoLinks(work); if (Directory.Exists(work)) Directory.Delete(work, recursive: true); } catch { }
            }
        });
    }

    private void Uninstall(bool keepData)
    {
        if (_job is "downloading" or "verifying" or "installing") return;
        _ = Task.Run(() =>
        {
            try
            {
                var registrations = RustyFilesInstaller.RegistrationsInto(RustyFilesApp.InstallDir);
                if (registrations.Count > 0)
                {
                    // Removing the files now would break Windows (folders, dialogs). RustyFiles' own switches undo these.
                    SetJob("error", 0, "Not removed: " + string.Join("; ", registrations)
                        + ". Turn these off in RustyFiles › Settings first, then uninstall here.");
                    return;
                }
                if (RustyFilesApp.IsRunning(RustyFilesApp.InstallDir)) RustyFilesApp.CloseManaged();
                RustyFilesInstaller.Uninstall(keepData);
                _settings.InstalledKind = _settings.InstalledTag = _settings.InstalledSha256 = _settings.InstalledSignature = "";
                _ctx.OnUi(Save);
                SetJob("idle", 0, "");
                _ctx.Toast(keepData ? "RustyFiles removed. Its settings were kept." : "RustyFiles and its settings were removed.", "success");
                PostPlaces();
            }
            catch (Exception ex)
            {
                SetJob("error", 0, "Uninstall failed: " + ex.Message);
            }
        });
    }

    // ---------- Opening ----------

    private void OpenTarget(string target)
    {
        _ = Task.Run(() =>
        {
            string? path = RustyFilesApp.ResolveTarget(target);
            if (!string.IsNullOrEmpty(path) && !Directory.Exists(path))
            {
                _ctx.Toast("Folder not found: " + path, "error");
                return;
            }
            Report(RustyFilesApp.Open(path));
            Thread.Sleep(1500);
            PostState();
        });
    }

    private static readonly string[] UrlPrefixes =
    {
        "https://github.com/gelenmedya/", "https://rustup.rs", "https://rustyfiles.com", "https://visualstudio.microsoft.com/"
    };

    private void OpenUrl(string url)
    {
        if (UrlPrefixes.Any(p => url.StartsWith(p, StringComparison.Ordinal))) Report(UserLauncher.Open(url));
    }

    // ---------- Build from source ----------

    private void StartBuild()
    {
        if (_build.Busy) return;
        var tools = _tools ?? RustyFilesSourceBuild.Detect();
        _tools = tools;
        if (!tools.Cargo)
        {
            _ctx.Toast("Install Rust (rustup) first.", "error");
            PostState();
            return;
        }
        string tag = _latest?.Tag ?? _settings.InstalledTag;
        if (tag.Length == 0)
        {
            _ctx.Toast("Check for the latest release first.", "error");
            return;
        }
        _build.Start(tag, tools);
    }

    private void InstallBuild()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (RustyFilesApp.IsRunning(RustyFilesApp.InstallDir)) throw new InvalidOperationException("Close RustyFiles first.");
                string tag = _build.InstallBuilt();
                _settings.InstalledKind = "source";
                _settings.InstalledTag = tag;
                _settings.InstalledSha256 = "";
                _settings.InstalledSignature = "Built on this PC from the source of " + tag;
                _ctx.OnUi(Save);
                _ctx.Toast($"RustyFiles built from {tag} is installed.", "success");
                PostState();
            }
            catch (Exception ex)
            {
                _ctx.Toast("RustyFiles: " + ex.Message, "error");
            }
        });
    }

    // ---------- Add-ons ----------

    private object AddonsPayload()
    {
        var list = _addons ?? new List<RustyFilesAddons.Addon>();
        return list.Select(a =>
        {
            var inst = RustyFilesAddons.GetInstalled(a.Id);
            (string state, double progress, string message) job;
            lock (_addonJobs) job = _addonJobs.TryGetValue(a.Id, out var j) ? j : ("idle", 0, "");
            return new
            {
                id = a.Id,
                name = a.Name,
                version = a.Version,
                summary = a.Summary,
                source = a.Source,
                experimental = a.Experimental,
                size = a.Size,
                installedVersion = inst?.Version ?? "",
                update = inst != null && RustyFilesApp.CompareVersions(a.Version, inst.Version) > 0,
                windowed = a.Id != "hyperdownload",
                job = new { state = job.state, progress = job.progress, message = job.message }
            };
        }).ToList();
    }

    private async Task LoadAddonsAsync()
    {
        try
        {
            _addons = await RustyFilesAddons.FetchManifestAsync(CancellationToken.None);
            _addonsError = "";
        }
        catch (Exception ex)
        {
            _addonsError = "Could not load the add-on list: " + ex.Message;
        }
        PostState();
    }

    private void SetAddonJob(string id, string state, double progress, string message)
    {
        lock (_addonJobs) _addonJobs[id] = (state, progress, message);
    }

    private async Task InstallAddonAsync(string id)
    {
        var addon = _addons?.FirstOrDefault(a => a.Id == id);
        if (addon == null) return;
        lock (_addonJobs)
        {
            if (_addonJobs.TryGetValue(id, out var j) && j.state == "downloading") return;
        }
        var path = RustyFilesAddons.ProgramPath(id);
        if (path != null && RustyFilesApp.IsRunning(Path.GetDirectoryName(path)!))
        {
            _ctx.Toast($"Close {addon.Name} first.", "error");
            return;
        }
        SetAddonJob(id, "downloading", 0, "");
        PostState();
        try
        {
            var last = DateTime.MinValue;
            string summary = await Task.Run(() => RustyFilesAddons.InstallAsync(addon, p =>
            {
                SetAddonJob(id, "downloading", p, "");
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(400))
                {
                    last = DateTime.UtcNow;
                    PostState();
                }
            }, CancellationToken.None));
            SetAddonJob(id, "done", 1, "SHA-256 verified. " + summary + ".");
            _ctx.Toast($"{addon.Name} {addon.Version} installed.", "success");
        }
        catch (Exception ex)
        {
            SetAddonJob(id, "error", 0, ex.Message);
        }
        PostState();
    }

    private void UninstallAddon(string id)
    {
        if (!RustyFilesAddons.IsAllowed(id)) return;
        try
        {
            RustyFilesAddons.Uninstall(id);
            SetAddonJob(id, "idle", 0, "");
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not remove the add-on (close it first): " + ex.Message, "error");
        }
        PostState();
    }

    private void OpenAddon(string id)
    {
        if (id == "hyperdownload")
        {
            // HyperDownload has no window of its own: its downloads page is in RustyFiles (upstream --downloads).
            Report(RustyFilesApp.StartWithFlag("--downloads"));
            return;
        }
        string? exe = RustyFilesAddons.ProgramPath(id);
        Report(exe == null ? "The add-on is not installed." : UserLauncher.Open(exe));
    }

    public void Dispose()
    {
        _poll?.Dispose();
        _jobCts?.Cancel();
        _build.Cancel();
    }
}
