using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>
/// Where RustyFiles lives and how it is started.
///
/// The managed copy is the upstream portable build (Velopack layout): <c>.portable</c>, <c>rustyfiles.exe</c> (upstream's own
/// launcher, which runs <c>Update.exe start -- args</c>), <c>Update.exe</c>, <c>current\rustyfiles.exe</c> and friends. Because of
/// <c>.portable</c>, RustyFiles keeps its settings, folder history, themes and add-ons in <c>data\</c> beside <c>current\</c>
/// (upstream <c>rf_win::portable::data_dir_for</c>), so the managed copy never touches <c>%APPDATA%\rustyfiles</c>.
/// A copy installed with upstream's own Setup.exe (<c>%LOCALAPPDATA%\rustyfiles</c>) is detected and used when there is no managed copy.
/// </summary>
internal static class RustyFilesApp
{
    public const string Repo = "gelenmedya/rustyfiles";
    public const string RepoUrl = "https://github.com/gelenmedya/rustyfiles";

    /// <summary>
    /// %LOCALAPPDATA%\MultiKeyDashboard\apps, or &lt;MKD_DATA_DIR&gt;\apps for a test instance (so tests never install for the user).
    /// </summary>
    public static string AppsRoot => ModuleHost.IsTestInstance
        ? Path.Combine(ModuleHost.DataDirectory, "apps")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiKeyDashboard", "apps");

    public static string InstallDir => Path.Combine(AppsRoot, "rustyfiles");
    public static string BuildRoot => Path.Combine(AppsRoot, "rustyfiles-build");
    public static string ManagedDataDir => Path.Combine(InstallDir, "data");
    public static string ManagedMarker => Path.Combine(InstallDir, "multikey.json");

    /// <summary>A copy installed with upstream's Setup.exe: %LOCALAPPDATA%\rustyfiles\current\rustyfiles.exe.</summary>
    public static string SystemExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustyfiles", "current", "rustyfiles.exe");

    public static string ManagedAppExe => Path.Combine(InstallDir, "current", "rustyfiles.exe");

    public static bool ManagedInstalled => File.Exists(ManagedAppExe);

    public static bool SystemInstalled => !ModuleHost.IsTestInstance && File.Exists(SystemExe);

    /// <summary>The program to start: the managed copy's launcher (it finishes a pending self-update first), its app exe, or the system copy.</summary>
    public static string? LaunchExe
    {
        get
        {
            if (ManagedInstalled)
            {
                string launcher = Path.Combine(InstallDir, "rustyfiles.exe");
                return File.Exists(launcher) && File.Exists(Path.Combine(InstallDir, "Update.exe")) ? launcher : ManagedAppExe;
            }
            return SystemInstalled ? SystemExe : null;
        }
    }

