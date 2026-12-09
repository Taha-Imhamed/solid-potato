using System.IO;

namespace MultiKeyDashboard.Modules.Launcher;

/// <summary>An installed app found in the Start Menu or the Store app list.</summary>
internal sealed class CatalogApp
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>What to open: the .lnk path, or shell:AppsFolder\&lt;AUMID&gt; for Store apps.</summary>
    public string Target { get; init; } = "";
    /// <summary>The resolved .exe of a shortcut (no arguments), if any.</summary>
    public string? ExePath { get; init; }
    /// <summary>"app" (Start Menu shortcut) or "store" (packaged app).</summary>
    public string Kind { get; init; } = "app";
    /// <summary>Shell parsing name used to render the icon.</summary>
    public string IconSource { get; init; } = "";
    public string Detail { get; init; } = "";
}

/// <summary>Enumerates Start Menu shortcuts and installed Store/UWP apps for the current user.</summary>
internal static class AppCatalog
{
    private static readonly string[] SkipWords = { "uninstall", "uninst", "readme", "read me", "release notes", "license", "documentation", "help", "website", "manual" };
    private static readonly string[] SkipTargetExt = { ".txt", ".chm", ".pdf", ".html", ".htm", ".url", ".ini", ".log", ".rtf", ".md", ".hlp" };

    public static async Task<List<CatalogApp>> BuildAsync()
    {
        var shortcuts = await StaWorker.Shared.Run(ScanStartMenu).ConfigureAwait(false);
        List<CatalogApp> store;
        try
        {
            store = await Task.Run(ScanPackages).ConfigureAwait(false);
        }
        catch
        {
            store = new List<CatalogApp>();
        }

        var byName = new Dictionary<string, CatalogApp>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in shortcuts.Concat(store))
        {
            if (!byName.ContainsKey(app.Name)) byName[app.Name] = app;
        }
        return byName.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<CatalogApp> ScanStartMenu()
    {
        var result = new List<CatalogApp>();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };

        dynamic? shell = null;
        try
        {
            Type? type = Type.GetTypeFromProgID("WScript.Shell");
            if (type != null) shell = Activator.CreateInstance(type);
        }
        catch
        {
            shell = null;
        }

        foreach (string root in roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 });
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    string lower = name.ToLowerInvariant();
                    if (SkipWords.Any(lower.Contains)) continue;

                    string target = "";
                    string args = "";
                    if (shell != null)
                    {
                        try
                        {
                            dynamic link = shell.CreateShortcut(file);
                            target = (string)(link.TargetPath ?? "");
                            args = (string)(link.Arguments ?? "");
                        }
                        catch
                        {
                            // Unreadable shortcut: still openable.
                        }
                    }

                    string ext = Path.GetExtension(target).ToLowerInvariant();
                    if (SkipTargetExt.Contains(ext)) continue;
                    string targetName = Path.GetFileName(target).ToLowerInvariant();
                    if (targetName.StartsWith("unins", StringComparison.Ordinal)) continue;

                    bool exe = ext == ".exe" && File.Exists(target);
                    string folder = Path.GetFileName(Path.GetDirectoryName(file) ?? "");
                    result.Add(new CatalogApp
                    {
                        Key = "app:" + ShellImage.Hash(file),
                        Name = name,
                        Target = file,
                        ExePath = exe && string.IsNullOrWhiteSpace(args) ? target : null,
                        Kind = "app",
                        IconSource = file,
                        Detail = exe ? target : (folder.Equals("Programs", StringComparison.OrdinalIgnoreCase) ? "Start Menu" : folder)
                    });
                }
                catch
                {
                    // Skip this shortcut.
                }
            }
        }
        return result;
    }

    private static List<CatalogApp> ScanPackages()
    {
        var result = new List<CatalogApp>();
        var manager = new Windows.Management.Deployment.PackageManager();
        foreach (var package in manager.FindPackagesForUser(""))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage) continue;
                IReadOnlyList<Windows.ApplicationModel.Core.AppListEntry> entries;
                try
                {
                    entries = package.GetAppListEntries();
                }
                catch
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    string aumid = entry.AppUserModelId;
                    string name = entry.DisplayInfo?.DisplayName ?? "";
                    if (string.IsNullOrWhiteSpace(aumid) || string.IsNullOrWhiteSpace(name)) continue;
                    if (name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) continue;
                    string target = @"shell:AppsFolder\" + aumid;
                    result.Add(new CatalogApp
                    {
                        Key = "store:" + ShellImage.Hash(aumid),
                        Name = name,
                        Target = target,
                        Kind = "store",
                        IconSource = target,
                        Detail = "Microsoft Store app"
                    });
                }
            }
            catch
            {
                // Skip broken packages.
            }
        }
        return result;
    }
}
