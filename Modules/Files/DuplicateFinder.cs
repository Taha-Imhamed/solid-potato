using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Files;

internal sealed class DupOptions
{
    public List<string> Folders { get; set; } = new();
    /// <summary>Minimum file size in bytes.</summary>
    public long MinSize { get; set; } = 1024 * 1024;
    /// <summary>Only these extensions (empty = all). Without dots, lower case.</summary>
    public List<string> Extensions { get; set; } = new();
    /// <summary>Preset type filter: all, images, video, audio, documents, archives.</summary>
    public string Kind { get; set; } = "all";
    public bool IncludeHidden { get; set; }
}

internal sealed class DupFile
{
    public string Path { get; set; } = "";
    public long Modified { get; set; }
    public long Created { get; set; }
    /// <summary>Hard links of this file (1 = none). Deleting one link of several frees no space.</summary>
    public int Links { get; set; } = 1;
}

internal sealed class DupGroup
{
    public int Id { get; set; }
    public string Hash { get; set; } = "";
    public long Size { get; set; }
    public List<DupFile> Files { get; set; } = new();
    /// <summary>Space the extra copies use; hard-linked copies share their data, so they count once.</summary>
    public long Wasted => Size * Math.Max(0, Files.Count(f => f.Links <= 1) - (Files.All(f => f.Links <= 1) ? 1 : 0));
}

internal sealed class DupProgress
{
    public string Stage = "listing";
    public long Files;
    public long Candidates;
    public long Hashed;
    public long HashTotal;
    public long BytesHashed;
}

/// <summary>
/// Finds identical files: group by size, then by a partial hash (size + first and last 64 KB),
/// then by a full SHA-256, each stage in parallel. Hard links of one file are recognised by
/// their file id and kept as one entry, since deleting a hard link frees nothing.
/// </summary>
internal sealed class DuplicateFinder
{
    private const int Chunk = 64 * 1024;
    public DupProgress Progress { get; } = new();