    /// <summary>The folder RustyFiles keeps settings.toml (and bookmarks, themes) in for the copy we start.</summary>
    public static string? SettingsDir => ManagedInstalled ? ManagedDataDir
        : SystemInstalled ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "rustyfiles") : null;

    /// <summary>The folder with folder_history.json for the copy we start.</summary>
    public static string? LocalDataDir => ManagedInstalled ? ManagedDataDir
        : SystemInstalled ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rustyfiles") : null;

    /// <summary>Version of a Velopack copy (current\sq.version), else the exe's file version.</summary>
    public static string ReadVersion(string appExe)
    {
        try
        {
            string sq = Path.Combine(Path.GetDirectoryName(appExe)!, "sq.version");
            if (File.Exists(sq))
            {
                var m = Regex.Match(File.ReadAllText(sq), "<version>([^<]+)</version>");
                if (m.Success) return m.Groups[1].Value.Trim();
            }
            if (File.Exists(appExe))
            {
                var info = FileVersionInfo.GetVersionInfo(appExe);
                string v = (info.ProductVersion ?? info.FileVersion ?? "").Trim();
                int plus = v.IndexOf('+');
                return plus > 0 ? v[..plus] : v;
            }
        }
        catch
        {
            // Unknown version.
        }
        return "";
    }

    // ---------- Starting it ----------

    /// <summary>Keywords a macro or tile may use instead of a path.</summary>
    public static string? ResolveTarget(string target)
    {
        string t = (target ?? "").Trim().Trim('"');
        switch (t.ToLowerInvariant())
        {
            case "": return "";
            case "home": return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            case "downloads": return KnownFolder(DownloadsId) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            case "desktop": return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            case "documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            case "pictures": return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            case "music": return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            case "videos": return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }
        return Environment.ExpandEnvironmentVariables(t);
    }

    /// <summary>
    /// One command-line argument for a path. UserLauncher's elevated path wraps the whole command in quotes for runas and turns
    /// every quote into \" without doubling backslashes before it, so a quoted path that ends in a backslash ("C:\") would lose
    /// its closing quote. Paths therefore never end in a backslash here, and are quoted only when they hold a space
    /// (a drive root such as C:\ has none, so it stays bare). A bare root still ends in a backslash, which would escape the closing
    /// quote runas adds after the arguments, so it gets a trailing space (argument parsing drops it).
    /// </summary>
    public static string PathArg(string path)
    {
        string p = path.Replace('/', '\\');
        bool root = p.Length <= 3 && p.Length >= 2 && p[1] == ':';
        if (root) return p[..2] + "\\ ";
        p = p.TrimEnd('\\');
        if (p.StartsWith(@"\\", StringComparison.Ordinal) && p.Count(c => c == '\\') < 3) p = path; // \\server stays as given
        return p.Contains(' ') ? "\"" + p + "\"" : p;
    }

    /// <summary>
    /// Opens RustyFiles (no folder), or a folder in it. Upstream's command line: a folder path opens it (a running RustyFiles
    /// gets it handed over); several folders open as tabs. Starts unelevated through UserLauncher. Returns an error or null.
    /// </summary>
    public static string? Open(string? folder)
    {
        string? exe = LaunchExe;
        if (exe == null) return "RustyFiles is not installed.";
        if (string.IsNullOrWhiteSpace(folder)) return UserLauncher.Open(exe);
        return UserLauncher.Start(exe, PathArg(folder));
    }

    /// <summary>Upstream's <c>--select &lt;file&gt;</c>: the file's folder with the file selected.</summary>
    public static string? Select(string file)
    {
        string? exe = LaunchExe;
        if (exe == null) return "RustyFiles is not installed.";
        return UserLauncher.Start(exe, "--select " + PathArg(file));
    }

    /// <summary>A flag-only start: <c>--new-window</c>, <c>--quick-search</c>, <c>--downloads</c>, <c>--settings=...</c>.</summary>
    public static string? StartWithFlag(string flag)
    {
        string? exe = LaunchExe;
        if (exe == null) return "RustyFiles is not installed.";
        return UserLauncher.Start(exe, flag);
    }

    // ---------- Safety for an elevated app writing in a user folder ----------

    /// <summary>
    /// Throws when any existing folder in <paramref name="paths"/> (or its parents up to %LOCALAPPDATA%) is a junction or symbolic
    /// link. The installed dashboard runs elevated and deletes and replaces files under %LOCALAPPDATA%\MultiKeyDashboard\apps,
    /// which the normal user can write: a link planted there must never steer those deletes elsewhere.
    /// </summary>
    public static void GuardNoLinks(params string[] paths)
    {
        string stop = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).TrimEnd('\\');
        foreach (string start in paths)
        {
            string? dir = Path.GetFullPath(start).TrimEnd('\\');
            while (!string.IsNullOrEmpty(dir) && !dir.Equals(stop, StringComparison.OrdinalIgnoreCase))
            {
                var info = new DirectoryInfo(dir);
                if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException($"{dir} is a link to another folder. MultiKey does not install or delete through links.");
                }
                dir = Path.GetDirectoryName(dir);
            }
        }
    }

    // ---------- Running copies ----------

    private static readonly string[] ProcessNames = { "rustyfiles", "directlook", "rustyfiles-shellguard", "rustyfiles-elevated", "Update" };

    /// <summary>Processes whose program is inside <paramref name="root"/> (the managed copy). Caller disposes.</summary>
    public static List<Process> ProcessesUnder(string root)
    {
        var list = new List<Process>();
        string prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        foreach (string name in ProcessNames)
        {
            Process[] found;
            try { found = Process.GetProcessesByName(name); }
            catch { continue; }
            foreach (var p in found)
            {
                string? path = ImagePath(p);
                if (path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) list.Add(p);
                else p.Dispose();
            }
        }
        return list;
    }

    public static bool IsRunning(string root)
    {
        var list = ProcessesUnder(root);
        bool any = list.Count > 0;
        foreach (var p in list) p.Dispose();
        return any;
    }

    /// <summary>Whether a system (Setup.exe) copy is running.</summary>
    public static bool IsSystemRunning()
    {
        if (!SystemInstalled) return false;
        return IsRunning(Path.GetDirectoryName(Path.GetDirectoryName(SystemExe)!)!);
    }

    /// <summary>
    /// Closes the managed copy: asks each window to close, waits, then ends what is left. Only processes whose program is in
    /// our install folder are touched. Blocking (up to about 6 s): call off the UI thread. Returns how many were ended by force.
    /// </summary>
    public static int CloseManaged()
    {
        var list = ProcessesUnder(InstallDir);
        try
        {
            foreach (var p in list)
            {
                try { if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
            }
            var until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until && list.Any(p => { try { return !p.HasExited; } catch { return false; } }))
            {
                Thread.Sleep(200);
            }
            int forced = 0;
            foreach (var p in list)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(3000); // Kill is asynchronous: the program file stays locked until the process is gone.
                        forced++;
                    }
                }
                catch
                {
                    // Gone already, or not ours to end.
                }
            }
            return forced;
        }
        finally
        {
            foreach (var p in list) p.Dispose();
        }
    }

    private static string? ImagePath(Process p)
    {
        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero) return null;
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (h != IntPtr.Zero) CloseHandle(h);
        }
    }

    // ---------- Known folders ----------

    public static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out IntPtr ptr) != 0) return null;
            try { return Marshal.PtrToStringUni(ptr); }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }
        catch
        {
            return null;
        }
    }

    // ---------- Versions ----------

    /// <summary>Compares "1.3.1-beta.1" style versions: numbers first, then a release beats its pre-releases.</summary>
    public static int CompareVersions(string a, string b)
    {
        static (int[] nums, string pre) Parse(string v)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            int plus = v.IndexOf('+');
            if (plus >= 0) v = v[..plus];
            int dash = v.IndexOf('-');
            string core = dash >= 0 ? v[..dash] : v;
            string pre = dash >= 0 ? v[(dash + 1)..] : "";
            var nums = core.Split('.').Select(s => int.TryParse(s, out int n) ? n : 0).ToList();
            while (nums.Count < 3) nums.Add(0);
            return (nums.ToArray(), pre);
        }
        var (an, ap) = Parse(a);
        var (bn, bp) = Parse(b);
        for (int i = 0; i < Math.Max(an.Length, bn.Length); i++)
        {
            int x = i < an.Length ? an[i] : 0, y = i < bn.Length ? bn[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        if (ap.Length == 0 || bp.Length == 0) return (ap.Length == 0 ? 1 : 0) - (bp.Length == 0 ? 1 : 0);
        var pa = ap.Split('.');
        var pb = bp.Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            if (i >= pa.Length) return -1;
            if (i >= pb.Length) return 1;
            bool na = int.TryParse(pa[i], out int ia), nb = int.TryParse(pb[i], out int ib);
            int c = na && nb ? ia.CompareTo(ib) : string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c;
        }
        return 0;
    }

    // ---------- Native ----------

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>
/// For other modules (Launcher, Files): open a folder in RustyFiles when the user turned that on in the RustyFiles tab and
/// RustyFiles is installed, otherwise in Explorer exactly as before. Nothing system-wide changes: this only decides what
/// MultiKey itself opens.
/// </summary>
public static class RustyFilesHub
{
    private static volatile bool _useForLauncher;
    private static volatile bool _useForFiles;

