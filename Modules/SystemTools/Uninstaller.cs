using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.SystemTools;

/// <summary>An installed app as the page sees it. Commands stay on the host side (see <see cref="Uninstaller"/>).</summary>
internal sealed class InstalledApp
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    /// <summary>yyyy-MM-dd or null.</summary>
    public string? InstallDate { get; init; }
    /// <summary>Bytes, or null while unknown.</summary>
    public long? Size { get; set; }
    /// <summary>"estimated" (from the installer), "measured" (folder size) or null.</summary>
    public string? SizeSource { get; set; }
    /// <summary>True when the folder size will be measured in the background.</summary>
    public bool SizePending { get; set; }
    /// <summary>Other entries use the same install folder (Office language packs...): its size is shared.</summary>
    public bool SharedFolder { get; set; }
    public string? IconUrl { get; set; }
    /// <summary>"machine" (all users) or "user".</summary>
    public string Scope { get; init; } = "machine";
    /// <summary>"win32" or "store".</summary>
    public string Kind { get; init; } = "win32";
    public bool HasQuiet { get; init; }
    public string? InstallLocation { get; init; }
    /// <summary>The command that will run, for display.</summary>
    public string Command { get; init; } = "";
}

/// <summary>
/// Installed programs from the Uninstall registry keys (64-bit, 32-bit and per-user; system components
/// and updates are skipped) and Microsoft Store apps for the current user. Folder sizes are measured
/// lazily in the background for entries whose installer did not record one.
/// Uninstalling runs the app's own uninstaller (or removes the Store package); it never deletes files itself.
/// </summary>
internal sealed class Uninstaller
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private sealed class Source
    {
        public RegistryHive Hive;
        public RegistryView View;
        public string KeyName = "";
        public string? Uninstall;
        public string? Quiet;
        public bool Msi;
        public string? PackageFullName;
        public string Name = "";
    }

    private readonly string _iconDir;
    private readonly Func<string, string?> _exeIcon;
    private readonly ConcurrentDictionary<string, Source> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _measured = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _watching = new(StringComparer.OrdinalIgnoreCase);
    private int _generation;

    public Uninstaller(string iconsDirectory, Func<string, string?> exeIcon)
    {
        _iconDir = Path.Combine(iconsDirectory, "system");
        _exeIcon = exeIcon;
    }

    // ================= Listing =================

    public List<InstalledApp> List(bool includeStore, out string? storeError)
    {
        storeError = null;
        var apps = new List<InstalledApp>();
        _sources.Clear();

        ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry64, "hklm64", apps);
        ReadRegistry(RegistryHive.LocalMachine, RegistryView.Registry32, "hklm32", apps);
        ReadRegistry(RegistryHive.CurrentUser, RegistryView.Registry64, "hkcu", apps);

        // The same product can be registered in both views or for both scopes: keep the first.
        apps = apps
            .GroupBy(a => (a.Name.ToLowerInvariant(), (a.Version ?? "").ToLowerInvariant()))
            .Select(g => g.First())
            .ToList();

        if (includeStore)
        {
            try { ReadPackages(apps); }
            catch (Exception ex) { storeError = "Store apps could not be read: " + ex.Message; }
        }

        // Entries that point at the same folder (Office and its language packs) share one measured size.
        foreach (var group in apps.Where(a => a.InstallLocation != null && a.SizeSource != "estimated")
                     .GroupBy(a => a.InstallLocation!.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            foreach (var app in group) app.SharedFolder = true;
        }

        foreach (var app in apps)
        {
            if (app.Size == null && _measured.TryGetValue(MeasureKey(app), out long measured))
            {
                app.Size = measured;
                app.SizeSource = "measured";
                app.SizePending = false;
            }
        }
        return apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void ReadRegistry(RegistryHive hive, RegistryView view, string tag, List<InstalledApp> apps)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(UninstallPath);
            if (uninstall == null) return;
            foreach (string keyName in uninstall.GetSubKeyNames())
            {
                try
                {
                    using var key = uninstall.OpenSubKey(keyName);
                    if (key == null) continue;
                    var app = ReadEntry(key, keyName, hive, view, tag);
                    if (app != null) apps.Add(app);
                }
                catch
                {
                    // One unreadable entry must not hide the rest.
                }
            }
        }
        catch
        {
            // Hive or view not available.
        }
    }

    private InstalledApp? ReadEntry(RegistryKey key, string keyName, RegistryHive hive, RegistryView view, string tag)
    {
        string name = (key.GetValue("DisplayName") as string)?.Trim() ?? "";
        if (name.Length == 0) return null;
        if (key.GetValue("SystemComponent") is int sys && sys == 1) return null;
        if (key.GetValue("ParentKeyName") is string parent && parent.Length > 0) return null;
        string releaseType = key.GetValue("ReleaseType") as string ?? "";
        if (releaseType is "Update" or "Hotfix" or "Security Update" or "ServicePack" or "Update Rollup") return null;
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"\(KB\d{6,}\)|^KB\d{6,}$")) return null;

        string? uninstall = (key.GetValue("UninstallString") as string)?.Trim();
        string? quiet = (key.GetValue("QuietUninstallString") as string)?.Trim();
        if (string.IsNullOrEmpty(uninstall) && string.IsNullOrEmpty(quiet)) return null;

        bool msi = key.GetValue("WindowsInstaller") is int wi && wi == 1
                   || (uninstall ?? "").StartsWith("msiexec", StringComparison.OrdinalIgnoreCase);
        string id = $"{tag}|{keyName}";
        _sources[id] = new Source
        {
            Hive = hive, View = view, KeyName = keyName, Uninstall = uninstall, Quiet = string.IsNullOrEmpty(quiet) ? null : quiet, Msi = msi, Name = name
        };

        long? size = key.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
        string? location = (key.GetValue("InstallLocation") as string)?.Trim().Trim('"');
        if (string.IsNullOrEmpty(location) || !IsMeasurable(location)) location = null;

        string? iconUrl = null;
        string? displayIcon = key.GetValue("DisplayIcon") as string;
        string? iconPath = IconPath(displayIcon);
        if (iconPath != null) iconUrl = _exeIcon(iconPath);

        var probe = new Source { Uninstall = uninstall, Quiet = quiet, Msi = msi, KeyName = keyName };
        return new InstalledApp
        {
            Id = id,
            Name = name,
            Publisher = (key.GetValue("Publisher") as string)?.Trim(),
            Version = (key.GetValue("DisplayVersion") as string)?.Trim(),
            InstallDate = ParseDate(key.GetValue("InstallDate") as string),
            Size = size,
            SizeSource = size.HasValue ? "estimated" : null,
            SizePending = !size.HasValue && location != null,
            IconUrl = iconUrl,
            Scope = hive == RegistryHive.CurrentUser ? "user" : "machine",
            Kind = "win32",
            HasQuiet = !string.IsNullOrEmpty(quiet) || (msi && ProductCode(keyName, uninstall) != null),
            InstallLocation = location,
            Command = BuildCommand(probe, false, out _) is { } c ? Display(c) : (uninstall ?? "")
        };
    }

    private void ReadPackages(List<InstalledApp> apps)
    {
        var manager = new Windows.Management.Deployment.PackageManager();
        foreach (var package in manager.FindPackagesForUser(""))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage || package.IsBundle) continue;
                if (package.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System) continue;
                if (package.GetAppListEntries().Count == 0) continue; // Nothing in Start: an internal component.

                string name = package.DisplayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = package.Id.Name;
                string? location = null;
                try { location = package.InstalledLocation?.Path; } catch { }

                string id = "pkg|" + package.Id.FullName;
                _sources[id] = new Source { PackageFullName = package.Id.FullName, Name = name };
                var v = package.Id.Version;
                string? date = null;
                try { date = package.InstalledDate.LocalDateTime.ToString("yyyy-MM-dd"); } catch { }

                apps.Add(new InstalledApp
                {
                    Id = id,
                    Name = name,
                    Publisher = package.PublisherDisplayName,
                    Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    InstallDate = date is "1601-01-01" ? null : date,
                    SizePending = location != null,
                    IconUrl = PackageLogo(package),
                    Scope = "user",
                    Kind = "store",
                    InstallLocation = location,
                    Command = "Remove package " + package.Id.FullName + " (current user)"
                });
            }
            catch
            {
                // Skip packages we cannot read.
            }
        }
    }

    /// <summary>Copies a package's logo into the served icon folder and returns its URL.</summary>
    private string? PackageLogo(Windows.ApplicationModel.Package package)
    {
        try
        {
            string? logo = package.Logo?.LocalPath;
            if (logo == null || !File.Exists(logo)) return null;
            string ext = Path.GetExtension(logo).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg")) return null;
            string file = "pkg-" + Hash(package.Id.FamilyName + "|" + logo) + ext;
            string target = Path.Combine(_iconDir, file);
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(_iconDir);
                File.Copy(logo, target, true);
            }
            return "https://icons.local/system/" + file;
        }
        catch
        {
            return null;
        }
    }

    // ================= Sizes =================

    /// <summary>
    /// Measures folder sizes for the apps that have no recorded size, one folder at a time, and reports them in
    /// small batches. A newer call (a refresh) cancels an older one.
    /// </summary>
    public void MeasureSizes(List<InstalledApp> apps, Action<Dictionary<string, long?>> report)
    {
        int generation = Interlocked.Increment(ref _generation);
        var todo = apps.Where(a => a.SizePending && a.InstallLocation != null).ToList();
        if (todo.Count == 0) return;

        var thread = new Thread(() =>
        {
            var batch = new Dictionary<string, long?>();
            var clock = Stopwatch.StartNew();
            foreach (var app in todo)
            {
                if (generation != Volatile.Read(ref _generation)) return;
                long? size = null;
                try
                {
                    // Shared folders are measured once.
                    if (_measured.TryGetValue(MeasureKey(app), out long known))
                    {
                        size = known;
                    }
                    else
                    {
                        long measured = FolderSize(app.InstallLocation!, TimeSpan.FromSeconds(15));
                        if (measured > 0)
                        {
                            size = measured;
                            _measured[MeasureKey(app)] = measured;
                        }
                    }
                }
                catch
                {
                    // Unreadable folder: leave the size unknown.
                }
                batch[app.Id] = size;
                if (clock.ElapsedMilliseconds > 400 || batch.Count >= 15)
                {
                    report(batch);
                    batch = new Dictionary<string, long?>();
                    clock.Restart();
                }
            }
            if (batch.Count > 0 && generation == Volatile.Read(ref _generation)) report(batch);
        })
        { IsBackground = true, Name = "SystemTools app sizes", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    public void CancelSizes() => Interlocked.Increment(ref _generation);

    private static string MeasureKey(InstalledApp app) => (app.InstallLocation ?? "").TrimEnd('\\').ToLowerInvariant();

    /// <summary>Total size of the files under a folder. Junctions and symlinks are not followed.</summary>
    private static long FolderSize(string root, TimeSpan budget)
    {
        long total = 0;
        var clock = Stopwatch.StartNew();
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            if (clock.Elapsed > budget) break;
            var dir = stack.Pop();
            try
            {
                foreach (var info in dir.EnumerateFileSystemInfos())
                {
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (info is FileInfo f) total += f.Length;
                    else if (info is DirectoryInfo d) stack.Push(d);
                }
            }
            catch
            {
                // Access denied on a sub-folder: count what we can.
            }
        }
        return total;
    }

    /// <summary>Refuse to measure drive roots, Program Files or the Windows folder (bad InstallLocation values).</summary>
    private static bool IsMeasurable(string path)
    {
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (!Directory.Exists(full)) return false;
            if (full.Length <= 3) return false;
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
            };
            return !roots.Any(r => !string.IsNullOrEmpty(r) && string.Equals(r.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    // ================= Uninstall =================

    /// <summary>
    /// Runs an app's own uninstaller (or removes a Store package). Returns an error or null. <paramref name="plan"/>
    /// describes what is (or, for a dry run, would be) run. <paramref name="removed"/> is called once the entry
    /// disappears (checked every few seconds for up to 15 minutes).
    /// </summary>
    public async Task<(string? Error, string? Plan)> UninstallAsync(string id, bool quiet, bool elevated, bool dryRun, Action<string>? removed)
    {
        if (!_sources.TryGetValue(id, out var src)) return ("This app is no longer in the list. Refresh and try again.", null);

        if (src.PackageFullName != null)
        {
            string plan = $"PackageManager.RemovePackageAsync(\"{src.PackageFullName}\") for the current user";
            if (dryRun) return (null, plan);
            try
            {
                var manager = new Windows.Management.Deployment.PackageManager();
                var result = await manager.RemovePackageAsync(src.PackageFullName);
                if (result.ExtendedErrorCode != null) return (string.IsNullOrWhiteSpace(result.ErrorText) ? result.ExtendedErrorCode.Message : result.ErrorText.Trim(), plan);
                removed?.Invoke(src.Name);
                return (null, plan);
            }
            catch (Exception ex)
            {
                return (ex.Message, plan);
            }
        }

        var command = BuildCommand(src, quiet, out string? error);
        if (command == null) return (error, null);
        var (exe, args) = command.Value;
        bool userScope = src.Hive == RegistryHive.CurrentUser;
        string how = userScope ? "as the signed-in user (UserLauncher)"
            : elevated ? "directly, as administrator (machine-wide app)"
            : "through the shell (Windows asks for permission if the uninstaller needs it)";
        string runPlan = $"{Display(command.Value)} · {how}";
        if (!File.Exists(exe)) return ($"The uninstaller was not found: {exe}", runPlan);
        if (dryRun) return (null, runPlan);

        if (userScope || !elevated)
        {
            error = UserLauncher.Start(exe, args, Path.GetDirectoryName(exe));
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                    UseShellExecute = false
                })?.Dispose();
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
        if (error == null && removed != null) WatchRemoval(id, src, removed);
        return (error, runPlan);
    }

    private void WatchRemoval(string id, Source src, Action<string> removed)
    {
        if (!_watching.TryAdd(id, 0)) return;
        Task.Run(async () =>
        {
            try
            {
                var deadline = DateTime.UtcNow.AddMinutes(15);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(4000);
                    bool exists = true;
                    try
                    {
                        using var root = RegistryKey.OpenBaseKey(src.Hive, src.View);
                        using var key = root.OpenSubKey(UninstallPath + "\\" + src.KeyName);
                        exists = key != null;
                    }
                    catch
                    {
                        // Keep waiting.
                    }
                    if (!exists)
                    {
                        removed(src.Name);
                        return;
                    }
                }
            }
            finally
            {
                _watching.TryRemove(id, out _);
            }
        });
    }

    /// <summary>The program and arguments to run, or null with an error.</summary>
    private static (string Exe, string Args)? BuildCommand(Source src, bool quiet, out string? error)
    {
        error = null;
        string msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        string? product = src.Msi ? ProductCode(src.KeyName, src.Uninstall) : null;

        if (quiet)
        {
            if (!string.IsNullOrEmpty(src.Quiet)) return SplitCommand(src.Quiet);
            if (product != null) return (msiexec, $"/x {product} /qb");
            error = "This app has no quiet uninstaller. Use the normal uninstall instead.";
            return null;
        }

        // MSI entries often say "/I{code}" (which opens Modify); /X always uninstalls.
        if (product != null) return (msiexec, $"/x {product}");
        if (!string.IsNullOrEmpty(src.Uninstall)) return SplitCommand(src.Uninstall);
        if (!string.IsNullOrEmpty(src.Quiet)) return SplitCommand(src.Quiet);
        error = "This app has no uninstaller.";
        return null;
    }

    private static string? ProductCode(string keyName, string? uninstall)
    {
        var guid = System.Text.RegularExpressions.Regex.Match(keyName, @"^\{[0-9A-Fa-f\-]{36}\}$");
        if (guid.Success) return guid.Value;
        var inCommand = System.Text.RegularExpressions.Regex.Match(uninstall ?? "", @"\{[0-9A-Fa-f\-]{36}\}");
        return inCommand.Success ? inCommand.Value : null;
    }

    /// <summary>Splits a command line into program + arguments, coping with unquoted paths that contain spaces.</summary>
    public static (string Exe, string Args) SplitCommand(string command)
    {
        string cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        string exe;
        string args;
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            exe = end > 1 ? cmd[1..end] : cmd.Trim('"');
            args = end > 1 ? cmd[(end + 1)..].Trim() : "";
        }
        else
        {
            string[] parts = cmd.Split(' ');
            exe = parts[0];
            args = string.Join(' ', parts.Skip(1)).Trim();
            for (int i = parts.Length; i >= 1; i--)
            {
                string candidate = string.Join(' ', parts, 0, i);
                if (File.Exists(candidate))
                {
                    exe = candidate;
                    args = string.Join(' ', parts.Skip(i)).Trim();
                    break;
                }
            }
        }

        if (!exe.Contains('\\'))
        {
            foreach (string dir in new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) })
            {
                string candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) { exe = candidate; break; }
                if (File.Exists(candidate + ".exe")) { exe = candidate + ".exe"; break; }
            }
        }
        return (exe, args);
    }

    private static string Display((string Exe, string Args) c) => string.IsNullOrEmpty(c.Args) ? $"\"{c.Exe}\"" : $"\"{c.Exe}\" {c.Args}";

    /// <summary>"C:\x\app.exe,0" or "\"C:\x\app.ico\"" → an existing file path, or null.</summary>
    private static string? IconPath(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon)) return null;
        string s = Environment.ExpandEnvironmentVariables(displayIcon.Trim());
        int comma = s.LastIndexOf(',');
        if (comma > 2 && int.TryParse(s[(comma + 1)..].Trim(), out _)) s = s[..comma];
        s = s.Trim().Trim('"');
        try { return File.Exists(s) ? s : null; }
        catch { return null; }
    }

    private static string? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (DateTime.TryParseExact(value, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("yyyy-MM-dd");
        return DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)
            ? d.ToString("yyyy-MM-dd") : null;
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant())))[..16].ToLowerInvariant();
}
