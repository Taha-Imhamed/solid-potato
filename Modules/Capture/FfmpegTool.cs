using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>
/// ffmpeg + ffprobe, downloaded on first use from the official BtbN GitHub builds (GPL, a separate program the
/// app only runs). The zip's SHA-256 must match the release's checksums.sha256 before anything is extracted;
/// the extracted executables' hashes are pinned in tools.json, re-checked at startup through a handle that is
/// then kept open (others may read, nobody may write, rename or delete), so the checked file is the one that
/// runs for the whole session. When elevated, the tools folder is limited to Administrators and SYSTEM.
/// Every process runs hidden in a kill-on-close Job Object, so it dies with the app.
/// </summary>
internal sealed class FfmpegTool : IDisposable
{
    public const string ReleaseBase = "https://github.com/BtbN/FFmpeg-Builds/releases/latest/download/";
    private const long MaxZipBytes = 450L * 1024 * 1024;
    private const long MaxExeBytes = 400L * 1024 * 1024;
    private static readonly Regex ReleaseZip = new(@"^([0-9a-fA-F]{64})\s+\*?(ffmpeg-n(\d+)\.(\d+)-latest-win64-gpl-\d+\.\d+\.zip)\s*$", RegexOptions.Multiline);
    private static readonly Regex MasterZip = new(@"^([0-9a-fA-F]{64})\s+\*?(ffmpeg-master-latest-win64-gpl\.zip)\s*$", RegexOptions.Multiline);

    private readonly object _lock = new();
    private readonly CaptureJob _job = new();
    private readonly CaptureLog _log;
    private FileStream? _holdFfmpeg;
    private FileStream? _holdProbe;
    private CancellationTokenSource? _installCts;

    public FfmpegTool(string dataDirectory, CaptureLog log)
    {
        Dir = Path.Combine(dataDirectory, "tools", "ffmpeg");
        _log = log;
    }

    public string Dir { get; }
    public string FfmpegPath => Path.Combine(Dir, "ffmpeg.exe");
    public string ProbePath => Path.Combine(Dir, "ffprobe.exe");
    private string ManifestPath => Path.Combine(Dir, "tools.json");

    /// <summary>missing, checking, downloading, verifying, extracting, ready, error.</summary>
    public string State { get; private set; } = "checking";
    public double Progress { get; private set; }
    public long DownloadedBytes { get; private set; }
    public long TotalBytes { get; private set; }
    public string Error { get; private set; } = "";
    public string Build { get; private set; } = "";
    public string Sha256 { get; private set; } = "";
    public bool Ready => State == "ready";

    /// <summary>Any state change (any thread).</summary>
    public event Action? Changed;

    private sealed class Manifest
    {
        public string Build { get; set; } = "";
        public string ZipSha256 { get; set; } = "";
        public string Ffmpeg { get; set; } = "";
        public string Ffprobe { get; set; } = "";
        public DateTime Installed { get; set; }
    }

