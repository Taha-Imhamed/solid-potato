using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>
/// The 2FA accounts, stored as one AES-GCM blob (totp.dat) under the "totp" sub-key of the vault key, so issuers and
/// account names are hidden too. Decrypted into memory on unlock and wiped on lock.
/// </summary>
internal sealed class OtpStore
{
    private static readonly byte[] Aad = VaultCrypto.Aad("mkd-vault/v1/totp");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly VaultStore _vault;
    private readonly string _path;
    private readonly object _lock = new();
    private List<OtpAccount> _accounts = new();

    public OtpStore(VaultStore vault)
    {
        _vault = vault;
        _path = Path.Combine(vault.Directory, "totp.dat");
    }

    /// <summary>Decrypts the accounts. Returns an error if the file exists but can't be read (it is left untouched).</summary>
    public string? Load()
    {
        string? error = null;
        _vault.WithSubKey("totp", key =>
        {
            try
            {
                var list = new List<OtpAccount>();
                if (File.Exists(_path))
                {
                    byte[] plain = VaultCrypto.Open(key, File.ReadAllBytes(_path), Aad);
                    try { list = JsonSerializer.Deserialize<List<OtpAccount>>(plain, Json) ?? new(); }
                    finally { CryptographicOperations.ZeroMemory(plain); }
                }
                lock (_lock) _accounts = list;
            }
            catch (Exception ex)
            {
                error = "Could not read the 2FA accounts: " + ex.Message;
            }
        });
        return error;
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var a in _accounts) CryptographicOperations.ZeroMemory(a.Secret);
            _accounts = new();
        }
    }

    public List<OtpAccount> All()
    {
        lock (_lock) return _accounts.ToList();
    }

    public OtpAccount? Get(string id)
    {
        lock (_lock) return _accounts.FirstOrDefault(a => a.Id == id);
    }

    public string? Add(OtpAccount account)
    {
        lock (_lock)
        {
            if (_accounts.Any(a => a.Secret.AsSpan().SequenceEqual(account.Secret)))
                return "That account is already in the vault.";
            _accounts.Add(account);
        }
        return Save();
    }

    public string? Remove(string id)
    {
        lock (_lock)
        {
            var a = _accounts.FirstOrDefault(x => x.Id == id);
            if (a == null) return null;
            _accounts.Remove(a);
            CryptographicOperations.ZeroMemory(a.Secret);
        }
        return Save();
    }

    public string? Save()
    {
        string? error = "The vault is locked.";
        _vault.WithSubKey("totp", key =>
        {
            byte[] plain;
            lock (_lock) plain = JsonSerializer.SerializeToUtf8Bytes(_accounts, Json);
            try
            {
                Directory.CreateDirectory(_vault.Directory);
                VaultCrypto.WriteAtomic(_path, VaultCrypto.Seal(key, plain, Aad));
                error = null;
            }
            catch (Exception ex) { error = "Could not save: " + ex.Message; }
            finally { CryptographicOperations.ZeroMemory(plain); }
        });
        return error;
    }
}