    private static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["images"] = "jpg jpeg png gif bmp webp heic heif tif tiff raw cr2 nef arw dng psd avif".Split(' '),
        ["video"] = "mp4 mkv avi mov wmv webm m4v flv mpg mpeg ts m2ts 3gp".Split(' '),
        ["audio"] = "mp3 wav flac aac m4a ogg opus wma aiff".Split(' '),
        ["documents"] = "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf md epub csv".Split(' '),
        ["archives"] = "zip 7z rar tar gz tgz bz2 xz iso img".Split(' ')
    };

    public List<DupGroup> Find(DupOptions options, CancellationToken token)
    {
        var allowed = new HashSet<string>(options.Extensions.Select(e => e.Trim().TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        if (Kinds.TryGetValue(options.Kind ?? "", out var kind)) foreach (var e in kind) allowed.Add(e);
        long minSize = Math.Max(1, options.MinSize);

        // 1. List every file (parallel per folder), skipping reparse points and cloud placeholders.
        Progress.Stage = "listing";
        var files = new ConcurrentBag<(string Path, long Size, long Modified)>();
        var roots = options.Folders.Select(f => Path.GetFullPath(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // A folder inside another chosen folder would be listed twice.
        roots = roots.Where(r => !roots.Any(o => o != r && r.StartsWith(Path.TrimEndingDirectorySeparator(o) + "\\", StringComparison.OrdinalIgnoreCase))).ToList();

        var queue = new ConcurrentQueue<string>(roots);
        int pending = roots.Count;
        int workers = Math.Clamp(Environment.ProcessorCount, 4, 12);
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ =>
        {
            var entries = new List<FilesNative.Entry>(256);
            while (Volatile.Read(ref pending) > 0 && !token.IsCancellationRequested)
            {
                if (!queue.TryDequeue(out var dir)) { Thread.Sleep(2); continue; }
                try
                {
                    entries.Clear();
                    FilesNative.List(dir, entries, out _);
                    foreach (var e in entries)
                    {
                        if (!options.IncludeHidden && (e.Attributes & (FilesNative.FILE_ATTRIBUTE_HIDDEN | FilesNative.FILE_ATTRIBUTE_SYSTEM)) != 0) continue;
                        if (e.IsReparse) continue;
                        string path = Path.Combine(dir, e.Name);
                        if (e.IsDirectory)
                        {
                            Interlocked.Increment(ref pending);
                            queue.Enqueue(path);
                            continue;
                        }
                        if (e.IsCloudOnly || e.Size < minSize) continue;
                        if (allowed.Count > 0 && !allowed.Contains(FileCategories.Extension(e.Name))) continue;
                        files.Add((path, e.Size, e.LastWriteUtcTicks));
                        Interlocked.Increment(ref Progress.Files);
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Decrement(ref pending);
                }
            }
        });
        token.ThrowIfCancellationRequested();

        // 2. Same size.
        var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
        Progress.Candidates = bySize.Sum(g => g.Count());

        // 3. Partial hash: size + first and last 64 KB.
        Progress.Stage = "partial";
        Progress.HashTotal = Progress.Candidates;
        Progress.Hashed = 0;
        var partial = new ConcurrentDictionary<string, ConcurrentBag<(string Path, long Size, long Modified)>>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = token };
        Parallel.ForEach(bySize.SelectMany(g => g), parallel, f =>
        {
            string? h = PartialHash(f.Path, f.Size);
            Interlocked.Increment(ref Progress.Hashed);
            if (h != null) partial.GetOrAdd(f.Size + ":" + h, _ => new()).Add(f);
        });

        // 4. Full SHA-256 for files whose partial hashes match (files up to 128 KB are already fully hashed).
        Progress.Stage = "full";
        var needFull = partial.Values.Where(b => b.Count > 1).ToList();
        Progress.HashTotal = needFull.Sum(b => b.Count);
        Progress.Hashed = 0;
        var full = new ConcurrentDictionary<string, ConcurrentDictionary<string, (string Path, long Size, long Modified)>>();
        var links = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(needFull.SelectMany(b => b), parallel, f =>
        {
            var (hash, id, linkCount) = FullHash(f.Path, f.Size, token);
            links[f.Path] = linkCount;
            Interlocked.Increment(ref Progress.Hashed);
            Interlocked.Add(ref Progress.BytesHashed, f.Size);
            if (hash == null) return;
            // Keyed by file id: hard links of the same file collapse into one entry.
            full.GetOrAdd(f.Size + ":" + hash, _ => new(StringComparer.OrdinalIgnoreCase)).TryAdd(id ?? f.Path, f);
        });
        token.ThrowIfCancellationRequested();

        Progress.Stage = "done";
        int nextId = 1;
        return full
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => new DupGroup
            {
                Hash = kv.Key[(kv.Key.IndexOf(':') + 1)..],
                Size = kv.Value.Values.First().Size,
                Files = kv.Value.Values
                    .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                    .Select(f => new DupFile { Path = f.Path, Modified = f.Modified, Created = SafeCreated(f.Path), Links = links.GetValueOrDefault(f.Path, 1) })
                    .ToList()
            })
            .OrderByDescending(g => g.Wasted)
            .Select(g => { g.Id = nextId++; return g; })
            .ToList();
    }

    private static long SafeCreated(string path)
    {
        try { return File.GetCreationTimeUtc(path).Ticks; } catch { return 0; }
    }

    private static string? PartialHash(string path, long size)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            byte[] buffer = new byte[Chunk * 2];
            int read = RandomAccess.Read(handle, buffer.AsSpan(0, Chunk), 0);
            if (size > Chunk)
            {
                long tail = Math.Max(Chunk, size - Chunk);
                read += RandomAccess.Read(handle, buffer.AsSpan(read, (int)Math.Min(Chunk, size - tail)), tail);
            }
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, read)));
        }
        catch
        {
            return null; // Locked or vanished: not a candidate.
        }
    }

    private static (string? Hash, string? Id, int Links) FullHash(string path, long size, CancellationToken token)
    {
        try
        {
            using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
            string? id = FilesNative.FileId(handle, out int linkCount);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1024 * 1024];
            long offset = 0;
            while (offset < size)
            {
                token.ThrowIfCancellationRequested();
                int n = RandomAccess.Read(handle, buffer, offset);
                if (n <= 0) break;
                sha.AppendData(buffer, 0, n);
                offset += n;
            }
            if (offset != size) return (null, null, 1); // Changed while hashing.
            return (Convert.ToHexString(sha.GetHashAndReset()), id, linkCount);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (null, null, 1);
        }
    }
}
