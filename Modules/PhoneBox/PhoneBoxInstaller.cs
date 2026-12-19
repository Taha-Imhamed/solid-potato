using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.PhoneBox;

/// <summary>Where MultiKey keeps the PhoneBox agent, and where PhoneBox keeps its own settings.</summary>
internal static class PhoneBoxPaths
{
    public const string Repo = "ersinkoc/phonebox";
    public const string RepoUrl = "https://github.com/ersinkoc/phonebox";
    public const string ExeName = "PhoneBoxAgent.exe";

    /// <summary>Port for the agent of an isolated test copy (MKD_DATA_DIR): never the installed agent's 8765.</summary>
    public const int TestPort = 18765;

    /// <summary>%LOCALAPPDATA%\MultiKeyDashboard\apps\phonebox, or &lt;MKD_DATA_DIR&gt;\apps\phonebox for a test copy.</summary>
    public static readonly string Root = ModuleHost.IsTestInstance
        ? Path.Combine(ModuleHost.DataDirectory, "apps", "phonebox")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiKeyDashboard", "apps", "phonebox");

    public static string AppDir => Path.Combine(Root, "app");
    public static string StagingDir => Path.Combine(Root, "staging");
    public static string OldDir => Path.Combine(Root, "app.old");
    public static string DownloadDir => Path.Combine(Root, "download");
    public static string InstallInfoPath => Path.Combine(Root, "install.json");
    public static string ExePath => Path.Combine(AppDir, ExeName);

    /// <summary>A test copy gives the agent its own settings file (PhoneBox's --config); the real app uses PhoneBox's own.</summary>
    public static string? TestConfigPath => ModuleHost.IsTestInstance ? Path.Combine(Root, "data", "config.json") : null;

    /// <summary>PhoneBox's settings folder: %APPDATA%\PhoneBox (documented in PhoneBox's docs/SETUP.md).</summary>
    public static string ConfigDir => TestConfigPath is { } test
        ? Path.GetDirectoryName(test)!
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneBox");

    /// <summary>PhoneBox writes its log here whatever --config says (AppPaths.LogPath in the agent).</summary>
    public static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneBox");
}

/// <summary>What is installed (install.json next to the app folder).</summary>
internal sealed class PhoneBoxInstallInfo
{
    public string Version { get; set; } = "";
    public string Asset { get; set; } = "";
    public string ZipSha256 { get; set; } = "";
    public string ExeSha256 { get; set; } = "";
    public string Signature { get; set; } = "";
    public bool Signed { get; set; }
    public string Runtime { get; set; } = "";
    public DateTime InstalledAt { get; set; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static PhoneBoxInstallInfo? Load()
    {
        try
        {
            if (!File.Exists(PhoneBoxPaths.InstallInfoPath) || !File.Exists(PhoneBoxPaths.ExePath)) return null;
            return JsonSerializer.Deserialize<PhoneBoxInstallInfo>(File.ReadAllText(PhoneBoxPaths.InstallInfoPath), Json);
        }
        catch
        {
            return null;
        }
    }

    public void Save() => File.WriteAllText(PhoneBoxPaths.InstallInfoPath, JsonSerializer.Serialize(this, Json));
}

internal sealed record PhoneBoxAsset(string Name, string Url, long Size, string? Sha256);

internal sealed record PhoneBoxRelease(string Version, string Tag, string HtmlUrl, DateTime Published,
    PhoneBoxAsset? Agent, PhoneBoxAsset? Apk, PhoneBoxAsset? Sums, PhoneBoxAsset? Setup);

/// <summary>
/// Finds the latest PhoneBox release on GitHub and installs the portable Windows agent zip:
/// download (size-capped, GitHub hosts only), SHA-256 against the API's asset digest and the release's
/// SHA256SUMS file, Authenticode when the agent is signed (releases are unsigned until PhoneBox's SignPath
/// certificate is issued), safe extraction, then an atomic swap of the app folder.
/// </summary>
internal static class PhoneBoxInstaller
{
    private const long MaxZipBytes = 400L * 1024 * 1024;
    private const long MaxExtractedBytes = 1200L * 1024 * 1024;

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");
        return http;
    }

