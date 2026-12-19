using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>A 2FA account. The secret only exists in memory while the vault is unlocked.</summary>
internal sealed class OtpAccount
{
    public string Id { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Account { get; set; } = "";
    /// <summary>The shared secret (raw bytes, base64 in the encrypted store).</summary>
    public byte[] Secret { get; set; } = Array.Empty<byte>();
    /// <summary>SHA1, SHA256 or SHA512.</summary>
    public string Algorithm { get; set; } = "SHA1";
    public int Digits { get; set; } = 6;
    public int Period { get; set; } = 30;
    /// <summary>totp or hotp.</summary>
    public string Type { get; set; } = "totp";
    public long Counter { get; set; }
    public DateTime Added { get; set; }
}

/// <summary>HOTP (RFC 4226), TOTP (RFC 6238), Base32 (RFC 4648) and otpauth:// URIs.</summary>
internal static class Totp
{
    public static string Hotp(byte[] secret, long counter, int digits, string algorithm)
    {
        Span<byte> msg = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(msg, counter);
        byte[] hash = algorithm.ToUpperInvariant() switch
        {
            "SHA256" => HMACSHA256.HashData(secret, msg),
            "SHA512" => HMACSHA512.HashData(secret, msg),
            _ => HMACSHA1.HashData(secret, msg)
        };
        int offset = hash[^1] & 0x0F;
        int binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        int mod = digits switch { 8 => 100_000_000, 7 => 10_000_000, _ => 1_000_000 };
        CryptographicOperations.ZeroMemory(hash);
        return (binary % mod).ToString().PadLeft(digits, '0');
    }

    public static long TimeStep(long unixSeconds, int period) => unixSeconds / Math.Max(1, period);

    public static string TotpAt(byte[] secret, long unixSeconds, int digits, int period, string algorithm) =>
        Hotp(secret, TimeStep(unixSeconds, period), digits, algorithm);