    private void Set(string state, string? error = null)
    {
        State = state;
        if (error != null) Error = error;
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Checks an existing install (background). Sets ready, missing or error.</summary>
    public void Initialize()
    {
        try
        {
            if (!File.Exists(FfmpegPath) || !File.Exists(ProbePath) || !File.Exists(ManifestPath))
            {
                Set("missing", "");
                return;
            }
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath)) ?? new Manifest();
            Build = manifest.Build;
            Sha256 = manifest.ZipSha256;
            string? error = HoldAndVerify(manifest);
            if (error != null)
            {
                Set("error", error);
                return;
            }
            Set("ready", "");
        }
        catch (Exception ex)
        {
            Set("error", "ffmpeg check failed: " + ex.Message);
        }
    }

    /// <summary>Opens both executables share-read (no write, rename or delete while held) and checks their pinned hashes.</summary>
    private string? HoldAndVerify(Manifest manifest)
    {
        lock (_lock)
        {
            ReleaseHolds();
            try
            {
                var ff = new FileStream(FfmpegPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var fp = new FileStream(ProbePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                string h1 = Convert.ToHexString(SHA256.HashData(ff));
                string h2 = Convert.ToHexString(SHA256.HashData(fp));
                if (!h1.Equals(manifest.Ffmpeg, StringComparison.OrdinalIgnoreCase) || !h2.Equals(manifest.Ffprobe, StringComparison.OrdinalIgnoreCase))
                {
                    ff.Dispose();
                    fp.Dispose();
                    return "ffmpeg changed on disk since it was installed and was not started. Reinstall it.";
                }
                _holdFfmpeg = ff;
                _holdProbe = fp;
                return null;
            }
            catch (Exception ex)
            {
                ReleaseHolds();
                return "ffmpeg can't be opened: " + ex.Message;
            }
        }
    }

    private void ReleaseHolds()
    {
        _holdFfmpeg?.Dispose();
        _holdProbe?.Dispose();
        _holdFfmpeg = null;
        _holdProbe = null;
    }

    // ---------- Install ----------

    public bool Installing => State is "downloading" or "verifying" or "extracting";

    public void StartInstall()
    {
        lock (_lock)
        {
            if (Installing) return;
            _installCts?.Dispose();
            _installCts = new CancellationTokenSource();
        }
        var ct = _installCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await InstallAsync(ct);
            }
            catch (OperationCanceledException)
            {
                Set(File.Exists(FfmpegPath) ? "error" : "missing", "Download cancelled.");
            }
            catch (Exception ex)
            {
                _log.Write("ffmpeg install failed: " + ex.Message);
                Set("error", ex.Message);
            }
        });
    }

    public void CancelInstall()
    {
        try { _installCts?.Cancel(); } catch { }
    }

    private async Task InstallAsync(CancellationToken ct)
    {
        Progress = 0;
        DownloadedBytes = 0;
        TotalBytes = 0;
        Set("downloading", "");
        PrepareToolsDirectory(Dir);

        using var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 6 };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");

        // 1. The release's checksum list names the builds and their SHA-256.
        string sums;
        using (var response = await http.GetAsync(ReleaseBase + "checksums.sha256", HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            CheckHost(response);
            if (response.Content.Headers.ContentLength > 256 * 1024) throw new InvalidOperationException("The checksum list is unexpectedly large.");
            sums = await response.Content.ReadAsStringAsync(ct);
        }
        var (zipName, expected) = PickBuild(sums);
        _log.Begin($"Downloading {zipName} (expected SHA-256 {expected})");

        // 2. Download, hashing as it arrives; the file stays open exclusively until it is extracted.
        string zipPath = Path.Combine(Dir, "download.zip.part");
        try { File.Delete(zipPath); } catch { }
        try
        {
            await using var zipFile = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var response = await http.GetAsync(ReleaseBase + zipName, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                CheckHost(response);
                long? total = response.Content.Headers.ContentLength;
                if (total > MaxZipBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                TotalBytes = total ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[1 << 16];
                long done = 0;
                var lastReport = DateTime.MinValue;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await zipFile.WriteAsync(buffer.AsMemory(0, read), ct);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    if (done > MaxZipBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                    if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(300))
                    {
                        lastReport = DateTime.UtcNow;
                        DownloadedBytes = done;
                        Progress = total > 0 ? Math.Min(1, done / (double)total) : 0;
                        Set("downloading");
                    }
                }
                DownloadedBytes = done;
            }

            // 3. SHA-256 against the release's checksums.sha256.
            Progress = 1;
            Set("verifying");
            string actual = Convert.ToHexString(sha.GetHashAndReset());
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"The download failed the checksum check (got {actual[..16]}…, expected {expected[..16]}…). Nothing was installed.");
            }
            _log.Write("SHA-256 verified: " + actual);

            // 4. Extract only bin/ffmpeg.exe and bin/ffprobe.exe.
            Set("extracting");
            zipFile.Seek(0, SeekOrigin.Begin);
            lock (_lock) ReleaseHolds();
            var manifest = new Manifest { Build = zipName, ZipSha256 = actual.ToLowerInvariant(), Installed = DateTime.UtcNow };
            using (var zip = new ZipArchive(zipFile, ZipArchiveMode.Read, leaveOpen: true))
            {
                manifest.Ffmpeg = Extract(zip, "/bin/ffmpeg.exe", FfmpegPath, ct);
                manifest.Ffprobe = Extract(zip, "/bin/ffprobe.exe", ProbePath, ct);
            }
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            Build = zipName;
            Sha256 = manifest.ZipSha256;
            string? error = HoldAndVerify(manifest);
            if (error != null) throw new InvalidOperationException(error);
            _log.Write("ffmpeg installed: " + zipName);
            Set("ready", "");
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }

    private static void CheckHost(HttpResponseMessage response)
    {
        var uri = response.RequestMessage?.RequestUri;
        string host = uri?.Host ?? "";
        bool ok = uri?.Scheme == Uri.UriSchemeHttps &&
                  (host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
        if (!ok) throw new InvalidOperationException("Unexpected download host: " + host);
    }

    /// <summary>The newest numbered release build (win64, GPL, static), else the master build.</summary>
    internal static (string Name, string Sha) PickBuild(string sums)
    {
        var best = ReleaseZip.Matches(sums)
            .Select(m => (Name: m.Groups[2].Value, Sha: m.Groups[1].Value, Major: int.Parse(m.Groups[3].Value), Minor: int.Parse(m.Groups[4].Value)))
            .OrderByDescending(m => m.Major).ThenByDescending(m => m.Minor)
            .FirstOrDefault();
        if (best.Name != null) return (best.Name, best.Sha);
        var master = MasterZip.Match(sums);
        if (master.Success) return (master.Groups[2].Value, master.Groups[1].Value);
        throw new InvalidOperationException("The ffmpeg release has no Windows 64-bit GPL build listed.");
    }

    private static string Extract(ZipArchive zip, string suffix, string destination, CancellationToken ct)
    {
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("The archive has no " + suffix.TrimStart('/'));
        if (entry.Length > MaxExeBytes) throw new InvalidOperationException("Unexpected file size in the archive.");
        string temp = destination + ".part";
        try { File.Delete(temp); } catch { }
        using (var input = entry.Open())
        using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[1 << 16];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += read;
                if (total > MaxExeBytes) throw new InvalidOperationException("Unexpected file size in the archive.");
                output.Write(buffer, 0, read);
            }
        }
        File.Move(temp, destination, overwrite: true);
        using var check = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(check)).ToLowerInvariant();
    }

    /// <summary>Removes the installed copy (used by "Reinstall").</summary>
    public void Uninstall()
    {
        lock (_lock) ReleaseHolds();
        foreach (string f in new[] { FfmpegPath, ProbePath, ManifestPath })
        {
            try { File.Delete(f); } catch { }
        }
        Set("missing", "");
    }

    /// <summary>
    /// When elevated, the tools folder is limited to Administrators and SYSTEM (others read and run only),
    /// so a standard-user process can't swap a file the elevated app later starts.
    /// </summary>
    private static void PrepareToolsDirectory(string dir)
    {
        Directory.CreateDirectory(dir);
        if (!ModuleHost.Elevated) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(dir).SetAccessControl(security);
        }
        catch
        {
            // The pinned hashes still protect the files.
        }
    }

    // ---------- Running ----------

    /// <summary>
    /// Starts ffmpeg (or ffprobe) hidden in the job. stderr lines go to <paramref name="onStderr"/> once started;
    /// stdin stays open when <paramref name="stdin"/> (send "q" to stop gracefully).
    /// </summary>
    public Process Start(IEnumerable<string> args, Action<string>? onStderr, bool stdin = false, Action<string>? onStdout = null, bool probe = false)
    {
        if (!Ready) throw new InvalidOperationException("ffmpeg is not installed yet.");
        var info = new ProcessStartInfo
        {
            FileName = probe ? ProbePath : FfmpegPath,
            WorkingDirectory = Dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = stdin,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string a in args) info.ArgumentList.Add(a);
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) onStderr?.Invoke(e.Data); };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) onStdout?.Invoke(e.Data); };
        lock (_lock)
        {
            if (_holdFfmpeg == null) throw new InvalidOperationException("ffmpeg is not verified.");
            process.Start();
        }
        if (_job.Add(process) is { } jobError) _log.Write("Could not add ffmpeg to the job object: " + jobError);
        try { process.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        return process;
    }

    /// <summary>Runs a short ffmpeg/ffprobe job to completion. Returns the exit code (-1 on timeout) and output.</summary>
    public async Task<(int Code, string Out, string Err)> RunAsync(IEnumerable<string> args, TimeSpan timeout, CancellationToken ct,
        bool probe = false, Action<string>? onStdout = null)
    {
        var err = new StringBuilder();
        var output = new StringBuilder();
        Process process;
        try
        {
            process = Start(args, line => { lock (err) if (err.Length < 32768) err.AppendLine(line); }, stdin: false,
                line => { lock (output) if (output.Length < 1 << 20) output.AppendLine(line); onStdout?.Invoke(line); }, probe);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
        using (process)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return (-1, output.ToString(), "Timed out. " + err);
            }
            lock (err) lock (output) return (process.ExitCode, output.ToString(), err.ToString());
        }
    }

    /// <summary>Duration in seconds (0 if unknown), size of the first video stream and its codec.</summary>
    public async Task<(double Duration, int Width, int Height, string VideoCodec, string AudioCodec)> ProbeAsync(string path, CancellationToken ct)
    {
        var (code, json, _) = await RunAsync(new[]
        {
            "-v", "error", "-show_entries", "format=duration:stream=codec_type,codec_name,width,height", "-of", "json", path
        }, TimeSpan.FromSeconds(20), ct, probe: true);
        if (code != 0) return (0, 0, 0, "", "");
        try
        {
            using var doc = JsonDocument.Parse(json);
            double duration = 0;
            if (doc.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var d))
            {
                double.TryParse(d.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out duration);
            }
            int w = 0, h = 0;
            string vc = "", ac = "";
            if (doc.RootElement.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    string type = s.TryGetProperty("codec_type", out var t) ? t.GetString() ?? "" : "";
                    string name = s.TryGetProperty("codec_name", out var n) ? n.GetString() ?? "" : "";
                    if (type == "video" && vc.Length == 0)
                    {
                        vc = name;
                        if (s.TryGetProperty("width", out var sw)) w = sw.GetInt32();
                        if (s.TryGetProperty("height", out var sh)) h = sh.GetInt32();
                    }
                    else if (type == "audio" && ac.Length == 0) ac = name;
                }
            }
            return (duration, w, h, vc, ac);
        }
        catch
        {
            return (0, 0, 0, "", "");
        }
    }

    public void Dispose()
    {
        try { _installCts?.Cancel(); } catch { }
        _job.Dispose();
        lock (_lock) ReleaseHolds();
    }
}

