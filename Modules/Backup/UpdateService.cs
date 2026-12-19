using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>An update problem with a message meant for the user.</summary>
internal sealed class UpdateException : Exception
{
    public UpdateException(string code, string message) : base(message) => Code = code;

    /// <summary>"network", "bad-manifest", "bad-host", "bad-hash", "bad-signature", "cancelled" or "failed".</summary>
    public string Code { get; }
}

/// <summary>latest.json of a release (written by installer\manifest.ps1).</summary>
internal sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string File { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Notes { get; set; } = "";
}

internal enum SignatureState { Unsigned, Valid, Invalid }

internal sealed record SignatureResult(SignatureState State, string Signer, string Detail);

/// <summary>
/// A downloaded setup whose SHA-256 matched latest.json. It keeps the file open so that no other
/// program can replace it between the check and the start. Dispose it only when the setup is no longer needed.
/// </summary>
internal sealed class VerifiedSetup : IDisposable
{
    private readonly FileStream _hold;

    internal VerifiedSetup(string path, FileStream hold, UpdateManifest manifest, SignatureResult signature)
    {
        Path = path;
        _hold = hold;
        Manifest = manifest;
        Signature = signature;
    }

    public string Path { get; }
    public UpdateManifest Manifest { get; }
    public SignatureResult Signature { get; }

    public void Dispose() => _hold.Dispose();
}

