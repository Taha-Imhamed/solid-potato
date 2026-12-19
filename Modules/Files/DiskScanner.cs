using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace MultiKeyDashboard.Modules.Files;

/// <summary>File type groups used for colours and the "size by type" list.</summary>
internal static class FileCategories
{
    public const int Count = 8;
    public static readonly string[] Names = { "Video", "Audio", "Images", "Documents", "Archives", "Apps & system", "Code & data", "Other" };

    private static readonly Dictionary<string, byte> Map = Build();

    private static Dictionary<string, byte> Build()
    {
        var map = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        void Add(byte cat, string list) { foreach (var e in list.Split(' ')) map[e] = cat; }
        Add(0, "mp4 mkv avi mov wmv webm m4v flv mpg mpeg ts m2ts 3gp vob");
        Add(1, "mp3 wav flac aac m4a ogg opus wma aiff aif mid midi");
        Add(2, "jpg jpeg png gif bmp webp heic heif tif tiff raw cr2 nef arw dng psd svg ico avif");
        Add(3, "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf md epub csv one pub");
        Add(4, "zip 7z rar tar gz tgz bz2 xz zst iso img vhd vhdx cab wim esd");
        Add(5, "exe dll sys msi msix appx msp cat mui drv ocx efi pak bin dat");
        Add(6, "cs js ts json xml html css py java c cpp h hpp go rs rb php sql db sqlite mdb pdb lib obj o a jar class log ini cfg yml yaml");
        return map;
    }

    public static byte Of(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        if (dot < 0 || dot == fileName.Length - 1) return 7;
        return Map.TryGetValue(fileName[(dot + 1)..], out byte c) ? c : (byte)7;
    }

    public static string Extension(string fileName)
    {
        int dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1 || fileName.Length - dot > 12) return "";
        return fileName[(dot + 1)..].ToLowerInvariant();
    }
}

internal sealed class FileItem
{
    public string Name = "";
    public long Size;
    public byte Cat;
    public long Modified;
}

internal sealed class DirNode
{
    public const int KeepFiles = 16;

    public string Name = "";
    public DirNode? Parent;
    public List<DirNode>? Dirs;
    /// <summary>The largest files directly in this folder (at most <see cref="KeepFiles"/>), biggest first.</summary>
    public FileItem[]? Files;
    /// <summary>Files directly in this folder that are not in <see cref="Files"/>.</summary>
    public long OtherSize;
    public int OtherCount;
    /// <summary>Totals including every sub-folder (filled after the scan).</summary>
    public long Size;
    public int FileCount;
    public int DirCount;
    public long[] Cat = new long[FileCategories.Count];
    public bool Denied;
}

internal sealed class ScanResult
{
    public string RootPath = "";
    public DirNode Root = new();
    public DateTime FinishedUtc;
    public double Seconds;
    public int DeniedCount;
    public int SkippedLinks;
    public long CloudOnlyBytes;
    public bool Cancelled;
    public Dictionary<string, (long Size, int Count)> Extensions = new(StringComparer.OrdinalIgnoreCase);

    public string PathOf(DirNode node)
    {
        var parts = new Stack<string>();
        for (var n = node; n != null && n != Root; n = n.Parent) parts.Push(n.Name);
        string path = RootPath;
        foreach (var p in parts) path = Path.Combine(path, p);
        return path;
    }

    public DirNode? Find(string path)
    {
        if (string.IsNullOrEmpty(path)) return Root;
        string root = Path.TrimEndingDirectorySeparator(RootPath);
        string full = Path.TrimEndingDirectorySeparator(path);
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return Root;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        string rel = full[root.Length..].TrimStart('\\');
        var node = Root;
        foreach (string part in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Dirs?.FirstOrDefault(d => d.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (node == null) return null;
        }
        return node;
    }
}

internal sealed class ScanProgress
{
    public long Files;
    public long Dirs;
    public long Bytes;
    public long Denied;
    public long ExpectedBytes;
    public string Current = "";
}

/// <summary>
/// Parallel folder scanner. Worker threads take folders from a shared stack and list them with
/// FindFirstFileEx (basic info, large fetch). Reparse points (junctions, symlinks, mount points) are
/// not followed, so nothing is counted twice; cloud-only placeholders are not counted as used space.
/// Only the largest files of each folder are kept, which bounds memory on whole-drive scans.
/// </summary>
internal sealed class DiskScanner
{
    public ScanProgress Progress { get; } = new();

