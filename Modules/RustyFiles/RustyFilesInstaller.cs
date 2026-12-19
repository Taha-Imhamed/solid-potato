using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>A GitHub release of RustyFiles and the portable zip for this PC.</summary>
internal sealed record RustyRelease(string Tag, string Version, bool Prerelease, DateTime? Published, string HtmlUrl,
    string AssetName, long Size, string Sha256, string DownloadUrl);

/// <summary>
/// Install, update and uninstall of the managed copy from upstream's GitHub releases.
///
/// Verification: the portable zip's SHA-256 must equal the <c>digest</c> GitHub computed for the release asset (the API's
/// <c>sha256:...</c> field; a release asset without one is refused). After unpacking, every .exe/.dll is checked with
/// WinVerifyTrust: a file with a valid Authenticode signature shows its signer, an unsigned file is accepted on the strength of
/// the digest (upstream is not signed yet: README, "waiting for a code-signing certificate from SignPath Foundation"), and a file
/// that carries a signature Windows rejects (tampered) stops the install.
/// </summary>
internal static class RustyFilesInstaller
{
    private const string Api = "https://api.github.com/repos/" + RustyFilesApp.Repo;
    private const long MaxZipBytes = 400L * 1024 * 1024;

    public static HttpClient NewHttp(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    /// <summary>GitHub's download hosts (release assets redirect to *.githubusercontent.com).</summary>
    public static bool AllowedHost(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("codeload.github.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    public static string PortableAssetName =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "rustyfiles-win-arm64-Portable.zip" : "rustyfiles-win-Portable.zip";

    /// <summary>The newest release (stable only unless <paramref name="includeBeta"/>) that has the portable zip for this PC.</summary>
    public static async Task<RustyRelease> GetLatestAsync(bool includeBeta, CancellationToken ct)
    {
        using var http = NewHttp(TimeSpan.FromSeconds(20));
        string json = await http.GetStringAsync(Api + "/releases?per_page=15", ct);
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.GetProperty("draft").GetBoolean()) continue;
            bool pre = rel.GetProperty("prerelease").GetBoolean();
            if (pre && !includeBeta) continue;
            string tag = rel.GetProperty("tag_name").GetString() ?? "";
            foreach (var asset in rel.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(asset.GetProperty("name").GetString(), PortableAssetName, StringComparison.Ordinal)) continue;
                string digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                string sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : "";
                DateTime? published = rel.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String && p.TryGetDateTime(out var dt) ? dt : null;
                return new RustyRelease(tag, tag.TrimStart('v'), pre, published, rel.GetProperty("html_url").GetString() ?? RustyFilesApp.RepoUrl + "/releases",
                    PortableAssetName, asset.GetProperty("size").GetInt64(), sha, asset.GetProperty("browser_download_url").GetString() ?? "");
            }
        }
        throw new InvalidOperationException("No release with a Windows portable build was found.");
    }

    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="destination"/> over HTTPS from a GitHub host, capped at
    /// <paramref name="maxBytes"/>, and returns the SHA-256 (lowercase hex) of what was written.
    /// </summary>
    public static async Task<string> DownloadAsync(string url, string destination, long maxBytes, Action<double> progress, CancellationToken ct)
    {
        using var http = NewHttp(TimeSpan.FromMinutes(30));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var final = response.RequestMessage?.RequestUri;
        if (final?.Scheme != Uri.UriSchemeHttps || !AllowedHost(final.Host))
        {
            throw new InvalidOperationException("Unexpected download host: " + final?.Host);
        }
        long? total = response.Content.Headers.ContentLength;
        if (total > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            long done = 0;
            var last = DateTime.MinValue;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                hash.AppendData(buffer, 0, read);
                done += read;
                if (done > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(200))
                {
                    last = DateTime.UtcNow;
                    progress(total > 0 ? Math.Min(1, done / (double)total) : 0);
                }
            }
        }
        progress(1);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Unpacks a zip into an empty folder (.NET refuses entries that would land outside it).</summary>
    public static void Extract(string zip, string folder)
    {
        RustyFilesApp.GuardNoLinks(folder);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        ZipFile.ExtractToDirectory(zip, folder, overwriteFiles: false);
    }

    /// <summary>Result of the signature pass over an unpacked copy.</summary>
    internal sealed record SignatureReport(string Summary, string Signer, int Signed, int Unsigned);

    /// <summary>Checks every program file in <paramref name="folder"/>. Throws when a signature is present but invalid.</summary>
    public static SignatureReport CheckSignatures(string folder)
    {
        int signed = 0, unsigned = 0;
        string signer = "";
        foreach (string file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            var (state, who, error) = Authenticode.Check(file);
            switch (state)
            {
                case Authenticode.State.Valid:
                    signed++;
                    if (signer.Length == 0) signer = who;
                    break;
                case Authenticode.State.NotSigned:
                    unsigned++;
                    break;
                default:
                    throw new InvalidOperationException($"{Path.GetFileName(file)} has a signature Windows rejects ({error}). Not installed.");
            }
        }
        string summary = signed > 0 && unsigned == 0 ? "Signed by " + signer
            : signed > 0 ? $"{signed} signed, {unsigned} unsigned file(s); checked by SHA-256"
            : "Not code-signed by upstream yet; verified by SHA-256";
        return new SignatureReport(summary, signer, signed, unsigned);
    }

