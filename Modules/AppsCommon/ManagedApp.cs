using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.AppsCommon;

/// <summary>What a bundled app looks like upstream and how its managed copy is laid out.</summary>
internal sealed class ManagedAppSpec
{
    /// <summary>Folder name under AppsRoot and module id, e.g. "localsend".</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>GitHub "owner/name".</summary>
    public required string Repo { get; init; }

    /// <summary>Picks the release asset for this PC by file name.</summary>
    public required Func<string, bool> AssetMatch { get; init; }

    /// <summary>Optional tag filter (for example: skip a rolling "nightly" tag).</summary>
    public Func<string, bool>? TagFilter { get; init; }

    /// <summary>The main program, relative to the install folder (after <see cref="FlattenSingleFolder"/>).</summary>
    public required string MainExe { get; init; }

    /// <summary>For a single-file (.exe) asset: the file name it is stored under. Null for a zip asset.</summary>
    public string? SingleExeName { get; init; }

    /// <summary>The zip holds one top folder (syncthing-windows-amd64-v2.2.0\...): unpack its contents instead.</summary>
    public bool FlattenSingleFolder { get; init; }

    /// <summary>
    /// Entries (files or folders directly in the install folder) that hold the app's own settings and data. They survive an
    /// update and, when asked, an uninstall; an update never overwrites them with the copy in the download.
    /// </summary>
    public string[] Keep { get; init; } = Array.Empty<string>();

    /// <summary>Process names (without .exe) that run from the install folder, for "running" and Close.</summary>
    public required string[] ProcessNames { get; init; }

    /// <summary>Upper bound for the download, besides GitHub's listed size.</summary>
    public long MaxBytes { get; init; } = 400L * 1024 * 1024;

    /// <summary>Checks the unpacked copy looks like the app (throws with a message when not).</summary>
    public Action<string>? Validate { get; init; }

    /// <summary>
    /// Runs after validation, before the swap: (staged folder, current install folder). Used to carry data that lives inside a
    /// versioned folder (Flow Launcher's app-x.y.z\UserData) over to the new copy, or to add a portable-mode marker.
    /// </summary>
    public Action<string, string>? BeforeSwap { get; init; }

    /// <summary>Runs before an uninstall deletes files: (install folder, keepData). Used to park data that lives in a versioned folder.</summary>
    public Action<string, bool>? BeforeUninstall { get; init; }

    /// <summary>More folders whose processes count as this app (RustDesk's portable build runs its real program from %LOCALAPPDATA%\rustdesk).</summary>
    public Func<IEnumerable<string>>? ExtraProcessRoots { get; init; }

    /// <summary>When set, every .exe/.dll that carries a signature must be valid, and the main program must be signed by a subject containing this text.</summary>
    public string? ExpectedSigner { get; init; }
}

