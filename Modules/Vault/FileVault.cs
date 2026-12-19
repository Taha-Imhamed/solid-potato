using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>Metadata stored encrypted in each vault file's header.</summary>
internal sealed class FileMeta
{
    /// <summary>Per-file random AES-256 key (base64).</summary>
    public string Fk { get; set; } = "";
    /// <summary>Random 8-byte nonce prefix (base64); chunk nonce = prefix | big-endian chunk index.</summary>
    public string Np { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public DateTime Added { get; set; }
    /// <summary>SHA-256 of the plaintext (hex).</summary>
    public string Sha256 { get; set; } = "";
    public int Chunk { get; set; }
    public long Chunks { get; set; }
}

internal sealed record VaultFile(string Id, string Name, long Size, DateTime Added, bool Readable);

/// <summary>
/// The encrypted private folder. Each file becomes DataDirectory\vault\files\&lt;random id&gt;.mkv:
/// <code>
/// "MKV1" | version (1) | header length (int32 LE) | header = AES-GCM(files sub-key, FileMeta JSON, AAD "MKV1"+id)
/// then chunks: plain length (int32 LE) | AES-GCM(per-file key, chunk, nonce = prefix|index, AAD = id|index|last flag) | tag
/// </code>
/// The real name is only inside the encrypted header. The last-chunk flag in the AAD and the chunk count in the header
/// detect truncation; reordering fails the nonce/AAD check. Adding never loses data: the source is hashed, encrypted to
/// a .tmp file, the .tmp is decrypted again and its hash compared, and only then renamed into place.
/// </summary>
internal static class FileVault
{
    public const int ChunkSize = 1 << 20;
    private static readonly byte[] Magic = "MKV1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private static byte[] HeaderAad(string id) => Encoding.ASCII.GetBytes("MKV1" + id);

    private static void ChunkNonce(Span<byte> nonce, byte[] prefix, long index)
    {
        prefix.CopyTo(nonce);
        BinaryPrimitives.WriteUInt32BigEndian(nonce[8..], checked((uint)index));
    }

    private static byte[] ChunkAad(string id, long index, bool last)
    {
        byte[] idBytes = Encoding.ASCII.GetBytes(id);
        byte[] aad = new byte[idBytes.Length + 5];
        idBytes.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(idBytes.Length), checked((uint)index));
        aad[^1] = last ? (byte)1 : (byte)0;
        return aad;
    }

    public static string IdFromPath(string path) => Path.GetFileNameWithoutExtension(path);

