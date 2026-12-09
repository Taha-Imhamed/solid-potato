using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// "Access from anywhere": a Cloudflare quick tunnel (cloudflared) to the remote's loopback listener.
/// cloudflared is downloaded from Cloudflare's GitHub releases only when the user turns this on,
/// its Authenticode signature (WinVerifyTrust + "Cloudflare, Inc." signer) is checked before every
/// start while the file is held open against changes, it runs hidden in a kill-on-close Job Object
/// (it dies with the app), and it is restarted with backoff if it exits.
/// </summary>
internal sealed class RemoteTunnel : IDisposable
{
    public const string DownloadUrl = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";
    private const long MaxDownloadBytes = 200L * 1024 * 1024;
    private static readonly Regex UrlPattern = new(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly int[] BackoffSeconds = { 2, 5, 15, 30, 60 };
    private static readonly Regex AnsiPattern = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"\sINF Version (\d+\.\d+\.\d+)", RegexOptions.Compiled);
    private static readonly Regex ErrorPattern = new(@"\s(ERR|FTL)\s|level=(error|fatal)", RegexOptions.Compiled);
    private const long MaxLogBytes = 512 * 1024;

    private readonly string _toolsDir;
    private readonly string _logPath;
    private readonly object _logLock = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Process? _process;
    private SafeFileHandle? _job;
    private int _failures;
    private bool _blocked;
    private bool _disposed;

    public RemoteTunnel(string dataDirectory)
    {
        _toolsDir = Path.Combine(dataDirectory, "tools");
        _logPath = Path.Combine(dataDirectory, "remote-tunnel.log");
    }

    /// <summary>cloudflared's output of the current run (no secrets: it never sees the remote token or PIN).</summary>
    public string LogPath => _logPath;

    public string ExePath => Path.Combine(_toolsDir, "cloudflared.exe");
    public bool Downloaded => File.Exists(ExePath);

    /// <summary>off, downloading, verifying, starting, connecting, running, restarting, error.</summary>
    public string State { get; private set; } = "off";
    public double Progress { get; private set; }
    public string Url { get; private set; } = "";
    public string Error { get; private set; } = "";
    public string Signer { get; private set; } = "";
    public string Version { get; private set; } = "";
    public DateTime? UrlSince { get; private set; }

    /// <summary>Raised (any thread) on any state change.</summary>
    public event Action? Changed;

    public bool Active => _cts != null;

    /// <summary>Starts (downloading first if needed) the tunnel to http://127.0.0.1:<paramref name="port"/>.</summary>
    public void Start(int port, bool allowDownload)
    {
        lock (_lock)
        {
            if (_disposed) return;
            StopLocked();
            _cts = new CancellationTokenSource();
            _failures = 0;
            var ct = _cts.Token;
            _ = Task.Run(() => RunAsync(port, allowDownload, ct));
        }
    }

    public void Stop()
    {
        lock (_lock) StopLocked();
        Set("off", error: "");
    }

