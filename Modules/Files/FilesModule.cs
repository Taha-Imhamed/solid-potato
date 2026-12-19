using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Files;

/// <summary>
/// Files and downloads: a disk space map (parallel scan, treemap, biggest folders/files, size by
/// type), a duplicate file finder and a segmented download manager. Deleting always goes to the
/// Recycle Bin and only after the page asked the user to confirm.
/// </summary>
public sealed class FilesModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private FilesSettings _settings = new();
    private string _dir = "";
    private string ScanCacheFile => Path.Combine(_dir, "scan.bin");

    private bool _visible;
    private System.Threading.Timer? _progressTimer;
    private System.Threading.Timer? _dropTimer;

    // Disk map
    private readonly object _scanLock = new();
    private ScanResult? _scan;
    private DiskScanner? _scanner;
    private CancellationTokenSource? _scanCts;
    private bool _cacheLoading;

    // Duplicates
    private DuplicateFinder? _dupFinder;
    private CancellationTokenSource? _dupCts;
    private List<DupGroup> _dupGroups = new();

    // Downloads
    private DownloadManager _downloads = null!;
    private DateTime _lastDlPost;

    public string Id => "files";

    private sealed class FilesSettings
    {
        public string DownloadFolder { get; set; } = "";
        public int Segments { get; set; } = 6;
        public long SpeedLimitKb { get; set; }
        /// <summary>none, sleep or shutdown: once, when every download has finished.</summary>
        public string AfterAll { get; set; } = "none";
        public List<string> DupFolders { get; set; } = new();
        public long DupMinSize { get; set; } = 1024 * 1024;
        public string DupKind { get; set; } = "all";
        public string DupExtensions { get; set; } = "";
        public bool DupHidden { get; set; }
        public string LastScanPath { get; set; } = "";
    }

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<FilesSettings>();
        _dir = Path.Combine(context.DataDirectory, "files");
        Directory.CreateDirectory(_dir);

        _downloads = new DownloadManager(Path.Combine(_dir, "downloads.json"))
        {
            Segments = Math.Clamp(_settings.Segments, 1, 16),
            SpeedLimit = Math.Max(0, _settings.SpeedLimitKb) * 1024
        };
        _downloads.Changed += () =>
        {
            // Progress every second only while the view is open; state changes always.
            if ((!_visible || _ctx.ShouldThrottle) && _downloads.AnyActive()) return;
            if ((DateTime.UtcNow - _lastDlPost).TotalMilliseconds < 400 && _downloads.AnyActive()) return;
            PostDownloads();
        };
        _downloads.Finished += (item, ok) =>
        {
            if (ok)
            {
                _ctx.Notify("Download finished", item.FileName + (item.HashOk == true ? " (SHA-256 verified)" : ""));
                _ctx.Toast("Downloaded " + item.FileName, "success");
            }
            else if (item.Status == "error")
            {
                _ctx.Notify("Download failed", $"{item.FileName}: {item.Error}");
            }
            PostDownloads();
        };
        _downloads.AllFinished += OnAllDownloadsFinished;
        // Catch up on progress when the window comes back.
        context.WindowVisibleChanged += visible => { if (visible && _visible) PostDownloads(); };

        context.RegisterAction("files.downloads", target =>
        {
            switch ((target ?? "").Trim().ToLowerInvariant())
            {
                case "pauseall": Task.Run(_downloads.PauseAll); return null;
                case "resumeall": Task.Run(_downloads.ResumeAll); return null;
                default: return "Use pauseall or resumeall.";
            }
        });
    }

    public void OnPageReady()
    {
        PostSettings();
        PostDownloads();
    }

    public void Handle(string type, JsonElement p)
    {
        p = p.Clone(); // Some handlers read it on a background task.
        switch (type)
        {
            case "watch":
                SetVisible(ModuleContext.GetBool(p, "on"));
                break;
            case "drives":
                Task.Run(PostDrives);
                break;
            case "pickFolder":
                PickFolder(ModuleContext.GetString(p, "purpose"));
                break;

            // ----- disk map -----
            case "scan":
                StartScan(ModuleContext.GetString(p, "path"));
                break;
            case "cancelScan":
                _scanCts?.Cancel();
                break;
            case "node":
                PostNode(ModuleContext.GetString(p, "path"));
                break;
            case "open":
                OpenInExplorer(ModuleContext.GetString(p, "path"));
                break;
            case "delete":
                DeleteFromMap(ReadPaths(p));
                break;

            // ----- duplicates -----
            case "dupScan":
                StartDupScan(p);
                break;
            case "dupCancel":
                _dupCts?.Cancel();
                break;
            case "dupDelete":
                DeleteDuplicates(ReadPaths(p));
                break;

            // ----- downloads -----
            case "dlAdd":
                AddDownloads(p);
                break;
            case "dlPause": _downloads.Pause(ModuleContext.GetString(p, "id")); break;
            case "dlResume": _downloads.Resume(ModuleContext.GetString(p, "id")); break;
            case "dlRemove": _downloads.Remove(ModuleContext.GetString(p, "id")); break;
            case "dlPauseAll": _downloads.PauseAll(); break;
            case "dlResumeAll": _downloads.ResumeAll(); break;
            case "dlClear": _downloads.ClearFinished(); break;
            case "dlOpen":
            {
                var item = _downloads.Snapshot().FirstOrDefault(i => i.Id == ModuleContext.GetString(p, "id"));
                if (item != null) OpenInExplorer(File.Exists(item.FinalPath) ? item.FinalPath : item.Folder);
                break;
            }
            case "dlSettings":
                SaveDownloadSettings(p);
                break;
        }
    }

    private static List<string> ReadPaths(JsonElement p)
    {
        var list = new List<string>();
        if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("paths", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in arr.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())) list.Add(e.GetString()!);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void SetVisible(bool on)
    {
        _visible = on;
        if (on)
        {
            _dropTimer?.Dispose();
            _dropTimer = null;
            Task.Run(PostDrives);
            PostDownloads();
            EnsureScanLoaded();
        }
        else
        {
            // Free the scan tree a while after the view closes; it is cached on disk.
            _dropTimer?.Dispose();
            _dropTimer = new System.Threading.Timer(_ =>
            {
                lock (_scanLock)
                {
                    if (!_visible && _scanner == null) _scan = null;
                }
            }, null, TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan);
        }
    }

    private void PostSettings()
    {
        _ctx.Post("files.settings", new
        {
            downloadFolder = DownloadFolder,
            segments = _settings.Segments,
            speedLimitKb = _settings.SpeedLimitKb,
            afterAll = _settings.AfterAll,
            dupFolders = _settings.DupFolders,
            dupMinSize = _settings.DupMinSize,
            dupKind = _settings.DupKind,
            dupExtensions = _settings.DupExtensions,
            dupHidden = _settings.DupHidden,
            lastScanPath = _settings.LastScanPath,
            elevated = _ctx.IsElevated,
            testInstance = ModuleHost.IsTestInstance
        });
    }

    private string DownloadFolder => string.IsNullOrWhiteSpace(_settings.DownloadFolder) ? FilesNative.DownloadsFolder() : _settings.DownloadFolder;

    private void PostDrives()
    {
        var list = new List<object>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                list.Add(new
                {
                    path = drive.Name,
                    name = drive.Name.TrimEnd('\\'),
                    label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? (drive.DriveType == DriveType.Removable ? "Removable" : "Local Disk") : drive.VolumeLabel,
                    total = drive.TotalSize,
                    free = drive.TotalFreeSpace
                });
            }
            catch { }
        }
        _ctx.Post("files.drives", new { drives = list });
    }

    private void PickFolder(string purpose)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder" };
        if (purpose == "download") dialog.InitialDirectory = DownloadFolder;
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string path = dialog.FolderName;
        if (purpose == "download")
        {
            _settings.DownloadFolder = path;
            _ctx.SaveSettings(_settings);
            PostSettings();
        }
        _ctx.Post("files.folderPicked", new { purpose, path });
    }

    /// <summary>"Show in folder" for files and "open" for folders, through RustyFiles when the user chose it (it falls back to Explorer).</summary>
    private void OpenInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string? error = null;
        if (File.Exists(path)) error = RustyFiles.RustyFilesHub.ShowInFolder(path);
        else if (Directory.Exists(path)) error = RustyFiles.RustyFilesHub.OpenFolder(path);
        else error = "It no longer exists.";
        if (error != null) _ctx.Toast("Could not open: " + error, "error");
    }

    // ================= Disk map =================

    private void EnsureScanLoaded()
    {
        lock (_scanLock)
        {
            if (_scan != null)
            {
                PostScanDone(_scan);
                PostNode(_scan.RootPath);
                return;
            }
            if (_cacheLoading || _scanner != null) return;
            _cacheLoading = true;
        }
        Task.Run(() =>
        {
            var cached = DiskScanner.Load(ScanCacheFile);
            bool adopted = false;
            lock (_scanLock)
            {
                _cacheLoading = false;
                if (_scan == null && _scanner == null && cached != null) { _scan = cached; adopted = true; }
            }
            if (adopted && cached != null)
            {
                PostScanDone(cached);
                PostNode(cached.RootPath);
            }
        });
    }

    private void StartScan(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            _ctx.Toast("Choose a drive or folder that exists.", "error");
            return;
        }
        CancellationTokenSource cts;
        DiskScanner scanner;
        lock (_scanLock)
        {
            if (_scanner != null) return;
            scanner = _scanner = new DiskScanner();
            cts = _scanCts = new CancellationTokenSource();
        }
        _settings.LastScanPath = path;
        _ctx.SaveSettings(_settings);

        _progressTimer?.Dispose();
        _progressTimer = new System.Threading.Timer(_ => PostScanProgress(scanner, true), null, 0, 250);

        Task.Run(() =>
        {
            ScanResult? result = null;
            try
            {
                result = scanner.Scan(path, cts.Token);
            }
            catch (Exception ex)
            {
                _ctx.Toast("Scan failed: " + ex.Message, "error");
            }
            finally
            {
                _progressTimer?.Dispose();
                _progressTimer = null;
                lock (_scanLock)
                {
                    _scanner = null;
                    _scanCts = null;
                    if (result != null) _scan = result;
                }
                cts.Dispose();
                PostScanProgress(scanner, false);
            }
            if (result == null) return;
            PostScanDone(result);
            PostNode(result.RootPath);
            if (!result.Cancelled)
            {
                try { DiskScanner.Save(result, ScanCacheFile); } catch { }
            }
        });
    }

    private void PostScanProgress(DiskScanner scanner, bool running)
    {
        var p = scanner.Progress;
        _ctx.Post("files.scanProgress", new
        {
            running,
            files = p.Files,
            dirs = p.Dirs,
            bytes = p.Bytes,
            expected = p.ExpectedBytes,
            denied = p.Denied,
            current = p.Current
        });
    }

    private void PostScanDone(ScanResult scan)
    {
        _ctx.Post("files.scanDone", new
        {
            root = scan.RootPath,
            finished = new DateTimeOffset(scan.FinishedUtc).ToUnixTimeMilliseconds(),
            seconds = Math.Round(scan.Seconds, 1),
            size = scan.Root.Size,
            files = scan.Root.FileCount,
            dirs = scan.Root.DirCount,
            denied = scan.DeniedCount,
            links = scan.SkippedLinks,
            cloudBytes = scan.CloudOnlyBytes,
            cancelled = scan.Cancelled,
            extensions = scan.Extensions
                .OrderByDescending(kv => kv.Value.Size)
                .Take(14)
                .Select(kv => new { ext = kv.Key, size = kv.Value.Size, count = kv.Value.Count, cat = FileCategories.Of("x." + kv.Key) })
                .ToList()
        });
    }

    private static int Dominant(long[] cat)
    {
        int best = 7;
        long max = -1;
        for (int i = 0; i < cat.Length; i++) if (cat[i] > max) { max = cat[i]; best = i; }
        return best;
    }

    private void PostNode(string path)
    {
        ScanResult? scan;
        lock (_scanLock) scan = _scan;
        if (scan == null) return;
        var node = scan.Find(path);
        if (node == null)
        {
            node = scan.Root;
            path = scan.RootPath;
        }
        string nodePath = scan.PathOf(node);

        object Child(DirNode d, bool withKids)
        {
            string childPath = Path.Combine(nodePath, d.Name);
            List<object>? kids = null;
            if (withKids)
            {
                kids = new List<object>();
                var items = new List<(string Name, long Size, bool Dir, int Cat)>();
                if (d.Dirs != null) items.AddRange(d.Dirs.Take(24).Select(k => (k.Name, k.Size, true, Dominant(k.Cat))));
                if (d.Files != null) items.AddRange(d.Files.Take(12).Select(f => (f.Name, f.Size, false, (int)f.Cat)));
                long shown = 0;
                foreach (var it in items.OrderByDescending(i => i.Size).Take(24))
                {
                    kids.Add(new { name = it.Name, size = it.Size, isDir = it.Dir, cat = it.Cat });
                    shown += it.Size;
                }
                long rest = d.Size - shown;
                if (rest > 0) kids.Add(new { name = "", size = rest, isDir = false, cat = 7, other = true });
            }
            return new
            {
                name = d.Name,
                path = childPath,
                size = d.Size,
                isDir = true,
                files = d.FileCount,
                dirs = d.DirCount,
                denied = d.Denied,
                cat = Dominant(d.Cat),
                kids
            };
        }

        var children = new List<object>();
        if (node.Dirs != null)
        {
            int i = 0;
            foreach (var d in node.Dirs.Take(300)) children.Add(Child(d, i++ < 60));
            long rest = node.Dirs.Skip(300).Sum(d => d.Size);
            if (rest > 0) children.Add(new { name = $"{node.Dirs.Count - 300} smaller folders", path = "", size = rest, isDir = false, other = true, cat = 7 });
        }
        if (node.Files != null)
        {
            foreach (var f in node.Files)
                children.Add(new { name = f.Name, path = Path.Combine(nodePath, f.Name), size = f.Size, isDir = false, cat = (int)f.Cat, modified = Ticks(f.Modified) });
        }
        if (node.OtherSize > 0)
            children.Add(new { name = $"{node.OtherCount:N0} smaller files", path = "", size = node.OtherSize, isDir = false, other = true, cat = 7 });

        // Breadcrumb from the scan root.
        var crumbs = new List<object>();
        for (var n = node; n != null; n = n.Parent)
            crumbs.Insert(0, new { name = n == scan.Root ? scan.RootPath : n.Name, path = scan.PathOf(n) });

        // Biggest files under this folder: each folder keeps its largest files, so the union is exact.
        var biggestFiles = new List<(string Path, FileItem File)>();
        var biggestFolders = new List<DirNode>();
        var stack = new Stack<(DirNode Node, string Path)>();
        stack.Push((node, nodePath));
        int visited = 0;
        while (stack.Count > 0 && visited < 400_000)
        {
            var (n, p) = stack.Pop();
            visited++;
            if (n.Files != null) foreach (var f in n.Files) Insert(biggestFiles, (Path: Path.Combine(p, f.Name), File: f), 20, x => x.File.Size);
            if (n != node)
            {
                // A folder that is mostly one sub-folder repeats it: list the sub-folder instead.
                long biggestChild = n.Dirs?.FirstOrDefault()?.Size ?? 0;
                if (biggestChild < n.Size * 0.8) Insert(biggestFolders, n, 15, x => x.Size);
            }
            if (n.Dirs != null) foreach (var c in n.Dirs) if (c.Size > 0) stack.Push((c, Path.Combine(p, c.Name)));
        }

        _ctx.Post("files.node", new
        {
            path = nodePath,
            name = node == scan.Root ? scan.RootPath : node.Name,
            isRoot = node == scan.Root,
            size = node.Size,
            files = node.FileCount,
            dirs = node.DirCount,
            crumbs,
            children,
            biggestFiles = biggestFiles.Select(b => new { path = b.Path, name = b.File.Name, size = b.File.Size, cat = (int)b.File.Cat, modified = Ticks(b.File.Modified) }),
            biggestFolders = biggestFolders.Select(d => new { path = scan.PathOf(d), name = d.Name, size = d.Size, files = d.FileCount, cat = Dominant(d.Cat) }),
            categories = Enumerable.Range(0, FileCategories.Count).Select(i => new { cat = i, name = FileCategories.Names[i], size = node.Cat[i] })
        });
    }

    private static long Ticks(long utcTicks) =>
        utcTicks <= 0 ? 0 : new DateTimeOffset(new DateTime(utcTicks, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    private static void Insert<T>(List<T> list, T item, int max, Func<T, long> key)
    {
        long k = key(item);
        if (list.Count >= max && k <= key(list[^1])) return;
        int i = list.FindIndex(x => key(x) < k);
        if (i < 0) list.Add(item); else list.Insert(i, item);
        if (list.Count > max) list.RemoveAt(list.Count - 1);
    }

    private void DeleteFromMap(List<string> paths)
    {
        if (paths.Count == 0) return;
        foreach (string path in paths)
        {
            string? reason = FileSafety.Check(path);
            if (reason != null) { _ctx.Toast(reason, "error"); return; }
        }
        Task.Run(() =>
        {
            long freed = 0;
            ScanResult? scan;
            lock (_scanLock) scan = _scan;
            foreach (var path in paths)
            {
                var node = scan?.Find(path);
                if (node != null && node != scan!.Root) freed += node.Size;
                else if (File.Exists(path)) try { freed += new FileInfo(path).Length; } catch { }
            }

            string? error = FilesNative.Recycle(paths);
            var gone = paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
            if (scan != null)
            {
                lock (_scanLock) foreach (var p in gone) DiskScanner.Remove(scan, p);
                try { DiskScanner.Save(scan, ScanCacheFile); } catch { }
            }
            _ctx.Post("files.deleted", new { source = "map", paths = gone, error, freed = gone.Count == paths.Count ? freed : -1 });
            if (error != null) _ctx.Toast(error, "error");
            else _ctx.Toast($"Moved {gone.Count} item(s) to the Recycle Bin.", "success");
            // The page asks for the folder it shows again (files.node) when it gets files.deleted.
            if (scan != null && gone.Count > 0) PostScanDone(scan);
        });
    }

    // ================= Duplicates =================

    private void StartDupScan(JsonElement p)
    {
        if (_dupFinder != null) return;
        var options = new DupOptions
        {
            MinSize = (long)Math.Max(1, ModuleContext.GetDouble(p, "minSize", 1024 * 1024)),
            Kind = ModuleContext.GetString(p, "kind") is { Length: > 0 } k ? k : "all",
            IncludeHidden = ModuleContext.GetBool(p, "includeHidden"),
            Extensions = ModuleContext.GetString(p, "extensions").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).ToList()
        };
        if (p.TryGetProperty("folders", out var folders) && folders.ValueKind == JsonValueKind.Array)
            options.Folders = folders.EnumerateArray().Select(f => f.GetString() ?? "").Where(Directory.Exists).ToList();
        if (options.Folders.Count == 0)
        {
            _ctx.Toast("Add at least one folder to search.", "error");
            return;
        }

        _settings.DupFolders = options.Folders;
        _settings.DupMinSize = options.MinSize;
        _settings.DupKind = options.Kind;
        _settings.DupExtensions = ModuleContext.GetString(p, "extensions");
        _settings.DupHidden = options.IncludeHidden;
        _ctx.SaveSettings(_settings);

        var finder = _dupFinder = new DuplicateFinder();
        var cts = _dupCts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var timer = new System.Threading.Timer(_ => PostDupProgress(finder, true), null, 0, 300);

        Task.Run(() =>
        {
            List<DupGroup>? groups = null;
            string? error = null;
            try { groups = finder.Find(options, cts.Token); }
            catch (OperationCanceledException) { error = "cancelled"; }
            catch (Exception ex) { error = ex.Message; }
            finally
            {
                timer.Dispose();
                _dupFinder = null;
                _dupCts = null;
                cts.Dispose();
                PostDupProgress(finder, false);
            }
            if (groups != null) _dupGroups = groups;
            _ctx.Post("files.dupResult", new
            {
                error,
                seconds = Math.Round(watch.Elapsed.TotalSeconds, 1),
                scanned = finder.Progress.Files,
                groups = (groups ?? new()).Take(2000).Select(GroupDto),
                totalGroups = groups?.Count ?? 0,
                wasted = groups?.Sum(g => g.Wasted) ?? 0
            });
        });
    }

    private static object GroupDto(DupGroup g) => new
    {
        id = g.Id,
        hash = g.Hash,
        size = g.Size,
        wasted = g.Wasted,
        files = g.Files.Select(f => new { path = f.Path, modified = Ticks(f.Modified), created = Ticks(f.Created), links = f.Links })
    };

    private void PostDupProgress(DuplicateFinder finder, bool running)
    {
        var p = finder.Progress;
        _ctx.Post("files.dupProgress", new { running, stage = p.Stage, files = p.Files, candidates = p.Candidates, hashed = p.Hashed, hashTotal = p.HashTotal, bytes = p.BytesHashed });
    }

    private void DeleteDuplicates(List<string> paths)
    {
        if (paths.Count == 0) return;
        var selected = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var groups = _dupGroups;

        // Every path must belong to a found group, and every group must keep at least one copy.
        var known = groups.SelectMany(g => g.Files.Select(f => f.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Any(s => !known.Contains(s)))
        {
            _ctx.Toast("The selection no longer matches the results. Search again.", "error");
            return;
        }
        foreach (var g in groups)
        {
            if (g.Files.All(f => selected.Contains(f.Path)))
            {
                _ctx.Toast("Every copy in a group is selected. At least one copy is always kept.", "error");
                return;
            }
        }
        foreach (string path in paths)
        {
            string? reason = FileSafety.Check(path);
            if (reason != null) { _ctx.Toast(reason, "error"); return; }
        }

        Task.Run(() =>
        {
            // Only delete files that still look like the ones that were hashed.
            var bySize = groups.SelectMany(g => g.Files.Select(f => (f.Path, g.Size))).ToDictionary(x => x.Path, x => x.Size, StringComparer.OrdinalIgnoreCase);
            var linked = groups.SelectMany(g => g.Files).Where(f => f.Links > 1).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var safe = paths.Where(p =>
            {
                try { return File.Exists(p) && new FileInfo(p).Length == bySize[p]; } catch { return false; }
            }).ToList();

            string? error = safe.Count < paths.Count ? $"{paths.Count - safe.Count} file(s) changed or vanished and were skipped." : null;
            string? recycleError = FilesNative.Recycle(safe);
            var gone = safe.Where(p => !File.Exists(p)).ToList();
            long freed = gone.Where(p => !linked.Contains(p)).Sum(p => bySize[p]); // A deleted hard link frees nothing.

            var goneSet = gone.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups) g.Files.RemoveAll(f => goneSet.Contains(f.Path));
            _dupGroups = groups.Where(g => g.Files.Count > 1).ToList();

            _ctx.Post("files.deleted", new { source = "dup", paths = gone, freed, error = recycleError ?? error });
            _ctx.Post("files.dupResult", new
            {
                error = (string?)null,
                seconds = 0,
                scanned = 0,
                groups = _dupGroups.Take(2000).Select(GroupDto),
                totalGroups = _dupGroups.Count,
                wasted = _dupGroups.Sum(g => g.Wasted),
                keepSelection = false
            });
            if (recycleError != null) _ctx.Toast(recycleError, "error");
            else _ctx.Toast($"Moved {gone.Count} duplicate(s) to the Recycle Bin, freeing {FormatBytes(freed)}.", "success");
        });
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }

    // ================= Downloads =================

    private void AddDownloads(JsonElement p)
    {
        string text = ModuleContext.GetString(p, "urls");
        var urls = text.Split(new[] { '\n', '\r', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(u => u.Trim())
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            .Distinct()
            .ToList();
        if (urls.Count == 0)
        {
            _ctx.Toast("Enter one or more http(s) links.", "error");
            return;
        }

        string folder = ModuleContext.GetString(p, "folder");
        if (string.IsNullOrWhiteSpace(folder)) folder = DownloadFolder;
        string sha = ModuleContext.GetString(p, "sha256").Trim();
        if (sha.Length > 0 && (sha.Length != 64 || !sha.All(Uri.IsHexDigit)))
        {
            _ctx.Toast("The SHA-256 must be 64 hexadecimal characters.", "error");
            return;
        }
        if (sha.Length > 0 && urls.Count > 1)
        {
            _ctx.Toast("A SHA-256 can only be checked for a single link.", "error");
            return;
        }

        DateTime? startAt = null;
        string when = ModuleContext.GetString(p, "startAt"); // Local "yyyy-MM-ddTHH:mm" from the page.
        if (when.Length > 0 && DateTime.TryParse(when, out var local))
        {
            var utc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
            if (utc > DateTime.UtcNow) startAt = utc;
        }

        foreach (var url in urls) _downloads.Add(url, folder, sha.Length > 0 ? sha : null, startAt);
        _ctx.Toast(startAt.HasValue
            ? $"Scheduled {urls.Count} download(s) for {startAt.Value.ToLocalTime():ddd HH:mm}."
            : $"Added {urls.Count} download(s).", "success");
        PostDownloads();
    }

    private void SaveDownloadSettings(JsonElement p)
    {
        _settings.Segments = Math.Clamp(ModuleContext.GetInt(p, "segments", _settings.Segments), 1, 16);
        _settings.SpeedLimitKb = Math.Max(0, (long)ModuleContext.GetDouble(p, "speedLimitKb", _settings.SpeedLimitKb));
        string after = ModuleContext.GetString(p, "afterAll");
        if (after is "none" or "sleep" or "shutdown") _settings.AfterAll = after;
        _ctx.SaveSettings(_settings);
        _downloads.Segments = _settings.Segments;
        _downloads.SpeedLimit = _settings.SpeedLimitKb * 1024;
        PostSettings();
        PostDownloads();
    }

    private void PostDownloads()
    {
        _lastDlPost = DateTime.UtcNow;
        var items = _downloads.Snapshot().Select(i =>
        {
            long done = i.Downloaded;
            double speed = i.Speed;
            double? eta = speed > 1 && i.Total > 0 ? (i.Total - done) / speed : null;
            return new
            {
                id = i.Id,
                url = i.Url,
                fileName = i.FileName,
                folder = i.Folder,
                total = i.Total,
                done,
                status = i.Status,
                error = i.Error,
                ranges = i.Ranges,
                segments = i.Segments.Count,
                connections = i.Connections,
                segmentProgress = i.Segments.Select(s => s.Length > 0 ? Math.Round(100.0 * s.Done / s.Length, 1) : 0).ToList(),
                speed = Math.Round(speed),
                eta = eta.HasValue ? Math.Round(eta.Value) : (double?)null,
                sha256 = i.Sha256,
                hashOk = i.HashOk,
                startAt = i.StartAtUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.StartAtUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : (long?)null,
                finished = i.FinishedUtc.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.FinishedUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : (long?)null
            };
        }).ToList();
        _ctx.Post("files.downloads", new { items, afterAll = _settings.AfterAll, folder = DownloadFolder });
    }

    /// <summary>
    /// "Sleep / shut down when all finish": a one-shot choice, reset after it runs. Shut down goes
    /// through the Remote module's power action when it exists (a cancellable 60 s countdown),
    /// otherwise through shutdown.exe /s /t 60. Test instances only report what they would do.
    /// </summary>
    private void OnAllDownloadsFinished()
    {
        string action = _settings.AfterAll;
        if (action is not ("sleep" or "shutdown")) return;
        _ctx.OnUi(() =>
        {
            _settings.AfterAll = "none";
            _ctx.SaveSettings(_settings);
            PostSettings();
            PostDownloads();
        });

        if (ModuleHost.IsTestInstance)
        {
            _ctx.Toast($"Test instance: would {action} now that every download has finished.", "info");
            return;
        }

        _ctx.Notify("Downloads finished", action == "shutdown" ? "Shutting down in 60 seconds." : "Going to sleep in 60 seconds.");
        string? error = _ctx.RunAction("remote.power", action + ":60");
        if (error == null) return;
        if (!error.StartsWith("Unknown action type", StringComparison.Ordinal))
        {
            _ctx.Toast("Power action failed: " + error, "error");
            return;
        }

        if (action == "shutdown")
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                    Arguments = "/s /t 60 /d p:0:0 /c \"Downloads finished (MultiKey Dashboard). Run shutdown /a to cancel.\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not start shutdown: " + ex.Message, "error");
            }
        }
        else
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(60_000).ConfigureAwait(false);
                // Only if nothing new started in the meantime.
                if (!_downloads.AnyActive()) FilesNative.SetSuspendState(false, false, false);
            });
        }
    }

    public void Dispose()
    {
        try { _scanCts?.Cancel(); } catch { }
        try { _dupCts?.Cancel(); } catch { }
        _progressTimer?.Dispose();
        _dropTimer?.Dispose();
        _downloads?.Dispose();
    }
}
