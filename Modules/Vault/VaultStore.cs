using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>vault.json: how the vault key is wrapped. Contains no secret in clear.</summary>
internal sealed class VaultHeader
{
    public int Version { get; set; } = 1;
    public string Kdf { get; set; } = "pbkdf2-sha256";
    public int Iterations { get; set; } = VaultCrypto.DefaultIterations;
    public string Salt { get; set; } = "";
    /// <summary>AES-GCM(KEK = PBKDF2(PIN), vault key), AAD "mkd-vault/v1/pin-wrap".</summary>
    public string PinWrap { get; set; } = "";
    /// <summary>Optional DPAPI (CurrentUser) copy of the vault key, only when "unlock with Windows account" is on.</summary>
    public string? DpapiWrap { get; set; }
    public DateTime Created { get; set; }
}

/// <summary>lockout.json: wrong-PIN counter and backoff. Kept apart from the header so the header is rarely rewritten.</summary>
internal sealed class VaultLockout
{
    public int Failed { get; set; }
    public DateTime? LockedUntil { get; set; }
}

/// <summary>
/// The vault key and its wrapping. A random 256-bit vault key encrypts everything; it is wrapped with a key derived from
/// the PIN (PBKDF2-HMAC-SHA256, 600k iterations, random salt) and optionally with DPAPI. While unlocked the key is held
/// in a byte array that is wiped on lock. PIN attempts are serialised and rate limited with a persistent backoff.
/// </summary>
internal sealed class VaultStore
{
    private static readonly byte[] PinWrapAad = VaultCrypto.Aad("mkd-vault/v1/pin-wrap");
    private static readonly byte[] DpapiEntropy = VaultCrypto.Aad("MultiKeyDashboard.Vault.v1");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    /// <summary>Wrong PINs allowed before the backoff starts.</summary>
    public const int FreeAttempts = 5;

    private readonly object _keyLock = new();
    private readonly SemaphoreSlim _attempt = new(1, 1);
    private readonly string _headerPath;
    private readonly string _lockoutPath;
    private VaultHeader? _header;
    private byte[]? _key;

    public VaultStore(string vaultDirectory)
    {
        Directory = vaultDirectory;
        _headerPath = Path.Combine(vaultDirectory, "vault.json");
        _lockoutPath = Path.Combine(vaultDirectory, "lockout.json");
        LoadHeader();
    }

    public string Directory { get; }
    public bool Exists => _header != null;
    public bool WindowsUnlock => _header?.DpapiWrap != null;

    public bool IsUnlocked
    {
        get { lock (_keyLock) return _key != null; }
    }

    private void LoadHeader()
    {
        try
        {
            if (!File.Exists(_headerPath)) return;
            var header = JsonSerializer.Deserialize<VaultHeader>(File.ReadAllText(_headerPath), Json);
            if (header != null && header.PinWrap.Length > 0 && header.Salt.Length > 0) _header = header;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Vault header: " + ex.Message);
        }
    }

    /// <summary>Runs <paramref name="use"/> with a copy of a sub-key while unlocked. Returns false if locked.</summary>
    public bool WithSubKey(string purpose, Action<byte[]> use)
    {
        byte[] sub;
        lock (_keyLock)
        {
            if (_key == null) return false;
            sub = VaultCrypto.SubKey(_key, purpose);
        }
        try { use(sub); }
        finally { CryptographicOperations.ZeroMemory(sub); }
        return true;
    }

    public byte[]? CopySubKey(string purpose)
    {
        lock (_keyLock) return _key == null ? null : VaultCrypto.SubKey(_key, purpose);
    }

    // ---------- Create / unlock / lock ----------

    public static string? ValidatePin(string pin) =>
        pin.Length < 6 ? "Use at least 6 characters." : pin.Length > 256 ? "That is too long." : null;

