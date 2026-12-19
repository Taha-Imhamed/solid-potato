using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>What both "access from anywhere" providers (cloudflared, devtunnel) offer the module.</summary>
internal interface IRemoteTunnel : IDisposable
{
    /// <summary>off, downloading, verifying, checking, signedout, preparing, starting, connecting, running, restarting, error.</summary>
    string State { get; }
    double Progress { get; }
    /// <summary>Public https base URL ("" until known).</summary>
    string Url { get; }
    string Error { get; }
    string Signer { get; }
    string Version { get; }
    bool Downloaded { get; }
    string ExePath { get; }
    DateTime? UrlSince { get; }
    bool Active { get; }
    event Action? Changed;
    void Start(int port, bool allowDownload);
    void Stop();
}

/// <summary>Who must have signed a downloaded tunnel tool.</summary>
internal sealed record TunnelPublisher(string Name, string[] Organizations)
{
    public static readonly TunnelPublisher Cloudflare = new("Cloudflare", new[] { "Cloudflare, Inc.", "Cloudflare Inc" });
    public static readonly TunnelPublisher Microsoft = new("Microsoft", new[] { "Microsoft Corporation" });
}

/// <summary>
/// Shared plumbing for the tunnel tools: the protected tools folder, a size-capped download that is
/// signature-checked before it is moved into place, the Authenticode check (WinVerifyTrust plus the
/// expected signer), and starting a tool hidden with the file held open from the check until it runs.
/// </summary>
internal static class TunnelTools
{
    /// <summary>
    /// When elevated, the tools folder is limited to Administrators and SYSTEM (others read and run only), so a
    /// standard-user process can't swap a file the elevated app later starts.
    /// </summary>
    public static void PrepareToolsDirectory(string toolsDir)
    {
        Directory.CreateDirectory(toolsDir);
        if (!ModuleHost.Elevated) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(toolsDir).SetAccessControl(security);
        }
        catch
        {
            // The signature check before every start still protects the file.
        }
    }

    /// <summary>
    /// Downloads <paramref name="url"/> to <paramref name="destination"/>: the final host must pass
    /// <paramref name="hostAllowed"/>, the size is capped, and the file only replaces the destination
    /// after it passed the signature check. Returns the signer subject.
    /// </summary>
    public static async Task<string> DownloadAsync(string url, Func<string, bool> hostAllowed, string destination, long maxBytes,
        TunnelPublisher publisher, string toolName, Action<double> progress, Action verifying, CancellationToken ct)
    {
        PrepareToolsDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + ".download";
        try { File.Delete(temp); } catch { }

        using var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/1.0");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        string host = response.RequestMessage?.RequestUri?.Host ?? "";
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps || !hostAllowed(host))
        {
            throw new InvalidOperationException("Unexpected download host: " + host);
        }
        long? total = response.Content.Headers.ContentLength;
        if (total > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");

        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long done = 0;
                var lastReport = DateTime.MinValue;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if (done > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                    if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
                    {
                        lastReport = DateTime.UtcNow;
                        progress(total > 0 ? Math.Min(1, done / (double)total) : 0);
                    }
                }
            }

            verifying();
            string? error;
            string signer;
            using (new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                error = VerifySignature(temp, publisher, out signer);
            }
            if (error != null) throw new InvalidOperationException($"The downloaded {toolName} failed the signature check: {error}");
            File.Move(temp, destination, overwrite: true);
            return signer;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    /// <summary>
    /// Verifies the signature and starts the tool hidden while the file is held open (others may read,
    /// nobody may write, rename or delete) until Windows has mapped the image, so the checked file is the
    /// one that runs. Output lines go to <paramref name="onLine"/> once the caller calls BeginRead.
    /// Throws <see cref="TunnelSignatureException"/> when the check fails.
    /// </summary>
    public static Process StartVerified(string exePath, TunnelPublisher publisher, IEnumerable<string> args, Action<string?> onLine,
        out string signer, out string version, Action<string?>? onErrorLine = null)
    {
        using var hold = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        string? error = VerifySignature(exePath, publisher, out signer);
        if (error != null) throw new TunnelSignatureException(error);
        var fileVersion = FileVersionInfo.GetVersionInfo(exePath);
        version = (fileVersion.ProductVersion ?? fileVersion.FileVersion ?? "").Trim();
        int plus = version.IndexOf('+');
        if (plus > 0) version = version[..plus];

        var info = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string a in args) info.ArgumentList.Add(a);
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var onError = onErrorLine ?? onLine;
        process.ErrorDataReceived += (_, e) => onError(e.Data);
        process.OutputDataReceived += (_, e) => onLine(e.Data);
        process.Start();
        return process;
    }

    // ---------- Signature ----------

    /// <summary>
    /// Authenticode check: WinVerifyTrust must accept the file and the signing certificate must belong
    /// to <paramref name="publisher"/>. Returns an error or null; <paramref name="signer"/> gets the signer subject.
    /// </summary>
    public static string? VerifySignature(string path, TunnelPublisher publisher, out string signer)
    {
        signer = "";
        int trust = WinVerify(path, WTD_REVOKE_WHOLECHAIN);
        // Revocation servers unreachable: accept the chain without the online revocation check.
        if (trust is CERT_E_REVOCATION_FAILURE or CRYPT_E_REVOCATION_OFFLINE or CRYPT_E_NO_REVOCATION_CHECK)
        {
            trust = WinVerify(path, WTD_REVOKE_NONE);
        }
        if (trust != 0) return $"Windows does not trust the signature (0x{trust:X8}).";

        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            signer = cert.Subject;
            string simple = cert.GetNameInfo(X509NameType.SimpleName, false);
            bool ok = publisher.Organizations.Any(o =>
                Regex.IsMatch(cert.Subject, @"(^|,\s*)O=""?" + Regex.Escape(o) + @"""?(\s*,|$)") || simple.Equals(o, StringComparison.Ordinal));
            return ok ? null : $"It is signed by \"{cert.Subject}\", not {publisher.Name}.";
        }
        catch (Exception ex)
        {
            return "No signer certificate: " + ex.Message;
        }
    }

    private static int WinVerify(string path, uint revocation)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path,
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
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

internal sealed class TunnelSignatureException : Exception
{
    public TunnelSignatureException(string message) : base(message) { }
}

/// <summary>A kill-on-close Job Object: every tool process added to it dies with the app.</summary>
internal sealed class TunnelJob : IDisposable
{
    private readonly object _lock = new();
    private SafeFileHandle? _job;

    /// <summary>Adds the process. Returns an error message or null (Process.Kill on stop still applies).</summary>
    public string? Add(Process process)
    {
        lock (_lock)
        {
            try
            {
                if (_job == null || _job.IsInvalid)
                {
                    var job = CreateJobObject(IntPtr.Zero, null);
                    if (job.IsInvalid) return "CreateJobObject failed.";
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                    IntPtr ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(info, ptr, false);
                        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                        {
                            job.Dispose();
                            return "SetInformationJobObject failed.";
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                    _job = job;
                }
                if (!AssignProcessToJobObject(_job, process.Handle))
                {
                    return new Win32Exception(Marshal.GetLastWin32Error()).Message;
                }
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _job?.Dispose(); // Kill-on-close: anything still in the job ends now.
            _job = null;
        }
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}

/// <summary>
/// remote-tunnel.log: the output of the tunnel tools (no secrets: they never see the remote token or PIN;
/// device sign-in codes are masked). Both providers write to the same file, one at a time.
/// </summary>
internal sealed class TunnelLog
{
    private const long MaxLogBytes = 512 * 1024;
    private static readonly object Lock = new();
    private readonly string _path;

    public TunnelLog(string path) => _path = path;

    public string Path => _path;

    /// <summary>Starts a new run section (earlier runs are kept unless the file grew too big).</summary>
    public void Begin(string first)
    {
        lock (Lock)
        {
            try
            {
                string text = $"{Environment.NewLine}{DateTime.Now:yyyy-MM-dd HH:mm:ss} {first}{Environment.NewLine}";
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxLogBytes / 2) File.WriteAllText(_path, text);
                else File.AppendAllText(_path, text);
            }
            catch
            {
                // Logging is best effort.
            }
        }
    }

    public void Write(string line)
    {
        lock (Lock)
        {
            try
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxLogBytes) return; // A run that only loops on errors: the start is what matters.
                File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch
            {
                // Logging is best effort.
            }
        }
    }

    /// <summary>The last <paramref name="lines"/> lines (for the error state in the PC view).</summary>
    public List<string> Tail(int lines)
    {
        lock (Lock)
        {
            try
            {
                using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long start = Math.Max(0, file.Length - 8192);
                file.Seek(start, SeekOrigin.Begin);
                using var reader = new StreamReader(file, Encoding.UTF8);
                var all = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
                if (start > 0 && all.Count > 0) all.RemoveAt(0); // Cut in the middle of a line.
                return all.Skip(Math.Max(0, all.Count - lines)).Select(l => l.Length > 240 ? l[..240] + "…" : l).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }
    }
}
