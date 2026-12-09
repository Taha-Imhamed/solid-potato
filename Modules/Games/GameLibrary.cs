using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>Finds installed games: Steam, Epic Games and Xbox / Microsoft Store.</summary>
internal static class GameLibrary
{
    private static readonly HashSet<string> SteamToolIds = new()
    {
        "228980",  // Steamworks Common Redistributables
        "1070560", // Steam Linux Runtime
        "1391110", // Steam Linux Runtime - Soldier
        "1628350", // Steam Linux Runtime - Sniper
        "250820",  // SteamVR
        "1826330", // Proton EasyAntiCheat Runtime
        "1161040", // Proton BattlEye Runtime
        "1493710", // Proton Experimental
        "2180100", // Proton Hotfix
        "1007",    // Steam client (Steamworks SDK Redist)
        "243750",  // Source SDK Base 2013 Multiplayer
        "243730"   // Source SDK Base 2013 Singleplayer
    };

    public sealed record DetectResult(List<GameEntry> Games, Dictionary<string, string> Status, string? SteamPath);

    public static DetectResult Detect()
    {
        var games = new List<GameEntry>();
        var status = new Dictionary<string, string>();
        string? steamPath = null;

        try
        {
            var steam = DetectSteam(out steamPath);
            games.AddRange(steam);
            status["steam"] = steamPath == null ? "notInstalled" : "ok";
        }
        catch (Exception ex)
        {
            status["steam"] = "error: " + ex.Message;
        }

        try
        {
            var epic = DetectEpic(out bool epicInstalled);
            games.AddRange(epic);
            status["epic"] = epicInstalled ? "ok" : "notInstalled";
        }
        catch (Exception ex)
        {
            status["epic"] = "error: " + ex.Message;
        }

        try
        {
            games.AddRange(DetectXbox());
            status["xbox"] = "ok";
        }
        catch (Exception ex)
        {
            status["xbox"] = "error: " + ex.Message;
        }

        return new DetectResult(games, status, steamPath);
    }

    // ---------- Steam ----------

