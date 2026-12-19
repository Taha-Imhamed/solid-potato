using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>A backup or restore problem with a message meant for the user.</summary>
internal sealed class BackupException : Exception
{
    public BackupException(string code, string message) : base(message) => Code = code;

    /// <summary>
    /// "password-needed", "wrong-password", "newer-schema", "tampered", "unsafe-path", "bad-format",
    /// "locked" or "failed".
    /// </summary>
    public string Code { get; }
}

/// <summary>What an encrypted backup shows without its password, so a folder of backups can be listed.</summary>
internal sealed class BackupHint
{
    public string Created { get; set; } = "";
    public string Machine { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public int Schema { get; set; }
    public string Kind { get; set; } = "";
    public string ConfigHash { get; set; } = "";
}

/// <summary>The readable header of a password-protected backup.</summary>
internal sealed class EncryptedHeader
{
    public string Kdf { get; set; } = "PBKDF2-SHA256";
    public int Iterations { get; set; } = BackupCrypto.Iterations;
    public string Salt { get; set; } = "";
    public string Cipher { get; set; } = "AES-256-GCM";
    public int Chunk { get; set; } = BackupCrypto.ChunkSize;
    public string NoncePrefix { get; set; } = "";
    public BackupHint Hint { get; set; } = new();
}

/// <summary>
/// Password protection for a whole backup file: AES-256-GCM in chunks, so files of any size are
/// streamed, with the key from PBKDF2-SHA256 (600 000 iterations).
///
/// File layout: magic, header length (int32 LE), header JSON, then chunks of
/// [final flag: 1 byte][plain length: int32 LE][cipher text][tag: 16 bytes].
/// Each chunk's nonce is the header's 8-byte prefix plus a 4-byte counter. The additional data is
/// SHA-256(magic + length + header) + counter + final flag, so a changed header, reordered or
/// dropped chunks and a cut-off file are all detected.
/// </summary>
internal static class BackupCrypto
{
    public const int Iterations = 600_000;
    public const int ChunkSize = 64 * 1024;
    private const int TagSize = 16;
    private const int MaxHeaderBytes = 64 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("MKBACKUP-ENC1\n");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Reads the header when the stream starts with an encrypted backup; otherwise rewinds and returns null.</summary>
    public static EncryptedHeader? TryReadHeader(Stream input, out byte[] headerHash)
    {
        headerHash = Array.Empty<byte>();
        long start = input.Position;
        byte[] magic = new byte[Magic.Length];
        if (ReadFully(input, magic) != magic.Length || !magic.AsSpan().SequenceEqual(Magic))
        {
            input.Position = start;
            return null;
        }

        byte[] lengthBytes = new byte[4];
        if (ReadFully(input, lengthBytes) != 4) throw Damaged();
        int length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length <= 0 || length > MaxHeaderBytes) throw Damaged();
        byte[] json = new byte[length];
        if (ReadFully(input, json) != length) throw Damaged();

        EncryptedHeader? header;
        try { header = JsonSerializer.Deserialize<EncryptedHeader>(json, Json); }
        catch (JsonException) { throw Damaged(); }
        if (header == null || header.Kdf != "PBKDF2-SHA256" || header.Cipher != "AES-256-GCM"
            || header.Iterations < 100_000 || header.Iterations > 5_000_000
            || header.Chunk < 1024 || header.Chunk > 16 * 1024 * 1024)
        {
            throw new BackupException("bad-format", "This backup uses a protection this version of MultiKey Dashboard does not know. Update the app and try again.");
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(magic);
        sha.AppendData(lengthBytes);
        sha.AppendData(json);
        headerHash = sha.GetHashAndReset();
        return header;
    }

    /// <summary>Writes the header and returns a stream that encrypts everything written to it. Call Finish() at the end.</summary>
    public static EncryptingStream BeginEncrypt(Stream output, string password, BackupHint hint)
    {
        var header = new EncryptedHeader
        {
            Salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
            NoncePrefix = Convert.ToBase64String(RandomNumberGenerator.GetBytes(8)),
            Hint = hint
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(header, Json);
        byte[] lengthBytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthBytes, json.Length);
        output.Write(Magic);
        output.Write(lengthBytes);
        output.Write(json);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Magic);
        sha.AppendData(lengthBytes);
        sha.AppendData(json);
        byte[] key = DeriveKey(password, header);
        return new EncryptingStream(output, key, Convert.FromBase64String(header.NoncePrefix), sha.GetHashAndReset(), header.Chunk);
    }

