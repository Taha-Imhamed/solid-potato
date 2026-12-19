using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiKeyDashboard.Modules.AppsCommon;

/// <summary>
/// Paths and small helpers shared by the bundled-app spaces (LocalSend, Syncthing, Flow Launcher, ShareX, RustDesk).
/// Same layout as the RustyFiles space: every managed app lives in its own folder under <see cref="AppsRoot"/>.
/// </summary>
internal static class AppsPaths
{
    /// <summary>
    /// %LOCALAPPDATA%\MultiKeyDashboard\apps, or &lt;MKD_DATA_DIR&gt;\apps for a test instance (so tests never install for the user).
    /// </summary>
    public static string AppsRoot => ModuleHost.IsTestInstance
        ? Path.Combine(ModuleHost.DataDirectory, "apps")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiKeyDashboard", "apps");

    /// <summary>
    /// Throws when any existing folder in <paramref name="paths"/> (or its parents up to %LOCALAPPDATA%, or up to the test data
    /// folder) is a junction or symbolic link. The installed dashboard runs elevated and deletes and replaces files under
    /// %LOCALAPPDATA%\MultiKeyDashboard\apps, which the normal user can write: a link planted there must never steer those deletes.
    /// </summary>
    public static void GuardNoLinks(params string[] paths)
    {
        var stops = new List<string>
        {
            Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).TrimEnd('\\')
        };
        if (ModuleHost.IsTestInstance) stops.Add(Path.GetFullPath(ModuleHost.DataDirectory).TrimEnd('\\'));
        foreach (string start in paths)
        {
            string? dir = Path.GetFullPath(start).TrimEnd('\\');
            while (!string.IsNullOrEmpty(dir) && !stops.Any(s => dir.Equals(s, StringComparison.OrdinalIgnoreCase)))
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

    /// <summary>Deletes a file or folder, retrying briefly: a program that just exited can hold its files for a moment.</summary>
    public static void DeleteWithRetry(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    if (new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(path, recursive: false);
                    else Directory.Delete(path, recursive: true);
                }
                else if (File.Exists(path)) File.Delete(path);
                return;
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 10)
            {
                Thread.Sleep(300);
            }
        }
    }

    /// <summary>
    /// One command-line argument for a path (see RustyFilesApp.PathArg: UserLauncher's elevated runas path escapes quotes
    /// without doubling backslashes, so a path never ends in a backslash here and is quoted only when it holds a space).
    /// </summary>
    public static string PathArg(string path)
    {
        string p = path.Replace('/', '\\');
        bool root = p.Length <= 3 && p.Length >= 2 && p[1] == ':';
        if (root) return p[..2] + "\\ ";
        p = p.TrimEnd('\\');
        return p.Contains(' ') ? "\"" + p + "\"" : p;
    }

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
        return string.CompareOrdinal(ap, bp);
    }

    /// <summary>File or product version of a program ("1.19.1"), without a "+build" suffix; "" when unknown.</summary>
    public static string FileVersion(string exe)
    {
        try
        {
            if (!File.Exists(exe)) return "";
            var info = FileVersionInfo.GetVersionInfo(exe);
            string v = (info.ProductVersion ?? info.FileVersion ?? "").Trim();
            int plus = v.IndexOf('+');
            return plus > 0 ? v[..plus] : v;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Full image path of a process, or null (no rights, gone).</summary>
    public static string? ImagePath(Process p)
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

    /// <summary>Processes named one of <paramref name="names"/> whose program is inside <paramref name="root"/>. Caller disposes.</summary>
    public static List<Process> ProcessesUnder(string root, IEnumerable<string> names)
    {
        var list = new List<Process>();
        string prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        foreach (string name in names)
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

    /// <summary>The first process named one of <paramref name="names"/> (any location), with its image path. Read-only.</summary>
    public static string? RunningImage(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            Process[] found;
            try { found = Process.GetProcessesByName(name); }
            catch { continue; }
            string? hit = null;
            foreach (var p in found)
            {
                hit ??= ImagePath(p);
                p.Dispose();
            }
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>A folder that <paramref name="path"/> may be opened in without surprises: an existing local folder.</summary>
    public static bool IsExistingFolder(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Directory.Exists(path); }
        catch { return false; }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
