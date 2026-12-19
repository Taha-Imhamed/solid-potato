using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>
/// Backup &amp; updates: one-file backups of the data folder (.mkbackup), checked restores with an
/// automatic copy first, automatic backups to a folder (for example one that OneDrive syncs), and
/// in-app updates through the existing setup program and latest.json.
/// Page: wwwroot/modules/backup.js. The engine classes next to this file do not depend on the app.
/// </summary>
public sealed class BackupModule : IAppModule
{
    /// <summary>
    /// Test copies only (MKD_DATA_DIR set): the URL of a latest.json on a local test server. It is
    /// ignored in the installed app, and it must point at this PC.
    /// </summary>
    private const string TestManifestVariable = "MKD_TEST_UPDATE_MANIFEST";

    /// <summary>Test copies only: a folder that stands in for the user's OneDrive folder.</summary>
    private const string TestOneDriveVariable = "MKD_TEST_ONEDRIVE";

    private static readonly byte[] PasswordEntropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Backup.v1");
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly string AppVersion = typeof(BackupModule).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private readonly object _sync = new();
    private readonly object _stateFile = new();
    private readonly SemaphoreSlim _operation = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private State _state = new();
    private string _statePath = "";
    private UpdateService _updates = null!;
    private System.Threading.Timer? _timer;
    private bool _testServer;
    private bool _installAllowed;
    private string? _testOneDrive;
    private volatile bool _disposed;

    private string _busy = "";
    private string _updateStatus = "idle";
    private string _updateError = "";
    private double _updateProgress;
    private int _updateBusy;
    private UpdateManifest? _latest;
    private VerifiedSetup? _setup;
    private SyncCandidate? _syncCandidate;
    private string _autoError = "";
    private DateTime _autoRetryAfterUtc = DateTime.MinValue;
    private DateTime _lastSyncScanUtc = DateTime.MinValue;
    private int _lastProgress = -1;

    public string Id => "backup";

    /// <summary>The user's choices (config.json, so they are part of a backup).</summary>
    private sealed class Settings
    {
        /// <summary>Look for a new version after start and once a day.</summary>
        public bool AutoCheck { get; set; } = true;
        /// <summary>"notify" (tell me only) or "download" (download in the background, ask before installing).</summary>
        public string UpdateMode { get; set; } = "notify";
        public bool AutoBackup { get; set; }
        /// <summary>"daily" or "weekly".</summary>
        public string Interval { get; set; } = "weekly";
        /// <summary>How many automatic backups of this PC to keep.</summary>
        public int Keep { get; set; } = 7;
        /// <summary>Folder for automatic backups, for example &lt;OneDrive&gt;\Apps\MultiKey Dashboard.</summary>
        public string Folder { get; set; } = "";
        /// <summary>Keep this PC's newest backup in the folder and tell me when another PC wrote a newer one.</summary>
        public bool Sync { get; set; }
        /// <summary>Automatic backups include the vault's (PIN-encrypted) files.</summary>
        public bool AutoVault { get; set; }
        /// <summary>Optional password for automatic backups, protected with DPAPI ("dpapi:...").</summary>
        public string AutoPassword { get; set; } = "";
    }

    /// <summary>
    /// What this PC did last (backup\state.json). It is kept out of config.json and out of backups, so
    /// that restoring a backup does not bring back another day's "last checked" or another PC's history.
    /// </summary>
    private sealed class State
    {
        public string LastRunVersion { get; set; } = "";
        /// <summary>Show the "What's new" card for this version until it is dismissed.</summary>
        public string WhatsNewVersion { get; set; } = "";
        public string WhatsNewFrom { get; set; } = "";
        public DateTime? LastCheckUtc { get; set; }
        public string LatestVersion { get; set; } = "";
        public string LatestNotes { get; set; } = "";
        public string NotifiedVersion { get; set; } = "";
        public DateTime? LastAutoUtc { get; set; }
        public string LastAutoFile { get; set; } = "";
        public DateTime? LastSyncUtc { get; set; }
        public string LastSyncConfigHash { get; set; } = "";
        public DateTime SyncSeenUtc { get; set; }
        public DateTime SyncNotifiedUtc { get; set; }
        public DateTime? LastRestoreUtc { get; set; }
    }

    // ----- Lifetime -----

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = Sanitize(context.GetSettings<Settings>());
        _statePath = Path.Combine(context.DataDirectory, "backup", "state.json");

