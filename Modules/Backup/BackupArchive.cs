using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>manifest.json inside a .mkbackup file.</summary>
internal sealed class BackupManifest
{
    public string Format { get; set; } = "";
    public int FormatVersion { get; set; }
    public string AppVersion { get; set; } = "";
    /// <summary>Settings format of config.json (ConfigStore.CurrentSchema of the app that made the backup).</summary>
    public int Schema { get; set; }
    /// <summary>UTC, ISO 8601.</summary>
    public string Created { get; set; } = "";
    /// <summary>Hash of the PC name. Tells "this PC" from "another PC" without storing the name.</summary>
    public string Machine { get; set; } = "";
    /// <summary>"manual", "auto", "sync" or "before-restore".</summary>
    public string Kind { get; set; } = "manual";
    public bool IncludesVault { get; set; }
    public bool IncludesClipboard { get; set; }
    /// <summary>SHA-256 of config.json when the backup started; used to see whether settings changed.</summary>
    public string ConfigHash { get; set; } = "";
    public long TotalBytes { get; set; }
    public List<ProtectedNote> Protected { get; set; } = new();
    public List<ManifestFile> Files { get; set; } = new();
    /// <summary>Files that could not be read while backing up.</summary>
    public List<string> Skipped { get; set; } = new();
}

internal sealed class ManifestFile
{
    /// <summary>Path below the data folder, with forward slashes.</summary>
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Category { get; set; } = "";
    public string Modified { get; set; } = "";
}

internal sealed class BackupOptions
{
    public bool IncludeVault { get; set; }
    public bool IncludeClipboard { get; set; }
    public string? Password { get; set; }
    public string Kind { get; set; } = "manual";
}

/// <summary>What a restore would do to one part of the data.</summary>
internal sealed class CategoryChange
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public int Files { get; set; }
    public long Bytes { get; set; }
    public int Add { get; set; }
    public int Change { get; set; }
    public int Remove { get; set; }
    public int Same { get; set; }
}

internal sealed class RestoreResult
{
    public int Written { get; set; }
    public int Removed { get; set; }
    public int Unchanged { get; set; }
    /// <summary>The automatic copy of the data from before the restore, or null when there was nothing to copy.</summary>
    public string? PreBackup { get; set; }
    public bool ConfigRestored { get; set; }
    public List<string> Categories { get; set; } = new();
}

/// <summary>A backup file that passed every check and is open for reading.</summary>
internal sealed class OpenedBackup : IDisposable
{
    private readonly FileStream _stream;
    private readonly string? _tempFile;

    internal OpenedBackup(FileStream stream, string? tempFile, ZipArchive zip, BackupManifest manifest, bool legacy, bool encrypted, int ignored, long fileSize)
    {
        _stream = stream;
        _tempFile = tempFile;
        Zip = zip;
        Manifest = manifest;
        Legacy = legacy;
        Encrypted = encrypted;
        Ignored = ignored;
        FileSize = fileSize;
    }

    public ZipArchive Zip { get; }
    public BackupManifest Manifest { get; }
    /// <summary>A plain zip from the setup program (before-update-*.zip): no manifest of its own.</summary>
    public bool Legacy { get; }
    public bool Encrypted { get; }
    /// <summary>Files in an old zip that are never restored (downloaded tools, caches, logs).</summary>
    public int Ignored { get; }
    public long FileSize { get; }

    internal string EntryName(ManifestFile file) => Legacy ? file.Path : BackupArchive.DataPrefix + file.Path;

    public void Dispose()
    {
        Zip.Dispose();
        _stream.Dispose();
        if (_tempFile != null) BackupArchive.TryDelete(_tempFile);
    }
}

/// <summary>
/// Creates, checks and restores backups of the data folder.
///
/// A .mkbackup file is a zip: manifest.json plus the files under data/. With a password the whole zip is
/// sealed with <see cref="BackupCrypto"/>. Nothing here depends on the running app, so it is tested on its own.
/// </summary>
internal static class BackupArchive
{
    public const string Extension = ".mkbackup";
    public const string FormatName = "mkbackup";
    public const int FormatVersion = 1;
    public const string ManifestName = "manifest.json";
    public const string DataPrefix = "data/";
    public const string BackupsFolder = "backups";
    private const int KeepBeforeRestore = 5;
    private const long MaxManifestBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>Hash of this PC's name, as stored in manifests.</summary>
    public static string MachineId { get; } =
        Hex(SHA256.HashData(Encoding.UTF8.GetBytes("MultiKeyDashboard|" + Environment.MachineName.ToUpperInvariant())))[..16];