    /// <summary>Decrypts the chunks after the header into <paramref name="output"/>. A wrong password fails on the first chunk.</summary>
    public static void Decrypt(Stream input, Stream output, string password, EncryptedHeader header, byte[] headerHash, CancellationToken cancel)
    {
        byte[] prefix;
        try { prefix = Convert.FromBase64String(header.NoncePrefix); }
        catch (FormatException) { throw Damaged(); }
        if (prefix.Length != 8) throw Damaged();

        byte[] key = DeriveKey(password, header);
        try
        {
            using var gcm = new AesGcm(key, TagSize);
            byte[] cipher = new byte[header.Chunk];
            byte[] plain = new byte[header.Chunk];
            byte[] tag = new byte[TagSize];
            byte[] frame = new byte[5];
            byte[] nonce = new byte[12];
            byte[] aad = new byte[headerHash.Length + 5];
            headerHash.CopyTo(aad, 0);
            prefix.CopyTo(nonce, 0);

            uint counter = 0;
            bool finished = false;
            while (!finished)
            {
                cancel.ThrowIfCancellationRequested();
                int got = ReadFully(input, frame);
                if (got != frame.Length) throw CutOff();
                bool final = frame[0] == 1;
                if (frame[0] > 1) throw Damaged();
                int length = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(1));
                if (length < 0 || length > header.Chunk) throw Damaged();
                if (ReadFully(input, cipher.AsSpan(0, length)) != length || ReadFully(input, tag) != TagSize) throw CutOff();

                BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), counter);
                BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(headerHash.Length), counter);
                aad[^1] = frame[0];
                try
                {
                    gcm.Decrypt(nonce, cipher.AsSpan(0, length), tag, plain.AsSpan(0, length), aad);
                }
                catch (CryptographicException)
                {
                    throw counter == 0
                        ? new BackupException("wrong-password", "Wrong password, or the backup file is damaged.")
                        : new BackupException("tampered", "The backup file is damaged or was changed. Nothing was restored.");
                }
                output.Write(plain, 0, length);
                finished = final;
                counter = checked(counter + 1);
            }
            if (input.ReadByte() != -1) throw Damaged();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DeriveKey(string password, EncryptedHeader header)
    {
        byte[] salt;
        try { salt = Convert.FromBase64String(header.Salt); }
        catch (FormatException) { throw Damaged(); }
        if (salt.Length < 16) throw Damaged();
        return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, header.Iterations, HashAlgorithmName.SHA256, 32);
    }

    private static int ReadFully(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer[total..]);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static BackupException Damaged() =>
        new("bad-format", "The backup file is damaged or is not a MultiKey Dashboard backup.");

    private static BackupException CutOff() =>
        new("tampered", "The backup file is incomplete: it ends too early. Nothing was restored.");

    /// <summary>Write-only stream that seals what it receives into AES-GCM chunks.</summary>
    internal sealed class EncryptingStream : Stream
    {
        private readonly Stream _output;
        private readonly AesGcm _gcm;
        private readonly byte[] _key;
        private readonly byte[] _buffer;
        private readonly byte[] _cipher;
        private readonly byte[] _nonce = new byte[12];
        private readonly byte[] _aad;
        private readonly byte[] _tag = new byte[TagSize];
        private readonly byte[] _frame = new byte[5];
        private readonly int _hashLength;
        private int _filled;
        private uint _counter;
        private long _written;
        private bool _finished;

        internal EncryptingStream(Stream output, byte[] key, byte[] noncePrefix, byte[] headerHash, int chunk)
        {
            _output = output;
            _key = key;
            _gcm = new AesGcm(key, TagSize);
            _buffer = new byte[chunk];
            _cipher = new byte[chunk];
            noncePrefix.CopyTo(_nonce, 0);
            _hashLength = headerHash.Length;
            _aad = new byte[_hashLength + 5];
            headerHash.CopyTo(_aad, 0);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> data)
        {
            if (_finished) throw new InvalidOperationException("The backup is already closed.");
            _written += data.Length;
            while (data.Length > 0)
            {
                // A full buffer is only sent once more data arrives, so the last chunk can carry the final flag.
                if (_filled == _buffer.Length) Seal(final: false);
                int take = Math.Min(data.Length, _buffer.Length - _filled);
                data[..take].CopyTo(_buffer.AsSpan(_filled));
                _filled += take;
                data = data[take..];
            }
        }

        /// <summary>Writes the last chunk. Without it the file is rejected as incomplete.</summary>
        public void Finish()
        {
            if (_finished) return;
            Seal(final: true);
            _finished = true;
            _output.Flush();
        }

        private void Seal(bool final)
        {
            BinaryPrimitives.WriteUInt32BigEndian(_nonce.AsSpan(8), _counter);
            BinaryPrimitives.WriteUInt32BigEndian(_aad.AsSpan(_hashLength), _counter);
            _aad[^1] = _frame[0] = final ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(_frame.AsSpan(1), _filled);
            _gcm.Encrypt(_nonce, _buffer.AsSpan(0, _filled), _cipher.AsSpan(0, _filled), _tag, _aad);
            _output.Write(_frame);
            _output.Write(_cipher, 0, _filled);
            _output.Write(_tag);
            _filled = 0;
            _counter = checked(_counter + 1);
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _gcm.Dispose();
                CryptographicOperations.ZeroMemory(_key);
                CryptographicOperations.ZeroMemory(_buffer);
            }
            base.Dispose(disposing);
        }
    }
}