    private void StopLocked()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        KillProcess();
        Url = "";
        UrlSince = null;
    }

    private void KillProcess()
    {
        var p = _process;
        _process = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        try { p.Dispose(); } catch { }
    }

    private void Set(string state, string? error = null, double? progress = null)
    {
        State = state;
        if (error != null) Error = error;
        if (progress != null) Progress = progress.Value;
        Changed?.Invoke();
    }

    // ---------- Main loop ----------

    private async Task RunAsync(int port, bool allowDownload, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(ExePath))
            {
                if (!allowDownload)
                {
                    Set("error", "cloudflared is not downloaded. Turn the switch off and on again to download it.");
                    return;
                }
                await DownloadAsync(ct);
            }

            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                if (!await RunOnceAsync(port, ct)) break;
                if (ct.IsCancellationRequested) break;

                // Ran for a while: a fresh failure streak. Crashed right away: back off further.
                if (DateTime.UtcNow - started > TimeSpan.FromMinutes(2)) _failures = 0;
                int wait = BackoffSeconds[Math.Min(_failures, BackoffSeconds.Length - 1)];
                _failures++;
                Url = "";
                UrlSince = null;
                Set("restarting", progress: 0);
                WriteLog($"cloudflared stopped; restarting in {wait} s.");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Set("error", ex.Message);
        }
    }

    private async Task DownloadAsync(CancellationToken ct)
    {
        Set("downloading", "", 0);
        PrepareToolsDirectory();
        string temp = ExePath + ".download";
        try { File.Delete(temp); } catch { }

        using var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/1.0");
        using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        // Redirects must stay on GitHub's own hosts.
        string host = response.RequestMessage?.RequestUri?.Host ?? "";
        if (!(host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Unexpected download host: " + host);
        }
        long? total = response.Content.Headers.ContentLength;
        if (total > MaxDownloadBytes) throw new InvalidOperationException("The download is unexpectedly large.");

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
                if (done > MaxDownloadBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
                {
                    lastReport = DateTime.UtcNow;
                    Set("downloading", progress: total > 0 ? Math.Min(1, done / (double)total) : 0);
                }
            }
        }

        Set("verifying", progress: 1);
        string? error;
        using (var hold = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            error = VerifySignature(temp, out string signer);
            Signer = signer;
        }
        if (error != null)
        {
            try { File.Delete(temp); } catch { }
            throw new InvalidOperationException("The downloaded cloudflared failed the signature check: " + error);
        }
        File.Move(temp, ExePath, overwrite: true);
    }

    /// <summary>
    /// When elevated, the tools folder is limited to Administrators and SYSTEM (others read and run only), so a
    /// standard-user process can't swap the file the elevated app later starts.
    /// </summary>
    private void PrepareToolsDirectory()
    {
        Directory.CreateDirectory(_toolsDir);
        if (!ModuleHost.Elevated) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(_toolsDir).SetAccessControl(security);
        }
        catch
        {
            // The signature check before every start still protects the file.
        }
    }

    /// <summary>Runs cloudflared until it exits. False = don't restart (signature failure or stopped).</summary>
    private async Task<bool> RunOnceAsync(int port, CancellationToken ct)
    {
        Set("verifying", "");
        Process process;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Hold the file open (others may read, nobody may write, rename or delete) from the
        // signature check until Windows has mapped the image, so the checked file is the one that runs.
        using (var hold = new FileStream(ExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            string? error = VerifySignature(ExePath, out string signer);
            Signer = signer;
            if (error != null)
            {
                Set("error", "cloudflared failed the signature check and was not started: " + error);
                return false;
            }
            var fileVersion = FileVersionInfo.GetVersionInfo(ExePath);
            Version = (fileVersion.ProductVersion ?? fileVersion.FileVersion ?? "").Trim();
            _blocked = false;
            ResetLog($"Starting cloudflared {Version} for http://127.0.0.1:{port}");

            Set("starting");
            var info = new ProcessStartInfo
            {
                FileName = ExePath,
                WorkingDirectory = _toolsDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (string a in new[] { "tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{port}" }) info.ArgumentList.Add(a);
            process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.Exited += (_, _) => exited.TrySetResult();
            process.ErrorDataReceived += (_, e) => OnLine(e.Data);
            process.OutputDataReceived += (_, e) => OnLine(e.Data);
            process.Start();
        }

        AssignToJob(process);
        lock (_lock)
        {
            if (ct.IsCancellationRequested)
            {
                try { process.Kill(true); } catch { }
                process.Dispose();
                return false;
            }
            _process = process;
        }

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        Set("connecting");

        // No edge connection after a while: say why it probably fails, but keep trying (cloudflared retries itself).
        _ = Task.Delay(TimeSpan.FromSeconds(45), ct).ContinueWith(_ =>
        {
            if (ct.IsCancellationRequested || State == "running" || _process != process) return;
            if (Error.Length == 0) Error = "cloudflared can't reach Cloudflare yet. A firewall or the network may block outbound port 7844 (TCP and UDP).";
            Changed?.Invoke();
        }, TaskScheduler.Default);

        using (ct.Register(() => exited.TrySetResult()))
        {
            await exited.Task;
        }
        lock (_lock)
        {
            if (_process == process) _process = null;
        }
        try { if (!process.HasExited) process.Kill(true); } catch { }
        if (!ct.IsCancellationRequested)
        {
            int code = -1;
            try { code = process.ExitCode; } catch { }
            Error = $"cloudflared exited (code {code}).";
        }
        process.Dispose();
        return !ct.IsCancellationRequested;
    }

    private void OnLine(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        line = AnsiPattern.Replace(line, "");
        WriteLog(line);
        if (Url.Length == 0)
        {
            var match = UrlPattern.Match(line);
            if (match.Success && !match.Value.StartsWith("https://api.", StringComparison.OrdinalIgnoreCase))
            {
                Url = match.Value.ToLowerInvariant();
                UrlSince = DateTime.UtcNow;
                Set("connecting", "");
                return;
            }
        }
        if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase) && Url.Length > 0)
        {
            _failures = 0;
            Set("running", "");
            return;
        }
        if (Version.Length == 0 && VersionPattern.Match(line) is { Success: true } version)
        {
            Version = version.Groups[1].Value;
            return;
        }
        // cloudflared's connectivity pre-check: name the likely cause instead of a raw dial error.
        if (State != "running" && line.Contains("outbound", StringComparison.OrdinalIgnoreCase) && line.Contains("7844", StringComparison.Ordinal))
        {
            _blocked = true;
            Error = "This network blocks Cloudflare's tunnel port (outbound TCP/UDP 7844). Allow it in the firewall or router, or try another network.";
            Changed?.Invoke();
            return;
        }
        if (State != "running" && !_blocked && ErrorPattern.IsMatch(line))
        {
            Error = line.Length > 300 ? line[..300] : line;
            Changed?.Invoke();
        }
    }

    // ---------- Log ----------

    private void ResetLog(string first)
    {
        lock (_logLock)
        {
            try
            {
                // Keep earlier runs (a crash right before a restart matters) unless the file grew too big.
                string text = $"{Environment.NewLine}{DateTime.Now:yyyy-MM-dd HH:mm:ss} {first}{Environment.NewLine}";
                var info = new FileInfo(_logPath);
                if (info.Exists && info.Length > MaxLogBytes / 2) File.WriteAllText(_logPath, text);
                else File.AppendAllText(_logPath, text);
            }
            catch
            {
                // Logging is best effort.
            }
        }
    }

    private void WriteLog(string line)
    {
        lock (_logLock)
        {
            try
            {
                var info = new FileInfo(_logPath);
                if (info.Exists && info.Length > MaxLogBytes) return; // A run that only loops on errors: the start is what matters.
                File.AppendAllText(_logPath, $"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}");
            }
            catch
            {
                // Logging is best effort.
            }
        }
    }

    // ---------- Job object: cloudflared dies with the app ----------

    private void AssignToJob(Process process)
    {
        try
        {
            if (_job == null || _job.IsInvalid)
            {
                var job = CreateJobObject(IntPtr.Zero, null);
                if (job.IsInvalid) return;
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
                        return;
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
                WriteLog("Could not add cloudflared to the job object: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
        }
        catch
        {
            // Process.Kill on stop and on exit still apply.
        }
    }

    // ---------- Signature ----------

    /// <summary>
    /// Authenticode check: WinVerifyTrust must accept the file and the signing certificate must belong
    /// to Cloudflare, Inc. Returns an error or null; <paramref name="signer"/> gets the signer subject.
    /// </summary>
    public static string? VerifySignature(string path, out string signer)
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
            string org = cert.GetNameInfo(X509NameType.SimpleName, false);
            bool cloudflare = Regex.IsMatch(cert.Subject, @"(^|,\s*)O=""?Cloudflare, Inc\.""?(\s*,|$)")
                              || org.Equals("Cloudflare, Inc.", StringComparison.Ordinal)
                              || org.Equals("Cloudflare Inc", StringComparison.Ordinal);
            return cloudflare ? null : "It is signed by \"" + cert.Subject + "\", not Cloudflare.";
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

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            StopLocked();
            _job?.Dispose(); // Kill-on-close: anything still in the job ends now.
            _job = null;
        }
    }

    // ---------- Native ----------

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