    /// <summary>"launcher" (Launcher tab) or "files" (Files tab).</summary>
    public const string SourceLauncher = "launcher";
    public const string SourceFiles = "files";

    /// <summary>True when RustyFiles is installed (the managed copy or upstream's own install).</summary>
    public static bool IsAvailable => RustyFilesApp.LaunchExe != null;

    /// <summary>Whether folders from <paramref name="source"/> go to RustyFiles right now.</summary>
    public static bool Handles(string source) =>
        (source == SourceLauncher ? _useForLauncher : source == SourceFiles && _useForFiles) && IsAvailable;

    internal static void Configure(bool launcher, bool files)
    {
        _useForLauncher = launcher;
        _useForFiles = files;
    }

    /// <summary>
    /// Opens <paramref name="path"/> (a folder) in RustyFiles when <paramref name="source"/> is switched on, else in Explorer
    /// via UserLauncher.Open. Returns an error message or null, like UserLauncher.
    /// </summary>
    public static string? OpenFolder(string path, string source = SourceFiles)
    {
        if (Handles(source) && !string.IsNullOrWhiteSpace(path))
        {
            try
            {
                if (Directory.Exists(path) && RustyFilesApp.Open(path) == null) return null;
            }
            catch
            {
                // Fall back to Explorer.
            }
        }
        return UserLauncher.Open(path);
    }

    /// <summary>"Show in folder": RustyFiles' --select when switched on, else Explorer's /select.</summary>
    public static string? ShowInFolder(string file, string source = SourceFiles)
    {
        if (Handles(source) && File.Exists(file) && RustyFilesApp.Select(file) == null) return null;
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return UserLauncher.Start(explorer, $"/select,\"{file}\"");
    }
}