    // ----- Create -----

    /// <summary>
    /// Writes a backup of <paramref name="dataDir"/> to <paramref name="destination"/>. The file is written
    /// under a temporary name, read back and checked, and only then given its final name.
    /// </summary>
    public static BackupManifest Create(string dataDir, string destination, BackupOptions options, string appVersion, int schema,
        Action<double>? progress = null, CancellationToken cancel = default, string? machine = null)
    {
        List<CatalogFile> files = BackupCatalog.Scan(dataDir, options.IncludeVault, options.IncludeClipboard);
        var manifest = new BackupManifest
        {
            Format = FormatName,
            FormatVersion = FormatVersion,
            AppVersion = appVersion,
            Schema = schema,
            Created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            Machine = machine ?? MachineId,
            Kind = options.Kind,
            IncludesVault = options.IncludeVault,
            IncludesClipboard = options.IncludeClipboard,
            ConfigHash = ConfigHashOf(dataDir),
            Protected = BackupCatalog.FindProtected(files)
        };

        string? folder = Path.GetDirectoryName(Path.GetFullPath(destination));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        string temp = destination + ".part";
        bool encrypted = !string.IsNullOrEmpty(options.Password);
        try
        {
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                BackupCrypto.EncryptingStream? sealer = encrypted
                    ? BackupCrypto.BeginEncrypt(output, options.Password!, HintOf(manifest))
                    : null;
                try
                {
                    Stream sink = sealer != null ? sealer : output;
                    long total = Math.Max(1, files.Sum(f => f.Size));
                    long done = 0;
                    using (var zip = new ZipArchive(sink, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        byte[] buffer = new byte[81920];
                        foreach (CatalogFile file in files)
                        {
                            cancel.ThrowIfCancellationRequested();
                            string shown = file.Path.Replace('\\', '/');
                            FileStream input;
                            DateTime modified;
                            try
                            {
                                input = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                                modified = File.GetLastWriteTimeUtc(file.FullPath);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                manifest.Skipped.Add(shown);
                                continue;
                            }

                            using (input)
                            {
                                ZipArchiveEntry entry = zip.CreateEntry(DataPrefix + shown, CompressionLevel.Optimal);
                                entry.LastWriteTime = new DateTimeOffset(ClampZipTime(modified), TimeSpan.Zero);
                                using Stream target = entry.Open();
                                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                                long size = 0;
                                int read;
                                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    cancel.ThrowIfCancellationRequested();
                                    sha.AppendData(buffer, 0, read);
                                    target.Write(buffer, 0, read);
                                    size += read;
                                    done += read;
                                    progress?.Invoke(Math.Min(0.9, 0.9 * done / total));
                                }
                                manifest.Files.Add(new ManifestFile
                                {
                                    Path = shown,
                                    Size = size,
                                    Sha256 = Hex(sha.GetHashAndReset()),
                                    Category = file.Category,
                                    Modified = modified.ToString("o", CultureInfo.InvariantCulture)
                                });
                                manifest.TotalBytes += size;
                            }
                        }

                        ZipArchiveEntry manifestEntry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
                        using Stream manifestStream = manifestEntry.Open();
                        JsonSerializer.Serialize(manifestStream, manifest, Json);
                    }
                    sealer?.Finish();
                    output.Flush(flushToDisk: true);
                }
                finally
                {
                    sealer?.Dispose();
                }
            }

            // Read the file back and check every hash before it gets its final name.
            using (Open(temp, options.Password, schema, dataDir)) { }
            progress?.Invoke(1);
            File.Move(temp, destination, overwrite: true);
            return manifest;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static DateTime ClampZipTime(DateTime utc) =>
        utc.Year < 1980 ? new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        : utc.Year > 2107 ? new DateTime(2107, 12, 31, 0, 0, 0, DateTimeKind.Utc)
        : utc;

    public static BackupHint HintOf(BackupManifest manifest) => new()
    {
        Created = manifest.Created,
        Machine = manifest.Machine,
        AppVersion = manifest.AppVersion,
        Schema = manifest.Schema,
        Kind = manifest.Kind,
        ConfigHash = manifest.ConfigHash
    };

    /// <summary>SHA-256 of config.json, or "" when there is none.</summary>
    public static string ConfigHashOf(string dataDir)
    {
        try
        {
            string path = Path.Combine(dataDir, "config.json");
            if (!File.Exists(path)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Hex(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // ----- Open and validate -----

    /// <summary>
    /// Reads only who made a backup and when. Works without the password. Returns null when the file is
    /// not a backup.
    /// </summary>
    public static BackupHint? ReadHint(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            EncryptedHeader? header = BackupCrypto.TryReadHeader(stream, out _);
            if (header != null) return header.Hint;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            ZipArchiveEntry? entry = zip.GetEntry(ManifestName);
            if (entry == null || entry.Length > MaxManifestBytes) return null;
            using Stream manifestStream = entry.Open();
            BackupManifest? manifest = JsonSerializer.Deserialize<BackupManifest>(manifestStream, Json);
            return manifest == null || manifest.Format != FormatName ? null : HintOf(manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or BackupException)
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a backup and checks all of it: the format, the settings format (a newer one is refused), every
    /// path (nothing may leave the data folder) and every file's size and SHA-256. Throws
    /// <see cref="BackupException"/> with a message for the user when anything is wrong.
    /// </summary>
    public static OpenedBackup Open(string path, string? password, int currentSchema, string dataDir, CancellationToken cancel = default)
    {
        FileStream? stream = null;
        string? temp = null;
        ZipArchive? zip = null;
        try
        {
            long fileSize;
            bool encrypted;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                fileSize = stream.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new BackupException("failed", "The backup file could not be opened: " + ex.Message);
            }

            EncryptedHeader? header = BackupCrypto.TryReadHeader(stream, out byte[] headerHash);
            encrypted = header != null;
            if (header != null)
            {
                if (string.IsNullOrEmpty(password))
                {
                    throw new BackupException("password-needed", "This backup is protected with a password.");
                }
                temp = Path.Combine(Path.GetTempPath(), "mkbackup-" + Guid.NewGuid().ToString("N") + ".tmp");
                var plain = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
                try
                {
                    BackupCrypto.Decrypt(stream, plain, password, header, headerHash, cancel);
                }
                catch
                {
                    plain.Dispose();
                    throw;
                }
                stream.Dispose();
                stream = plain;
                temp = null; // DeleteOnClose removes it.
                stream.Position = 0;
            }

            try
            {
                zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            }
            catch (InvalidDataException)
            {
                throw new BackupException("bad-format", "This file is not a MultiKey Dashboard backup, or it is damaged.");
            }

            BackupManifest manifest;
            bool legacy;
            int ignored = 0;
            try
            {
                (manifest, legacy, ignored) = Validate(zip, dataDir, currentSchema, File.GetLastWriteTimeUtc(path), cancel);
            }
            catch (InvalidDataException)
            {
                throw new BackupException("tampered", "The backup file is damaged: its contents could not be read. Nothing was restored.");
            }

            var opened = new OpenedBackup(stream, temp, zip, manifest, legacy, encrypted, ignored, fileSize);
            stream = null;
            zip = null;
            temp = null;
            return opened;
        }
        finally
        {
            zip?.Dispose();
            stream?.Dispose();
            if (temp != null) TryDelete(temp);
        }
    }

    private static (BackupManifest Manifest, bool Legacy, int Ignored) Validate(ZipArchive zip, string dataDir, int currentSchema, DateTime fileTimeUtc, CancellationToken cancel)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (IsFolderEntry(entry)) continue;
            if (!entries.TryAdd(entry.FullName.Replace('\\', '/'), entry))
            {
                throw new BackupException("tampered", "The backup holds the same file twice (" + Shorten(entry.FullName) + "). It was refused.");
            }
        }

        if (!entries.TryGetValue(ManifestName, out ZipArchiveEntry? manifestEntry))
        {
            return ValidateLegacy(entries, dataDir, currentSchema, fileTimeUtc, cancel);
        }

        BackupManifest? manifest;
        try
        {
            if (manifestEntry.Length > MaxManifestBytes) throw new JsonException();
            using Stream manifestStream = manifestEntry.Open();
            manifest = JsonSerializer.Deserialize<BackupManifest>(manifestStream, Json);
        }
        catch (JsonException)
        {
            manifest = null;
        }
        if (manifest == null || manifest.Format != FormatName || manifest.Files == null)
        {
            throw new BackupException("bad-format", "The backup's contents list (manifest.json) is damaged. It was refused.");
        }
        if (manifest.FormatVersion > FormatVersion)
        {
            throw new BackupException("newer-schema", "This backup was made by a newer MultiKey Dashboard (backup format " + manifest.FormatVersion + "). Update the app, then restore it.");
        }
        CheckSchema(manifest.Schema, currentSchema, manifest.AppVersion);

        var listed = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFile file in manifest.Files)
        {
            if (file == null || !BackupCatalog.IsSafeRelative(dataDir, file.Path ?? ""))
            {
                throw new BackupException("unsafe-path", "The backup holds a file with an unsafe path (" + Shorten(file?.Path) + "). It was refused and nothing was changed.");
            }
            if (BackupCatalog.IsExcluded(file.Path!))
            {
                throw new BackupException("tampered", "The backup holds a file that MultiKey Dashboard never backs up (" + Shorten(file.Path) + "). It was refused.");
            }
            file.Path = file.Path!.Replace('\\', '/');
            // Categories are worked out again here, never taken from the file.
            file.Category = BackupCatalog.CategoryOf(file.Path);
            if (!listed.TryAdd(file.Path, file))
            {
                throw new BackupException("tampered", "The backup lists the same file twice (" + Shorten(file.Path) + "). It was refused.");
            }
        }

        foreach (string name in entries.Keys)
        {
            if (name.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = name.StartsWith(DataPrefix, StringComparison.Ordinal) ? name[DataPrefix.Length..] : "";
            if (relative.Length == 0 || !BackupCatalog.IsSafeRelative(dataDir, relative))
            {
                throw new BackupException("unsafe-path", "The backup holds a file with an unsafe path (" + Shorten(name) + "). It was refused and nothing was changed.");
            }
            if (!listed.ContainsKey(relative))
            {
                throw new BackupException("tampered", "The backup holds a file that is not in its contents list (" + Shorten(relative) + "). It was refused.");
            }
        }

        foreach (ManifestFile file in manifest.Files)
        {
            cancel.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(DataPrefix + file.Path, out ZipArchiveEntry? entry))
            {
                throw new BackupException("tampered", "A file is missing from the backup (" + Shorten(file.Path) + "). It was refused.");
            }
            string hash = HashEntry(entry, file.Size, cancel, out long size);
            if (size != file.Size || !hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new BackupException("tampered", "A file in the backup does not match its checksum (" + Shorten(file.Path) + "). The backup is damaged or was changed, so it was refused.");
            }
        }

        CheckConfigSchema(entries, DataPrefix + "config.json", currentSchema);
        return (manifest, false, 0);
    }

    /// <summary>A zip made by the setup program before an update: the data folder's files, no manifest.</summary>
    private static (BackupManifest, bool, int) ValidateLegacy(Dictionary<string, ZipArchiveEntry> entries, string dataDir, int currentSchema, DateTime fileTimeUtc, CancellationToken cancel)
    {
        if (!entries.ContainsKey("config.json"))
        {
            throw new BackupException("bad-format", "This file is not a MultiKey Dashboard backup: it has no contents list and no settings file.");
        }

        var manifest = new BackupManifest
        {
            Format = FormatName,
            FormatVersion = 0,
            Created = fileTimeUtc.ToString("o", CultureInfo.InvariantCulture),
            Kind = "before-update",
            IncludesVault = true,
            IncludesClipboard = true
        };
        int ignored = 0;
        foreach ((string name, ZipArchiveEntry entry) in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            if (!BackupCatalog.IsSafeRelative(dataDir, name))
            {
                throw new BackupException("unsafe-path", "The backup holds a file with an unsafe path (" + Shorten(name) + "). It was refused and nothing was changed.");
            }
            if (BackupCatalog.IsExcluded(name))
            {
                ignored++;
                continue;
            }
            string hash = HashEntry(entry, long.MaxValue, cancel, out long size);
            manifest.Files.Add(new ManifestFile
            {
                Path = name,
                Size = size,
                Sha256 = hash,
                Category = BackupCatalog.CategoryOf(name),
                Modified = entry.LastWriteTime.UtcDateTime.ToString("o", CultureInfo.InvariantCulture)
            });
            manifest.TotalBytes += size;
        }
        manifest.Schema = CheckConfigSchema(entries, "config.json", currentSchema);
        return (manifest, true, ignored);
    }

    private static void CheckSchema(int schema, int currentSchema, string appVersion)
    {
        if (schema <= currentSchema) return;
        string from = string.IsNullOrWhiteSpace(appVersion) ? "a newer MultiKey Dashboard" : "MultiKey Dashboard " + appVersion;
        throw new BackupException("newer-schema",
            $"This backup was made by {from}, which stores settings in a newer format ({schema}) than this version understands ({currentSchema}). Update MultiKey Dashboard first, then restore it. Nothing was changed.");
    }

    /// <summary>Reads "schema" from the config.json inside the backup, so a wrong manifest cannot hide a newer file.</summary>
    private static int CheckConfigSchema(Dictionary<string, ZipArchiveEntry> entries, string name, int currentSchema)
    {
        if (!entries.TryGetValue(name, out ZipArchiveEntry? entry) || entry.Length > MaxManifestBytes) return 0;
        int schema = 0;
        try
        {
            using Stream stream = entry.Open();
            using JsonDocument document = JsonDocument.Parse(stream);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("schema", out JsonElement value) && value.ValueKind == JsonValueKind.Number)
            {
                schema = value.GetInt32();
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new BackupException("tampered", "The settings file inside the backup cannot be read. The backup was refused.");
        }
        CheckSchema(schema, currentSchema, "");
        return schema;
    }

    private static bool IsFolderEntry(ZipArchiveEntry entry) =>
        entry.Length == 0 && (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'));

    /// <summary>SHA-256 of a zip entry. Stops when the entry is longer than declared (no zip bombs).</summary>
    private static string HashEntry(ZipArchiveEntry entry, long expectedSize, CancellationToken cancel, out long size)
    {
        using Stream stream = entry.Open();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        size = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            size += read;
            if (size > expectedSize) break;
            sha.AppendData(buffer, 0, read);
        }
        return Hex(sha.GetHashAndReset());
    }

    // ----- Preview -----

    private sealed class Plan
    {
        public List<ManifestFile> Write { get; } = new();
        public List<string> Remove { get; } = new();
        public int Same { get; set; }
        public Dictionary<string, CategoryChange> Categories { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>What restoring would change, per part. Pass <paramref name="categories"/> to look at some parts only.</summary>
    public static List<CategoryChange> Preview(OpenedBackup backup, string dataDir, IReadOnlyCollection<string>? categories = null, CancellationToken cancel = default) =>
        MakePlan(backup, dataDir, categories, cancel).Categories.Values
            .OrderBy(c => BackupCatalog.OrderOf(c.Id)).ThenBy(c => c.Label, StringComparer.OrdinalIgnoreCase).ToList();

    private static Plan MakePlan(OpenedBackup backup, string dataDir, IReadOnlyCollection<string>? categories, CancellationToken cancel)
    {
        var plan = new Plan();
        string root = Path.GetFullPath(dataDir).TrimEnd('\\');
        bool Selected(string category) => categories == null || categories.Contains(category);

        CategoryChange Change(string category)
        {
            if (!plan.Categories.TryGetValue(category, out CategoryChange? change))
            {
                plan.Categories[category] = change = new CategoryChange { Id = category, Label = BackupCatalog.LabelOf(category) };
            }
            return change;
        }

        var inBackup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (ManifestFile file in backup.Manifest.Files)
        {
            present.Add(file.Category);
            if (!Selected(file.Category)) continue;
            cancel.ThrowIfCancellationRequested();
            inBackup.Add(file.Path);
            CategoryChange change = Change(file.Category);
            change.Files++;
            change.Bytes += file.Size;

            string target = Path.Combine(root, file.Path.Replace('/', '\\'));
            if (!File.Exists(target))
            {
                change.Add++;
                plan.Write.Add(file);
            }
            else if (SameContent(target, file))
            {
                change.Same++;
                plan.Same++;
            }
            else
            {
                change.Change++;
                plan.Write.Add(file);
            }
        }

        // Files of a restored part that the backup does not have are taken away, so the part ends up
        // exactly as it was. Parts the backup does not hold at all are left alone.
        foreach (CatalogFile file in BackupCatalog.Scan(root, includeVault: true, includeClipboard: true))
        {
            if (!present.Contains(file.Category) || !Selected(file.Category)) continue;
            string shown = file.Path.Replace('\\', '/');
            if (inBackup.Contains(shown)) continue;
            Change(file.Category).Remove++;
            plan.Remove.Add(shown);
        }
        return plan;
    }

    private static bool SameContent(string path, ManifestFile file)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length != file.Size) return false;
            return Hex(SHA256.HashData(stream)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ----- Restore -----

    /// <summary>
    /// Restores a checked backup into <paramref name="dataDir"/>:
    /// 1. copies the current data to backups\before-restore-*.zip,
    /// 2. unpacks the wanted files into a staging folder and checks every hash again,
    /// 3. swaps them in. If any file cannot be swapped, every change is undone and the data stays as it was.
    /// </summary>
    public static RestoreResult Restore(OpenedBackup backup, string dataDir, IReadOnlyCollection<string>? categories, string appVersion, int schema,
        Action<double>? progress = null, CancellationToken cancel = default)
    {
        string root = Path.GetFullPath(dataDir).TrimEnd('\\');
        Directory.CreateDirectory(root);
        Plan plan = MakePlan(backup, root, categories, cancel);
        var result = new RestoreResult
        {
            Unchanged = plan.Same,
            Categories = plan.Categories.Keys.ToList()
        };
        if (plan.Write.Count == 0 && plan.Remove.Count == 0) return result;

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string backups = Path.Combine(root, BackupsFolder);
        Directory.CreateDirectory(backups);

        // 1. A copy of what is there now, including the vault and clipboard, so the restore can be taken back.
        if (BackupCatalog.Scan(root, includeVault: true, includeClipboard: true).Count > 0)
        {
            string before = UniquePath(Path.Combine(backups, $"before-restore-{stamp}.zip"));
            Create(root, before, new BackupOptions { IncludeVault = true, IncludeClipboard = true, Kind = "before-restore" }, appVersion, schema, null, cancel);
            result.PreBackup = before;
            Prune(backups, "before-restore-*.zip", KeepBeforeRestore);
        }
        progress?.Invoke(0.3);

        string staging = Path.Combine(backups, ".restore-" + stamp + "-" + Guid.NewGuid().ToString("N")[..6]);
        string incoming = Path.Combine(staging, "new");
        string outgoing = Path.Combine(staging, "old");
        try
        {
            // 2. Stage and verify.
            long total = Math.Max(1, plan.Write.Sum(f => f.Size));
            long done = 0;
            foreach (ManifestFile file in plan.Write)
            {
                cancel.ThrowIfCancellationRequested();
                string relative = file.Path.Replace('/', '\\');
                if (!BackupCatalog.IsSafeRelative(incoming, relative) || !BackupCatalog.IsSafeRelative(root, relative))
                {
                    throw new BackupException("unsafe-path", "The backup holds a file with an unsafe path (" + Shorten(file.Path) + "). Nothing was changed.");
                }
                ZipArchiveEntry entry = backup.Zip.GetEntry(backup.EntryName(file))
                    ?? throw new BackupException("tampered", "A file is missing from the backup (" + Shorten(file.Path) + "). Nothing was changed.");
                string target = Path.Combine(incoming, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string hash = ExtractEntry(entry, target, file.Size, cancel);
                if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BackupException("tampered", "A restored file does not match its checksum (" + Shorten(file.Path) + "). Nothing was changed.");
                }
                done += file.Size;
                progress?.Invoke(0.3 + 0.5 * done / total);
            }

            // 3. Swap, keeping a journal so a failure half-way is undone.
            var journal = new List<(string Target, string? Kept, bool Placed)>();
            try
            {
                foreach (ManifestFile file in plan.Write)
                {
                    string relative = file.Path.Replace('/', '\\');
                    string target = Path.Combine(root, relative);
                    string? kept = null;
                    if (File.Exists(target))
                    {
                        kept = Path.Combine(outgoing, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                        File.Move(target, kept);
                    }
                    journal.Add((target, kept, false));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(Path.Combine(incoming, relative), target);
                    journal[^1] = (target, kept, true);
                }
                foreach (string shown in plan.Remove)
                {
                    string relative = shown.Replace('/', '\\');
                    if (!BackupCatalog.IsSafeRelative(root, relative)) continue;
                    string target = Path.Combine(root, relative);
                    if (!File.Exists(target)) continue;
                    string kept = Path.Combine(outgoing, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    File.Move(target, kept);
                    journal.Add((target, kept, false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Rollback(journal);
                throw new BackupException("locked",
                    "A file is in use and could not be replaced (" + ex.Message + ") Every change was undone: your data is as it was. Close what is using it, or restart MultiKey Dashboard, and try again.");
            }

            result.Written = plan.Write.Count;
            result.Removed = plan.Remove.Count;
            result.ConfigRestored = plan.Write.Any(f => f.Path.Equals("config.json", StringComparison.OrdinalIgnoreCase));
            foreach (string shown in plan.Remove) RemoveEmptyFolders(root, Path.GetDirectoryName(Path.Combine(root, shown.Replace('/', '\\'))));
            progress?.Invoke(1);
            return result;
        }
        finally
        {
            TryDeleteFolder(staging);
        }
    }

    private static void Rollback(List<(string Target, string? Kept, bool Placed)> journal)
    {
        for (int i = journal.Count - 1; i >= 0; i--)
        {
            (string target, string? kept, bool placed) = journal[i];
            try
            {
                if (placed && File.Exists(target)) File.Delete(target);
                if (kept != null && File.Exists(kept)) File.Move(kept, target, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep undoing the rest; the before-restore copy still holds everything.
            }
        }
    }

    private static string ExtractEntry(ZipArchiveEntry entry, string target, long expectedSize, CancellationToken cancel)
    {
        using Stream input = entry.Open();
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long size = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancel.ThrowIfCancellationRequested();
            size += read;
            if (size > expectedSize) throw new BackupException("tampered", "A file in the backup is larger than its contents list says. Nothing was changed.");
            sha.AppendData(buffer, 0, read);
            output.Write(buffer, 0, read);
        }
        output.Flush(flushToDisk: true);
        return Hex(sha.GetHashAndReset());
    }

    private static void RemoveEmptyFolders(string root, string? folder)
    {
        try
        {
            while (!string.IsNullOrEmpty(folder) && folder.Length > root.Length && folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ----- Files and folders -----

    /// <summary>Deletes all but the newest <paramref name="keep"/> files matching a pattern. Returns the deleted paths.</summary>
    public static List<string> Prune(string folder, string pattern, int keep)
    {
        var deleted = new List<string>();
        try
        {
            if (!Directory.Exists(folder)) return deleted;
            foreach (FileInfo file in new DirectoryInfo(folder).GetFiles(pattern).OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).Skip(Math.Max(1, keep)))
            {
                try
                {
                    file.Delete();
                    deleted.Add(file.FullName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return deleted;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string folder = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(folder, $"{name}-{i}{extension}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    /// <summary>A file name for messages: short, and without control characters.</summary>
    private static string Shorten(string? value)
    {
        string text = new((value ?? "").Where(c => !char.IsControl(c)).ToArray());
        return text.Length > 80 ? text[..77] + "..." : text;
    }
}