    private static bool GitHubHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>The asset suffix for this PC: win-arm64 on ARM64 Windows, else win-x64.</summary>
    public static string Rid => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    public static async Task<PhoneBoxRelease> GetLatestAsync(CancellationToken ct)
    {
        using var http = NewClient(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{PhoneBoxPaths.Repo}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, ct);
        if ((int)response.StatusCode == 403) throw new InvalidOperationException("GitHub's rate limit was reached. Try again in a few minutes.");
        response.EnsureSuccessStatusCode();
        var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) ?? throw new InvalidOperationException("Empty answer from GitHub.");

        string tag = root["tag_name"]?.GetValue<string>() ?? "";
        string version = tag.TrimStart('v', 'V');
        var assets = (root["assets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(a => new PhoneBoxAsset(
            a["name"]?.GetValue<string>() ?? "",
            a["browser_download_url"]?.GetValue<string>() ?? "",
            a["size"]?.GetValue<long>() ?? 0,
            a["digest"]?.GetValue<string>() is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d[7..].ToLowerInvariant() : null)).ToList();

        PhoneBoxAsset? Find(string name) => assets.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return new PhoneBoxRelease(version, tag, root["html_url"]?.GetValue<string>() ?? PhoneBoxPaths.RepoUrl + "/releases/latest",
            root["published_at"]?.GetValue<DateTime>() ?? DateTime.MinValue,
            Find($"PhoneBoxAgent-{version}-{Rid}.zip"),
            Find($"PhoneBox-{version}.apk"),
            Find($"SHA256SUMS-{version}.txt"),
            Find($"PhoneBox-{version}-win-x64-setup.exe"));
    }

    /// <summary>
    /// Downloads, verifies and installs <paramref name="release"/>. <paramref name="stopAgent"/> runs right before the
    /// app folder is swapped. Progress: (phase, 0..1).
    /// </summary>
    public static async Task<PhoneBoxInstallInfo> InstallAsync(PhoneBoxRelease release, Action<string, double> progress,
        Func<Task> stopAgent, CancellationToken ct)
    {
        var asset = release.Agent ?? throw new InvalidOperationException($"This release has no Windows agent for {Rid}.");
        PrepareRoot();
        Directory.CreateDirectory(PhoneBoxPaths.DownloadDir);
        string zipPath = Path.Combine(PhoneBoxPaths.DownloadDir, asset.Name);
        try
        {
            // 1. The checksum list, small, first: a release without any checksum is not installed.
            string? sumsHash = null;
            if (release.Sums != null)
            {
                progress("Reading checksums", 0);
                string sums = await DownloadTextAsync(release.Sums.Url, 64 * 1024, ct);
                sumsHash = ParseSums(sums, asset.Name);
            }
            if (asset.Sha256 == null && sumsHash == null) throw new InvalidOperationException("The release lists no SHA-256 checksum for the agent, so it was not installed.");
            if (asset.Sha256 != null && sumsHash != null && asset.Sha256 != sumsHash)
            {
                throw new InvalidOperationException("GitHub's checksum and the release's SHA256SUMS file disagree, so the agent was not installed.");
            }
            string expected = asset.Sha256 ?? sumsHash!;

            // 2. The zip, hashed while it downloads.
            string actual = await DownloadFileAsync(asset.Url, zipPath, MaxZipBytes, p => progress("Downloading", p), ct);
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The download does not match the release checksum, so it was not installed.");
            }

            // 3. Extract to staging (no path may leave it), find the exe, check its signature and runtime.
            progress("Extracting", 0);
            DeleteDirectory(PhoneBoxPaths.StagingDir);
            Directory.CreateDirectory(PhoneBoxPaths.StagingDir);
            ExtractSafely(zipPath, PhoneBoxPaths.StagingDir, ct);
            string stagingApp = LocateAppFolder(PhoneBoxPaths.StagingDir);

            progress("Verifying", 0.5);
            string stagedExe = Path.Combine(stagingApp, PhoneBoxPaths.ExeName);
            var state = PhoneBoxNative.CheckSignature(stagedExe, out string signer);
            if (state == PhoneBoxNative.SignatureState.Invalid)
            {
                throw new InvalidOperationException("The agent carries a signature Windows does not trust: " + signer);
            }
            string runtime = PhoneBoxRuntime.Describe(stagingApp, out string? runtimeProblem);
            var info = new PhoneBoxInstallInfo
            {
                Version = release.Version,
                Asset = asset.Name,
                ZipSha256 = actual,
                ExeSha256 = HashFile(stagedExe),
                Signed = state == PhoneBoxNative.SignatureState.Trusted,
                Signature = state == PhoneBoxNative.SignatureState.Trusted ? signer : "Not code-signed (checksum verified)",
                Runtime = runtimeProblem ?? runtime,
                InstalledAt = DateTime.Now
            };

            // 4. Swap: stop the agent, keep the old folder until the new one is in place.
            progress("Installing", 0.8);
            await stopAgent();
            DeleteDirectory(PhoneBoxPaths.OldDir);
            // The stopped agent's exe can stay mapped for a moment: retry the rename for up to 10 s.
            for (int attempt = 0; Directory.Exists(PhoneBoxPaths.AppDir); attempt++)
            {
                try
                {
                    Directory.Move(PhoneBoxPaths.AppDir, PhoneBoxPaths.OldDir);
                }
                catch (IOException) when (attempt < 20)
                {
                    await Task.Delay(500, ct);
                }
                catch (UnauthorizedAccessException) when (attempt < 20)
                {
                    await Task.Delay(500, ct);
                }
            }
            try
            {
                Directory.Move(stagingApp, PhoneBoxPaths.AppDir);
            }
            catch
            {
                if (Directory.Exists(PhoneBoxPaths.OldDir) && !Directory.Exists(PhoneBoxPaths.AppDir)) Directory.Move(PhoneBoxPaths.OldDir, PhoneBoxPaths.AppDir);
                throw;
            }
            info.Save();
            DeleteDirectory(PhoneBoxPaths.OldDir);
            DeleteDirectory(PhoneBoxPaths.StagingDir);
            progress("Done", 1);
            return info;
        }
        finally
        {
            try { File.Delete(zipPath); } catch { }
            try { File.Delete(zipPath + ".part"); } catch { }
            DeleteDirectory(PhoneBoxPaths.StagingDir);
            DeleteDirectory(PhoneBoxPaths.DownloadDir);
        }
    }

    /// <summary>Removes the program (PhoneBox's own settings in %APPDATA%\PhoneBox are kept).</summary>
    public static async Task UninstallAsync()
    {
        try { File.Delete(PhoneBoxPaths.InstallInfoPath); } catch { }
        // Windows can keep a just-ended process's exe mapped (and an antivirus may be scanning it) for a moment.
        for (int attempt = 0; attempt < 20 && Directory.Exists(PhoneBoxPaths.AppDir); attempt++)
        {
            DeleteDirectory(PhoneBoxPaths.AppDir);
            if (Directory.Exists(PhoneBoxPaths.AppDir)) await Task.Delay(500);
        }
        DeleteDirectory(PhoneBoxPaths.OldDir);
        DeleteDirectory(PhoneBoxPaths.StagingDir);
        DeleteDirectory(PhoneBoxPaths.DownloadDir);
        if (Directory.Exists(PhoneBoxPaths.AppDir))
        {
            throw new IOException("Some PhoneBox files are still in use and were not removed: " + PhoneBoxPaths.AppDir);
        }
    }

    public static string HashFile(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }

    /// <summary>"&lt;sha256&gt;  &lt;name&gt;" lines (sha256sum format).</summary>
    internal static string? ParseSums(string text, string name)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            int space = line.IndexOf(' ');
            if (space != 64) continue;
            if (line[space..].Trim().TrimStart('*').Equals(name, StringComparison.OrdinalIgnoreCase)) return line[..64].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// When MultiKey runs elevated the program folder is limited to Administrators and SYSTEM (users read and run):
    /// a standard-user process then can't swap a file MultiKey later starts. The exe hash is checked before each start too.
    /// </summary>
    private static void PrepareRoot()
    {
        Directory.CreateDirectory(PhoneBoxPaths.Root);
        if (!ModuleHost.Elevated || ModuleHost.IsTestInstance) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(PhoneBoxPaths.Root).SetAccessControl(security);
        }
        catch
        {
            // The hash check before every start still protects the exe.
        }
    }

    private static async Task<string> DownloadTextAsync(string url, int maxBytes, CancellationToken ct)
    {
        using var http = NewClient(TimeSpan.FromSeconds(30));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        CheckHost(response);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > maxBytes) throw new InvalidOperationException("The checksum file is unexpectedly large.");
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static void CheckHost(HttpResponseMessage response)
    {
        var uri = response.RequestMessage?.RequestUri;
        if (uri?.Scheme != Uri.UriSchemeHttps || !GitHubHost(uri.Host))
        {
            throw new InvalidOperationException("Unexpected download host: " + uri?.Host);
        }
    }

    /// <summary>Downloads to <paramref name="destination"/> and returns the lowercase SHA-256 of what was written.</summary>
    private static async Task<string> DownloadFileAsync(string url, string destination, long maxBytes, Action<double> progress, CancellationToken ct)
    {
        string part = destination + ".part";
        try { File.Delete(part); } catch { }
        using var http = NewClient(TimeSpan.FromMinutes(20));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        CheckHost(response);
        long? total = response.Content.Headers.ContentLength;
        if (total > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
        {
            var buffer = new byte[1 << 16];
            long done = 0;
            var last = DateTime.MinValue;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                hash.AppendData(buffer, 0, read);
                done += read;
                if (done > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(250))
                {
                    last = DateTime.UtcNow;
                    progress(total > 0 ? Math.Min(1, done / (double)total) : 0);
                }
            }
        }
        File.Move(part, destination, overwrite: true);
        progress(1);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void ExtractSafely(string zipPath, string targetDir, CancellationToken ct)
    {
        string root = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long total = 0;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The zip contains a path outside its folder.");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(full);
                continue;
            }
            total += entry.Length;
            if (total > MaxExtractedBytes) throw new InvalidOperationException("The zip unpacks to an unexpectedly large size.");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: false);
        }
    }

    /// <summary>The folder holding PhoneBoxAgent.exe: the staging root, or its single top-level folder.</summary>
    private static string LocateAppFolder(string staging)
    {
        if (File.Exists(Path.Combine(staging, PhoneBoxPaths.ExeName))) return staging;
        var dirs = Directory.GetDirectories(staging);
        if (dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], PhoneBoxPaths.ExeName))) return dirs[0];
        throw new InvalidOperationException("The zip has no " + PhoneBoxPaths.ExeName + ".");
    }

    internal static void DeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}