    /// <summary>
    /// Replaces the managed copy with the unpacked one in <paramref name="staged"/>, keeping <c>data\</c> (RustyFiles' settings,
    /// history, themes and add-ons). RustyFiles must not be running.
    /// </summary>
    public static void SwapIn(string staged)
    {
        string root = RustyFilesApp.InstallDir;
        RustyFilesApp.GuardNoLinks(root, staged);
        Directory.CreateDirectory(root);
        foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToList())
        {
            string name = Path.GetFileName(entry);
            if (name.Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
            DeleteWithRetry(entry);
        }
        foreach (string entry in Directory.EnumerateFileSystemEntries(staged))
        {
            string to = Path.Combine(root, Path.GetFileName(entry));
            if (Directory.Exists(entry)) Directory.Move(entry, to);
            else File.Move(entry, to, overwrite: true);
        }
        try { Directory.Delete(staged, recursive: true); } catch { }
    }

    /// <summary>Removes the managed copy; <c>data\</c> too unless <paramref name="keepData"/>.</summary>
    public static void Uninstall(bool keepData)
    {
        string root = RustyFilesApp.InstallDir;
        if (!Directory.Exists(root)) return;
        RustyFilesApp.GuardNoLinks(root);
        foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToList())
        {
            if (keepData && Path.GetFileName(entry).Equals("data", StringComparison.OrdinalIgnoreCase)) continue;
            DeleteWithRetry(entry);
        }
        if (!keepData) DeleteWithRetry(root);
    }

    /// <summary>Deletes a file or folder, retrying briefly: a program that just exited can hold its file for a moment.</summary>
    private static void DeleteWithRetry(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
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
    /// Windows registrations that RustyFiles itself can make (its Settings: default file manager, Open/Save dialogs, start with
    /// Windows) and that point into <paramref name="dir"/>. Deleting the files under them would leave Windows unable to open
    /// folders or dialogs (upstream README, "No folder opens any more"), so uninstall refuses while any is found. Read-only.
    /// </summary>
    public static List<string> RegistrationsInto(string dir)
    {
        var found = new List<string>();
        string needle = Path.GetFullPath(dir).TrimEnd('\\');
        bool Points(object? value) => value is string v && v.Contains(needle, StringComparison.OrdinalIgnoreCase);
        try
        {
            using var classes = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes");
            if (classes != null)
            {
                foreach (string cls in new[] { "Folder", "Directory", "Drive" })
                {
                    using var shell = classes.OpenSubKey(cls + @"\shell");
                    if (shell == null) continue;
                    foreach (string verb in shell.GetSubKeyNames())
                    {
                        using var cmd = shell.OpenSubKey(verb + @"\command");
                        if (Points(cmd?.GetValue(null))) { found.Add("RustyFiles is the default file manager"); break; }
                    }
                }
                foreach (string clsid in new[] { "{DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7}", "{C0B4E2F3-BA21-4773-8DBA-335EC946EB8B}" })
                {
                    using var server = classes.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
                    if (Points(server?.GetValue(null))) { found.Add("RustyFiles' Open/Save dialogs are turned on"); break; }
                }
            }
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (run != null && run.GetValueNames().Any(n => Points(run.GetValue(n)))) found.Add("RustyFiles starts with Windows");
        }
        catch
        {
            // Unreadable keys: nothing to report.
        }
        return found.Distinct().ToList();
    }

    /// <summary>The Velopack portable layout we expect from upstream's zip.</summary>
    public static void CheckLayout(string staged)
    {
        string sq = Path.Combine(staged, "current", "sq.version");
        if (!File.Exists(Path.Combine(staged, ".portable")) || !File.Exists(Path.Combine(staged, "current", "rustyfiles.exe")) || !File.Exists(sq))
        {
            throw new InvalidOperationException("The download does not look like RustyFiles' portable build.");
        }
        if (!Regex.IsMatch(File.ReadAllText(sq), @"<id>\s*rustyfiles\s*</id>", RegexOptions.IgnoreCase))
        {
            throw new InvalidOperationException("The package is not RustyFiles.");
        }
    }
}

/// <summary>WinVerifyTrust (Authenticode) for one file.</summary>
internal static class Authenticode
{
    public enum State { Valid, NotSigned, Invalid }

    public static (State state, string signer, string error) Check(string path)
    {
        int trust = WinVerify(path, WTD_REVOKE_WHOLECHAIN);
        if (trust is CERT_E_REVOCATION_FAILURE or CRYPT_E_REVOCATION_OFFLINE or CRYPT_E_NO_REVOCATION_CHECK)
        {
            trust = WinVerify(path, WTD_REVOKE_NONE);
        }
        if (trust == TRUST_E_NOSIGNATURE || trust == TRUST_E_SUBJECT_FORM_UNKNOWN || trust == TRUST_E_PROVIDER_UNKNOWN)
        {
            return (State.NotSigned, "", "");
        }
        if (trust != 0) return (State.Invalid, "", $"0x{trust:X8}");
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return (State.Valid, cert.GetNameInfo(X509NameType.SimpleName, false), "");
        }
        catch (Exception ex)
        {
            return (State.Invalid, "", ex.Message);
        }
    }

    private static int WinVerify(string path, uint revocation)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path,
        };
        IntPtr filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = revocation,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = filePtr,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_SAFER_FLAG | (revocation == WTD_REVOKE_NONE ? 0u : WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT)
            };
            var action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
            int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return result;
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(filePtr);
            Marshal.FreeHGlobal(filePtr);
        }
    }

    private static Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_REVOKE_WHOLECHAIN = 1;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_SAFER_FLAG = 0x100;
    private const uint WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT = 0x80;
    private const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);
    private const int TRUST_E_SUBJECT_FORM_UNKNOWN = unchecked((int)0x800B0003);
    private const int TRUST_E_PROVIDER_UNKNOWN = unchecked((int)0x800B0001);
    private const int CERT_E_REVOCATION_FAILURE = unchecked((int)0x800B010E);
    private const int CRYPT_E_REVOCATION_OFFLINE = unchecked((int)0x80092013);
    private const int CRYPT_E_NO_REVOCATION_CHECK = unchecked((int)0x80092012);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
