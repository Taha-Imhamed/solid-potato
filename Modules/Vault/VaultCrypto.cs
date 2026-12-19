using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>
/// Primitives used by the vault. All authenticated encryption is AES-256-GCM with a random 96-bit nonce.
/// Blob layout: nonce (12) | ciphertext | tag (16).
/// </summary>
internal static class VaultCrypto
{
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int SaltSize = 16;
    /// <summary>OWASP (2023) recommendation for PBKDF2-HMAC-SHA256.</summary>
    public const int DefaultIterations = 600_000;
    public const int MinIterations = 310_000;

    /// <summary>PBKDF2-HMAC-SHA256 over the NFKC-normalised PIN (UTF-8). The PIN bytes are wiped after use.</summary>
    public static byte[] DeriveKek(string pin, byte[] salt, int iterations)
    {
        byte[] pinBytes = Encoding.UTF8.GetBytes(pin.Normalize(NormalizationForm.FormKC));
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, Math.Max(iterations, MinIterations), HashAlgorithmName.SHA256, KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pinBytes);
        }
    }

    /// <summary>A sub-key for one purpose (HKDF-SHA256), so one vault key never encrypts two kinds of data directly.</summary>
    public static byte[] SubKey(byte[] vaultKey, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, vaultKey, KeySize, salt: null, info: Encoding.UTF8.GetBytes("mkd-vault/" + purpose));

    public static byte[] Random(int size) => RandomNumberGenerator.GetBytes(size);

    public static byte[] Seal(byte[] key, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> aad)
    {
        byte[] blob = new byte[NonceSize + plain.Length + TagSize];
        var nonce = blob.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(key, TagSize);
        gcm.Encrypt(nonce, plain, blob.AsSpan(NonceSize, plain.Length), blob.AsSpan(NonceSize + plain.Length, TagSize), aad);
        return blob;
    }

    /// <summary>Decrypts and authenticates. Throws <see cref="CryptographicException"/> on a wrong key or tampering.</summary>
    public static byte[] Open(byte[] key, ReadOnlySpan<byte> blob, ReadOnlySpan<byte> aad)
    {
        if (blob.Length < NonceSize + TagSize) throw new CryptographicException("Blob too short.");
        int len = blob.Length - NonceSize - TagSize;
        byte[] plain = new byte[len];
        using var gcm = new AesGcm(key, TagSize);
        gcm.Decrypt(blob[..NonceSize], blob.Slice(NonceSize, len), blob.Slice(NonceSize + len, TagSize), plain, aad);
        return plain;
    }

    public static byte[] Aad(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>Writes a file atomically: temp file, flush to disk, then rename over the target. No backup is kept.</summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes);
            fs.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    /// <summary>Creates a folder only the current user (and nobody else, not even Administrators or SYSTEM) can access.</summary>
    public static void CreatePrivateDirectory(string path)
    {
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("No user SID.");
        var security = new DirectorySecurity();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // Store apps (Photos, Media Player) run in an AppContainer and also need this ACE to read the file they are asked to open.
        // The access check still requires the user's own SID too, so other users stay locked out.
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-15-2-1"), FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (Directory.Exists(path))
        {
            new DirectoryInfo(path).SetAccessControl(security);
            return;
        }
        new DirectoryInfo(path).Create(security);
    }

    /// <summary>Overwrites a file with random bytes, truncates it, renames it and deletes it. Returns false if it is in use.</summary>
    public static bool SecureDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            File.SetAttributes(path, FileAttributes.Normal);
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                long remaining = fs.Length;
                byte[] buffer = new byte[1 << 20];
                while (remaining > 0)
                {
                    int n = (int)Math.Min(buffer.Length, remaining);
                    RandomNumberGenerator.Fill(buffer.AsSpan(0, n));
                    fs.Write(buffer, 0, n);
                    remaining -= n;
                }
                fs.Flush(true);
                fs.SetLength(0);
            }
            string renamed = Path.Combine(Path.GetDirectoryName(path)!, Convert.ToHexString(Random(8)));
            File.Move(path, renamed);
            File.Delete(renamed);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Securely deletes every file under a folder, then the folder. Returns how many files could not be removed.</summary>
    public static int SecureDeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        int failed = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (!SecureDelete(file)) failed++;
            }
            if (failed == 0) Directory.Delete(dir, true);
        }
        catch
        {
            failed = Math.Max(failed, 1);
        }
        return failed;
    }
}