    // ---------- Base32 ----------

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[]? Base32Decode(string input)
    {
        var clean = new StringBuilder();
        foreach (char ch in input)
        {
            if (ch is ' ' or '-' or '=' or '\t' or '\r' or '\n') continue;
            clean.Append(char.ToUpperInvariant(ch));
        }
        var bytes = new List<byte>(clean.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (char ch in clean.ToString())
        {
            int v = Alphabet.IndexOf(ch);
            if (v < 0) return null;
            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)((buffer >> bits) & 0xFF));
            }
        }
        return bytes.ToArray();
    }

    // ---------- otpauth:// ----------

    /// <summary>Parses otpauth://totp/Issuer:account?secret=...&amp;issuer=...&amp;digits=6&amp;period=30&amp;algorithm=SHA1 (and hotp with counter).</summary>
    public static OtpAccount? ParseUri(string uriText, out string? error)
    {
        error = null;
        if (!Uri.TryCreate(uriText.Trim(), UriKind.Absolute, out var uri) || !uri.Scheme.Equals("otpauth", StringComparison.OrdinalIgnoreCase))
        {
            error = uriText.TrimStart().StartsWith("otpauth-migration:", StringComparison.OrdinalIgnoreCase)
                ? "Google Authenticator export links (otpauth-migration) are not supported. Add each account from its own QR code or secret."
                : "That is not an otpauth:// link.";
            return null;
        }
        string type = uri.Host.ToLowerInvariant();
        if (type is not ("totp" or "hotp")) { error = $"Unsupported type \"{uri.Host}\"."; return null; }

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
            string value = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            query[key] = value;
        }

        string label = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        string issuer = query.TryGetValue("issuer", out var iss) ? iss : "";
        string account = label;
        int colon = label.IndexOf(':');
        if (colon >= 0)
        {
            if (issuer.Length == 0) issuer = label[..colon].Trim();
            account = label[(colon + 1)..].Trim();
        }

        if (!query.TryGetValue("secret", out var secretText) || secretText.Length == 0) { error = "The link has no secret."; return null; }
        var account2 = Build(secretText, issuer, account, query.GetValueOrDefault("algorithm"), query.GetValueOrDefault("digits"),
            query.GetValueOrDefault("period"), type, query.GetValueOrDefault("counter"), out error);
        return account2;
    }

    /// <summary>Validates fields and builds an account. Returns null with an error message when something is wrong.</summary>
    public static OtpAccount? Build(string secretBase32, string issuer, string account, string? algorithm, string? digits,
        string? period, string? type, string? counter, out string? error)
    {
        error = null;
        byte[]? secret = Base32Decode(secretBase32 ?? "");
        if (secret == null) { error = "The secret must be Base32 (letters A-Z and digits 2-7)."; return null; }
        if (secret.Length < 10) { error = "The secret is too short (at least 16 Base32 characters)."; return null; }
        if (secret.Length > 128) { error = "The secret is too long."; return null; }

        string alg = (algorithm ?? "SHA1").Trim().ToUpperInvariant().Replace("-", "");
        if (alg.Length == 0) alg = "SHA1";
        if (alg is not ("SHA1" or "SHA256" or "SHA512")) { error = $"Unsupported algorithm {algorithm}."; return null; }
        int d = int.TryParse(digits, out var dv) ? dv : 6;
        if (d is not (6 or 7 or 8)) { error = "Digits must be 6, 7 or 8."; return null; }
        int p = int.TryParse(period, out var pv) ? pv : 30;
        if (p is < 10 or > 300) { error = "The period must be between 10 and 300 seconds."; return null; }
        string t = string.IsNullOrWhiteSpace(type) ? "totp" : type.Trim().ToLowerInvariant();
        if (t is not ("totp" or "hotp")) { error = "Type must be TOTP or HOTP."; return null; }
        long c = long.TryParse(counter, out var cv) && cv >= 0 ? cv : 0;

        issuer = (issuer ?? "").Trim();
        account = (account ?? "").Trim();
        if (issuer.Length > 100) issuer = issuer[..100];
        if (account.Length > 200) account = account[..200];
        if (issuer.Length == 0 && account.Length == 0) issuer = "Account";

        return new OtpAccount
        {
            Id = "o" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
            Issuer = issuer,
            Account = account,
            Secret = secret,
            Algorithm = alg,
            Digits = d,
            Period = p,
            Type = t,
            Counter = c,
            Added = DateTime.UtcNow
        };
    }

    // ---------- Self-test (RFC 6238 appendix B, RFC 4226 appendix D) ----------

    /// <summary>Runs the published test vectors. Returns (passed, total, first failure or null).</summary>
    public static (int Passed, int Total, string? Failure) SelfTest()
    {
        byte[] s1 = Encoding.ASCII.GetBytes("12345678901234567890");
        byte[] s256 = Encoding.ASCII.GetBytes("12345678901234567890123456789012");
        byte[] s512 = Encoding.ASCII.GetBytes("1234567890123456789012345678901234567890123456789012345678901234");
        var totp = new (long Time, string Sha1, string Sha256, string Sha512)[]
        {
            (59, "94287082", "46119246", "90693936"),
            (1111111109, "07081804", "68084774", "25091201"),
            (1111111111, "14050471", "67062674", "99943326"),
            (1234567890, "89005924", "91819424", "93441116"),
            (2000000000, "69279037", "90698825", "38618901"),
            (20000000000, "65353130", "77737706", "47863826"),
        };
        string[] hotp = { "755224", "287082", "359152", "969429", "338314", "254676", "287922", "162583", "399871", "520489" };

        int passed = 0, total = 0;
        string? failure = null;
        void Check(string got, string want, string what)
        {
            total++;
            if (got == want) passed++;
            else failure ??= $"{what}: got {got}, expected {want}";
        }
        foreach (var v in totp)
        {
            Check(TotpAt(s1, v.Time, 8, 30, "SHA1"), v.Sha1, $"TOTP SHA1 T={v.Time}");
            Check(TotpAt(s256, v.Time, 8, 30, "SHA256"), v.Sha256, $"TOTP SHA256 T={v.Time}");
            Check(TotpAt(s512, v.Time, 8, 30, "SHA512"), v.Sha512, $"TOTP SHA512 T={v.Time}");
        }
        for (int i = 0; i < hotp.Length; i++) Check(Hotp(s1, i, 6, "SHA1"), hotp[i], $"HOTP count={i}");
        // Base32 round trip of the RFC secret: "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ".
        total++;
        if (Base32Decode("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ") is { } b && b.AsSpan().SequenceEqual(s1)) passed++;
        else failure ??= "Base32 decode";
        return (passed, total, failure);
    }
}
