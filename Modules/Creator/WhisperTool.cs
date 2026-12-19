using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MultiKeyDashboard.Modules.Capture;

namespace MultiKeyDashboard.Modules.Creator;

/// <summary>One downloadable ggml model, with the hashes it must match.</summary>
internal sealed record WhisperModel(string Id, string Label, string File, long Bytes, string Sha256, string Sha1, string Note);

/// <summary>
/// whisper.cpp (MIT) for local speech-to-text. The command-line build is downloaded from the official
/// ggml-org/whisper.cpp GitHub releases and must match the SHA-256 digest GitHub publishes for the asset
/// before anything is extracted. Models come from the official Hugging Face repository ggerganov/whisper.cpp
/// and must match a pinned SHA-256 (the Git LFS object id) and the SHA-1 listed in whisper.cpp's
/// models/README.md. Everything lives in DataDirectory\tools\whisper. The extracted program files are pinned
/// in tools.json and held open (no write, rename or delete) while the app runs. whisper-cli runs hidden in a
/// kill-on-close Job Object, reads a local wav file and writes a local JSON file: nothing leaves the PC.
/// </summary>
internal sealed class WhisperTool : IDisposable
{
    public const string ReleasesApi = "https://api.github.com/repos/ggml-org/whisper.cpp/releases?per_page=15";
    public const string AssetName = "whisper-bin-x64.zip";
    public const string ModelBase = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";
    private const long MaxZipBytes = 80L * 1024 * 1024;
    private const long MaxFileBytes = 40L * 1024 * 1024;

    /// <summary>
    /// Multilingual models. SHA-256 = the Git LFS object id on Hugging Face; SHA-1 = the value in the table of
    /// whisper.cpp's models/README.md. Both were read on 2026-12-19. A download must match both.
    /// </summary>
    public static readonly WhisperModel[] Models =
    {
        new("tiny", "Tiny", "ggml-tiny.bin", 77691713, "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21", "bd577a113a864445d4c299885e0cb97d4ba92b5f", "Fastest, least accurate"),
        new("base", "Base", "ggml-base.bin", 147951465, "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe", "465707469ff3a37a2b9b8d8f89f2f99de7299dac", "Good default"),
        new("small", "Small", "ggml-small.bin", 487601967, "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b", "55356645c2b361a969dfd0ef2c5a50d530afd8d5", "More accurate, about 3 times slower"),
        new("medium", "Medium", "ggml-medium.bin", 1533763059, "6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208", "fd9727b6e1217c2f614f9b698455c4ffd82463b4", "Best accuracy, slow on a CPU")
    };

    private readonly object _lock = new();
    private readonly CaptureJob _job = new();
    private readonly CaptureLog _log;
    private readonly List<FileStream> _holds = new();
    private readonly Dictionary<string, FileStream> _modelHolds = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _installCts;
    private int _busy;

    public WhisperTool(string dataDirectory, CaptureLog log)
    {
        Dir = Path.Combine(dataDirectory, "tools", "whisper");
        _log = log;
    }

    public string Dir { get; }
    public string BinDir => Path.Combine(Dir, "bin");
    public string ModelDir => Path.Combine(Dir, "models");
    public string CliPath => Path.Combine(BinDir, "whisper-cli.exe");
    private string ManifestPath => Path.Combine(Dir, "tools.json");

    /// <summary>missing, checking, downloading, verifying, extracting, ready, error.</summary>
    public string State { get; private set; } = "checking";
    public string Error { get; private set; } = "";
    public string Build { get; private set; } = "";
    public string Sha256 { get; private set; } = "";
    public bool Ready => State == "ready";

    /// <summary>What is being downloaded now: "program", a model id, or "".</summary>
    public string Downloading { get; private set; } = "";
    public double Progress { get; private set; }
    public long DownloadedBytes { get; private set; }
    public long TotalBytes { get; private set; }
    public string ModelError { get; private set; } = "";
    public bool Busy => _busy == 1;

    /// <summary>Any state change (any thread).</summary>
    public event Action? Changed;

