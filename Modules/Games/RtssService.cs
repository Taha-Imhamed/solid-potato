using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// FPS limiter through RivaTuner Statistics Server (free, by Unwinder). We never inject anything: RTSS does
/// the limiting. We edit its profile files (Profiles\Global, Profiles\&lt;exe&gt;.cfg, [Framerate] Limit=) and
/// then ask the running RTSS to reload them with UpdateProfiles() from its own RTSSHooks64.dll, which is
/// how the RTSS SDK's profile sample (CRTSSProfileInterface) does it. Fallback: restart RTSS.
/// Writing under Program Files needs administrator rights (the installed app has them).
/// </summary>
internal sealed class RtssService
{
    public const string DownloadPage = "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/";

    private readonly ModuleContext _ctx;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private readonly object _writeLock = new();

    public RtssService(ModuleContext ctx, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _settings = settings;
        _save = save;
    }

    /// <summary>RTSS install folder, or null. Registry first (the installer's value), then the default path.</summary>
    public static string? FindInstallDir()
    {
        foreach (string key in new[] { @"SOFTWARE\WOW6432Node\Unwinder\RTSS", @"SOFTWARE\Unwinder\RTSS" })
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(key);
                if (k?.GetValue("InstallDir") is string dir && File.Exists(Path.Combine(dir, "RTSS.exe"))) return dir.TrimEnd('\\');
            }
            catch
            {
                // Next.
            }
        }
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "RivaTuner Statistics Server");
        return File.Exists(Path.Combine(fallback, "RTSS.exe")) ? fallback : null;
    }

    public static bool IsRunning()
    {
        try
        {
            var p = Process.GetProcessesByName("RTSS");
            bool running = p.Length > 0;
            foreach (var x in p) x.Dispose();
            return running;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Builds the page state (background thread).</summary>
    public object Status()
    {
        string? dir = FindInstallDir();
        if (dir == null)
        {
            return new { installed = false, elevated = _ctx.IsElevated, downloadPage = DownloadPage };
        }
        string profiles = Path.Combine(dir, "Profiles");
        string version = "";
        try { version = FileVersionInfo.GetVersionInfo(Path.Combine(dir, "RTSS.exe")).ProductVersion ?? ""; } catch { }
        double global = 0;
        string error = "";
        var games = new List<object>();
        try
        {
            string globalPath = Path.Combine(profiles, "Global");
            if (File.Exists(globalPath)) global = new RtssProfile(File.ReadAllText(globalPath, Encoding.Latin1)).FramerateLimit;
            foreach (var file in Directory.EnumerateFiles(profiles, "*.exe.cfg").Take(300))
            {
                string name = Path.GetFileName(file)[..^4];
                double fps = new RtssProfile(File.ReadAllText(file, Encoding.Latin1)).FramerateLimit;
                games.Add(new { exe = name, fps });
            }
        }
        catch (Exception ex)
        {
            error = "Could not read the RTSS profiles: " + ex.Message;
        }
        return new
        {
            installed = true,
            running = IsRunning(),
            installDir = dir,
            version,
            elevated = _ctx.IsElevated,
            global,
            games,
            error,
            reloadSupported = HooksDllPath(dir) != null,
            downloadPage = DownloadPage,
            lastLimits = _settings().Fps.LastLimits
        };
    }

    /// <summary>Sets a limit (0 = off) globally (<paramref name="exe"/> "") or for one program. Background thread. Returns an error or null.</summary>
    public string? SetLimit(int fps, string exe, out string summary)
    {
        summary = "";
        if (!_ctx.IsElevated) return "Changing RTSS profiles needs administrator rights. The installed app runs as administrator.";
        string? dir = FindInstallDir();
        if (dir == null) return "RivaTuner Statistics Server is not installed.";
        string? fileName = RtssProfile.FileNameFor(exe);
        if (fileName == null) return $"\"{exe}\" is not a program name.";
        string profiles = Path.Combine(dir, "Profiles");
        string path = Path.Combine(profiles, fileName);
        string globalPath = Path.Combine(profiles, "Global");

        lock (_writeLock)
        {
            try
            {
                // A new per-game profile starts as a copy of Global, as RTSS does when you add one.
                string text = File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1)
                    : File.Exists(globalPath) ? File.ReadAllText(globalPath, Encoding.Latin1) : "";
                Backup(path);
                var profile = new RtssProfile(text);
                profile.SetFramerateLimit(fps);
                string temp = path + ".mkd-tmp";
                File.WriteAllText(temp, profile.ToString(), Encoding.Latin1);
                File.Move(temp, path, overwrite: true);
            }
            catch (UnauthorizedAccessException)
            {
                return "Windows denied access to the RTSS profile folder.";
            }
            catch (Exception ex)
            {
                return "Could not write the RTSS profile: " + ex.Message;
            }
        }

        string who = fileName == "Global" ? "all games" : fileName[..^4];
        string key = fileName == "Global" ? "" : fileName[..^4].ToLowerInvariant();
        if (fps > 0) _ctx.OnUi(() => { _settings().Fps.LastLimits[key] = fps; _save(); });
        string reload = Reload(dir);
        summary = (fps > 0 ? $"FPS limit {fps} for {who}" : $"FPS limit off for {who}") + reload;
        return null;
    }

    /// <summary>Keeps the first original of each profile we touch in DataDirectory\games\rtss-backup.</summary>
    private void Backup(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            string dir = Path.Combine(_ctx.DataDirectory, "games", "rtss-backup");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(path) + ".orig");
            if (!File.Exists(target)) File.Copy(path, target);
        }
        catch
        {
            // The edit itself only changes the limit lines.
        }
    }

    /// <summary>
    /// RTSSHooks64.dll, but only from a Program Files install: this app runs elevated, so it never loads a DLL from
    /// a folder a standard user could write to.
    /// </summary>
    private static string? HooksDllPath(string dir)
    {
        string dll = Path.Combine(dir, "RTSSHooks64.dll");
        if (!File.Exists(dll)) return null;
        string full = Path.GetFullPath(dll);
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
        {
            string r = Environment.GetFolderPath(root).TrimEnd('\\') + "\\";
            if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return full;
        }
        return null;
    }

    /// <summary>Asks the running RTSS to re-read its profiles. Returns text for the summary.</summary>
    private static string Reload(string dir)
    {
        if (!IsRunning()) return " (applies when RTSS starts).";
        string? dll = HooksDllPath(dir);
        if (dll == null) return ". Restart RTSS to apply it.";
        IntPtr module = IntPtr.Zero;
        try
        {
            module = NativeLibrary.Load(dll);
            if (!NativeLibrary.TryGetExport(module, "UpdateProfiles", out IntPtr fn)) return ". Restart RTSS to apply it.";
            Marshal.GetDelegateForFunctionPointer<UpdateProfilesFn>(fn)();
            return ".";
        }
        catch
        {
            return ". Restart RTSS to apply it.";
        }
        finally
        {
            if (module != IntPtr.Zero) NativeLibrary.Free(module);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void UpdateProfilesFn();

    /// <summary>Restarts RTSS (it needs administrator rights itself, so this is elevated-only). Background thread.</summary>
    public string? Restart()
    {
        if (!_ctx.IsElevated) return "Restarting RTSS needs administrator rights.";
        string? dir = FindInstallDir();
        if (dir == null) return "RivaTuner Statistics Server is not installed.";
        try
        {
            foreach (var p in Process.GetProcessesByName("RTSS"))
            {
                using (p)
                {
                    try
                    {
                        p.CloseMainWindow();
                        if (!p.WaitForExit(3000)) p.Kill();
                    }
                    catch
                    {
                        // Already gone.
                    }
                }
            }
            // RTSS is an elevated tool we control (not something the user opens), so start it directly.
            Process.Start(new ProcessStartInfo { FileName = Path.Combine(dir, "RTSS.exe"), WorkingDirectory = dir, UseShellExecute = false })?.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            return "Could not restart RTSS: " + ex.Message;
        }
    }
}