    /// <summary>First use: makes a random vault key and wraps it with the PIN. Leaves the vault unlocked.</summary>
    public string? Create(string pin)
    {
        if (Exists) return "A vault already exists.";
        if (ValidatePin(pin) is { } bad) return bad;
        System.IO.Directory.CreateDirectory(Directory);
        byte[] key = VaultCrypto.Random(VaultCrypto.KeySize);
        byte[] salt = VaultCrypto.Random(VaultCrypto.SaltSize);
        byte[] kek = VaultCrypto.DeriveKek(pin, salt, VaultCrypto.DefaultIterations);
        try
        {
            var header = new VaultHeader
            {
                Salt = Convert.ToBase64String(salt),
                Iterations = VaultCrypto.DefaultIterations,
                PinWrap = Convert.ToBase64String(VaultCrypto.Seal(kek, key, PinWrapAad)),
                Created = DateTime.UtcNow
            };
            VaultCrypto.WriteAtomic(_headerPath, JsonSerializer.SerializeToUtf8Bytes(header, Json));
            _header = header;
            lock (_keyLock) _key = key;
            SaveLockout(new VaultLockout());
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Seconds left in the wrong-PIN backoff (0 when PIN entry is allowed).</summary>
    public int LockoutSecondsLeft()
    {
        var l = LoadLockout();
        if (l.LockedUntil is not { } until) return 0;
        double s = (until - DateTime.UtcNow).TotalSeconds;
        // A clock moved backwards by more than an hour can't extend the lockout forever.
        return s <= 0 ? 0 : (int)Math.Ceiling(Math.Min(s, 3600));
    }

    public int FailedAttempts => LoadLockout().Failed;

    /// <summary>Checks a PIN. On success returns the unwrapped key (caller owns and wipes it). Counts failures.</summary>
    private async Task<(byte[]? Key, string? Error)> TryPin(string pin)
    {
        if (_header == null) return (null, "No vault yet.");
        await _attempt.WaitAsync().ConfigureAwait(false);
        try
        {
            int wait = LockoutSecondsLeft();
            if (wait > 0) return (null, $"Too many wrong attempts. Try again in {FormatWait(wait)}.");
            var header = _header;
            byte[] result = await Task.Run(() =>
            {
                byte[] kek = VaultCrypto.DeriveKek(pin, Convert.FromBase64String(header.Salt), header.Iterations);
                try { return VaultCrypto.Open(kek, Convert.FromBase64String(header.PinWrap), PinWrapAad); }
                catch (CryptographicException) { return Array.Empty<byte>(); }
                finally { CryptographicOperations.ZeroMemory(kek); }
            }).ConfigureAwait(false);

            if (result.Length == VaultCrypto.KeySize)
            {
                SaveLockout(new VaultLockout());
                return (result, null);
            }

            var l = LoadLockout();
            l.Failed++;
            int over = l.Failed - FreeAttempts;
            if (over >= 0)
            {
                // 30 s, 60 s, 2 min, 4 min ... capped at one hour.
                double seconds = Math.Min(3600, 30 * Math.Pow(2, Math.Min(over, 10)));
                l.LockedUntil = DateTime.UtcNow.AddSeconds(seconds);
            }
            SaveLockout(l);
            string msg = over >= 0
                ? $"Wrong PIN. Locked for {FormatWait(LockoutSecondsLeft())}."
                : $"Wrong PIN. {FreeAttempts - l.Failed} attempt{(FreeAttempts - l.Failed == 1 ? "" : "s")} left before a delay.";
            return (null, msg);
        }
        finally
        {
            _attempt.Release();
        }
    }

    public async Task<string?> Unlock(string pin)
    {
        var (key, error) = await TryPin(pin).ConfigureAwait(false);
        if (key == null) return error;
        lock (_keyLock)
        {
            if (_key != null) CryptographicOperations.ZeroMemory(_key);
            _key = key;
        }
        return null;
    }

    /// <summary>Checks the PIN without unlocking (app-lock prompt). Counts towards the lockout like any attempt.</summary>
    public async Task<string?> VerifyPin(string pin)
    {
        var (key, error) = await TryPin(pin).ConfigureAwait(false);
        if (key != null) CryptographicOperations.ZeroMemory(key);
        return error;
    }

    public string? UnlockWithWindows()
    {
        if (_header?.DpapiWrap is not { } wrap) return "Unlock with your Windows account is off.";
        try
        {
            byte[] key = ProtectedData.Unprotect(Convert.FromBase64String(wrap), DpapiEntropy, DataProtectionScope.CurrentUser);
            if (key.Length != VaultCrypto.KeySize) return "The Windows unlock key is damaged. Use your PIN.";
            lock (_keyLock)
            {
                if (_key != null) CryptographicOperations.ZeroMemory(_key);
                _key = key;
            }
            return null;
        }
        catch (CryptographicException)
        {
            return "Windows could not unlock the vault (different user or profile). Use your PIN.";
        }
    }

    public void Lock()
    {
        lock (_keyLock)
        {
            if (_key != null) CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
    }

    // ---------- Changing how the key is wrapped ----------

    /// <summary>Re-wraps the same vault key under a new PIN (new salt). The data files are not touched.</summary>
    public async Task<string?> ChangePin(string oldPin, string newPin)
    {
        if (ValidatePin(newPin) is { } bad) return bad;
        var (key, error) = await TryPin(oldPin).ConfigureAwait(false);
        if (key == null) return error;
        try
        {
            byte[] salt = VaultCrypto.Random(VaultCrypto.SaltSize);
            byte[] kek = await Task.Run(() => VaultCrypto.DeriveKek(newPin, salt, VaultCrypto.DefaultIterations)).ConfigureAwait(false);
            try
            {
                var header = CloneHeader();
                header.Salt = Convert.ToBase64String(salt);
                header.Iterations = VaultCrypto.DefaultIterations;
                header.PinWrap = Convert.ToBase64String(VaultCrypto.Seal(kek, key, PinWrapAad));
                // Verify the new wrap opens before replacing the old one.
                byte[] check = VaultCrypto.Open(kek, Convert.FromBase64String(header.PinWrap), PinWrapAad);
                bool same = CryptographicOperations.FixedTimeEquals(check, key);
                CryptographicOperations.ZeroMemory(check);
                if (!same) return "Could not verify the new PIN. Nothing was changed.";
                SaveHeader(header);
                return null;
            }
            finally { CryptographicOperations.ZeroMemory(kek); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public string? SetWindowsUnlock(bool on)
    {
        if (_header == null) return "No vault yet.";
        var header = CloneHeader();
        if (on)
        {
            byte[]? key;
            lock (_keyLock) key = _key == null ? null : (byte[])_key.Clone();
            if (key == null) return "Unlock the vault first.";
            try { header.DpapiWrap = Convert.ToBase64String(ProtectedData.Protect(key, DpapiEntropy, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        else
        {
            header.DpapiWrap = null;
        }
        SaveHeader(header);
        return null;
    }

    private VaultHeader CloneHeader() => JsonSerializer.Deserialize<VaultHeader>(JsonSerializer.Serialize(_header, Json), Json)!;

    private void SaveHeader(VaultHeader header)
    {
        VaultCrypto.WriteAtomic(_headerPath, JsonSerializer.SerializeToUtf8Bytes(header, Json));
        _header = header;
    }

    /// <summary>Forgot PIN: moves the whole vault folder aside (still encrypted) so a new vault can be made.</summary>
    public string? EraseAll()
    {
        Lock();
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                string aside = Directory.TrimEnd('\\') + ".erased-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                System.IO.Directory.Move(Directory, aside);
            }
            _header = null;
            return null;
        }
        catch (Exception ex)
        {
            return "Could not reset the vault: " + ex.Message;
        }
    }

    // ---------- Lockout file ----------

    private VaultLockout LoadLockout()
    {
        try
        {
            if (File.Exists(_lockoutPath)) return JsonSerializer.Deserialize<VaultLockout>(File.ReadAllText(_lockoutPath), Json) ?? new();
        }
        catch { }
        return new VaultLockout();
    }

    private void SaveLockout(VaultLockout l)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            VaultCrypto.WriteAtomic(_lockoutPath, JsonSerializer.SerializeToUtf8Bytes(l, Json));
        }
        catch { }
    }

    public static string FormatWait(int seconds) =>
        seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{(seconds + 59) / 60} min" : "1 hour";
}