    private sealed class Manifest
    {
        public string Build { get; set; } = "";
        public string ZipSha256 { get; set; } = "";
        public Dictionary<string, string> Files { get; set; } = new();
        public DateTime Installed { get; set; }
    }

    private void Set(string state, string? error = null)
    {
        State = state;
        if (error != null) Error = error;
        Raise();
    }

    private void Raise()
    {
        try { Changed?.Invoke(); } catch { }
    }

    public static WhisperModel? Model(string id) => Models.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public string ModelPath(WhisperModel model) => Path.Combine(ModelDir, model.File);

    public bool ModelInstalled(WhisperModel model)
    {
        try
        {
            var info = new FileInfo(ModelPath(model));
            return info.Exists && info.Length == model.Bytes;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Checks an existing install (background). Sets ready, missing or error.</summary>
    public void Initialize()
    {
        try
        {
            if (!File.Exists(CliPath) || !File.Exists(ManifestPath))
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
            Set("error", "The whisper.cpp check failed: " + ex.Message);
        }
    }

    /// <summary>Opens every program file share-read (so nothing can replace it) and checks the pinned hashes.</summary>
    private string? HoldAndVerify(Manifest manifest)
    {
        lock (_lock)
        {
            ReleaseHolds();
            try
            {
                if (!manifest.Files.ContainsKey("whisper-cli.exe")) return "The whisper.cpp install is incomplete. Reinstall it.";
                // Nothing else may sit next to the program: a planted DLL would be loaded by it.
                foreach (string path in Directory.EnumerateFiles(BinDir))
                {
                    if (!manifest.Files.ContainsKey(Path.GetFileName(path)))
                    {
                        return "An unexpected file is in the whisper.cpp folder (" + Path.GetFileName(path) + "). Reinstall it.";
                    }
                }
                foreach (var (name, hash) in manifest.Files)
                {
                    if (name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return "The whisper.cpp install list is damaged. Reinstall it.";
                    var stream = new FileStream(Path.Combine(BinDir, name), FileMode.Open, FileAccess.Read, FileShare.Read);
                    _holds.Add(stream);
                    string actual = Convert.ToHexString(SHA256.HashData(stream));
                    if (!actual.Equals(hash, StringComparison.OrdinalIgnoreCase))
                    {
                        ReleaseHolds();
                        return "whisper.cpp changed on disk since it was installed and was not started. Reinstall it.";
                    }
                }
                return null;
            }
            catch (Exception ex)
            {
                ReleaseHolds();
                return "whisper.cpp can't be opened: " + ex.Message;
            }
        }
    }

    private void ReleaseHolds()
    {
        foreach (var hold in _holds) hold.Dispose();
        _holds.Clear();
    }

    // ---------- Downloads ----------

    private static HttpClient NewClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 6 };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromHours(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");
        return http;
    }

    private static void CheckHost(HttpResponseMessage response, params string[] allowed)
    {
        var uri = response.RequestMessage?.RequestUri;
        string host = uri?.Host ?? "";
        bool ok = uri?.Scheme == Uri.UriSchemeHttps && allowed.Any(a =>
            a.StartsWith('.') ? host.EndsWith(a, StringComparison.OrdinalIgnoreCase) : host.Equals(a, StringComparison.OrdinalIgnoreCase));
        if (!ok) throw new InvalidOperationException("Unexpected download host: " + host);
    }

    private bool Begin(string what)
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return false;
        lock (_lock)
        {
            _installCts?.Dispose();
            _installCts = new CancellationTokenSource();
        }
        Downloading = what;
        Progress = 0;
        DownloadedBytes = 0;
        TotalBytes = 0;
        return true;
    }

    private void End()
    {
        Downloading = "";
        Interlocked.Exchange(ref _busy, 0);
        Raise();
    }

    public void Cancel()
    {
        try { _installCts?.Cancel(); } catch { }
    }

    /// <summary>Downloads to <paramref name="target"/> while hashing. Returns (sha256, sha1) in lower-case hex.</summary>
    private async Task<(string Sha256, string Sha1)> DownloadAsync(HttpClient http, string url, FileStream target, long maxBytes, string[] hosts, CancellationToken ct)
    {
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        CheckHost(response, hosts);
        long? total = response.Content.Headers.ContentLength;
        if (total > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
        TotalBytes = total ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[1 << 17];
        long done = 0;
        var lastReport = DateTime.MinValue;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            sha256.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
            done += read;
            if (done > maxBytes) throw new InvalidOperationException("The download is unexpectedly large.");
            if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(300))
            {
                lastReport = DateTime.UtcNow;
                DownloadedBytes = done;
                Progress = total > 0 ? Math.Min(1, done / (double)total) : 0;
                Raise();
            }
        }
        DownloadedBytes = done;
        Progress = 1;
        await target.FlushAsync(ct);
        return (Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant(), Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant());
    }