    public ScanResult Scan(string rootPath, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        rootPath = Path.GetFullPath(rootPath);
        var result = new ScanResult { RootPath = rootPath, Root = new DirNode { Name = rootPath } };

        try
        {
            string? root = Path.GetPathRoot(rootPath);
            if (root != null && Path.TrimEndingDirectorySeparator(root).Equals(Path.TrimEndingDirectorySeparator(rootPath), StringComparison.OrdinalIgnoreCase))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady) Progress.ExpectedBytes = drive.TotalSize - drive.TotalFreeSpace;
            }
        }
        catch { }

        var stack = new ConcurrentStack<(DirNode Node, string Path)>();
        using var available = new SemaphoreSlim(0);
        int pending = 1;
        int workers = Math.Clamp(Environment.ProcessorCount, 4, 16);
        bool done = false;
        int denied = 0, links = 0;
        long cloud = 0;
        var extensionMaps = new ConcurrentBag<Dictionary<string, (long Size, int Count)>>();

        stack.Push((result.Root, rootPath));
        available.Release();

        void Worker()
        {
            var entries = new List<FilesNative.Entry>(256);
            var extensions = new Dictionary<string, (long Size, int Count)>(StringComparer.OrdinalIgnoreCase);
            extensionMaps.Add(extensions);
            var keep = new List<FileItem>(64);
            while (true)
            {
                try { available.Wait(token); }
                catch (OperationCanceledException) { return; }
                if (Volatile.Read(ref done)) return;
                if (!stack.TryPop(out var work)) continue;

                try
                {
                    entries.Clear();
                    if (!FilesNative.List(work.Path, entries, out _))
                    {
                        work.Node.Denied = true;
                        Interlocked.Increment(ref denied);
                        Interlocked.Increment(ref Progress.Denied);
                    }

                    keep.Clear();
                    long otherSize = 0;
                    int otherCount = 0;
                    long bytes = 0;
                    int files = 0;
                    foreach (var e in entries)
                    {
                        if (e.IsDirectory)
                        {
                            if (e.IsReparse) { Interlocked.Increment(ref links); continue; }
                            var child = new DirNode { Name = e.Name, Parent = work.Node };
                            (work.Node.Dirs ??= new List<DirNode>()).Add(child);
                            Interlocked.Increment(ref pending);
                            stack.Push((child, Path.Combine(work.Path, e.Name)));
                            available.Release();
                            continue;
                        }
                        if (e.IsReparse && e.Size == 0) { Interlocked.Increment(ref links); continue; }
                        if (e.IsCloudOnly) { Interlocked.Add(ref cloud, e.Size); continue; }

                        files++;
                        bytes += e.Size;
                        byte cat = FileCategories.Of(e.Name);
                        work.Node.Cat[cat] += e.Size;
                        string ext = FileCategories.Extension(e.Name);
                        extensions[ext] = extensions.TryGetValue(ext, out var s) ? (s.Size + e.Size, s.Count + 1) : (e.Size, 1);
                        keep.Add(new FileItem { Name = e.Name, Size = e.Size, Cat = cat, Modified = e.LastWriteUtcTicks });
                    }

                    if (keep.Count > DirNode.KeepFiles)
                    {
                        keep.Sort((a, b) => b.Size.CompareTo(a.Size));
                        for (int i = DirNode.KeepFiles; i < keep.Count; i++) { otherSize += keep[i].Size; otherCount++; }
                        keep.RemoveRange(DirNode.KeepFiles, keep.Count - DirNode.KeepFiles);
                    }
                    else
                    {
                        keep.Sort((a, b) => b.Size.CompareTo(a.Size));
                    }
                    work.Node.Files = keep.Count > 0 ? keep.ToArray() : null;
                    work.Node.OtherSize = otherSize;
                    work.Node.OtherCount = otherCount;
                    work.Node.Size = bytes;
                    work.Node.FileCount = files;

                    Interlocked.Add(ref Progress.Files, files);
                    Interlocked.Add(ref Progress.Bytes, bytes);
                    Interlocked.Increment(ref Progress.Dirs);
                    if ((Progress.Dirs & 63) == 0) Progress.Current = work.Path;
                }
                catch
                {
                    // One bad folder never stops the scan.
                }

                if (Interlocked.Decrement(ref pending) == 0)
                {
                    Volatile.Write(ref done, true);
                    available.Release(workers);
                    return;
                }
            }
        }

