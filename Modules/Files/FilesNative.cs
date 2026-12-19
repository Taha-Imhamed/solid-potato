using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Files;

/// <summary>Win32 calls used by the Files module: fast directory enumeration and the Recycle Bin.</summary>
internal static class FilesNative
{
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    public const uint FILE_ATTRIBUTE_HIDDEN = 0x2;
    public const uint FILE_ATTRIBUTE_SYSTEM = 0x4;
    public const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    public const uint FILE_ATTRIBUTE_OFFLINE = 0x1000;
    public const uint FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x40000;
    public const uint FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x400000;

    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const int FIND_FIRST_EX_LARGE_FETCH = 2;
    private static readonly IntPtr InvalidHandle = new(-1);

    // FILETIMEs are two DWORDs: Pack = 4 keeps the 64-bit fields from adding padding.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    public struct WIN32_FIND_DATA
    {
        public uint dwFileAttributes;
        public long ftCreationTime;
        public long ftLastAccessTime;
        public long ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATA lpFindFileData,
        int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATA lpFindFileData);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr hFindFile);

    /// <summary>One directory entry.</summary>
    public readonly record struct Entry(string Name, uint Attributes, long Size, long LastWriteUtcTicks)
    {
        public bool IsDirectory => (Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
        public bool IsReparse => (Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        /// <summary>Cloud placeholder (OneDrive "online-only"): its size is not on this disk.</summary>
        public bool IsCloudOnly => (Attributes & (FILE_ATTRIBUTE_OFFLINE | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0;
    }

    /// <summary>Long-path form of a directory for the Win32 calls (\\?\C:\... or \\?\UNC\server\share).</summary>
    public static string LongPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }

    /// <summary>
    /// Lists a directory with FindFirstFileEx (basic info, large fetch). Returns false when the
    /// directory could not be opened (access denied, vanished). "." and ".." are skipped.
    /// </summary>
    public static bool List(string directory, List<Entry> into, out int error)
    {
        error = 0;
        string pattern = LongPath(directory.EndsWith('\\') ? directory + "*" : directory + "\\*");
        IntPtr handle = FindFirstFileExW(pattern, FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
        if (handle == InvalidHandle)
        {
            error = Marshal.GetLastWin32Error();
            // ERROR_FILE_NOT_FOUND on an empty root is not an error.
            return error == 2;
        }
        try
        {
            do
            {
                string name = data.cFileName;
                if (name == "." || name == "..") continue;
                long size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow;
                into.Add(new Entry(name, data.dwFileAttributes, size, DateTime.FromFileTimeUtc(data.ftLastWriteTime).Ticks));
            }
            while (FindNextFileW(handle, out data));
        }
        catch
        {
            // A bad timestamp (FromFileTimeUtc) on one entry: keep what we have.
        }
        finally
        {
            FindClose(handle);
        }
        return true;
    }

    // ---------- Recycle Bin ----------

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    /// <summary>
    /// Moves files or folders to the Recycle Bin (SHFileOperation, FOF_ALLOWUNDO). Paths must be full
    /// paths, or Windows deletes them permanently. FOF_WANTNUKEWARNING makes Windows ask before it
    /// deletes something that cannot go to the bin (too large, no bin on that drive).
    /// Returns null on success or an error.
    /// </summary>
    public static string? Recycle(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return null;
        foreach (string p in paths)
        {
            if (!Path.IsPathFullyQualified(p)) return "Only full paths can be deleted: " + p;
        }

        string? result = null;
        // The shell wants an STA thread.
        var thread = new Thread(() =>
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE,
                pFrom = string.Join('\0', paths) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING
            };
            int code = SHFileOperationW(ref op);
            if (code != 0) result = $"Windows could not move the item(s) to the Recycle Bin (code 0x{code:X}).";
            else if (op.fAnyOperationsAborted) result = "The delete was cancelled.";
        })
        { IsBackground = true, Name = "Files recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    // ---------- File identity (hard links) ----------

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public long ftCreationTime;
        public long ftLastAccessTime;
        public long ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);

    /// <summary>Volume serial + file index: equal for hard links of the same file.</summary>
    public static string? FileId(SafeFileHandle handle, out int links)
    {
        links = 1;
        if (!GetFileInformationByHandle(handle, out var info)) return null;
        links = (int)Math.Max(1, info.nNumberOfLinks);
        return $"{info.dwVolumeSerialNumber:X8}-{info.nFileIndexHigh:X8}{info.nFileIndexLow:X8}";
    }

    // ---------- Known folders ----------

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsFolderId, 0, IntPtr.Zero, out IntPtr ptr) == 0)
            {
                string? path = Marshal.PtrToStringUni(ptr);
                Marshal.FreeCoTaskMem(ptr);
                if (!string.IsNullOrEmpty(path)) return path;
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    // ---------- Sleep ----------

    [DllImport("powrprof.dll", SetLastError = true)]
    public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}

/// <summary>Paths that are never offered for deletion.</summary>
internal static class FileSafety
{
    private static readonly string[] Protected = BuildList();

    private static string[] BuildList()
    {
        var list = new List<string>();
        void Add(Environment.SpecialFolder f)
        {
            try
            {
                string p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p)) list.Add(Normalize(p));
            }
            catch { }
        }
        Add(Environment.SpecialFolder.Windows);
        Add(Environment.SpecialFolder.System);
        Add(Environment.SpecialFolder.ProgramFiles);
        Add(Environment.SpecialFolder.ProgramFilesX86);
        Add(Environment.SpecialFolder.UserProfile);
        Add(Environment.SpecialFolder.ApplicationData);
        Add(Environment.SpecialFolder.LocalApplicationData);
        Add(Environment.SpecialFolder.CommonApplicationData);
        Add(Environment.SpecialFolder.Desktop);
        Add(Environment.SpecialFolder.MyDocuments);
        try { list.Add(Normalize(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "")); } catch { }
        return list.Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Null when the path may be deleted, otherwise the reason it may not.</summary>
    public static string? Check(string path)
    {
        string full;
        try { full = Normalize(path); }
        catch { return "Invalid path."; }
        if (Path.GetPathRoot(full) is { } root && Path.TrimEndingDirectorySeparator(root).Equals(full, StringComparison.OrdinalIgnoreCase))
            return "A whole drive cannot be deleted.";
        if (Protected.Any(p => p.Equals(full, StringComparison.OrdinalIgnoreCase)))
            return "This is a system or profile folder and cannot be deleted from here.";
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows) && full.StartsWith(Normalize(windows) + "\\", StringComparison.OrdinalIgnoreCase))
            return "Files inside the Windows folder cannot be deleted from here.";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.DriveType != DriveType.Fixed)
                return "Only items on fixed drives can be deleted here (other drives have no Recycle Bin).";
        }
        catch { }
        return null;
    }
}