/// <summary>What multikey.json in the install folder records about the installed copy.</summary>
internal sealed class ManagedMarker
{
    public string Source { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Asset { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Signature { get; set; } = "";
    public string MainSha256 { get; set; } = "";
    public DateTime InstalledAt { get; set; }
}

/// <summary>
/// Install, update and uninstall of one bundled app from its upstream GitHub releases, the same way as the RustyFiles space:
/// the asset's SHA-256 must equal GitHub's <c>digest</c> for it (an asset without one is refused); a zip is unpacked by .NET
/// (which refuses entries outside the target); every .exe/.dll is checked with WinVerifyTrust (a valid signature shows its
/// signer, an unsigned file is accepted on the strength of the digest unless the spec expects a signer, and a signature Windows
/// rejects stops the install); then the folder is swapped in, keeping the app's own data entries. Paths are guarded against
/// junctions because the installed dashboard runs elevated in a user-writable folder.
/// </summary>
internal sealed class ManagedApp
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private readonly object _jobLock = new();
    private CancellationTokenSource? _jobCts;
    private DateTime _lastCheck = DateTime.MinValue;

    public ManagedApp(ManagedAppSpec spec) => Spec = spec;

    public ManagedAppSpec Spec { get; }

    /// <summary>Raised (any thread) whenever the job or release state changes.</summary>
    public event Action? Changed;

    public string InstallDir => Path.Combine(AppsPaths.AppsRoot, Spec.Id);
    public string MainExePath => Path.Combine(InstallDir, Spec.MainExe);
    public string MarkerPath => Path.Combine(InstallDir, "multikey.json");
    public bool Installed => File.Exists(MainExePath);

    public GitHubRelease? Latest { get; private set; }
    public string CheckError { get; private set; } = "";
    public bool Checking { get; private set; }
    public bool IncludeBeta { get; set; }

    public string JobState { get; private set; } = "idle"; // idle, downloading, verifying, installing, done, error
    public double JobProgress { get; private set; }
    public string JobMessage { get; private set; } = "";
    public bool Busy => JobState is "downloading" or "verifying" or "installing";

    public ManagedMarker? ReadMarker()
    {
        try { return File.Exists(MarkerPath) ? JsonSerializer.Deserialize<ManagedMarker>(File.ReadAllText(MarkerPath), Json) : null; }
        catch { return null; }
    }

    /// <summary>Installed version: the tag recorded at install, else the program's file version.</summary>
    public string InstalledVersion()
    {
        if (!Installed) return "";
        string tag = ReadMarker()?.Tag ?? "";
        return tag.Length > 0 ? tag.TrimStart('v', 'V') : AppsPaths.FileVersion(MainExePath);
    }

    public bool UpdateAvailable
    {
        get
        {
            var latest = Latest;
            string version = InstalledVersion();
            return Installed && latest != null && version.Length > 0 && AppsPaths.CompareVersions(latest.Version, version) > 0;
        }
    }

    // ---------- Running copies ----------

    private List<Process> OwnProcesses()
    {
        var list = AppsPaths.ProcessesUnder(InstallDir, Spec.ProcessNames);
        if (Spec.ExtraProcessRoots != null)
        {
            foreach (string root in Spec.ExtraProcessRoots())
            {
                if (Directory.Exists(root)) list.AddRange(AppsPaths.ProcessesUnder(root, Spec.ProcessNames));
            }
        }
        return list;
    }

    public bool IsRunning()
    {
        var list = OwnProcesses();
        bool any = list.Count > 0;
        foreach (var p in list) p.Dispose();
        return any;
    }

    /// <summary>
    /// Closes the managed copy: asks each window to close, waits, then ends what is left. Only processes whose program is in the
    /// install folder are touched. Blocking (up to about 6 s): call off the UI thread. Returns how many were ended by force.
    /// </summary>
    public int CloseAll(bool graceful = true)
    {
        var list = OwnProcesses();
        try
        {
            if (graceful)
            {
                foreach (var p in list)
                {
                    try { if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                }
                var until = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < until && list.Any(p => { try { return !p.HasExited; } catch { return false; } }))
                {
                    Thread.Sleep(200);
                }
            }
            int forced = 0;
            foreach (var p in list)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000); // The program files stay locked until the process is gone.
                        forced++;
                    }
                }
                catch
                {
                    // Gone already, or not ours to end.
                }
            }
            return forced;
        }
        finally
        {
            foreach (var p in list) p.Dispose();
        }
    }

    /// <summary>
    /// Refuses to start a program that changed since it was installed (the hash recorded in multikey.json). Returns an error or null.
    /// </summary>
    public string? CheckIntegrity()
    {
        if (!Installed) return Spec.Name + " is not installed.";
        var marker = ReadMarker();
        if (marker == null || marker.MainSha256.Length != 64) return null; // Older marker: nothing recorded to compare.
        try
        {
            return GitHubReleases.HashFile(MainExePath).Equals(marker.MainSha256, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"{Path.GetFileName(MainExePath)} changed since it was installed, so it was not started. Reinstall {Spec.Name} from its tab.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // ---------- Update check ----------

    public async Task CheckAsync(bool force)
    {
        if (Checking || (!force && DateTime.UtcNow - _lastCheck < TimeSpan.FromMinutes(30))) return;
        Checking = true;
        CheckError = "";
        Changed?.Invoke();
        try
        {
            Latest = await GitHubReleases.GetLatestAsync(Spec.Repo, Spec.AssetMatch, IncludeBeta, Spec.TagFilter, CancellationToken.None);
            _lastCheck = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            CheckError = "Could not check for updates: " + ex.Message;
        }
        finally
        {
            Checking = false;
            Changed?.Invoke();
        }
    }

    public bool CheckDue => DateTime.UtcNow - _lastCheck > TimeSpan.FromMinutes(30);

    // ---------- Install / update ----------

    private void SetJob(string state, double progress, string message)
    {
        JobState = state;
        JobProgress = progress;
        JobMessage = message;
        Changed?.Invoke();
    }

    public void ClearJob()
    {
        if (!Busy) SetJob("idle", 0, "");
    }

    public void Cancel() => _jobCts?.Cancel();

    /// <summary>Starts install or update in the background. <paramref name="onInstalled"/> runs after a successful swap.</summary>
    public void StartInstall(Action<GitHubRelease>? onInstalled = null)
    {
        lock (_jobLock)
        {
            if (Busy) return;
            JobState = "downloading";
        }
        _jobCts?.Dispose();
        _jobCts = new CancellationTokenSource();
        var ct = _jobCts.Token;
        _ = Task.Run(async () =>
        {
            string work = Path.Combine(AppsPaths.AppsRoot, Spec.Id + ".download");
            try
            {
                SetJob("downloading", 0, "Looking up the latest release");
                var release = Latest ?? await GitHubReleases.GetLatestAsync(Spec.Repo, Spec.AssetMatch, IncludeBeta, Spec.TagFilter, ct);
                Latest = release;
                if (release.Sha256.Length != 64) throw new InvalidOperationException("GitHub lists no SHA-256 digest for this release asset. Not installed.");
                AppsPaths.GuardNoLinks(AppsPaths.AppsRoot, work, InstallDir);
                if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
                Directory.CreateDirectory(work);
                string download = Path.Combine(work, Path.GetFileName(release.AssetName));
                SetJob("downloading", 0, $"Downloading {release.AssetName} ({release.Tag})");
                var lastPost = DateTime.MinValue;
                string sha = await GitHubReleases.DownloadAsync(release.DownloadUrl, download, Math.Min(Spec.MaxBytes, release.Size + 1024), p =>
                {
                    JobProgress = p;
                    if (DateTime.UtcNow - lastPost > TimeSpan.FromMilliseconds(400))
                    {
                        lastPost = DateTime.UtcNow;
                        Changed?.Invoke();
                    }
                }, ct);

                SetJob("verifying", 1, "Checking the SHA-256 against GitHub's digest");
                if (!sha.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"SHA-256 mismatch (got {sha[..12]}…, GitHub lists {release.Sha256[..12]}…). Not installed.");
                }

                string staged = Path.Combine(work, "staged");
                Directory.CreateDirectory(staged);
                if (Spec.SingleExeName != null)
                {
                    File.Move(download, Path.Combine(staged, Spec.SingleExeName));
                }
                else
                {
                    SetJob("verifying", 1, "Unpacking");
                    string unpack = Spec.FlattenSingleFolder ? Path.Combine(work, "unpack") : staged;
                    ZipFile.ExtractToDirectory(download, unpack, overwriteFiles: false);
                    if (Spec.FlattenSingleFolder)
                    {
                        var dirs = Directory.GetDirectories(unpack);
                        if (dirs.Length != 1 || Directory.GetFiles(unpack).Length != 0)
                        {
                            throw new InvalidOperationException($"The download does not look like {Spec.Name}'s Windows build.");
                        }
                        Directory.Delete(staged);
                        Directory.Move(dirs[0], staged);
                    }
                    File.Delete(download);
                }
                if (!File.Exists(Path.Combine(staged, Spec.MainExe)))
                {
                    throw new InvalidOperationException($"The download does not look like {Spec.Name}'s Windows build ({Spec.MainExe} is missing).");
                }
                Spec.Validate?.Invoke(staged);

                SetJob("verifying", 1, "Checking code signatures");
                string signature = CheckSignatures(staged);

                if (IsRunning()) throw new InvalidOperationException($"{Spec.Name} is running. Close it, then install again.");
                SetJob("installing", 1, "Installing");
                Spec.BeforeSwap?.Invoke(staged, InstallDir);
                SwapIn(staged);
                var marker = new ManagedMarker
                {
                    Source = "https://github.com/" + Spec.Repo,
                    Tag = release.Tag,
                    Asset = release.AssetName,
                    Sha256 = sha,
                    Signature = signature,
                    MainSha256 = GitHubReleases.HashFile(MainExePath),
                    InstalledAt = DateTime.UtcNow
                };
                File.WriteAllText(MarkerPath, JsonSerializer.Serialize(marker, Json));
                onInstalled?.Invoke(release);
                SetJob("done", 1, $"{Spec.Name} {release.Version} installed. SHA-256 verified. {signature}.");
            }
            catch (OperationCanceledException)
            {
                SetJob("error", 0, "Cancelled.");
            }
            catch (Exception ex)
            {
                SetJob("error", 0, ex.Message);
            }
            finally
            {
                try
                {
                    AppsPaths.GuardNoLinks(work);
                    if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
                }
                catch
                {
                    // Left for the next install to clear.
                }
            }
        });
    }

    /// <summary>Checks every .exe/.dll in <paramref name="folder"/>; returns a one-line summary. Throws when a signature is invalid.</summary>
    private string CheckSignatures(string folder)
    {
        int signed = 0, unsigned = 0;
        string signer = "";
        string main = Path.GetFullPath(Path.Combine(folder, Spec.MainExe));
        var (mainState, mainSigner, mainError) = AppsAuthenticode.Check(main, checkRevocation: true);
        if (mainState == AppsAuthenticode.State.Invalid)
        {
            throw new InvalidOperationException($"{Path.GetFileName(main)} has a signature Windows rejects ({mainError}). Not installed.");
        }
        if (Spec.ExpectedSigner != null && (mainState != AppsAuthenticode.State.Valid
                || !mainSigner.Contains(Spec.ExpectedSigner, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"{Path.GetFileName(main)} is not signed by {Spec.ExpectedSigner} as expected. Not installed.");
        }
        if (mainState == AppsAuthenticode.State.Valid) { signed++; signer = mainSigner; }
        else unsigned++;

        foreach (string file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
        {
            if (!(file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) continue;
            if (Path.GetFullPath(file).Equals(main, StringComparison.OrdinalIgnoreCase)) continue;
            // Revocation is checked online for the main program only; the rest are checked offline (fast) for a broken signature.
            var (state, who, error) = AppsAuthenticode.Check(file, checkRevocation: false);
            switch (state)
            {
                case AppsAuthenticode.State.Valid:
                    signed++;
                    if (signer.Length == 0) signer = who;
                    break;
                case AppsAuthenticode.State.NotSigned:
                    unsigned++;
                    break;
                default:
                    throw new InvalidOperationException($"{Path.GetFileName(file)} has a signature Windows rejects ({error}). Not installed.");
            }
        }
        if (mainState == AppsAuthenticode.State.Valid && unsigned == 0) return "Signed by " + signer;
        if (mainState == AppsAuthenticode.State.Valid) return $"Signed by {signer} ({unsigned} unsigned helper file(s), covered by the SHA-256)";
        return signed > 0 ? $"Main program not code-signed ({signed} signed file(s)); verified by SHA-256" : "Not code-signed by upstream; verified by SHA-256";
    }

    /// <summary>Replaces the managed copy with <paramref name="staged"/>, keeping <see cref="ManagedAppSpec.Keep"/>. The app must not be running.</summary>
    private void SwapIn(string staged)
    {
        string root = InstallDir;
        AppsPaths.GuardNoLinks(root, staged);
        Directory.CreateDirectory(root);
        var keep = new HashSet<string>(Spec.Keep, StringComparer.OrdinalIgnoreCase);
        foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToList())
        {
            if (keep.Contains(Path.GetFileName(entry))) continue;
            AppsPaths.DeleteWithRetry(entry);
        }
        foreach (string entry in Directory.EnumerateFileSystemEntries(staged))
        {
            string name = Path.GetFileName(entry);
            string to = Path.Combine(root, name);
            if (keep.Contains(name) && (File.Exists(to) || Directory.Exists(to))) continue; // The user's data wins over the download's copy.
            if (Directory.Exists(entry)) Directory.Move(entry, to);
            else File.Move(entry, to, overwrite: true);
        }
        try { Directory.Delete(staged, recursive: true); } catch { }
    }

    // ---------- Uninstall ----------

    /// <summary>Closes and removes the managed copy; the <see cref="ManagedAppSpec.Keep"/> entries too unless <paramref name="keepData"/>.</summary>
    public void StartUninstall(bool keepData, Action? onRemoved = null)
    {
        if (Busy) return;
        _ = Task.Run(() =>
        {
            try
            {
                string root = InstallDir;
                if (Directory.Exists(root))
                {
                    AppsPaths.GuardNoLinks(root);
                    if (IsRunning()) CloseAll();
                    Spec.BeforeUninstall?.Invoke(root, keepData);
                    var keep = new HashSet<string>(Spec.Keep, StringComparer.OrdinalIgnoreCase);
                    foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToList())
                    {
                        if (keepData && keep.Contains(Path.GetFileName(entry))) continue;
                        AppsPaths.DeleteWithRetry(entry);
                    }
                    if (!Directory.EnumerateFileSystemEntries(root).Any()) AppsPaths.DeleteWithRetry(root);
                }
                onRemoved?.Invoke();
                SetJob("idle", 0, "");
            }
            catch (Exception ex)
            {
                SetJob("error", 0, "Uninstall failed: " + ex.Message);
            }
        });
    }

    /// <summary>The state block every app tab shows (hero, install card).</summary>
    public object Snapshot()
    {
        var marker = Installed ? ReadMarker() : null;
        var latest = Latest;
        return new
        {
            installed = Installed,
            version = InstalledVersion(),
            installDir = InstallDir,
            latest = latest == null ? null : new
            {
                tag = latest.Tag,
                version = latest.Version,
                prerelease = latest.Prerelease,
                published = latest.Published,
                url = latest.HtmlUrl,
                asset = latest.AssetName,
                size = latest.Size,
                sha256 = latest.Sha256
            },
            checking = Checking,
            checkError = CheckError,
            updateAvailable = UpdateAvailable,
            beta = IncludeBeta,
            job = new { state = JobState, progress = JobProgress, message = JobMessage },
            verified = new { tag = marker?.Tag ?? "", sha256 = marker?.Sha256 ?? "", signature = marker?.Signature ?? "" }
        };
    }

    public void Dispose() => _jobCts?.Cancel();
}