    /// <summary>Installs the program (if needed) and then the model (if needed), in the background.</summary>
    public void StartInstall(string? modelId)
    {
        if (!Begin(Ready ? modelId ?? "" : "program")) return;
        var ct = _installCts!.Token;
        ModelError = "";
        _ = Task.Run(async () =>
        {
            try
            {
                if (!Ready)
                {
                    try
                    {
                        await InstallProgramAsync(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        Set(File.Exists(CliPath) ? "error" : "missing", "Download cancelled.");
                        return;
                    }
                    catch (Exception ex)
                    {
                        _log.Write("whisper.cpp install failed: " + ex.Message);
                        Set("error", ex.Message);
                        return;
                    }
                }
                var model = modelId == null ? null : Model(modelId);
                if (model != null && !ModelInstalled(model))
                {
                    try
                    {
                        Downloading = model.Id;
                        Progress = 0;
                        Raise();
                        await InstallModelAsync(model, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        ModelError = "Download cancelled.";
                    }
                    catch (Exception ex)
                    {
                        _log.Write($"Model {model.Id} install failed: {ex.Message}");
                        ModelError = ex.Message;
                    }
                }
            }
            finally
            {
                End();
            }
        });
    }

    /// <summary>The newest release that carries the Windows x64 build, with the SHA-256 digest GitHub publishes for it.</summary>
    internal static (string Tag, string Url, string Sha256, long Size) PickAsset(string releasesJson)
    {
        using var doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("GitHub did not return the release list (rate limit?). Try again later.");
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            foreach (var asset in assets.EnumerateArray())
            {
                if (ModuleContext.GetString(asset, "name") != AssetName) continue;
                string digest = ModuleContext.GetString(asset, "digest");
                string url = ModuleContext.GetString(asset, "browser_download_url");
                string tag = ModuleContext.GetString(release, "tag_name");
                if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || digest.Length != 71) continue;
                if (!url.StartsWith("https://github.com/ggml-org/whisper.cpp/releases/download/", StringComparison.OrdinalIgnoreCase)) continue;
                long size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                return (tag, url, digest[7..].ToLowerInvariant(), size);
            }
        }
        throw new InvalidOperationException("No whisper.cpp release with a checksummed Windows 64-bit build was found.");
    }