/// <summary>
/// The in-app side of the existing update pipeline: it reads latest.json from the newest GitHub release,
/// downloads the same setup program that MultiKeyDashboard-Updater.exe would, checks it, and runs it with
/// the same switches. The setup does the update itself: it keeps the user's options, backs up the data
/// folder and opens the app again.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    public const string Repo = "Taha-Imhamed/solid-potato";
    public const string RepoUrl = "https://github.com/" + Repo;
    public const string DefaultManifestUrl = RepoUrl + "/releases/latest/download/latest.json";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string SetupArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART";

    private const int MaxRedirects = 6;
    private const long MaxManifestBytes = 64 * 1024;
    private const long MaxSetupBytes = 1024L * 1024 * 1024;
    private static readonly Regex SetupName = new(@"^MultiKeyDashboard-Setup-[0-9A-Za-z.\-]{1,40}\.exe$", RegexOptions.CultureInvariant);
    private static readonly Regex VersionText = new(@"^\d+(\.\d+){1,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Text = new("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly Uri _manifestUri;
    private readonly bool _testServer;
    private readonly string _downloadFolder;

    /// <param name="manifestUrl">Where latest.json is.</param>
    /// <param name="testServer">
    /// True only for a test copy pointed at a local test server: plain http on this PC is then allowed.
    /// Everywhere else only https from GitHub's hosts is accepted.
    /// </param>
    /// <param name="downloadFolder">Temporary folder for the setup program.</param>
    public UpdateService(string manifestUrl, bool testServer, string downloadFolder)
    {
        _manifestUri = new Uri(manifestUrl);
        _testServer = testServer;
        _downloadFolder = downloadFolder;
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard-Updater");
    }

    public string ManifestUrl => _manifestUri.ToString();

    /// <summary>GitHub's own hosts over https. A test copy with a local test server may also use this PC over http.</summary>
    public bool IsAllowedHost(Uri uri)
    {
        if (_testServer && uri.IsLoopback && uri.Scheme is "http" or "https") return true;
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        string host = uri.Host.ToLowerInvariant();
        return host == "github.com" || host.EndsWith(".github.com", StringComparison.Ordinal) || host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    /// <summary>Negative when <paramref name="a"/> is older than <paramref name="b"/>, 0 when equal (same rule as Updater.iss).</summary>
    public static int CompareVersions(string a, string b)
    {
        int[] x = Parts(a);
        int[] y = Parts(b);
        for (int i = 0; i < 4; i++)
        {
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        }
        return 0;
    }

    private static int[] Parts(string version)
    {
        int[] parts = new int[4];
        string[] text = (version ?? "").Trim().TrimStart('v', 'V').Split('.');
        for (int i = 0; i < 4 && i < text.Length; i++)
        {
            string digits = new(text[i].TakeWhile(char.IsDigit).ToArray());
            _ = int.TryParse(digits, out parts[i]);
        }
        return parts;
    }

    /// <summary>Downloads and checks latest.json.</summary>
    public async Task<UpdateManifest> FetchManifestAsync(CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        byte[] bytes;
        try
        {
            using HttpResponseMessage response = await GetAsync(_manifestUri, timeout.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength > MaxManifestBytes) throw new UpdateException("bad-manifest", "The update information is not valid.");
            bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UpdateException("network", "Checking for updates took too long. Check your internet connection and try again.");
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException("network", "Could not check for updates: " + ex.Message);
        }
        if (bytes.Length > MaxManifestBytes) throw new UpdateException("bad-manifest", "The update information is not valid.");

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(bytes, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            manifest = null;
        }
        if (manifest == null || !VersionText.IsMatch(manifest.Version ?? "") || !Sha256Text.IsMatch(manifest.Sha256 ?? "")
            || !SetupName.IsMatch(manifest.File ?? "") || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out Uri? setupUri))
        {
            throw new UpdateException("bad-manifest", "The update information from GitHub is incomplete. Please try again later.");
        }
        if (!IsAllowedSetupUrl(setupUri))
        {
            throw new UpdateException("bad-host", "The update points to a download that is not on MultiKey Dashboard's GitHub page. It was refused.");
        }

        manifest.Sha256 = manifest.Sha256!.ToLowerInvariant();
        // The notes link is opened in the browser: only the project's own GitHub pages are accepted.
        if (!(manifest.Notes ?? "").StartsWith(RepoUrl + "/", StringComparison.OrdinalIgnoreCase)) manifest.Notes = NotesUrl(manifest.Version!);
        return manifest;
    }

    public static string NotesUrl(string version) => $"{RepoUrl}/releases/tag/v{version}";

    private bool IsAllowedSetupUrl(Uri uri)
    {
        if (!IsAllowedHost(uri)) return false;
        if (_testServer && uri.IsLoopback) return true;
        return uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>GET that follows redirects itself, so that every hop stays on an allowed host.</summary>
    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancel)
    {
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedHost(uri)) throw new UpdateException("bad-host", $"The download was sent to a site that is not GitHub ({uri.Host}). It was refused.");
            HttpResponseMessage response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location != null)
            {
                Uri next = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(uri, response.Headers.Location);
                response.Dispose();
                uri = next;
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new UpdateException("network", status == 404
                    ? "No update information was found on GitHub (404). There may be no release yet."
                    : $"GitHub answered with an error ({status}). Please try again later.");
            }
            return response;
        }
        throw new UpdateException("network", "The download was redirected too many times.");
    }

    /// <summary>
    /// Downloads the setup, checks its SHA-256 against latest.json and its Authenticode signature.
    /// A wrong hash or a broken signature deletes the file and throws; an unsigned setup is accepted on its hash.
    /// </summary>
    public async Task<VerifiedSetup> DownloadAsync(UpdateManifest manifest, Action<long, long>? progress, CancellationToken cancel)
    {
        if (!SetupName.IsMatch(manifest.File) || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out Uri? uri) || !IsAllowedSetupUrl(uri))
        {
            throw new UpdateException("bad-host", "The update points to a download that is not on MultiKey Dashboard's GitHub page. It was refused.");
        }

        Directory.CreateDirectory(_downloadFolder);
        string target = Path.Combine(_downloadFolder, manifest.File);
        string part = target + ".part";
        try
        {
            using (HttpResponseMessage response = await GetAsync(uri, cancel).ConfigureAwait(false))
            {
                long total = response.Content.Headers.ContentLength ?? 0;
                if (total > MaxSetupBytes) throw new UpdateException("failed", "The download is larger than a setup program can be. It was refused.");
                await using Stream input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                byte[] buffer = new byte[81920];
                long done = 0;
                long lastReport = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > MaxSetupBytes) throw new UpdateException("failed", "The download is larger than a setup program can be. It was refused.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    if (done - lastReport >= 256 * 1024)
                    {
                        lastReport = done;
                        progress?.Invoke(done, total);
                    }
                }
                await output.FlushAsync(cancel).ConfigureAwait(false);
                progress?.Invoke(done, total);
            }
            File.Move(part, target, overwrite: true);
        }
        catch (HttpRequestException ex)
        {
            BackupArchive.TryDelete(part);
            throw new UpdateException("network", "The download failed: " + ex.Message + " Nothing was changed.");
        }
        catch (IOException ex)
        {
            BackupArchive.TryDelete(part);
            throw new UpdateException("failed", "The download could not be saved: " + ex.Message + " Nothing was changed.");
        }
        catch
        {
            BackupArchive.TryDelete(part);
            throw;
        }

        return Verify(target, manifest);
    }

    /// <summary>Checks a setup file on disk and keeps it open (others may read it, not change it).</summary>
    public static VerifiedSetup Verify(string path, UpdateManifest manifest)
    {
        FileStream hold;
        try
        {
            hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException("failed", "The downloaded setup could not be opened: " + ex.Message);
        }

        try
        {
            string actual = BackupArchive.Hex(SHA256.HashData(hold));
            if (!actual.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new UpdateException("bad-hash",
                    "The download does not match the checksum published with the release, so it was deleted and not installed. Try again later; if it keeps happening, download the setup from the GitHub releases page.");
            }

            SignatureResult signature = CheckSignature(path);
            if (signature.State == SignatureState.Invalid)
            {
                throw new UpdateException("bad-signature",
                    "The setup's digital signature is not valid (" + signature.Detail + "), so it was deleted and not installed.");
            }
            return new VerifiedSetup(path, hold, manifest, signature);
        }
        catch
        {
            hold.Dispose();
            BackupArchive.TryDelete(path);
            throw;
        }
    }

    /// <summary>
    /// Starts the checked setup with the updater's switches. An elevated app starts it directly; otherwise
    /// the shell starts it so that Windows asks for administrator permission.
    /// </summary>
    public static void Launch(VerifiedSetup setup, bool elevated)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = setup.Path,
                Arguments = SetupArguments,
                WorkingDirectory = System.IO.Path.GetDirectoryName(setup.Path) ?? "",
                UseShellExecute = !elevated
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new UpdateException("cancelled", "The update was cancelled at the Windows permission prompt. Nothing was changed.");
        }
        catch (Win32Exception ex)
        {
            throw new UpdateException("failed", "The update could not start: " + ex.Message + " Nothing was changed.");
        }
    }

    public void Dispose() => _http.Dispose();

    // ----- Authenticode -----

    private const uint TrustNoSignature = 0x800B0100;
    private const uint TrustSubjectFormUnknown = 0x800B0003;
    private const uint TrustProviderUnknown = 0x800B0001;
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>
    /// Verifies the Authenticode signature with Windows (WinVerifyTrust). No signature is "Unsigned";
    /// a signature that does not match the file, or whose certificate is not trusted, is "Invalid".
    /// </summary>
    public static SignatureResult CheckSignature(string path)
    {
        uint code;
        IntPtr filePointer = IntPtr.Zero;
        IntPtr dataPointer = IntPtr.Zero;
        IntPtr pathPointer = IntPtr.Zero;
        try
        {
            pathPointer = Marshal.StringToCoTaskMemUni(path);
            var fileInfo = new WinTrustFileInfo
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = pathPointer
            };
            filePointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, filePointer, false);

            var data = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2,              // WTD_UI_NONE
                RevocationChecks = 0,      // WTD_REVOKE_NONE: no network wait
                UnionChoice = 1,           // WTD_CHOICE_FILE
                FileInfo = filePointer,
                StateAction = 1,           // WTD_STATEACTION_VERIFY
                ProviderFlags = 0x1000     // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            dataPointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustData>());
            Marshal.StructureToPtr(data, dataPointer, false);

            Guid action = ActionGenericVerifyV2;
            code = WinVerifyTrust(new IntPtr(-1), ref action, dataPointer);

            // Release the state Windows allocated for the check.
            data = Marshal.PtrToStructure<WinTrustData>(dataPointer);
            data.StateAction = 2;          // WTD_STATEACTION_CLOSE
            Marshal.StructureToPtr(data, dataPointer, false);
            _ = WinVerifyTrust(new IntPtr(-1), ref action, dataPointer);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or OutOfMemoryException)
        {
            return new SignatureResult(SignatureState.Invalid, "", "Windows could not check the signature: " + ex.Message);
        }
        finally
        {
            if (dataPointer != IntPtr.Zero) Marshal.FreeCoTaskMem(dataPointer);
            if (filePointer != IntPtr.Zero) Marshal.FreeCoTaskMem(filePointer);
            if (pathPointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pathPointer);
        }

        if (code is TrustNoSignature or TrustSubjectFormUnknown or TrustProviderUnknown)
        {
            return new SignatureResult(SignatureState.Unsigned, "", "not signed");
        }
        if (code != 0)
        {
            return new SignatureResult(SignatureState.Invalid, "", new Win32Exception(unchecked((int)code)).Message.Trim());
        }

        string signer = "";
        try
        {
            using X509Certificate certificate = X509Certificate.CreateFromSignedFile(path);
            signer = new X509Certificate2(certificate).GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (CryptographicException)
        {
        }
        return new SignatureResult(SignatureState.Valid, signer, "signed");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern uint WinVerifyTrust(IntPtr window, ref Guid action, IntPtr data);
}
