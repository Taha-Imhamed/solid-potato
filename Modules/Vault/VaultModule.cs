using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Vault;

internal sealed class VaultSettings
{
    /// <summary>Lock after this many minutes without using the vault (1 to 240).</summary>
    public int AutoLockMinutes { get; set; } = 5;
    /// <summary>Move the original to the Recycle Bin after it was added and verified.</summary>
    public bool RecycleOriginals { get; set; }
    /// <summary>Process names (without .exe) that need the PIN to start while the vault is locked.</summary>
    public List<string> LockedApps { get; set; } = new();
}

/// <summary>
/// Vault: a PIN-protected store for 2FA codes (TOTP/HOTP), an encrypted private folder, and an app lock.
/// See VaultStore (key wrapping, lockout), OtpStore, FileVault (file format) and AppLockService.
///
/// Cost: nothing polls while the vault is locked and the app-lock list is empty. While unlocked, a 15 s timer checks
/// the idle auto-lock. The page asks for codes once per period. The app lock uses a WMI event (elevated) or a 1 s
/// snapshot only while the list has apps.
/// </summary>
public sealed class VaultModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private VaultSettings _settings = new();
    private VaultStore _store = null!;
    private OtpStore _otp = null!;
    private AppLockService _appLock = null!;
    private DispatcherTimer? _idleTimer;
    private DateTime _lastActivity = DateTime.UtcNow;
    private CancellationTokenSource _session = new();
    private readonly SemaphoreSlim _fileQueue = new(1, 1);
    private (int Passed, int Total, string? Failure) _selfTest;
    private string _filesDir = "";
    private string _sessionRoot = "";
    private string? _sessionDir;
    private bool _light = true;
    private bool _webHooked;
    private volatile bool _disposed;
    private int _busy;

    public string Id => "vault";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = Sanitize(context.GetSettings<VaultSettings>());
        string dir = Path.Combine(context.DataDirectory, "vault");
        _store = new VaultStore(dir);
        _otp = new OtpStore(_store);
        _filesDir = Path.Combine(dir, "files");
        string tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.DataDirectory.ToLowerInvariant())))[..10];
        _sessionRoot = Path.Combine(Path.GetTempPath(), "MKDVault", tag);
        _light = WindowsPrefersLight();

        _appLock = new AppLockService(context.IsElevated, () => _store.IsUnlocked, () => _settings.LockedApps, AskForApp,
            msg => _ctx.Notify("App lock", msg));

        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _idleTimer.Tick += (_, _) => CheckIdle();
        _idleTimer.Start();

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;

        _ctx.RegisterAction("vault.lock", _ =>
        {
            _ctx.OnUi(() => Lock("key"));
            return null;
        });
        _ctx.RegisterAction("vault.copycode", target =>
        {
            if (!_store.IsUnlocked) return "The vault is locked. Unlock it in the dashboard first.";
            if (_otp.Get(target) == null) return "That 2FA account is not in the vault.";
            _ctx.OnUi(() => CopyCode(target, fromKey: true));
            return null;
        });

        Task.Run(() =>
        {
            _selfTest = Totp.SelfTest();
            // Leftover decrypted files from a crash: wipe them.
            try { VaultCrypto.SecureDeleteTree(_sessionRoot); } catch { }
            _appLock.Update();
            PostState();
        });
    }

    private static VaultSettings Sanitize(VaultSettings s)
    {
        s.AutoLockMinutes = Math.Clamp(s.AutoLockMinutes, 1, 240);
        s.LockedApps = (s.LockedApps ?? new())
            .Select(AppLockService.Normalize)
            .Where(n => n.Length is > 0 and <= 80 && !AppLockService.Protected.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToList();
        return s;
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        // Codes refresh and theme changes don't count as use of the vault.
        if (type is not ("codes" or "theme" or "get" or "watch" or "dropFiles")) Touch();
        switch (type)
        {
            case "get":
                PostAll();
                break;
            case "theme":
                _light = ModuleContext.GetString(payload, "theme") != "dark";
                break;
            case "setup":
                Setup(ModuleContext.GetString(payload, "pin"), ModuleContext.GetString(payload, "confirm"));
                break;
            case "unlock":
                _ = UnlockAsync(ModuleContext.GetString(payload, "pin"));
                break;
            case "unlockWindows":
                AfterUnlock(_store.UnlockWithWindows());
                break;
            case "lock":
                Lock("manual");
                break;
            case "changePin":
                _ = ChangePinAsync(ModuleContext.GetString(payload, "old"), ModuleContext.GetString(payload, "new"));
                break;
            case "setWindowsUnlock":
            {
                string? error = _store.SetWindowsUnlock(ModuleContext.GetBool(payload, "on"));
                if (error != null) _ctx.Toast(error, "error");
                else _ctx.Toast(_store.WindowsUnlock ? "You can now unlock the vault with your Windows account." : "Unlock with Windows account is off.", "success");
                PostState();
                break;
            }
            case "saveSettings":
            {
                int minutes = ModuleContext.GetInt(payload, "autoLockMinutes", _settings.AutoLockMinutes);
                _settings.AutoLockMinutes = Math.Clamp(minutes, 1, 240);
                _settings.RecycleOriginals = ModuleContext.GetBool(payload, "recycleOriginals");
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            }
            case "erase":
                if (ModuleContext.GetString(payload, "confirm") != "ERASE") { _ctx.Toast("Type ERASE to confirm.", "error"); break; }
                Lock("erase");
                string? eraseError = _store.EraseAll();
                _ctx.Toast(eraseError ?? "The vault was reset. The old encrypted data was moved aside, not deleted.", eraseError == null ? "success" : "error");
                PostAll();
                break;

            // ----- 2FA -----
            case "codes":
                PostCodes();
                break;
            case "totpAdd":
                AddAccount(payload);
                break;
            case "totpImportQr":
                _ctx.Dispatcher.BeginInvoke(ImportQr);
                break;
            case "totpDelete":
                if (!RequireUnlocked()) break;
                _ctx.Toast(_otp.Remove(ModuleContext.GetString(payload, "id")) ?? "Account removed.", "success");
                PostAccounts();
                break;
            case "copyCode":
                CopyCode(ModuleContext.GetString(payload, "id"), fromKey: false);
                break;

            // ----- Files -----
            case "filesAdd":
                _ctx.Dispatcher.BeginInvoke(PickAndAddFiles);
                break;
            case "dropFiles":
                // Handled in OnWebMessage, which receives the dropped files' paths.
                break;
            case "fileOpen":
                OpenFile(ModuleContext.GetString(payload, "id"));
                break;
            case "fileExport":
            {
                string id = ModuleContext.GetString(payload, "id");
                _ctx.Dispatcher.BeginInvoke(() => ExportFile(id));
                break;
            }
            case "fileDelete":
                DeleteFile(ModuleContext.GetString(payload, "id"));
                break;

            // ----- App lock -----
            case "appAdd":
                AddApp(ModuleContext.GetString(payload, "name"));
                break;
            case "appPick":
                _ctx.Dispatcher.BeginInvoke(PickApp);
                break;
            case "appRemove":
                if (!RequireUnlocked()) break;
                _settings.LockedApps.RemoveAll(a => a.Equals(ModuleContext.GetString(payload, "name"), StringComparison.OrdinalIgnoreCase));
                _ctx.SaveSettings(_settings);
                _appLock.Update();
                PostState();
                break;
        }
    }

    public void OnPageReady()
    {
        HookWebView();
        PostAll();
    }

    private void Touch() => _lastActivity = DateTime.UtcNow;

    private bool RequireUnlocked()
    {
        if (_store.IsUnlocked) return true;
        _ctx.Toast("Unlock the vault first.", "error");
        PostState();
        return false;
    }

    // ================= State =================

    private void PostAll()
    {
        PostState();
        if (_store.IsUnlocked)
        {
            PostAccounts();
            PostCodes();
            PostFiles();
        }
    }

    private void PostState()
    {
        int idleLeft = _store.IsUnlocked
            ? Math.Max(0, (int)(_settings.AutoLockMinutes * 60 - (DateTime.UtcNow - _lastActivity).TotalSeconds))
            : 0;
        _ctx.Post("vault.state", new
        {
            exists = _store.Exists,
            unlocked = _store.IsUnlocked,
            lockoutSeconds = _store.Exists ? _store.LockoutSecondsLeft() : 0,
            failed = _store.Exists ? _store.FailedAttempts : 0,
            windowsUnlock = _store.WindowsUnlock,
            elevated = _ctx.IsElevated,
            settings = _settings,
            appLock = new { mode = _appLock.Mode, error = _appLock.Error, allowed = _appLock.Allowed },
            selfTest = new { passed = _selfTest.Passed, total = _selfTest.Total, failure = _selfTest.Failure },
            qrAvailable = QrDecoder.Available,
            idleLeft,
            busy = _busy > 0
        });
    }

    private void PostAccounts()
    {
        if (!_store.IsUnlocked) return;
        _ctx.Post("vault.accounts", _otp.All().Select(a => new { a.Id, a.Issuer, a.Account, a.Digits, a.Period, a.Type, a.Algorithm, a.Counter }));
    }

    private void PostCodes()
    {
        if (!_store.IsUnlocked) return;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long now = nowMs / 1000;
        _ctx.Post("vault.codes", new
        {
            now = nowMs,
            items = _otp.All().Select(a => a.Type == "hotp"
                ? new { a.Id, code = (string?)null, next = (string?)null, validFrom = 0L, a.Period }
                : new
                {
                    a.Id,
                    code = (string?)Totp.TotpAt(a.Secret, now, a.Digits, a.Period, a.Algorithm),
                    next = (string?)Totp.TotpAt(a.Secret, now + a.Period, a.Digits, a.Period, a.Algorithm),
                    validFrom = Totp.TimeStep(now, a.Period) * a.Period * 1000,
                    a.Period
                })
        });
    }

    private void PostFiles()
    {
        byte[]? key = _store.CopySubKey("files");
        if (key == null) return;
        Task.Run(() =>
        {
            try
            {
                var list = FileVault.List(_filesDir, key);
                _ctx.Post("vault.files", list.Select(f => new { f.Id, f.Name, f.Size, added = DateTime.SpecifyKind(f.Added, DateTimeKind.Utc), f.Readable }));
            }
            catch (Exception ex) { _ctx.Toast("Could not list the private files: " + ex.Message, "error"); }
            finally { CryptographicOperations.ZeroMemory(key); }
        });
    }

    // ================= Unlock / lock =================

    private void Setup(string pin, string confirm)
    {
        if (_store.Exists) { PostState(); return; }
        if (pin != confirm) { _ctx.Post("vault.authError", new { error = "The two PINs don't match." }); return; }
        if (VaultStore.ValidatePin(pin) is { } bad) { _ctx.Post("vault.authError", new { error = bad }); return; }
        Interlocked.Increment(ref _busy);
        PostState();
        Task.Run(() =>
        {
            string? error;
            try { error = _store.Create(pin); }
            catch (Exception ex) { error = "Could not create the vault: " + ex.Message; }
            finally { Interlocked.Decrement(ref _busy); }
            _ctx.OnUi(() => AfterUnlock(error, created: true));
        });
    }

    private async Task UnlockAsync(string pin)
    {
        if (pin.Length == 0) return;
        Interlocked.Increment(ref _busy);
        PostState();
        string? error;
        try { error = await _store.Unlock(pin); }
        catch (Exception ex) { error = ex.Message; }
        finally { Interlocked.Decrement(ref _busy); }
        _ctx.OnUi(() => AfterUnlock(error));
    }

    private void AfterUnlock(string? error, bool created = false)
    {
        if (error != null)
        {
            _ctx.Post("vault.authError", new { error });
            PostState();
            return;
        }
        _session = new CancellationTokenSource();
        Touch();
        string? loadError = _otp.Load();
        if (loadError != null) _ctx.Toast(loadError, "error");
        if (created) _ctx.Toast("Vault created. Don't forget your PIN: it can't be recovered.", "success");
        PostAll();
    }

    private void Lock(string reason)
    {
        _appLock.ResetAllowed();
        if (!_store.IsUnlocked) { PostState(); return; }
        _session.Cancel();
        _store.Lock();
        _otp.Clear();
        string? dir = _sessionDir;
        _sessionDir = null;
        if (dir != null)
        {
            Task.Run(() =>
            {
                int left = VaultCrypto.SecureDeleteTree(dir);
                if (left > 0) _ctx.Notify("Vault locked", $"{left} opened file{(left == 1 ? " is" : "s are")} still in use and could not be wiped yet. Close {(left == 1 ? "it" : "them")}; it will be wiped at the next start.");
            });
        }
        _ctx.Post("vault.locked", new { reason });
        PostState();
    }

    private void CheckIdle()
    {
        if (_disposed || !_store.IsUnlocked) return;
        if (_busy > 0) Touch();
        if ((DateTime.UtcNow - _lastActivity).TotalMinutes >= _settings.AutoLockMinutes) Lock("idle");
        else PostState();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff)
            _ctx.OnUi(() => Lock("windows"));
    }

    private void OnPowerMode(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _ctx.OnUi(() => Lock("sleep"));
    }

    private async Task ChangePinAsync(string oldPin, string newPin)
    {
        if (!RequireUnlocked()) return;
        Interlocked.Increment(ref _busy);
        PostState();
        string? error;
        try { error = await _store.ChangePin(oldPin, newPin); }
        catch (Exception ex) { error = ex.Message; }
        finally { Interlocked.Decrement(ref _busy); }
        _ctx.Toast(error ?? "PIN changed. Your data was re-wrapped with the new PIN.", error == null ? "success" : "error");
        _ctx.Post("vault.pinChanged", new { ok = error == null });
        PostState();
    }

    // ================= 2FA =================

    private void AddAccount(JsonElement payload)
    {
        if (!RequireUnlocked()) return;
        string uri = ModuleContext.GetString(payload, "uri").Trim();
        string? error;
        OtpAccount? account = uri.Length > 0
            ? Totp.ParseUri(uri, out error)
            : Totp.Build(ModuleContext.GetString(payload, "secret"), ModuleContext.GetString(payload, "issuer"),
                ModuleContext.GetString(payload, "account"), ModuleContext.GetString(payload, "algorithm"),
                ModuleContext.GetInt(payload, "digits", 6).ToString(), ModuleContext.GetInt(payload, "period", 30).ToString(),
                ModuleContext.GetString(payload, "type"), ModuleContext.GetInt(payload, "counter", 0).ToString(), out error);
        if (account == null)
        {
            _ctx.Post("vault.addResult", new { ok = false, error });
            return;
        }
        // Optional overrides when a URI has no issuer.
        if (uri.Length > 0 && account.Issuer is "" or "Account" && ModuleContext.GetString(payload, "issuer").Trim() is { Length: > 0 } iss) account.Issuer = iss;
        error = _otp.Add(account);
        _ctx.Post("vault.addResult", new { ok = error == null, error, id = account.Id });
        if (error == null) _ctx.Toast($"Added {(account.Issuer.Length > 0 ? account.Issuer : account.Account)}.", "success");
        PostAccounts();
        PostCodes();
    }

    private void ImportQr()
    {
        if (!RequireUnlocked()) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a QR code image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*"
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string path = dialog.FileName;
        Task.Run(() =>
        {
            string? text = QrDecoder.Decode(path, out string? error);
            _ctx.OnUi(() =>
            {
                if (text == null) { _ctx.Post("vault.addResult", new { ok = false, error }); return; }
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new { uri = text }));
                AddAccount(doc.RootElement.Clone());
            });
        });
    }

    private void CopyCode(string id, bool fromKey)
    {
        if (!_store.IsUnlocked) { if (!fromKey) RequireUnlocked(); return; }
        var a = _otp.Get(id);
        if (a == null) return;
        Touch();
        string code;
        if (a.Type == "hotp")
        {
            code = Totp.Hotp(a.Secret, a.Counter, a.Digits, a.Algorithm);
            a.Counter++;
            _otp.Save();
            PostAccounts();
        }
        else
        {
            code = Totp.TotpAt(a.Secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), a.Digits, a.Period, a.Algorithm);
        }
        if (!SecretClipboard.SetSensitiveText(code, TimeSpan.FromSeconds(30)))
        {
            _ctx.Toast("The clipboard is busy. Try again.", "error");
            return;
        }
        string label = a.Issuer.Length > 0 ? a.Issuer : a.Account;
        if (fromKey) _ctx.Notify("Vault", $"{label} code copied. The clipboard clears in 30 seconds.");
        else _ctx.Toast($"{label} code copied. The clipboard clears in 30 s.", "success");
        if (a.Type == "hotp") _ctx.Post("vault.hotpCode", new { id, code });
    }

    // ================= Files =================

    private void HookWebView()
    {
        if (_webHooked) return;
        try
        {
            if (_ctx.MainWindow.FindName("WebView") is Microsoft.Web.WebView2.Wpf.WebView2 { CoreWebView2: { } core })
            {
                core.WebMessageReceived += OnWebMessage;
                _webHooked = true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Vault drop hook: " + ex.Message);
        }
    }

    /// <summary>Files dropped on the vault page arrive with postMessageWithAdditionalObjects, which carries their real paths.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (ModuleContext.GetString(doc.RootElement, "type") != "vault.dropFiles") return;
            var paths = new List<string>();
            if (e.AdditionalObjects != null)
            {
                foreach (object obj in e.AdditionalObjects)
                {
                    if (obj is CoreWebView2File file && !string.IsNullOrEmpty(file.Path)) paths.Add(file.Path);
                }
            }
            Touch();
            AddFiles(paths);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Vault drop: " + ex.Message);
        }
    }

    private void PickAndAddFiles()
    {
        if (!RequireUnlocked()) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Add files to the vault", Multiselect = true, Filter = "All files|*.*" };
        if (dialog.ShowDialog(_ctx.MainWindow) == true) AddFiles(dialog.FileNames.ToList());
    }

    private void AddFiles(List<string> paths)
    {
        if (!RequireUnlocked()) return;
        var folders = paths.Where(Directory.Exists).ToList();
        if (folders.Count > 0) _ctx.Toast("Folders can't be added yet; add the files inside them.", "error");
        var files = paths.Where(File.Exists).ToList();
        if (files.Count == 0) return;
        var token = _session.Token;
        bool recycle = _settings.RecycleOriginals;
        Interlocked.Increment(ref _busy);
        PostState();
        Task.Run(async () =>
        {
            await _fileQueue.WaitAsync();
            int ok = 0;
            try
            {
                foreach (string path in files)
                {
                    string name = Path.GetFileName(path);
                    byte[]? key = _store.CopySubKey("files");
                    if (key == null || token.IsCancellationRequested) break;
                    try
                    {
                        int lastPct = -1;
                        var progress = new Progress<double>(p =>
                        {
                            int pct = (int)(p * 100);
                            if (pct == lastPct) return;
                            lastPct = pct;
                            _ctx.Post("vault.progress", new { name, pct, done = false });
                        });
                        var added = await Task.Run(() => FileVault.Add(path, _filesDir, key, progress, token), token);
                        ok++;
                        string? recycleError = recycle ? Recycle(path) : null;
                        _ctx.Post("vault.progress", new { name, pct = 100, done = true });
                        if (recycleError != null) _ctx.Toast($"{name} was added, but the original could not be moved to the Recycle Bin: {recycleError}", "error");
                    }
                    catch (OperationCanceledException)
                    {
                        _ctx.Post("vault.progress", new { name, pct = 0, done = true, error = "Cancelled: the vault was locked. The original is untouched." });
                        break;
                    }
                    catch (Exception ex)
                    {
                        _ctx.Post("vault.progress", new { name, pct = 0, done = true, error = ex.Message });
                        _ctx.Toast($"{name} was not added: {ex.Message} The original is untouched.", "error");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(key);
                    }
                }
            }
            finally
            {
                _fileQueue.Release();
                Interlocked.Decrement(ref _busy);
            }
            if (ok > 0) _ctx.Toast(ok == 1 ? "File encrypted and verified." : $"{ok} files encrypted and verified.", "success");
            PostFiles();
            PostState();
        });
    }

    private string FilePath(string id) =>
        id.Length == 32 && id.All(Uri.IsHexDigit) ? Path.Combine(_filesDir, id + ".mkv") : throw new ArgumentException("Bad file id.");

    private void OpenFile(string id)
    {
        if (!RequireUnlocked()) return;
        byte[]? key = _store.CopySubKey("files");
        if (key == null) return;
        var token = _session.Token;
        Task.Run(() =>
        {
            try
            {
                string vaultPath = FilePath(id);
                var meta = FileVault.ReadHeader(vaultPath, key);
                string sessionDir = EnsureSessionDir();
                string dir = Path.Combine(sessionDir, id[..12]);
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, SafeName(meta.Name));
                if (!File.Exists(target)) FileVault.Decrypt(vaultPath, id, key, target, null, 0, 1, token, out _);
                if (token.IsCancellationRequested) return;
                string? error = UserLauncher.Open(target);
                if (error != null) _ctx.Toast("Could not open it: " + error, "error");
                else _ctx.Toast($"Opened {meta.Name}. The decrypted copy is wiped when the vault locks; changes to it are not saved back.", "info");
            }
            catch (Exception ex) { _ctx.Toast("Could not open the file: " + ex.Message, "error"); }
            finally { CryptographicOperations.ZeroMemory(key); }
        });
    }

    private string EnsureSessionDir()
    {
        lock (_fileQueue)
        {
            if (_sessionDir != null && Directory.Exists(_sessionDir)) return _sessionDir;
            Directory.CreateDirectory(_sessionRoot);
            string dir = Path.Combine(_sessionRoot, "s" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant());
            VaultCrypto.CreatePrivateDirectory(dir);
            _sessionDir = dir;
            return dir;
        }
    }

    private static string SafeName(string name)
    {
        name = Path.GetFileName(name);
        foreach (char ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return name.Length == 0 ? "file" : name;
    }

    private void ExportFile(string id)
    {
        if (!RequireUnlocked()) return;
        byte[]? key = _store.CopySubKey("files");
        if (key == null) return;
        string name;
        string vaultPath;
        try
        {
            vaultPath = FilePath(id);
            name = FileVault.ReadHeader(vaultPath, key).Name;
        }
        catch (Exception ex)
        {
            CryptographicOperations.ZeroMemory(key);
            _ctx.Toast("Could not read the file: " + ex.Message, "error");
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export decrypted copy", FileName = SafeName(name), Filter = "All files|*.*" };
        if (dialog.ShowDialog(_ctx.MainWindow) != true)
        {
            CryptographicOperations.ZeroMemory(key);
            return;
        }
        string target = dialog.FileName;
        var token = _session.Token;
        Interlocked.Increment(ref _busy);
        Task.Run(() =>
        {
            try
            {
                int lastPct = -1;
                var progress = new Progress<double>(p =>
                {
                    int pct = (int)(p * 100);
                    if (pct == lastPct) return;
                    lastPct = pct;
                    _ctx.Post("vault.progress", new { name, pct, done = false, export = true });
                });
                FileVault.Decrypt(vaultPath, id, key, target, progress, 0, 1, token, out _);
                _ctx.Post("vault.progress", new { name, pct = 100, done = true, export = true });
                _ctx.Toast($"Exported {name}.", "success");
            }
            catch (Exception ex)
            {
                _ctx.Post("vault.progress", new { name, pct = 0, done = true, export = true, error = ex.Message });
                _ctx.Toast("Export failed: " + ex.Message, "error");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                Interlocked.Decrement(ref _busy);
            }
        });
    }

    private void DeleteFile(string id)
    {
        if (!RequireUnlocked()) return;
        try
        {
            File.Delete(FilePath(id));
            _ctx.Toast("Deleted from the vault.", "success");
        }
        catch (Exception ex) { _ctx.Toast("Could not delete: " + ex.Message, "error"); }
        PostFiles();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static string? Recycle(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };
        int result = SHFileOperation(ref op);
        return result == 0 && !op.fAnyOperationsAborted ? null : $"error {result}";
    }

    // ================= App lock =================

    private void AddApp(string raw)
    {
        if (!RequireUnlocked()) return;
        string name = AppLockService.Normalize(raw);
        if (name.Length == 0) return;
        if (AppLockService.Protected.Contains(name))
        {
            _ctx.Toast($"{name} is part of Windows or this app and can't be locked.", "error");
            return;
        }
        if (!_settings.LockedApps.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            if (_settings.LockedApps.Count >= 50) { _ctx.Toast("Up to 50 apps can be locked.", "error"); return; }
            _settings.LockedApps.Add(name);
            _ctx.SaveSettings(_settings);
        }
        Task.Run(() => { _appLock.Update(); PostState(); });
        PostState();
    }

    private void PickApp()
    {
        if (!RequireUnlocked()) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose an app to lock", Filter = "Programs|*.exe" };
        if (dialog.ShowDialog(_ctx.MainWindow) == true) AddApp(dialog.FileName);
    }

    /// <summary>A locked app started (any thread): show the PIN prompt on the UI thread.</summary>
    private void AskForApp(AppLockService.Pending pending)
    {
        _ctx.OnUi(() =>
        {
            try
            {
                var prompt = new VaultPrompt(pending.Name, pending.Path, _light, pin => _store.VerifyPin(pin), allow =>
                {
                    _appLock.Resolve(pending, allow);
                    if (allow) PostState();
                });
                prompt.Show();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("App lock prompt: " + ex.Message);
                _appLock.Resolve(pending, false);
            }
        });
    }

    // ================= Misc =================

    private static bool WindowsPrefersLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch { return true; }
    }

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerMode;
        _idleTimer?.Stop();
        try
        {
            if (_webHooked && _ctx.MainWindow.FindName("WebView") is Microsoft.Web.WebView2.Wpf.WebView2 { CoreWebView2: { } core })
                core.WebMessageReceived -= OnWebMessage;
        }
        catch { }
        _appLock?.Dispose();
        _session.Cancel();
        _store?.Lock();
        _otp?.Clear();
        if (_sessionDir != null) VaultCrypto.SecureDeleteTree(_sessionDir);
        SecretClipboard.ClearIfStillOurs();
    }
}

