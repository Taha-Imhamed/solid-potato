using System.IO;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class CleanTarget
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Path { get; init; } = "";
    public long Bytes { get; set; }
    public long Files { get; set; }
    /// <summary>Of <see cref="Bytes"/>, what a clean would remove (old enough, not in use by age rule).</summary>
    public long CleanableBytes { get; set; }
    public bool NeedsAdmin { get; set; }
    public string? Error { get; set; }
}

internal sealed class CleanResult
{
    public string Id { get; init; } = "";
    public long FreedBytes { get; set; }
    public long Deleted { get; set; }
    public long Skipped { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Temp cleaner. Scans and cleans the user temp folder, Windows\Temp (administrator), the recycle bin
/// and optionally Explorer's thumbnail cache. Folders are walked by hand so reparse points
/// (junctions, symlinks) are never followed out of the folder; files in use are skipped.
/// Only files untouched for <see cref="MinAge"/> are deleted, so running installers keep their files.
/// </summary>
internal static class TempCleaner
{
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(24);

    public static string UserTemp => System.IO.Path.GetTempPath().TrimEnd('\\');
    public static string WindowsTemp => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
    public static string ThumbnailFolder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");

    public static List<CleanTarget> Targets() => new()
    {
        new CleanTarget { Id = "user-temp", Name = "Temporary files", Description = "Your temp folder: installers, caches and leftovers apps forgot to remove", Path = UserTemp },
        new CleanTarget { Id = "windows-temp", Name = "Windows temporary files", Description = "Temp files written by Windows and services", Path = WindowsTemp },
        new CleanTarget { Id = "recycle-bin", Name = "Recycle Bin", Description = "Files you deleted, on every drive", Path = "" },
        new CleanTarget { Id = "thumbnails", Name = "Thumbnail cache", Description = "Picture previews Explorer rebuilds when needed (files in use are skipped)", Path = ThumbnailFolder }
    };

    public static List<CleanTarget> Scan(bool elevated)
    {
        var targets = Targets();
        DateTime cutoff = DateTime.UtcNow - MinAge;
        foreach (var t in targets)
        {
            try
            {
                switch (t.Id)
                {
                    case "recycle-bin":
                        var info = new SysNative.SHQUERYRBINFO { cbSize = Marshal.SizeOf<SysNative.SHQUERYRBINFO>() };
                        int hr = SysNative.SHQueryRecycleBin(null, ref info);
                        if (hr != 0) t.Error = "Could not read the recycle bin.";
                        t.Bytes = t.CleanableBytes = info.i64Size;
                        t.Files = info.i64NumItems;
                        break;
                    case "thumbnails":
                        foreach (var file in ThumbnailFiles())
                        {
                            t.Bytes += file.Length;
                            t.CleanableBytes += file.Length;
                            t.Files++;
                        }
                        break;
                    default:
                        if (!Directory.Exists(t.Path))
                        {
                            t.Error = "Folder not found.";
                            break;
                        }
                        if (!CanList(t.Path))
                        {
                            t.NeedsAdmin = !elevated;
                            t.Error = elevated ? "Access denied." : "Needs administrator";
                            break;
                        }
                        Walk(t.Path, file =>
                        {
                            t.Bytes += file.Length;
                            t.Files++;
                            if (file.LastWriteTimeUtc < cutoff && file.CreationTimeUtc < cutoff) t.CleanableBytes += file.Length;
                        }, null);
                        break;
                }
            }
            catch (Exception ex)
            {
                t.Error = ex.Message;
            }
        }
        return targets;
    }

    /// <summary>Cleans the chosen targets. With <paramref name="dryRun"/> nothing is deleted; the result says what would be.</summary>
    public static List<CleanResult> Clean(IEnumerable<string> ids, bool elevated, bool dryRun)
    {
        var results = new List<CleanResult>();
        DateTime cutoff = DateTime.UtcNow - MinAge;
        foreach (string id in ids.Distinct())
        {
            var r = new CleanResult { Id = id };
            results.Add(r);
            try
            {
                switch (id)
                {
                    case "user-temp":
                    case "windows-temp":
                        string root = id == "user-temp" ? UserTemp : WindowsTemp;
                        if (!Directory.Exists(root)) { r.Error = "Folder not found."; break; }
                        if (!CanList(root)) { r.Error = elevated ? "Access denied." : "Needs administrator."; break; }
                        CleanFolder(root, cutoff, dryRun, r);
                        break;

                    case "recycle-bin":
                        var info = new SysNative.SHQUERYRBINFO { cbSize = Marshal.SizeOf<SysNative.SHQUERYRBINFO>() };
                        SysNative.SHQueryRecycleBin(null, ref info);
                        if (info.i64NumItems == 0) break;
                        if (!dryRun)
                        {
                            int hr = SysNative.SHEmptyRecycleBin(IntPtr.Zero, null,
                                SysNative.SHERB_NOCONFIRMATION | SysNative.SHERB_NOPROGRESSUI | SysNative.SHERB_NOSOUND);
                            if (hr != 0) { r.Error = $"Windows could not empty the recycle bin (0x{hr:X8})."; break; }
                        }
                        r.FreedBytes = info.i64Size;
                        r.Deleted = info.i64NumItems;
                        break;

                    case "thumbnails":
                        foreach (var file in ThumbnailFiles())
                        {
                            if (dryRun || TryDelete(file))
                            {
                                r.FreedBytes += file.Length;
                                r.Deleted++;
                            }
                            else
                            {
                                r.Skipped++;
                            }
                        }
                        break;

                    default:
                        r.Error = "Unknown location.";
                        break;
                }
            }
            catch (Exception ex)
            {
                r.Error = ex.Message;
            }
        }
        return results;
    }

    private static void CleanFolder(string root, DateTime cutoff, bool dryRun, CleanResult r)
    {
        var directories = new List<(string Path, DateTime Written, DateTime Created)>();
        Walk(root, file =>
        {
            if (file.LastWriteTimeUtc >= cutoff || file.CreationTimeUtc >= cutoff)
            {
                r.Skipped++;
                return;
            }
            long size = file.Length;
            if (dryRun || TryDelete(file))
            {
                r.FreedBytes += size;
                r.Deleted++;
            }
            else
            {
                r.Skipped++;
            }
        }, directories);

        if (dryRun) return;
        // Remove folders that are now empty, deepest first (never the root itself). The age check uses the
        // timestamps from before this clean: deleting files inside a folder updates its LastWriteTime.
        foreach (var (dir, written, created) in directories.OrderByDescending(d => d.Path.Length))
        {
            try
            {
                if (written >= cutoff || created >= cutoff) continue;
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (!info.EnumerateFileSystemInfos().Any()) info.Delete(false);
            }
            catch
            {
                // In use or not empty: keep it.
            }
        }
    }

    private static bool TryDelete(FileInfo file)
    {
        try
        {
            if ((file.Attributes & FileAttributes.ReadOnly) != 0) file.Attributes &= ~FileAttributes.ReadOnly;
            file.Delete();
            return true;
        }
        catch
        {
            return false; // Locked or protected: skip it.
        }
    }

    private static bool CanList(string path)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Depth-first walk that never descends into (or reports files behind) reparse points, so a junction
    /// inside Temp pointing at C:\Users can't pull other folders into a scan or clean.
    /// </summary>
    private static void Walk(string root, Action<FileInfo> onFile, List<(string Path, DateTime Written, DateTime Created)>? directories)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false
        };
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options);
            }
            catch
            {
                continue;
            }

            try
            {
                foreach (var entry in entries)
                {
                    FileAttributes attributes;
                    try { attributes = entry.Attributes; } catch { continue; }
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue; // Never follow or delete links.

                    if (entry is DirectoryInfo sub)
                    {
                        stack.Push(sub.FullName);
                        directories?.Add((sub.FullName, sub.LastWriteTimeUtc, sub.CreationTimeUtc));
                    }
                    else if (entry is FileInfo file)
                    {
                        onFile(file);
                    }
                }
            }
            catch
            {
                // Folder vanished mid-walk.
            }
        }
    }

    private static IEnumerable<FileInfo> ThumbnailFiles()
    {
        var folder = new DirectoryInfo(ThumbnailFolder);
        if (!folder.Exists) return Array.Empty<FileInfo>();
        try
        {
            return folder.EnumerateFiles("thumbcache_*.db")
                .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .ToList();
        }
        catch
        {
            return Array.Empty<FileInfo>();
        }
    }
}