        // Test overrides are honoured only in a test copy, never in the installed app.
        string manifestUrl = UpdateService.DefaultManifestUrl;
        if (ModuleHost.IsTestInstance)
        {
            string? url = Environment.GetEnvironmentVariable(TestManifestVariable);
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.IsLoopback)
            {
                manifestUrl = url;
                _testServer = true;
            }
            string? folder = Environment.GetEnvironmentVariable(TestOneDriveVariable);
            if (!string.IsNullOrWhiteSpace(folder)) _testOneDrive = Path.GetFullPath(folder);
        }
        // A test copy never runs a real setup: it would update the installed app.
        _installAllowed = !ModuleHost.IsTestInstance || _testServer;
        string downloads = ModuleHost.IsTestInstance
            ? Path.Combine(context.DataDirectory, "update-temp")
            : Path.Combine(Path.GetTempPath(), "MultiKeyDashboard-update");
        _updates = new UpdateService(manifestUrl, _testServer, downloads);

        context.RegisterAction("backup.now", target =>
        {
            _ = Task.Run(() => BackupNow(fromKey: true));
            return null;
        });
        context.RegisterAction("backup.checkupdates", target =>
        {
            _ctx.ShowDashboard("backup");
            _ = Task.Run(() => CheckUpdatesAsync(manual: true));
            return null;
        });

        _ = Task.Run(LoadState);
        // The first tick looks for a newer backup from another PC; update checks wait until 60 s after start.
        _timer = new System.Threading.Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(45));
    }

    private void LoadState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            string marker = Path.Combine(Path.GetDirectoryName(_statePath)!, BackupCatalog.ExcludeMarker);
            if (!File.Exists(marker)) File.WriteAllText(marker, "This folder holds this PC's backup and update history. It is not part of backups.");

            State state = new();
            if (File.Exists(_statePath))
            {
                try { state = JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), Json) ?? new State(); }
                catch (JsonException) { state = new State(); }
            }

            // "What's new": the version changed since the last run.
            if (state.LastRunVersion.Length > 0 && UpdateService.CompareVersions(state.LastRunVersion, AppVersion) < 0)
            {
                state.WhatsNewFrom = state.LastRunVersion;
                state.WhatsNewVersion = AppVersion;
            }
            state.LastRunVersion = AppVersion;
            if (state.LatestVersion.Length > 0 && UpdateService.CompareVersions(AppVersion, state.LatestVersion) < 0)
            {
                // Known from the last check: show the badge at once; the next check confirms it.
                _updateStatus = "available";
            }
            lock (_sync) _state = state;
            SaveState();
            PostState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void SaveState()
    {
        try
        {
            string json;
            lock (_sync) json = JsonSerializer.Serialize(_state, Json);
            lock (_stateFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
                string temp = _statePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _statePath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void OnPageReady() => PostState();

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
        try { _stop.Cancel(); } catch (ObjectDisposedException) { }
        _updates?.Dispose();
        _setup?.Dispose();
        _setup = null;
    }

    private static Settings Sanitize(Settings s)
    {
        s.UpdateMode = s.UpdateMode == "download" ? "download" : "notify";
        s.Interval = s.Interval == "daily" ? "daily" : "weekly";
        s.Keep = Math.Clamp(s.Keep, 1, 90);
        s.Folder = (s.Folder ?? "").Trim();
        s.AutoPassword ??= "";
        return s;
    }

    // ----- Messages from the page -----

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone();
        switch (type)
        {
            case "get":
                PostState();
                _ = Task.Run(() => ScanSyncFolder(notify: false));
                break;

            case "estimate":
                Estimate(ModuleContext.GetBool(payload, "vault"), ModuleContext.GetBool(payload, "clipboard"));
                break;

            case "create":
                CreateBackup(payload);
                break;

            case "pick":
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Choose a MultiKey Dashboard backup",
                    Filter = "MultiKey backups (*.mkbackup;*.zip)|*.mkbackup;*.zip|All files (*.*)|*.*",
                    CheckFileExists = true
                };
                if (Directory.Exists(_settings.Folder)) dialog.InitialDirectory = _settings.Folder;
                if (dialog.ShowDialog(_ctx.MainWindow) == true) Inspect(dialog.FileName, "");
                break;
            }

            case "inspect":
                Inspect(ModuleContext.GetString(payload, "path"), ModuleContext.GetString(payload, "password"));
                break;

            case "restore":
                Restore(payload);
                break;

            case "deleteCopy":
            {
                string? path = BackupSchedule.ResolveSafetyCopy(_ctx.DataDirectory, ModuleContext.GetString(payload, "name"));
                if (path == null) { _ctx.Toast("That backup is no longer there.", "error"); PostState(); break; }
                try
                {
                    File.Delete(path);
                    _ctx.Toast("Backup deleted.", "success");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _ctx.Toast("Could not delete it: " + ex.Message, "error");
                }
                PostState();
                break;
            }

            case "saveSettings":
                SaveSettingsFromPage(payload);
                break;

            case "setAutoPassword":
            {
                string password = ModuleContext.GetString(payload, "password");
                try
                {
                    _settings.AutoPassword = password.Length == 0 ? "" : Protect(password);
                    _ctx.SaveSettings(_settings);
                    _ctx.Toast(password.Length == 0 ? "Automatic backups are no longer password-protected." : "Automatic backups are now password-protected.", "success");
                }
                catch (CryptographicException ex)
                {
                    _ctx.Toast("Could not store the password: " + ex.Message, "error");
                }
                PostState();
                break;
            }

            case "pickFolder":
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for automatic backups" };
                if (Directory.Exists(_settings.Folder)) dialog.InitialDirectory = _settings.Folder;
                if (dialog.ShowDialog(_ctx.MainWindow) == true) SetFolder(dialog.FolderName);
                break;
            }

            case "useOneDrive":
                UseOneDrive();
                break;

            case "runAuto":
                _ = Task.Run(() => RunScheduled(forced: true));
                break;

            case "now":
                _ = Task.Run(() => BackupNow(fromKey: false));
                break;

            case "dismissSync":
                lock (_sync)
                {
                    if (_syncCandidate != null) _state.SyncSeenUtc = _syncCandidate.CreatedUtc;
                    _syncCandidate = null;
                }
                SaveStateSoon();
                PostState();
                break;

            case "check":
                _ = Task.Run(() => CheckUpdatesAsync(manual: true));
                break;

            case "download":
                _ = Task.Run(() => DownloadUpdateAsync());
                break;

            case "install":
                _ = Task.Run(() => InstallUpdateAsync());
                break;

            case "dismissWhatsNew":
                lock (_sync) _state.WhatsNewVersion = "";
                SaveStateSoon();
                PostState();
                break;

            case "openNotes":
            {
                // Only the project's own GitHub pages are opened.
                string url = ModuleContext.GetString(payload, "url");
                if (!url.StartsWith(UpdateService.RepoUrl + "/", StringComparison.OrdinalIgnoreCase)) url = UpdateService.ReleasesUrl;
                string? error = UserLauncher.Open(url);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "openFolder":
            {
                string folder = ModuleContext.GetString(payload, "which") == "auto" && _settings.Folder.Length > 0
                    ? _settings.Folder
                    : Path.Combine(_ctx.DataDirectory, BackupArchive.BackupsFolder);
                try { Directory.CreateDirectory(folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                string? error = UserLauncher.Open(folder);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
        }
    }

    private void SaveStateSoon() => _ = Task.Run(SaveState);

    private void SaveSettingsFromPage(JsonElement payload)
    {
        var s = _settings;
        if (payload.TryGetProperty("autoCheck", out var v)) s.AutoCheck = v.ValueKind == JsonValueKind.True;
        if (payload.TryGetProperty("updateMode", out v)) s.UpdateMode = v.GetString() ?? "notify";
        if (payload.TryGetProperty("autoBackup", out v)) s.AutoBackup = v.ValueKind == JsonValueKind.True;
        if (payload.TryGetProperty("interval", out v)) s.Interval = v.GetString() ?? "weekly";
        if (payload.TryGetProperty("keep", out v) && v.ValueKind == JsonValueKind.Number) s.Keep = (int)Math.Round(v.GetDouble());
        if (payload.TryGetProperty("sync", out v)) s.Sync = v.ValueKind == JsonValueKind.True;
        if (payload.TryGetProperty("autoVault", out v)) s.AutoVault = v.ValueKind == JsonValueKind.True;
        _settings = Sanitize(s);
        _ctx.SaveSettings(_settings);
        _autoRetryAfterUtc = DateTime.MinValue;
        _autoError = "";
        PostState();
        if (_settings.Sync) _ = Task.Run(() => ScanSyncFolder(notify: false));
    }

    private void SetFolder(string folder)
    {
        _settings.Folder = folder.Trim();
        _ctx.SaveSettings(_settings);
        _autoRetryAfterUtc = DateTime.MinValue;
        _autoError = "";
        PostState();
        _ = Task.Run(() => ScanSyncFolder(notify: false));
    }

    private string? OneDriveRoot() => ModuleHost.IsTestInstance && _testOneDrive != null ? _testOneDrive : BackupSchedule.FindOneDriveFolder();

    private void UseOneDrive()
    {
        if (ModuleHost.IsTestInstance && _testOneDrive == null)
        {
            _ctx.Toast("This is a test copy: it does not write into your real OneDrive folder.", "info");
            return;
        }
        string? root = OneDriveRoot();
        if (root == null)
        {
            _ctx.Toast("OneDrive is not set up on this PC. Choose any folder instead: one that another sync program keeps in step works the same way.", "info");
            return;
        }
        string folder = BackupSchedule.OneDriveAppFolder(root);
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ctx.Toast("Could not create the folder in OneDrive: " + ex.Message, "error");
            return;
        }
        SetFolder(folder);
        _ctx.Toast("Automatic backups go to your OneDrive folder. Your OneDrive app uploads them.", "success");
    }

    // ----- State for the page -----

    private void PostState()
    {
        if (_disposed) return;
        Settings s = _settings;
        string? oneDrive = null;
        try
        {
            string? root = OneDriveRoot();
            if (root != null) oneDrive = BackupSchedule.OneDriveAppFolder(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        object payload;
        lock (_sync)
        {
            string latest = _latest?.Version ?? _state.LatestVersion;
            string notes = _latest?.Notes ?? _state.LatestNotes;
            DateTime? nextAuto = s.AutoBackup && s.Folder.Length > 0
                ? (_state.LastAutoUtc ?? DateTime.UtcNow) + (_state.LastAutoUtc == null ? TimeSpan.Zero : BackupSchedule.IntervalOf(s.Interval))
                : null;
            payload = new
            {
                version = AppVersion,
                elevated = _ctx.IsElevated,
                test = ModuleHost.IsTestInstance,
                installAllowed = _installAllowed,
                busy = _busy,
                dataFolder = _ctx.DataDirectory,
                settings = new
                {
                    s.AutoCheck,
                    s.UpdateMode,
                    s.AutoBackup,
                    s.Interval,
                    s.Keep,
                    s.Folder,
                    s.Sync,
                    s.AutoVault,
                    hasAutoPassword = s.AutoPassword.Length > 0
                },
                oneDrive = new { found = oneDrive != null, folder = oneDrive ?? "", selected = oneDrive != null && SamePath(oneDrive, s.Folder) },
                update = new
                {
                    status = _updateStatus,
                    latest,
                    notes = notes.Length > 0 ? notes : (latest.Length > 0 ? UpdateService.NotesUrl(latest) : UpdateService.ReleasesUrl),
                    releases = UpdateService.ReleasesUrl,
                    checkedUtc = _state.LastCheckUtc,
                    error = _updateError,
                    progress = _updateProgress,
                    downloaded = _setup != null,
                    signature = _setup == null ? "" : _setup.Signature.State.ToString().ToLowerInvariant(),
                    signer = _setup?.Signature.Signer ?? ""
                },
                whatsNew = _state.WhatsNewVersion.Length == 0 ? null : new
                {
                    version = _state.WhatsNewVersion,
                    from = _state.WhatsNewFrom,
                    notes = UpdateService.NotesUrl(_state.WhatsNewVersion)
                },
                sync = _syncCandidate == null ? null : new
                {
                    path = _syncCandidate.Path,
                    name = _syncCandidate.Name,
                    createdUtc = _syncCandidate.CreatedUtc,
                    appVersion = _syncCandidate.AppVersion
                },
                auto = new
                {
                    lastUtc = _state.LastAutoUtc,
                    lastFile = _state.LastAutoFile,
                    lastSyncUtc = _state.LastSyncUtc,
                    nextUtc = nextAuto,
                    error = _autoError
                },
                copies = BackupSchedule.ListSafetyCopies(_ctx.DataDirectory)
                    .Select(c => new { c.Name, c.Path, c.Kind, c.Size, c.ModifiedUtc }).ToList()
            };
        }
        _ctx.Post("backup.state", payload);
    }

    private static bool SamePath(string a, string b) =>
        b.Length > 0 && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void PostProgress(string operation, double value)
    {
        int percent = (int)Math.Round(value * 100);
        if (percent == _lastProgress) return;
        _lastProgress = percent;
        _ctx.Post("backup.progress", new { operation, percent });
    }

    /// <summary>Runs one backup or restore job at a time on a background thread.</summary>
    private void Run(string name, Action<CancellationToken> work)
    {
        _ = Task.Run(() =>
        {
            if (_disposed) return;
            if (!_operation.Wait(0))
            {
                _ctx.Toast("Another backup or restore is still running. Try again in a moment.", "info");
                return;
            }
            try
            {
                _busy = name;
                _lastProgress = -1;
                PostState();
                work(_stop.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _ctx.Toast(ex.Message, "error");
            }
            finally
            {
                _busy = "";
                _operation.Release();
                PostState();
            }
        });
    }

    // ----- Backup -----

    private static object CategoryRows(IEnumerable<CatalogFile> files) => files
        .GroupBy(f => f.Category)
        .OrderBy(g => BackupCatalog.OrderOf(g.Key)).ThenBy(g => BackupCatalog.LabelOf(g.Key), StringComparer.OrdinalIgnoreCase)
        .Select(g => new { id = g.Key, label = BackupCatalog.LabelOf(g.Key), files = g.Count(), bytes = g.Sum(f => f.Size) })
        .ToList();

    /// <summary>What a backup would hold, shown before the user saves it.</summary>
    private void Estimate(bool vault, bool clipboard)
    {
        string dataDir = _ctx.DataDirectory;
        _ = Task.Run(() =>
        {
            try
            {
                List<CatalogFile> all = BackupCatalog.Scan(dataDir, includeVault: true, includeClipboard: true);
                List<CatalogFile> files = all.Where(f => (vault || f.Category != BackupCatalog.Vault) && (clipboard || f.Category != BackupCatalog.Clipboard)).ToList();
                List<ProtectedNote> notes = BackupCatalog.FindProtected(files);
                _ctx.Post("backup.estimate", new
                {
                    vault,
                    clipboard,
                    files = files.Count,
                    bytes = files.Sum(f => f.Size),
                    categories = CategoryRows(files),
                    vaultFiles = all.Count(f => f.Category == BackupCatalog.Vault),
                    vaultBytes = all.Where(f => f.Category == BackupCatalog.Vault).Sum(f => f.Size),
                    clipboardFiles = all.Count(f => f.Category == BackupCatalog.Clipboard),
                    clipboardBytes = all.Where(f => f.Category == BackupCatalog.Clipboard).Sum(f => f.Size),
                    protectedValues = notes.Sum(n => n.Count),
                    protectedNotes = notes.Select(n => new { n.File, n.Where, n.Count }).ToList()
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ctx.Toast("Could not read the data folder: " + ex.Message, "error");
            }
        });
    }

    private void CreateBackup(JsonElement payload)
    {
        bool vault = ModuleContext.GetBool(payload, "vault");
        bool clipboard = ModuleContext.GetBool(payload, "clipboard");
        string password = ModuleContext.GetString(payload, "password");
        string path = ModuleContext.GetString(payload, "path");
        if (path.Length == 0)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the backup",
                Filter = "MultiKey backup (*.mkbackup)|*.mkbackup",
                DefaultExt = BackupArchive.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                FileName = BackupSchedule.ManualName(DateTime.Now)
            };
            if (Directory.Exists(_settings.Folder)) dialog.InitialDirectory = _settings.Folder;
            if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
            path = dialog.FileName;
        }

        string dataDir = _ctx.DataDirectory;
        Run("backup", cancel =>
        {
            try
            {
                var options = new BackupOptions { IncludeVault = vault, IncludeClipboard = clipboard, Password = password.Length > 0 ? password : null, Kind = "manual" };
                BackupManifest manifest = BackupArchive.Create(dataDir, path, options, AppVersion, ConfigStore.CurrentSchema, p => PostProgress("backup", p), cancel);
                _ctx.Post("backup.created", new
                {
                    ok = true,
                    path,
                    size = new FileInfo(path).Length,
                    files = manifest.Files.Count,
                    skipped = manifest.Skipped,
                    encrypted = options.Password != null,
                    protectedValues = manifest.Protected.Sum(n => n.Count)
                });
            }
            catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException)
            {
                _ctx.Post("backup.created", new { ok = false, path, error = ex.Message });
            }
        });
    }

    /// <summary>"Back up now" from a macro key or the palette: no dialog, into the chosen folder or &lt;data&gt;\backups.</summary>
    private void BackupNow(bool fromKey)
    {
        Settings s = _settings;
        string dataDir = _ctx.DataDirectory;
        string folder = s.Folder.Length > 0 ? s.Folder : Path.Combine(dataDir, BackupArchive.BackupsFolder);
        if (!_operation.Wait(0))
        {
            _ctx.Toast("Another backup or restore is still running.", "info");
            return;
        }
        try
        {
            _busy = "backup";
            PostState();
            string path = Path.Combine(folder, BackupSchedule.ManualName(DateTime.Now));
            var options = new BackupOptions { IncludeVault = s.AutoVault, Password = AutoPasswordOrNull(s), Kind = "manual" };
            BackupManifest manifest = BackupArchive.Create(dataDir, path, options, AppVersion, ConfigStore.CurrentSchema, null, _stop.Token);
            _ctx.Post("backup.created", new
            {
                ok = true,
                path,
                size = new FileInfo(path).Length,
                files = manifest.Files.Count,
                skipped = manifest.Skipped,
                encrypted = options.Password != null,
                protectedValues = manifest.Protected.Sum(n => n.Count)
            });
            _ctx.Toast("Backup saved to " + path, "success");
            if (fromKey) _ctx.Notify("MultiKey Dashboard", "Backup saved: " + Path.GetFileName(path));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            _ctx.Toast("The backup failed: " + ex.Message, "error");
            if (fromKey) _ctx.Notify("MultiKey Dashboard", "The backup failed: " + ex.Message);
        }
        finally
        {
            _busy = "";
            _operation.Release();
            PostState();
        }
    }

    private static string Protect(string password) =>
        "dpapi:" + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), PasswordEntropy, DataProtectionScope.CurrentUser));

    /// <summary>The password for automatic backups, or null when none is set. Throws when it cannot be read on this PC.</summary>
    private static string? AutoPasswordOrNull(Settings s)
    {
        if (s.AutoPassword.Length == 0) return null;
        try
        {
            if (!s.AutoPassword.StartsWith("dpapi:", StringComparison.Ordinal)) throw new CryptographicException();
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.AutoPassword[6..]), PasswordEntropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new BackupException("failed", "The password for automatic backups was saved on another PC and cannot be read here. Enter it again in Backup & updates.");
        }
    }

    // ----- Restore -----

    private void Inspect(string path, string password)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string dataDir = _ctx.DataDirectory;
        Run("inspect", cancel =>
        {
            try
            {
                using OpenedBackup backup = BackupArchive.Open(path, password, ConfigStore.CurrentSchema, dataDir, cancel);
                List<CategoryChange> changes = BackupArchive.Preview(backup, dataDir, null, cancel);
                BackupManifest m = backup.Manifest;
                bool? samePc = m.Machine.Length == 0 ? null : m.Machine == BackupArchive.MachineId;
                _ctx.Post("backup.inspected", new
                {
                    ok = true,
                    path,
                    name = Path.GetFileName(path),
                    size = backup.FileSize,
                    encrypted = backup.Encrypted,
                    legacy = backup.Legacy,
                    ignored = backup.Ignored,
                    created = m.Created,
                    appVersion = m.AppVersion,
                    schema = m.Schema,
                    kind = m.Kind,
                    samePc,
                    includesVault = m.Files.Any(f => f.Category == BackupCatalog.Vault),
                    includesClipboard = m.Files.Any(f => f.Category == BackupCatalog.Clipboard),
                    files = m.Files.Count,
                    bytes = m.TotalBytes,
                    protectedValues = m.Protected.Sum(n => n.Count),
                    protectedNotes = m.Protected.Select(n => new { n.File, n.Where, n.Count }).ToList(),
                    categories = changes
                });
            }
            catch (BackupException ex)
            {
                BackupHint? hint = ex.Code is "password-needed" or "wrong-password" ? BackupArchive.ReadHint(path) : null;
                _ctx.Post("backup.inspected", new
                {
                    ok = false,
                    path,
                    name = Path.GetFileName(path),
                    code = ex.Code,
                    error = ex.Message,
                    needPassword = ex.Code is "password-needed" or "wrong-password",
                    created = hint?.Created ?? "",
                    appVersion = hint?.AppVersion ?? ""
                });
            }
        });
    }

    private void Restore(JsonElement payload)
    {
        string path = ModuleContext.GetString(payload, "path");
        string password = ModuleContext.GetString(payload, "password");
        List<string>? categories = null;
        if (payload.TryGetProperty("categories", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            categories = list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList();
        }
        if (path.Length == 0) return;
        if (categories != null && categories.Count == 0)
        {
            _ctx.Toast("Tick at least one part to restore.", "info");
            return;
        }

        string dataDir = _ctx.DataDirectory;
        Run("restore", cancel =>
        {
            try
            {
                RestoreResult result;
                DateTime createdUtc = DateTime.MinValue;
                using (OpenedBackup backup = BackupArchive.Open(path, password, ConfigStore.CurrentSchema, dataDir, cancel))
                {
                    _ = DateTime.TryParse(backup.Manifest.Created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out createdUtc);
                    result = BackupArchive.Restore(backup, dataDir, categories, AppVersion, ConfigStore.CurrentSchema, p => PostProgress("restore", p), cancel);
                }

                lock (_sync)
                {
                    _state.LastRestoreUtc = DateTime.UtcNow;
                    if (_syncCandidate != null && SamePath(_syncCandidate.Path, path))
                    {
                        _state.SyncSeenUtc = _syncCandidate.CreatedUtc;
                        _syncCandidate = null;
                    }
                }
                SaveState();
                if (result.ConfigRestored) _ctx.Dispatcher.Invoke(AdoptRestoredConfig);

                _ctx.Post("backup.restored", new
                {
                    ok = true,
                    path,
                    written = result.Written,
                    removed = result.Removed,
                    unchanged = result.Unchanged,
                    preBackup = result.PreBackup ?? "",
                    preBackupName = result.PreBackup == null ? "" : Path.GetFileName(result.PreBackup),
                    restartNeeded = result.Written + result.Removed > 0
                });
            }
            catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException)
            {
                _ctx.Post("backup.restored", new { ok = false, path, code = (ex as BackupException)?.Code ?? "failed", error = ex.Message });
            }
        });
    }

    /// <summary>
    /// After config.json was restored: the running app still holds the old settings in memory and would
    /// write them back with its next save. This copies the restored file into the live settings object, so
    /// a save before the restart keeps the restored settings. Modules read their settings at start, so the
    /// app still needs a restart to use them.
    /// </summary>
    private void AdoptRestoredConfig()
    {
        try
        {
            string json = File.ReadAllText(Path.Combine(_ctx.DataDirectory, "config.json"));
            AppConfig? restored = JsonSerializer.Deserialize<AppConfig>(json, Json);
            if (restored == null) return;
            AppConfig live = _ctx.Config;
            foreach (var property in typeof(AppConfig).GetProperties())
            {
                if (property.CanRead && property.CanWrite) property.SetValue(live, property.GetValue(restored));
            }
            _settings = Sanitize(_ctx.GetSettings<Settings>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The restored file stays on disk; the restart reads it.
        }
    }

    // ----- Automatic backups and the sync folder -----

    private async Task TickAsync()
    {
        if (_disposed) return;
        try
        {
            Settings s = _settings;
            DateTime now = DateTime.UtcNow;

            if (now - _lastSyncScanUtc >= TimeSpan.FromMinutes(30))
            {
                _lastSyncScanUtc = now;
                ScanSyncFolder(notify: true);
            }

            DateTime? lastCheck;
            lock (_sync) lastCheck = _state.LastCheckUtc;
            if (s.AutoCheck && _uptime.Elapsed >= TimeSpan.FromSeconds(60) && (lastCheck == null || now - lastCheck.Value >= TimeSpan.FromHours(24) || lastCheck.Value > now.AddDays(1)))
            {
                await CheckUpdatesAsync(manual: false).ConfigureAwait(false);
            }

            if (s.Folder.Length == 0 || now < _autoRetryAfterUtc) return;
            DateTime? lastAuto, lastSync;
            string lastSyncHash;
            lock (_sync)
            {
                lastAuto = _state.LastAutoUtc;
                lastSync = _state.LastSyncUtc;
                lastSyncHash = _state.LastSyncConfigHash;
            }
            if (s.AutoBackup && BackupSchedule.IsDue(lastAuto, s.Interval, now))
            {
                RunScheduled(forced: false);
            }
            else if (s.Sync && BackupSchedule.IsDue(lastSync, "daily", now) && BackupArchive.ConfigHashOf(_ctx.DataDirectory) != lastSyncHash)
            {
                // Sync without a schedule: once a day, and only when the settings changed.
                RunScheduled(forced: false, syncOnly: true);
            }
        }
        catch (Exception)
        {
            // A timer must never throw.
        }
    }

    /// <summary>Writes an automatic backup (and this PC's sync backup) into the chosen folder.</summary>
    private void RunScheduled(bool forced, bool syncOnly = false)
    {
        Settings s = _settings;
        if (s.Folder.Length == 0)
        {
            if (forced) _ctx.Toast("Choose a folder for automatic backups first.", "info");
            return;
        }
        if (!_operation.Wait(0))
        {
            if (forced) _ctx.Toast("Another backup or restore is still running.", "info");
            return;
        }
        string dataDir = _ctx.DataDirectory;
        try
        {
            _busy = "auto";
            PostState();
            var options = new BackupOptions { IncludeVault = s.AutoVault, Password = AutoPasswordOrNull(s) };
            string configHash = BackupArchive.ConfigHashOf(dataDir);
            string written;
            if (syncOnly)
            {
                written = BackupSchedule.WriteSync(dataDir, s.Folder, options, AppVersion, ConfigStore.CurrentSchema, null, _stop.Token);
            }
            else
            {
                written = BackupSchedule.RunAuto(dataDir, s.Folder, options, s.Keep, AppVersion, ConfigStore.CurrentSchema, DateTime.Now, null, _stop.Token);
                if (s.Sync)
                {
                    // The same file under this PC's fixed sync name, swapped in whole.
                    string syncPath = Path.Combine(s.Folder, BackupSchedule.SyncName(BackupArchive.MachineId));
                    string temp = syncPath + ".part";
                    File.Copy(written, temp, overwrite: true);
                    File.Move(temp, syncPath, overwrite: true);
                }
            }

            lock (_sync)
            {
                if (!syncOnly)
                {
                    _state.LastAutoUtc = DateTime.UtcNow;
                    _state.LastAutoFile = written;
                }
                if (s.Sync)
                {
                    _state.LastSyncUtc = DateTime.UtcNow;
                    _state.LastSyncConfigHash = configHash;
                }
            }
            _autoError = "";
            SaveState();
            if (forced) _ctx.Toast("Backup saved to " + written, "success");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            // Try again in an hour, and say so once.
            bool first = _autoError.Length == 0;
            _autoError = ex.Message;
            _autoRetryAfterUtc = DateTime.UtcNow.AddHours(1);
            if (forced) _ctx.Toast("The automatic backup failed: " + ex.Message, "error");
            else if (first) _ctx.Notify("MultiKey Dashboard", "The automatic backup failed: " + ex.Message);
        }
        finally
        {
            _busy = "";
            _operation.Release();
            PostState();
        }
    }

    /// <summary>
    /// Looks in the sync folder for a newer backup from another PC. It only tells the user: nothing is
    /// ever restored without "Review and restore" and the confirmation after it.
    /// </summary>
    private void ScanSyncFolder(bool notify)
    {
        try
        {
            Settings s = _settings;
            SyncCandidate? candidate = null;
            if (s.Sync && s.Folder.Length > 0)
            {
                DateTime seen;
                lock (_sync) seen = _state.SyncSeenUtc;
                candidate = BackupSchedule.FindNewerFromOtherPc(s.Folder, BackupArchive.MachineId, seen);
                // The same settings as here: nothing to review.
                if (candidate != null && candidate.ConfigHash.Length > 0 && candidate.ConfigHash == BackupArchive.ConfigHashOf(_ctx.DataDirectory)) candidate = null;
            }

            bool tell = false;
            bool changed;
            lock (_sync)
            {
                changed = _syncCandidate?.Path != candidate?.Path || _syncCandidate?.CreatedUtc != candidate?.CreatedUtc;
                _syncCandidate = candidate;
                if (candidate != null && notify && _state.SyncNotifiedUtc != candidate.CreatedUtc)
                {
                    _state.SyncNotifiedUtc = candidate.CreatedUtc;
                    tell = true;
                }
            }
            if (tell)
            {
                SaveState();
                _ctx.Notify("MultiKey Dashboard", "Newer settings from another PC are in your backup folder. Open Backup & updates to review and restore them.");
            }
            if (changed || tell) PostState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ----- Updates -----

    private void SetUpdate(string status, string error = "")
    {
        _updateStatus = status;
        _updateError = error;
        PostState();
    }

    /// <summary>Reads latest.json and compares it with the running version.</summary>
    private async Task CheckUpdatesAsync(bool manual)
    {
        if (_disposed || Interlocked.CompareExchange(ref _updateBusy, 1, 0) != 0) return;
        string before = _updateStatus;
        try
        {
            SetUpdate("checking");
            UpdateManifest manifest = await _updates.FetchManifestAsync(_stop.Token).ConfigureAwait(false);
            bool newer = UpdateService.CompareVersions(AppVersion, manifest.Version) < 0;
            bool tell;
            lock (_sync)
            {
                _latest = manifest;
                _state.LastCheckUtc = DateTime.UtcNow;
                _state.LatestVersion = manifest.Version;
                _state.LatestNotes = manifest.Notes;
                tell = newer && _state.NotifiedVersion != manifest.Version;
                if (tell) _state.NotifiedVersion = manifest.Version;
            }
            SaveState();

            if (!newer)
            {
                DropSetup();
                SetUpdate("uptodate");
                return;
            }

            bool ready = _setup != null && _setup.Manifest.Sha256 == manifest.Sha256 && File.Exists(_setup.Path);
            if (!ready) DropSetup();
            SetUpdate(ready ? "ready" : "available");
            if (tell)
            {
                _ctx.Notify("Update available", $"MultiKey Dashboard {manifest.Version} is available. Open Backup & updates to install it.");
            }

            // "Download in the background, ask before installing": never installs by itself.
            if (!ready && _settings.UpdateMode == "download")
            {
                if (await DownloadCoreAsync(manifest).ConfigureAwait(false))
                {
                    _ctx.Notify("Update ready", $"MultiKey Dashboard {manifest.Version} is downloaded and checked. Open Backup & updates to install it.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (UpdateException ex)
        {
            // A failed background check keeps what was known and stays quiet.
            if (!manual && before is "available" or "ready" or "uptodate") SetUpdate(before);
            else SetUpdate("error", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            SetUpdate("error", "Could not check for updates: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _updateBusy, 0);
        }
    }

    private void DropSetup()
    {
        VerifiedSetup? old = Interlocked.Exchange(ref _setup, null);
        if (old == null) return;
        old.Dispose();
        BackupArchive.TryDelete(old.Path);
    }

    /// <summary>Downloads and checks the setup. Returns false (with the error shown) when it was refused.</summary>
    private async Task<bool> DownloadCoreAsync(UpdateManifest manifest)
    {
        try
        {
            DropSetup();
            _updateProgress = 0;
            SetUpdate("downloading");
            int last = -1;
            VerifiedSetup setup = await _updates.DownloadAsync(manifest, (done, total) =>
            {
                int percent = total > 0 ? (int)(done * 100 / total) : 0;
                if (percent == last) return;
                last = percent;
                _updateProgress = percent;
                _ctx.Post("backup.updateProgress", new { percent, done, total });
            }, _stop.Token).ConfigureAwait(false);
            _setup = setup;
            SetUpdate("ready");
            return true;
        }
        catch (UpdateException ex)
        {
            SetUpdate("error", ex.Message);
            return false;
        }
    }

    private async Task DownloadUpdateAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _updateBusy, 1, 0) != 0) return;
        try
        {
            UpdateManifest manifest = _latest ?? await _updates.FetchManifestAsync(_stop.Token).ConfigureAwait(false);
            lock (_sync) _latest = manifest;
            if (UpdateService.CompareVersions(AppVersion, manifest.Version) >= 0) { SetUpdate("uptodate"); return; }
            await DownloadCoreAsync(manifest).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (UpdateException ex)
        {
            SetUpdate("error", ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _updateBusy, 0);
        }
    }

    /// <summary>
    /// "Update now", only ever after a click: reads latest.json again, downloads the setup if needed,
    /// checks SHA-256 and signature, and starts the setup. The setup closes and reopens the app.
    /// </summary>
    private async Task InstallUpdateAsync()
    {
        if (_disposed) return;
        if (!_installAllowed)
        {
            SetUpdate("error", "This is a test copy of MultiKey Dashboard. It does not install updates; use the installed app.");
            return;
        }
        if (Interlocked.CompareExchange(ref _updateBusy, 1, 0) != 0) return;
        try
        {
            SetUpdate("checking");
            UpdateManifest manifest = await _updates.FetchManifestAsync(_stop.Token).ConfigureAwait(false);
            lock (_sync) _latest = manifest;
            if (UpdateService.CompareVersions(AppVersion, manifest.Version) >= 0)
            {
                DropSetup();
                SetUpdate("uptodate");
                return;
            }

            VerifiedSetup? setup = _setup;
            if (setup == null || setup.Manifest.Sha256 != manifest.Sha256 || !File.Exists(setup.Path))
            {
                if (!await DownloadCoreAsync(manifest).ConfigureAwait(false)) return;
                setup = _setup;
            }
            if (setup == null) return;

            SetUpdate("installing");
            UpdateService.Launch(setup, _ctx.IsElevated);
            _ctx.Toast("The update is installing. MultiKey Dashboard closes and opens again by itself.", "info");

            // The setup normally closes this app within seconds. If it is still here, it was cancelled.
            _ = Task.Delay(TimeSpan.FromMinutes(3), _stop.Token).ContinueWith(_ =>
            {
                if (!_disposed && _updateStatus == "installing") SetUpdate(_setup != null ? "ready" : "available");
            }, TaskScheduler.Default);
        }
        catch (OperationCanceledException)
        {
        }
        catch (UpdateException ex)
        {
            SetUpdate(ex.Code == "cancelled" && _setup != null ? "ready" : "error", ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _updateBusy, 0);
        }
    }
}