/// <summary>Copies secrets so clipboard history tools skip them, and clears them again after a delay.</summary>
internal static class SecretClipboard
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();

    private static uint _ourSeq;
    private static DispatcherTimer? _timer;

    /// <summary>UI thread. Marks the text as excluded from clipboard history and cloud sync.</summary>
    public static bool SetSensitiveText(string text, TimeSpan clearAfter)
    {
        var data = new System.Windows.DataObject();
        data.SetData(System.Windows.DataFormats.UnicodeText, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(data, true);
                _ourSeq = GetClipboardSequenceNumber();
                _timer?.Stop();
                _timer = new DispatcherTimer { Interval = clearAfter };
                _timer.Tick += (_, _) => { _timer?.Stop(); ClearIfStillOurs(); };
                _timer.Start();
                return true;
            }
            catch (COMException) { Thread.Sleep(40); }
            catch { return false; }
        }
        return false;
    }

    /// <summary>Empties the clipboard only if nothing else was copied since our secret.</summary>
    public static void ClearIfStillOurs()
    {
        if (_ourSeq == 0 || GetClipboardSequenceNumber() != _ourSeq) return;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try { EmptyClipboard(); }
                finally { CloseClipboard(); }
                _ourSeq = 0;
                return;
            }
            Thread.Sleep(20);
        }
    }
}