    public static string? FindSteamPath()
    {
        if (ModuleHost.IsTestInstance && Environment.GetEnvironmentVariable("MKD_TEST_STEAM_PATH") is { Length: > 0 } testPath)
        {
            return Directory.Exists(testPath) ? testPath : null;
        }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string? path = key?.GetValue("SteamPath") as string;
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = Path.GetFullPath(path.Replace('/', Path.DirectorySeparatorChar));
            return Directory.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private static List<GameEntry> DetectSteam(out string? steamPath)
    {
        var games = new List<GameEntry>();
        steamPath = FindSteamPath();
        if (steamPath == null) return games;

        var libraries = new List<string> { steamPath };
        var folders = VdfNode.Load(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"))?.Child("libraryfolders");
        if (folders != null)
        {
            foreach (var child in folders.Children.Values)
            {
                string p = child.Get("path");
                if (p.Length > 0) libraries.Add(p);
            }
            // Old format: "1" "D:\\SteamLibrary".
            foreach (var (key, value) in folders.Values)
            {
                if (int.TryParse(key, out _) && value.Length > 2) libraries.Add(value);
            }
        }

        var played = ReadSteamPlaytime(steamPath);
        var seen = new HashSet<string>();

        foreach (string library in libraries.Select(NormalizeDir).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(apps, "appmanifest_*.acf"); }
            catch { continue; }

            foreach (string file in manifests)
            {
                var state = VdfNode.Load(file)?.Child("AppState");
                if (state == null) continue;
                string appId = state.Get("appid");
                string name = state.Get("name");
                if (appId.Length == 0 || name.Length == 0 || !seen.Add(appId)) continue;
                if (IsSteamTool(appId, name)) continue;

                // StateFlags bit 4 = fully installed; skip half-downloaded or uninstalled entries.
                long flags = state.GetLong("StateFlags");
                if (state.Values.ContainsKey("StateFlags") && (flags & 4) == 0) continue;

                played.TryGetValue(appId, out var p);
                games.Add(new GameEntry
                {
                    Id = "steam:" + appId,
                    Platform = "steam",
                    Name = name,
                    LaunchUri = "steam://rungameid/" + appId,
                    InstallDir = Path.Combine(apps, "common", state.Get("installdir")),
                    SizeBytes = state.GetLong("SizeOnDisk"),
                    LastPlayed = Math.Max(state.GetLong("LastPlayed"), p.LastPlayed),
                    PlaytimeMinutes = p.Minutes
                });
            }
        }
        return games;
    }

    private static bool IsSteamTool(string appId, string name) =>
        SteamToolIds.Contains(appId)
        || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Steamworks", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Dedicated Server", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(" SDK", StringComparison.OrdinalIgnoreCase);

    /// <summary>LastPlayed / Playtime per app from every Steam user's localconfig.vdf.</summary>
    private static Dictionary<string, (long LastPlayed, int Minutes)> ReadSteamPlaytime(string steamPath)
    {
        var result = new Dictionary<string, (long, int)>();
        string userdata = Path.Combine(steamPath, "userdata");
        if (!Directory.Exists(userdata)) return result;
        try
        {
            foreach (string user in Directory.EnumerateDirectories(userdata))
            {
                string file = Path.Combine(user, "config", "localconfig.vdf");
                if (!File.Exists(file)) continue;
                var apps = VdfNode.Load(file)?.Path("UserLocalConfigStore", "Software", "Valve", "Steam", "apps");
                if (apps == null) continue;
                foreach (var (appId, node) in apps.Children)
                {
                    long last = node.GetLong("LastPlayed");
                    int minutes = (int)node.GetLong("Playtime");
                    if (result.TryGetValue(appId, out var existing))
                    {
                        result[appId] = (Math.Max(existing.Item1, last), Math.Max(existing.Item2, minutes));
                    }
                    else
                    {
                        result[appId] = (last, minutes);
                    }
                }
            }
        }
        catch
        {
            // Playtime is optional.
        }
        return result;
    }

    // ---------- Epic ----------

    private static List<GameEntry> DetectEpic(out bool installed)
    {
        var games = new List<GameEntry>();
        string dir = ModuleHost.IsTestInstance && Environment.GetEnvironmentVariable("MKD_TEST_EPIC_MANIFESTS") is { Length: > 0 } test
            ? test
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        installed = Directory.Exists(dir);
        if (!installed) return games;

        foreach (string file in Directory.EnumerateFiles(dir, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

                string displayName = Str("DisplayName");
                string location = Str("InstallLocation");
                string appName = Str("AppName");
                string ns = Str("CatalogNamespace");
                string itemId = Str("CatalogItemId");
                string mainApp = Str("MainGameAppName");
                if (displayName.Length == 0 || appName.Length == 0 || ns.Length == 0 || itemId.Length == 0) continue;
                if (mainApp.Length > 0 && !mainApp.Equals(appName, StringComparison.OrdinalIgnoreCase)) continue; // DLC
                if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) continue;
                if (root.TryGetProperty("AppCategories", out var categories) && categories.ValueKind == JsonValueKind.Array
                    && categories.GetArrayLength() > 0
                    && !categories.EnumerateArray().Any(c => c.GetString() == "games")) continue;
                if (location.Length > 0 && !Directory.Exists(location)) continue;

                string exe = Str("LaunchExecutable");
                string? exePath = exe.Length > 0 && location.Length > 0 ? Path.Combine(location, exe.Replace('/', '\\')) : null;
                long size = root.TryGetProperty("InstallSize", out var sizeElement) && sizeElement.ValueKind == JsonValueKind.Number ? sizeElement.GetInt64() : 0;

                games.Add(new GameEntry
                {
                    Id = "epic:" + appName,
                    Platform = "epic",
                    Name = displayName,
                    LaunchUri = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(itemId)}%3A{Uri.EscapeDataString(appName)}?action=launch&silent=true",
                    InstallDir = location,
                    ExePath = exePath != null && File.Exists(exePath) ? exePath : null,
                    SizeBytes = size,
                    ExeNames = exePath != null ? new List<string> { Path.GetFileNameWithoutExtension(exePath) } : new List<string>()
                });
            }
            catch
            {
                // Skip unreadable manifests.
            }
        }
        return games;
    }

    // ---------- Xbox / Microsoft Store ----------

    private static List<GameEntry> DetectXbox()
    {
        var games = new List<GameEntry>();
        var manager = new Windows.Management.Deployment.PackageManager();
        foreach (var package in manager.FindPackagesForUser(""))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage) continue;
                string location;
                try { location = package.InstalledLocation.Path; }
                catch { continue; }

                string config = Path.Combine(location, "MicrosoftGame.config");
                bool hasConfig = File.Exists(config);
                bool inXboxFolder = location.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase);
                if (!hasConfig && !inXboxFolder) continue;

                var entries = package.GetAppListEntries();
                if (entries.Count == 0) continue;
                string aumid = entries[0].AppUserModelId;
                string name = entries[0].DisplayInfo?.DisplayName ?? package.DisplayName;
                if (string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = package.DisplayName;

                var entry = new GameEntry
                {
                    Id = "xbox:" + package.Id.FamilyName,
                    Platform = "xbox",
                    Name = name,
                    LaunchUri = @"shell:AppsFolder\" + aumid,
                    InstallDir = location
                };

                string? logo = null;
                string? splash = null;
                if (hasConfig)
                {
                    try
                    {
                        var xml = XDocument.Load(config);
                        var visuals = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals");
                        if (visuals != null)
                        {
                            logo = ResolveAsset(location, (string?)visuals.Attribute("Square480x480Logo"))
                                   ?? ResolveAsset(location, (string?)visuals.Attribute("Square150x150Logo"))
                                   ?? ResolveAsset(location, (string?)visuals.Attribute("StoreLogo"));
                            splash = ResolveAsset(location, (string?)visuals.Attribute("SplashScreenImage"));
                        }
                        foreach (var exe in xml.Descendants().Where(e => e.Name.LocalName == "Executable"))
                        {
                            string exeName = (string?)exe.Attribute("Name") ?? "";
                            if (exeName.Length > 0) entry.ExeNames.Add(Path.GetFileNameWithoutExtension(exeName));
                            if (entry.ExePath == null && exeName.Length > 0 && File.Exists(Path.Combine(location, exeName))) entry.ExePath = Path.Combine(location, exeName);
                        }
                    }
                    catch
                    {
                        // Fall back to the package logo.
                    }
                }

                if (logo == null)
                {
                    try
                    {
                        string? packageLogo = package.Logo?.LocalPath;
                        if (packageLogo != null && File.Exists(packageLogo)) logo = packageLogo;
                    }
                    catch
                    {
                        // No logo.
                    }
                }

                entry.IconFile = logo;    // Copied into the served folder by CoverArt.
                entry.CoverFile = splash; // Ditto (landscape art).
                games.Add(entry);
            }
            catch
            {
                // Skip packages we cannot read.
            }
        }
        return games;
    }

    /// <summary>Finds a package asset, trying the scale-qualified variants (StoreLogo.scale-200.png ...).</summary>
    private static string? ResolveAsset(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            string path = Path.Combine(root, relative.Replace('/', '\\'));
            if (File.Exists(path)) return path;
            string? dir = Path.GetDirectoryName(path);
            if (dir == null || !Directory.Exists(dir)) return null;
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            return Directory.EnumerateFiles(dir, stem + ".*" + ext)
                .OrderByDescending(f => f.Contains("scale-", StringComparison.OrdinalIgnoreCase) ? ScaleOf(f) : 0)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static int ScaleOf(string file)
    {
        int i = file.IndexOf("scale-", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return 0;
        var digits = new string(file.Skip(i + 6).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out int s) ? s : 0;
    }

    private static string NormalizeDir(string path)
    {
        try { return Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\'); }
        catch { return path; }
    }
}