/// <summary>Whether the agent brings its own .NET (release zips are self-contained) or needs one installed.</summary>
internal static class PhoneBoxRuntime
{
    public const string DownloadUrl = "https://dotnet.microsoft.com/download/dotnet/10.0";

    /// <summary>
    /// Self-contained when the folder has no PhoneBoxAgent.runtimeconfig.json (single-file publish) or one with
    /// "includedFrameworks". Otherwise lists each framework it needs and whether a matching major version is installed;
    /// <paramref name="problem"/> is set when one is missing.
    /// </summary>
    public static string Describe(string appDir, out string? problem)
    {
        problem = null;
        string config = Path.Combine(appDir, "PhoneBoxAgent.runtimeconfig.json");
        if (!File.Exists(config)) return "Self-contained (includes .NET)";
        try
        {
            var options = JsonNode.Parse(File.ReadAllText(config))?["runtimeOptions"];
            if (options?["includedFrameworks"] != null) return "Self-contained (includes .NET)";
            var frameworks = new List<(string Name, string Version)>();
            if (options?["framework"] is JsonObject single) frameworks.Add((single["name"]?.GetValue<string>() ?? "", single["version"]?.GetValue<string>() ?? ""));
            if (options?["frameworks"] is JsonArray many)
            {
                frameworks.AddRange(many.OfType<JsonObject>().Select(f => (f["name"]?.GetValue<string>() ?? "", f["version"]?.GetValue<string>() ?? "")));
            }
            var missing = frameworks.Where(f => !Installed(f.Name, f.Version)).ToList();
            string needs = string.Join(", ", frameworks.Select(f => $"{f.Name} {f.Version}"));
            if (missing.Count > 0)
            {
                problem = $"Needs {string.Join(", ", missing.Select(f => $"{f.Name} {f.Version}"))}, which is not installed. Get it from {DownloadUrl}";
            }
            return "Uses the installed .NET: " + needs;
        }
        catch
        {
            return "Unknown runtime";
        }
    }

    private static bool Installed(string name, string version)
    {
        if (string.IsNullOrEmpty(name)) return true;
        string major = version.Split('.')[0];
        foreach (var root in new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", name),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet", "shared", name)
        })
        {
            try
            {
                // The default roll-forward policy (Minor) accepts any version with the same major number.
                if (Directory.Exists(root) && Directory.GetDirectories(root).Any(d => Path.GetFileName(d).Split('.')[0] == major)) return true;
            }
            catch
            {
                // Try the next location.
            }
        }
        return false;
    }
}