        var threads = Enumerable.Range(0, workers).Select(i => new Thread(Worker)
        {
            IsBackground = true,
            Name = "Files scan " + i,
            Priority = ThreadPriority.BelowNormal
        }).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        result.Cancelled = token.IsCancellationRequested && !done;
        result.DeniedCount = denied;
        result.SkippedLinks = links;
        result.CloudOnlyBytes = cloud;
        foreach (var map in extensionMaps)
        {
            foreach (var (ext, v) in map)
            {
                result.Extensions[ext] = result.Extensions.TryGetValue(ext, out var s) ? (s.Size + v.Size, s.Count + v.Count) : v;
            }
        }
        ComputeTotals(result.Root);
        result.FinishedUtc = DateTime.UtcNow;
        result.Seconds = watch.Elapsed.TotalSeconds;
        return result;
    }

    /// <summary>Adds every folder's own numbers into its parents (iterative post-order: no deep recursion).</summary>
    public static void ComputeTotals(DirNode root)
    {
        var order = new List<DirNode>();
        var stack = new Stack<DirNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            order.Add(n);
            if (n.Dirs != null) foreach (var c in n.Dirs) stack.Push(c);
        }
        for (int i = order.Count - 1; i >= 0; i--)
        {
            var n = order[i];
            if (n.Dirs == null) continue;
            n.Dirs.Sort((a, b) => b.Size.CompareTo(a.Size));
            foreach (var c in n.Dirs)
            {
                n.Size += c.Size;
                n.FileCount += c.FileCount;
                n.DirCount += c.DirCount + 1;
                for (int k = 0; k < FileCategories.Count; k++) n.Cat[k] += c.Cat[k];
            }
        }
    }

    /// <summary>Takes a deleted file or folder out of the tree and the totals above it.</summary>
    public static void Remove(ScanResult scan, string path)
    {
        string parentPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? "";
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var parent = scan.Find(parentPath);
        if (parent == null) return;

        long size = 0;
        int files = 0, dirs = 0;
        var cat = new long[FileCategories.Count];
        var dir = parent.Dirs?.FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (dir != null)
        {
            parent.Dirs!.Remove(dir);
            size = dir.Size; files = dir.FileCount; dirs = dir.DirCount + 1;
            Array.Copy(dir.Cat, cat, cat.Length);
        }
        else if (parent.Files?.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } file)
        {
            parent.Files = parent.Files.Where(f => f != file).ToArray();
            size = file.Size; files = 1;
            cat[file.Cat] = file.Size;
        }
        else return;

        for (var n = parent; n != null; n = n.Parent)
        {
            n.Size -= size;
            n.FileCount -= files;
            n.DirCount -= dirs;
            for (int k = 0; k < cat.Length; k++) n.Cat[k] -= cat[k];
        }
    }

    // ---------- Cache (gzip'd binary) ----------

    private const int CacheVersion = 2;

    public static void Save(ScanResult scan, string file)
    {
        string temp = file + ".tmp";
        using (var fs = File.Create(temp))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        using (var w = new BinaryWriter(gz))
        {
            w.Write(CacheVersion);
            w.Write(scan.RootPath);
            w.Write(scan.FinishedUtc.Ticks);
            w.Write(scan.Seconds);
            w.Write(scan.DeniedCount);
            w.Write(scan.SkippedLinks);
            w.Write(scan.CloudOnlyBytes);
            w.Write(scan.Cancelled);
            w.Write(scan.Extensions.Count);
            foreach (var (ext, v) in scan.Extensions) { w.Write(ext); w.Write(v.Size); w.Write(v.Count); }

            var stack = new Stack<DirNode>();
            stack.Push(scan.Root);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                w.Write(n.Name);
                w.Write(n.Denied);
                w.Write(n.OtherSize);
                w.Write(n.OtherCount);
                var files = n.Files ?? Array.Empty<FileItem>();
                w.Write((byte)files.Length);
                foreach (var f in files) { w.Write(f.Name); w.Write(f.Size); w.Write(f.Cat); w.Write(f.Modified); }
                int ownFiles = files.Length + n.OtherCount;
                w.Write(ownFiles);
                // Own category sizes: total minus the children's.
                var own = (long[])n.Cat.Clone();
                if (n.Dirs != null) foreach (var c in n.Dirs) for (int k = 0; k < own.Length; k++) own[k] -= c.Cat[k];
                foreach (long v in own) w.Write(v);
                int count = n.Dirs?.Count ?? 0;
                w.Write(count);
                if (n.Dirs != null) for (int i = count - 1; i >= 0; i--) stack.Push(n.Dirs[i]);
            }
        }
        File.Move(temp, file, overwrite: true);
    }

    public static ScanResult? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var r = new BinaryReader(gz);
            if (r.ReadInt32() != CacheVersion) return null;
            var scan = new ScanResult
            {
                RootPath = r.ReadString(),
                FinishedUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc),
                Seconds = r.ReadDouble(),
                DeniedCount = r.ReadInt32(),
                SkippedLinks = r.ReadInt32(),
                CloudOnlyBytes = r.ReadInt64(),
                Cancelled = r.ReadBoolean()
            };
            int extCount = r.ReadInt32();
            for (int i = 0; i < extCount; i++) scan.Extensions[r.ReadString()] = (r.ReadInt64(), r.ReadInt32());

            // Pre-order with child counts: rebuild with an explicit stack of (parent, remaining children).
            DirNode ReadNode(DirNode? parent, out int childCount)
            {
                var n = new DirNode { Name = r.ReadString(), Parent = parent, Denied = r.ReadBoolean(), OtherSize = r.ReadInt64(), OtherCount = r.ReadInt32() };
                int fc = r.ReadByte();
                if (fc > 0)
                {
                    n.Files = new FileItem[fc];
                    for (int i = 0; i < fc; i++) n.Files[i] = new FileItem { Name = r.ReadString(), Size = r.ReadInt64(), Cat = r.ReadByte(), Modified = r.ReadInt64() };
                }
                n.FileCount = r.ReadInt32();
                for (int k = 0; k < FileCategories.Count; k++) n.Cat[k] = r.ReadInt64();
                n.Size = n.Cat.Sum();
                childCount = r.ReadInt32();
                return n;
            }

            scan.Root = ReadNode(null, out int rootChildren);
            var open = new Stack<(DirNode Node, int Remaining)>();
            open.Push((scan.Root, rootChildren));
            while (open.Count > 0)
            {
                var (node, remaining) = open.Pop();
                if (remaining == 0) continue;
                open.Push((node, remaining - 1));
                var child = ReadNode(node, out int cc);
                (node.Dirs ??= new List<DirNode>()).Add(child);
                open.Push((child, cc));
            }
            ComputeTotals(scan.Root);
            return scan;
        }
        catch
        {
            return null;
        }
    }
}