    /// <summary>Program files taken from the archive: the command-line tool and the libraries it loads.</summary>
    internal static bool Wanted(string fileName) =>
        fileName.Equals("whisper-cli.exe", StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals("whisper.dll", StringComparison.OrdinalIgnoreCase) ||
        (fileName.StartsWith("ggml", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

    private async Task InstallProgramAsync(CancellationToken ct)
    {
        Set("downloading", "");
        PrepareToolsDirectory(Dir);
        using var http = NewClient();

        string json;
        using (var response = await http.GetAsync(ReleasesApi, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            if ((int)response.StatusCode is 403 or 429) throw new InvalidOperationException("GitHub is limiting requests from this network. Try again in an hour.");
            response.EnsureSuccessStatusCode();
            CheckHost(response, "api.github.com");
            if (response.Content.Headers.ContentLength > 4 * 1024 * 1024) throw new InvalidOperationException("The release list is unexpectedly large.");
            json = await response.Content.ReadAsStringAsync(ct);
        }
        var (tag, url, expected, size) = PickAsset(json);
        if (size > MaxZipBytes) throw new InvalidOperationException("The download is unexpectedly large.");
        _log.Begin($"Downloading whisper.cpp {tag} {AssetName} (expected SHA-256 {expected})");

        string zipPath = Path.Combine(Dir, "download.zip.part");
        try { File.Delete(zipPath); } catch { }
        try
        {
            await using var zipFile = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
            var (actual, _) = await DownloadAsync(http, url, zipFile, MaxZipBytes, new[] { "github.com", ".githubusercontent.com" }, ct);
            Set("verifying");
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"The download failed the checksum check (got {actual[..16]}…, expected {expected[..16]}…). Nothing was installed.");
            }
            _log.Write("SHA-256 verified: " + actual);

            Set("extracting");
            zipFile.Seek(0, SeekOrigin.Begin);
            lock (_lock) ReleaseHolds();
            // A clean folder: only files from the verified archive may sit next to the program.
            if (Directory.Exists(BinDir)) Directory.Delete(BinDir, true);
            Directory.CreateDirectory(BinDir);
            var manifest = new Manifest { Build = tag, ZipSha256 = actual, Installed = DateTime.UtcNow };
            using (var zip = new ZipArchive(zipFile, ZipArchiveMode.Read, leaveOpen: true))
            {
                foreach (var entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(entry.FullName.Replace('\\', '/'));
                    if (name.Length == 0 || !Wanted(name) || manifest.Files.ContainsKey(name)) continue;
                    if (entry.Length > MaxFileBytes) throw new InvalidOperationException("Unexpected file size in the archive.");
                    string destination = Path.Combine(BinDir, name);
                    using (var input = entry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                        if (output.Length > MaxFileBytes) throw new InvalidOperationException("Unexpected file size in the archive.");
                    }
                    using var check = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
                    manifest.Files[name] = Convert.ToHexString(SHA256.HashData(check)).ToLowerInvariant();
                }
            }
            if (!manifest.Files.ContainsKey("whisper-cli.exe")) throw new InvalidOperationException("The archive has no whisper-cli.exe.");
            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            Build = tag;
            Sha256 = actual;
            string? error = HoldAndVerify(manifest);
            if (error != null) throw new InvalidOperationException(error);
            _log.Write($"whisper.cpp installed: {tag} ({manifest.Files.Count} files)");
            Set("ready", "");
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }

    private async Task InstallModelAsync(WhisperModel model, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelDir);
        string part = ModelPath(model) + ".part";
        try { File.Delete(part); } catch { }
        using var http = NewClient();
        _log.Begin($"Downloading model {model.File} (expected SHA-256 {model.Sha256})");
        try
        {
            (string Sha256, string Sha1) hashes;
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 17))
            {
                hashes = await DownloadAsync(http, ModelBase + model.File, file, model.Bytes + 1024, new[] { "huggingface.co", ".huggingface.co", ".hf.co" }, ct);
            }
            if (!hashes.Sha256.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase) || !hashes.Sha1.Equals(model.Sha1, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"The model failed the checksum check (got {hashes.Sha256[..16]}…, expected {model.Sha256[..16]}…). It was not installed.");
            }
            lock (_lock)
            {
                if (_modelHolds.Remove(model.Id, out var old)) old.Dispose();
            }
            File.Move(part, ModelPath(model), overwrite: true);
            _log.Write($"Model installed: {model.File}, SHA-256 and SHA-1 verified.");
        }
        finally
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
        }
    }

    public string? DeleteModel(WhisperModel model)
    {
        try
        {
            lock (_lock)
            {
                if (_modelHolds.Remove(model.Id, out var hold)) hold.Dispose();
            }
            File.Delete(ModelPath(model));
            Raise();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Removes the program (models stay). Used by "Reinstall".</summary>
    public void Uninstall()
    {
        lock (_lock) ReleaseHolds();
        try { if (Directory.Exists(BinDir)) Directory.Delete(BinDir, true); } catch { }
        try { File.Delete(ManifestPath); } catch { }
        Set("missing", "");
    }

    /// <summary>
    /// Copied from Capture's FfmpegTool.PrepareToolsDirectory (private there): when elevated, the tools folder is
    /// limited to Administrators and SYSTEM, so a standard-user process can't swap a file the elevated app starts.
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
    /// Opens the model share-read and checks its pinned SHA-256 once per session; the handle stays open so the
    /// checked file is the one whisper reads. Returns an error or null.
    /// </summary>
    private string? HoldModel(WhisperModel model)
    {
        lock (_lock)
        {
            if (_modelHolds.ContainsKey(model.Id)) return null;
            try
            {
                var stream = new FileStream(ModelPath(model), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                string actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!actual.Equals(model.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    stream.Dispose();
                    return "The model file is damaged or was changed. Delete it and download it again.";
                }
                _modelHolds[model.Id] = stream;
                return null;
            }
            catch (Exception ex)
            {
                return "The model can't be opened: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Transcribes a 16 kHz mono wav into <paramref name="outputBase"/>.json. Returns an error or null.
    /// <paramref name="progress"/> gets 0..1.
    /// </summary>
    public async Task<string?> TranscribeAsync(string wav, WhisperModel model, string language, bool translate, int maxLen,
        string outputBase, Action<double> progress, CancellationToken ct)
    {
        if (!Ready) return "whisper.cpp is not installed yet.";
        if (!ModelInstalled(model)) return $"The {model.Label} model is not downloaded yet.";
        string? modelError = HoldModel(model);
        if (modelError != null) return modelError;

        int threads = Math.Clamp(Environment.ProcessorCount - 2, 2, 8);
        var info = new ProcessStartInfo
        {
            FileName = CliPath,
            WorkingDirectory = BinDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8
        };
        var args = new List<string>
        {
            "-m", ModelPath(model), "-f", wav, "-l", string.IsNullOrWhiteSpace(language) ? "auto" : language,
            "-t", threads.ToString(), "-oj", "-of", outputBase, "-pp"
        };
        if (translate) args.Add("-tr");
        if (maxLen > 0) args.AddRange(new[] { "-ml", maxLen.ToString(), "-sow" });
        foreach (string a in args) info.ArgumentList.Add(a);
        _log.Write("whisper-cli " + CaptureLog.Join(args));

        var errors = new Queue<string>();
        using var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            int at = e.Data.IndexOf("progress =", StringComparison.Ordinal);
            if (at >= 0)
            {
                string number = new string(e.Data[(at + 10)..].Where(char.IsDigit).ToArray());
                if (int.TryParse(number, out int percent)) progress(Math.Clamp(percent / 100.0, 0, 1));
                return;
            }
            lock (errors)
            {
                errors.Enqueue(e.Data.Length > 300 ? e.Data[..300] : e.Data);
                while (errors.Count > 6) errors.Dequeue();
            }
        };
        process.OutputDataReceived += (_, _) => { };
        lock (_lock)
        {
            if (_holds.Count == 0) return "whisper.cpp is not verified.";
            process.Start();
        }
        if (_job.Add(process) is { } jobError) _log.Write("Could not add whisper to the job object: " + jobError);
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            throw;
        }
        if (process.ExitCode != 0)
        {
            string last;
            lock (errors) last = errors.LastOrDefault() ?? "";
            _log.Write($"whisper-cli exited with {process.ExitCode}: {last}");
            return "Transcription failed" + (last.Length > 0 ? ": " + last : $" (exit code {process.ExitCode}).");
        }
        return File.Exists(outputBase + ".json") ? null : "whisper.cpp finished without a result.";
    }

    public void Dispose()
    {
        try { _installCts?.Cancel(); } catch { }
        _job.Dispose();
        lock (_lock)
        {
            ReleaseHolds();
            foreach (var hold in _modelHolds.Values) hold.Dispose();
            _modelHolds.Clear();
        }
    }
}