    /// <summary>Reads and decrypts a file's header. Throws on a wrong key or a damaged file.</summary>
    public static FileMeta ReadHeader(string path, byte[] metaKey)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadHeader(fs, IdFromPath(path), metaKey);
    }

    private static FileMeta ReadHeader(Stream fs, string id, byte[] metaKey)
    {
        Span<byte> pre = stackalloc byte[9];
        fs.ReadExactly(pre);
        if (!pre[..4].SequenceEqual(Magic) || pre[4] != 1) throw new InvalidDataException("Not a vault file.");
        int len = BinaryPrimitives.ReadInt32LittleEndian(pre[5..]);
        if (len is <= 0 or > 1 << 20) throw new InvalidDataException("Bad header.");
        byte[] blob = new byte[len];
        fs.ReadExactly(blob);
        byte[] plain = VaultCrypto.Open(metaKey, blob, HeaderAad(id));
        try { return JsonSerializer.Deserialize<FileMeta>(plain, Json) ?? throw new InvalidDataException("Bad header."); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Lists the vault files. Files that can't be decrypted are listed as unreadable (never deleted).</summary>
    public static List<VaultFile> List(string dir, byte[] metaKey)
    {
        var list = new List<VaultFile>();
        if (!Directory.Exists(dir)) return list;
        foreach (string path in Directory.EnumerateFiles(dir, "*.mkv"))
        {
            try
            {
                var meta = ReadHeader(path, metaKey);
                list.Add(new VaultFile(IdFromPath(path), meta.Name, meta.Size, meta.Added, true));
            }
            catch
            {
                list.Add(new VaultFile(IdFromPath(path), "Unreadable file " + IdFromPath(path)[..8], new FileInfo(path).Length, File.GetCreationTimeUtc(path), false));
            }
        }
        return list.OrderByDescending(f => f.Added).ToList();
    }

    private static string HashFile(string path, IProgress<double>? progress, double from, double span, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[ChunkSize];
        long total = Math.Max(1, fs.Length), done = 0;
        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.AppendData(buffer, 0, n);
            done += n;
            progress?.Report(from + span * done / total);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    /// <summary>
    /// Encrypts <paramref name="source"/> into <paramref name="dir"/>. Returns the committed file. The source is never
    /// modified. Throws (and leaves nothing behind) on any failure, including a source that changed while being read.
    /// </summary>
    public static VaultFile Add(string source, string dir, byte[] metaKey, IProgress<double>? progress, CancellationToken ct)
    {
        var info = new FileInfo(source);
        if (!info.Exists) throw new FileNotFoundException("File not found.", source);
        Directory.CreateDirectory(dir);
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!);
        if (drive.AvailableFreeSpace < info.Length + info.Length / 50 + (64L << 20))
            throw new IOException($"Not enough free space on {drive.Name} to add {info.Name}.");

        string id = NewId();
        string finalPath = Path.Combine(dir, id + ".mkv");
        string tmpPath = finalPath + ".tmp";
        byte[] fileKey = VaultCrypto.Random(VaultCrypto.KeySize);
        byte[] prefix = VaultCrypto.Random(8);
        try
        {
            // Pass 1: hash the source.
            string hash = HashFile(source, progress, 0, 0.3, ct);
            long size = info.Length;
            long chunks = Math.Max(1, (size + ChunkSize - 1) / ChunkSize);
            var meta = new FileMeta
            {
                Fk = Convert.ToBase64String(fileKey),
                Np = Convert.ToBase64String(prefix),
                Name = info.Name,
                Size = size,
                Added = DateTime.UtcNow,
                Sha256 = hash,
                Chunk = ChunkSize,
                Chunks = chunks
            };

            // Pass 2: encrypt to .tmp, hashing again to catch a source that changed meanwhile.
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.SequentialScan))
            using (var output = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkSize))
            using (var gcm = new AesGcm(fileKey, VaultCrypto.TagSize))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] metaPlain = JsonSerializer.SerializeToUtf8Bytes(meta, Json);
                byte[] header = VaultCrypto.Seal(metaKey, metaPlain, HeaderAad(id));
                CryptographicOperations.ZeroMemory(metaPlain);
                output.Write(Magic);
                output.WriteByte(1);
                Span<byte> len = stackalloc byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(len, header.Length);
                output.Write(len);
                output.Write(header);

                byte[] plain = new byte[ChunkSize];
                byte[] cipher = new byte[ChunkSize];
                byte[] tag = new byte[VaultCrypto.TagSize];
                byte[] nonce = new byte[VaultCrypto.NonceSize];
                long read = 0;
                for (long i = 0; i < chunks; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int want = (int)Math.Min(ChunkSize, size - read);
                    int got = 0;
                    while (got < want)
                    {
                        int n = input.Read(plain, got, want - got);
                        if (n == 0) throw new IOException($"{info.Name} got shorter while it was being added. Nothing was changed.");
                        got += n;
                    }
                    read += got;
                    sha.AppendData(plain, 0, got);
                    ChunkNonce(nonce, prefix, i);
                    gcm.Encrypt(nonce, plain.AsSpan(0, got), cipher.AsSpan(0, got), tag, ChunkAad(id, i, i == chunks - 1));
                    BinaryPrimitives.WriteInt32LittleEndian(len, got);
                    output.Write(len);
                    output.Write(cipher, 0, got);
                    output.Write(tag);
                    progress?.Report(0.3 + 0.4 * read / Math.Max(1, size));
                }
                CryptographicOperations.ZeroMemory(plain);
                if (input.ReadByte() != -1 || Convert.ToHexString(sha.GetHashAndReset()) != hash)
                    throw new IOException($"{info.Name} changed while it was being added. Nothing was changed.");
                output.Flush(true);
            }

            // Pass 3: decrypt the .tmp and compare the hash before committing.
            string check = Decrypt(tmpPath, id, metaKey, null, progress, 0.7, 0.3, ct, out _);
            if (check != hash) throw new CryptographicException("Verification failed. Nothing was changed.");

            File.Move(tmpPath, finalPath);
            progress?.Report(1);
            return new VaultFile(id, meta.Name, size, meta.Added, true);
        }
        catch
        {
            try { File.Delete(tmpPath); } catch { }
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }

    /// <summary>
    /// Decrypts a vault file to <paramref name="destination"/> (null: verify only). Writes to destination.part, checks
    /// every tag, the chunk count, the size and the SHA-256, then renames. Returns the plaintext hash.
    /// </summary>
    public static string Decrypt(string vaultPath, string id, byte[] metaKey, string? destination, IProgress<double>? progress,
        double from, double span, CancellationToken ct, out FileMeta meta)
    {
        string? part = destination == null ? null : destination + ".part";
        try
        {
            using var input = new FileStream(vaultPath, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkSize, FileOptions.SequentialScan);
            meta = ReadHeader(input, id, metaKey);
            byte[] fileKey = Convert.FromBase64String(meta.Fk);
            byte[] prefix = Convert.FromBase64String(meta.Np);
            if (fileKey.Length != VaultCrypto.KeySize || prefix.Length != 8 || meta.Chunks < 1) throw new InvalidDataException("Bad header.");

            using var output = part == null ? null : new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, ChunkSize);
            using var gcm = new AesGcm(fileKey, VaultCrypto.TagSize);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] cipher = new byte[ChunkSize];
            byte[] plain = new byte[ChunkSize];
            byte[] tag = new byte[VaultCrypto.TagSize];
            byte[] nonce = new byte[VaultCrypto.NonceSize];
            Span<byte> len = stackalloc byte[4];
            long total = 0;
            try
            {
                for (long i = 0; i < meta.Chunks; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    input.ReadExactly(len);
                    int n = BinaryPrimitives.ReadInt32LittleEndian(len);
                    if (n < 0 || n > ChunkSize) throw new InvalidDataException("Damaged file.");
                    input.ReadExactly(cipher, 0, n);
                    input.ReadExactly(tag);
                    ChunkNonce(nonce, prefix, i);
                    gcm.Decrypt(nonce, cipher.AsSpan(0, n), tag, plain.AsSpan(0, n), ChunkAad(id, i, i == meta.Chunks - 1));
                    sha.AppendData(plain, 0, n);
                    output?.Write(plain, 0, n);
                    total += n;
                    progress?.Report(from + span * total / Math.Max(1, meta.Size));
                }
                if (input.ReadByte() != -1) throw new InvalidDataException("Damaged file (extra data).");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                CryptographicOperations.ZeroMemory(fileKey);
            }
            string hash = Convert.ToHexString(sha.GetHashAndReset());
            if (total != meta.Size || hash != meta.Sha256) throw new CryptographicException("The decrypted file does not match its checksum.");
            if (output != null)
            {
                output.Flush(true);
                output.Dispose();
                File.Move(part!, destination!, true);
            }
            return hash;
        }
        catch
        {
            if (part != null) { try { File.Delete(part); } catch { } }
            throw;
        }
    }
}