/// <summary>A kill-on-close Job Object: every ffmpeg process added to it dies with the app.</summary>
internal sealed class CaptureJob : IDisposable
{
    private readonly object _lock = new();
    private SafeFileHandle? _job;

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
                        if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)size))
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
                return AssignProcessToJobObject(_job, process.Handle) ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message;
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
            _job?.Dispose();
            _job = null;
        }
    }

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
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}

/// <summary>capture.log: ffmpeg command lines and warnings (never key presses or window contents). Size-capped.</summary>
internal sealed class CaptureLog
{
    private const long MaxBytes = 512 * 1024;
    private readonly object _lock = new();

    public CaptureLog(string path) => Path = path;

    public string Path { get; }

    public void Begin(string first) => Append($"{Environment.NewLine}{DateTime.Now:yyyy-MM-dd HH:mm:ss} {first}{Environment.NewLine}", trim: true);

    public void Write(string line) => Append($"{DateTime.Now:HH:mm:ss} {line}{Environment.NewLine}", trim: false);

    private void Append(string text, bool trim)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var info = new FileInfo(Path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    if (!trim) return;
                    File.WriteAllText(Path, text);
                    return;
                }
                File.AppendAllText(Path, text);
            }
            catch
            {
                // Best effort.
            }
        }
    }

    /// <summary>Quotes an argument list for the log.</summary>
    public static string Join(IEnumerable<string> args) =>
        string.Join(' ', args.Select(a => a.Length == 0 || a.Any(c => c is ' ' or '"' or '\'') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a));
}
