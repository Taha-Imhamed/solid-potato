using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>A signed-in phone that reached the remote through the internet tunnel (stored as a hash only).</summary>
public sealed class RemoteSessionRecord
{
    /// <summary>SHA-256 (hex) of the cookie value. The cookie itself is never stored.</summary>
    public string Hash { get; set; } = "";
    /// <summary>Short public id for the PC view (revoke one session).</summary>
    public string Id { get; set; } = "";
    public DateTime Created { get; set; }
    public DateTime Expires { get; set; }
    public DateTime LastSeen { get; set; }
    public string Ip { get; set; } = "";
    public string UserAgent { get; set; } = "";
}

/// <summary>Outcome of a PIN attempt.</summary>
public sealed record PinResult(bool Ok, string? Cookie, string? Error, int RetryAfterSeconds);

/// <summary>
/// PIN hashing (PBKDF2-SHA256), remote sessions (random 256-bit cookies, 30 days, revocable) and
/// PIN attempt limits (per client IP and across all IPs, with lockouts). Thread safe.
/// </summary>
internal sealed class RemoteAuth
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);
    private const int MaxSessions = 20;
    private const int Iterations = 210_000;

    // Per IP: 5 wrong PINs within 15 minutes lock that IP for 15 minutes.
    private const int MaxFailuresPerIp = 5;
    // All IPs together: 10 wrong PINs within 15 minutes lock PIN entry for everyone for 15 minutes.
    private const int MaxFailuresGlobal = 10;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    private readonly object _lock = new();
    private readonly Dictionary<string, RemoteSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Count, DateTime Since, DateTime LockedUntil)> _ipFailures = new();
    private readonly Queue<DateTime> _globalFailures = new();
    private DateTime _globalLockedUntil = DateTime.MinValue;
    private readonly SemaphoreSlim _hashing = new(2, 2);
    private volatile string _pinHash = "";

    /// <summary>Raised (any thread) when sessions change: true = added/removed (save now), false = only "last seen" moved.</summary>
    public event Action<bool>? SessionsChanged;

    /// <summary>Raised (any thread) when PIN entry got locked: (message).</summary>
    public event Action<string>? LockedOut;

    public bool HasPin => _pinHash.Length > 0;

    public void Load(string pinHash, IEnumerable<RemoteSessionRecord> sessions)
    {
        _pinHash = pinHash ?? "";
        lock (_lock)
        {
            _sessions.Clear();
            foreach (var s in sessions)
            {
                if (s.Hash.Length == 64 && s.Expires > DateTime.UtcNow) _sessions[s.Hash] = s;
            }
        }
    }

    public List<RemoteSessionRecord> Snapshot()
    {
        lock (_lock)
        {
            return _sessions.Values.Select(s => new RemoteSessionRecord
            {
                Hash = s.Hash, Id = s.Id, Created = s.Created, Expires = s.Expires, LastSeen = s.LastSeen, Ip = s.Ip, UserAgent = s.UserAgent
            }).OrderByDescending(s => s.LastSeen).ToList();
        }
    }

    // ---------- PIN ----------

    /// <summary>Checks a new PIN: 6 to 12 digits, not trivially guessable. Returns an error or null.</summary>
    public static string? ValidateNewPin(string pin)
    {
        if (pin.Length is < 6 or > 12 || !pin.All(char.IsAsciiDigit)) return "Use 6 to 12 digits.";
        if (pin.Distinct().Count() == 1) return "Don't use the same digit for the whole PIN.";
        bool up = true, down = true;
        for (int i = 1; i < pin.Length; i++)
        {
            if (pin[i] - pin[i - 1] != 1) up = false;
            if (pin[i - 1] - pin[i] != 1) down = false;
        }
        if (up || down) return "Don't use a simple sequence like 123456.";
        return null;
    }

    public static string HashPin(string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"v1${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool VerifyPin(string pin, string stored)
    {
        try
        {
            string[] parts = stored.Split('$');
            if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out int iterations) || iterations < 10_000) return false;
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sets the PIN hash (empty to clear) and signs every remote phone out.</summary>
    public void SetPinHash(string hash)
    {
        _pinHash = hash ?? "";
        RevokeAll();
    }

    public string PinHash => _pinHash;

    /// <summary>Seconds until PIN entry is possible again for this client (0 = now).</summary>
    public int RetryAfter(string clientKey)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            double wait = 0;
            if (_globalLockedUntil > now) wait = (_globalLockedUntil - now).TotalSeconds;
            if (_ipFailures.TryGetValue(clientKey, out var f) && f.LockedUntil > now) wait = Math.Max(wait, (f.LockedUntil - now).TotalSeconds);
            return (int)Math.Ceiling(wait);
        }
    }

    public async Task<PinResult> TryPinAsync(IPAddress ip, string pin, string userAgent)
    {
        string key = ip.ToString();
        string stored = _pinHash;
        if (stored.Length == 0) return new PinResult(false, null, "No PIN is set on the PC.", 0);

        int wait = RetryAfter(key);
        if (wait > 0) return new PinResult(false, null, $"Too many wrong PINs. Try again in {Math.Max(1, (wait + 59) / 60)} min.", wait);

        if (pin.Length is < 6 or > 12 || !pin.All(char.IsAsciiDigit))
        {
            return Fail(key);
        }

        // PBKDF2 is deliberately slow: at most two checks at a time.
        if (!await _hashing.WaitAsync(TimeSpan.FromSeconds(3))) return new PinResult(false, null, "Busy. Try again.", 3);
        bool ok;
        try
        {
            ok = await Task.Run(() => VerifyPin(pin, stored));
        }
        finally
        {
            _hashing.Release();
        }
        if (!ok) return Fail(key);

        string cookie = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var now = DateTime.UtcNow;
        var record = new RemoteSessionRecord
        {
            Hash = HashCookie(cookie),
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            Created = now,
            Expires = now + SessionLifetime,
            LastSeen = now,
            Ip = key,
            UserAgent = userAgent.Length > 300 ? userAgent[..300] : userAgent
        };
        lock (_lock)
        {
            _ipFailures.Remove(key);
            PruneExpired(now);
            while (_sessions.Count >= MaxSessions)
            {
                var oldest = _sessions.Values.OrderBy(s => s.LastSeen).First();
                _sessions.Remove(oldest.Hash);
            }
            _sessions[record.Hash] = record;
        }
        SessionsChanged?.Invoke(true);
        return new PinResult(true, cookie, null, 0);
    }

    private PinResult Fail(string key)
    {
        string? lockMessage = null;
        int retry = 0;
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var f = _ipFailures.TryGetValue(key, out var existing) && now - existing.Since < FailureWindow
                ? existing
                : (Count: 0, Since: now, LockedUntil: DateTime.MinValue);
            f.Count++;
            if (f.Count >= MaxFailuresPerIp)
            {
                f = (0, now, now + Lockout);
                retry = (int)Lockout.TotalSeconds;
                lockMessage = $"5 wrong PINs from {key}. PIN entry from that address is paused for 15 minutes.";
            }
            _ipFailures[key] = f;
            if (_ipFailures.Count > 5000) _ipFailures.Clear();

            _globalFailures.Enqueue(now);
            while (_globalFailures.Count > 0 && now - _globalFailures.Peek() > FailureWindow) _globalFailures.Dequeue();
            if (_globalFailures.Count >= MaxFailuresGlobal)
            {
                _globalFailures.Clear();
                _globalLockedUntil = now + Lockout;
                retry = (int)Lockout.TotalSeconds;
                lockMessage = "Many wrong PINs from the internet. PIN entry is paused for everyone for 15 minutes.";
            }
        }
        if (lockMessage != null) LockedOut?.Invoke(lockMessage);
        return new PinResult(false, null, retry > 0 ? "Too many wrong PINs. Try again in 15 min." : "Wrong PIN.", retry);
    }

    // ---------- Sessions ----------

    public static string HashCookie(string cookie) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie))).ToLowerInvariant();

    /// <summary>The session hash for a cookie value if it is valid, else null. Updates last seen.</summary>
    public string? Validate(string? cookie, out bool wasIdle)
    {
        wasIdle = false;
        if (string.IsNullOrEmpty(cookie) || cookie.Length is < 20 or > 100) return null;
        string hash = HashCookie(cookie);
        bool changed = false;
        bool removed = false;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(hash, out var s)) return null;
            var now = DateTime.UtcNow;
            if (s.Expires <= now)
            {
                _sessions.Remove(hash);
                changed = removed = true;
                hash = "";
            }
            else
            {
                wasIdle = now - s.LastSeen > TimeSpan.FromMinutes(30);
                if (now - s.LastSeen > TimeSpan.FromMinutes(1)) changed = true;
                s.LastSeen = now;
            }
        }
        if (changed) SessionsChanged?.Invoke(removed);
        return hash.Length > 0 ? hash : null;
    }

    public bool IsValidHash(string hash)
    {
        lock (_lock) return _sessions.TryGetValue(hash, out var s) && s.Expires > DateTime.UtcNow;
    }

    public bool Revoke(string idOrHash)
    {
        bool removed;
        lock (_lock)
        {
            var match = _sessions.Values.FirstOrDefault(s => s.Id == idOrHash || s.Hash == idOrHash);
            removed = match != null && _sessions.Remove(match.Hash);
        }
        if (removed) SessionsChanged?.Invoke(true);
        return removed;
    }

    public void RevokeAll()
    {
        lock (_lock) _sessions.Clear();
        SessionsChanged?.Invoke(true);
    }

    private void PruneExpired(DateTime now)
    {
        foreach (var key in _sessions.Where(s => s.Value.Expires <= now).Select(s => s.Key).ToList()) _sessions.Remove(key);
    }
}
