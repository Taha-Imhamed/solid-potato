using System.Diagnostics;
using System.IO;
using System.Text;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>
/// "Build from source": downloads the source of a release tag from GitHub and runs upstream's own release command
/// (<c>cargo build --release --locked -p rf-app -p rf-dialog -p rf-shellguard -p rf-elevate -p rf-launcher</c>, from
/// .github/workflows/release.yml), streaming its log.
///
/// The build always runs as the normal user: build scripts are code from the internet and must never run with the dashboard's
/// administrator rights. Elevated, the script is opened through UserLauncher (Explorer, unelevated; a console window shows it);
/// not elevated, it runs hidden. Either way the output goes to build.log, which is followed, and exit.txt marks the end.
/// </summary>
internal sealed class RustyFilesSourceBuild
{
    private readonly object _lock = new();
    private readonly List<string> _log = new();
    private CancellationTokenSource? _cts;
    private Process? _process;

    public string State { get; private set; } = "idle"; // idle, downloading, extracting, building, done, failed
    public double Progress { get; private set; }
    public string Tag { get; private set; } = "";
    public string Error { get; private set; } = "";
    public string OutputDir { get; private set; } = "";
    public bool Busy => State is "downloading" or "extracting" or "building";

    public event Action? Changed;
    public event Action<string[]>? Lines;

    // ---------- Toolchain ----------

    public sealed record Toolchain(bool Cargo, string CargoPath, string CargoVersion, string RustcVersion, bool Git, bool Msvc);

    public static Toolchain Detect()
    {
        string? cargo = FindOnPath("cargo.exe");
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", "cargo.exe");
        if (cargo == null && File.Exists(home)) cargo = home;
        string cargoVersion = cargo != null ? RunQuick(cargo, "--version") : "";
        string rustc = cargo != null ? Path.Combine(Path.GetDirectoryName(cargo)!, "rustc.exe") : "";
        string rustcVersion = File.Exists(rustc) ? RunQuick(rustc, "--version") : "";
        bool git = FindOnPath("git.exe") != null;
        return new Toolchain(cargo != null, cargo ?? "", cargoVersion, rustcVersion, git, HasMsvc());
    }

    private static string? FindOnPath(string exe)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string p = Path.Combine(dir.Trim().Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch
            {
                // A malformed PATH entry.
            }
        }
        return null;
    }

    /// <summary>Visual Studio (Build Tools) with the C++ x64 tools, via vswhere.</summary>
    private static bool HasMsvc()
    {
        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return false;
        return RunQuick(vswhere, "-products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath").Length > 0;
    }

    /// <summary>Runs a version query of a tool we only read from (no shell, no window), at most 5 s.</summary>
    private static string RunQuick(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return "";
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } }
            return output.Trim().Split('\n').FirstOrDefault()?.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    // ---------- Build ----------

    public string[] LogTail(int n)
    {
        lock (_lock) return _log.Skip(Math.Max(0, _log.Count - n)).ToArray();
    }

    public void Start(string tag, Toolchain tools)
    {
        if (Busy) return;
        if (!tools.Cargo) { Fail("cargo was not found."); return; }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Tag = tag;
        Error = "";
        OutputDir = "";
        lock (_lock) _log.Clear();
        _ = Task.Run(async () =>
        {
            try
            {
                await RunAsync(tag, tools, ct);
            }
            catch (OperationCanceledException)
            {
                Fail("Cancelled.");
            }
            catch (Exception ex)
            {
                Fail(ex.Message);
            }
        });
    }

    public void Cancel()
    {
        _cts?.Cancel();
        try
        {
            // Our own hidden build (not elevated). Elevated, the build runs in its own console window: closing it stops it.
            if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Already finished.
        }
    }

    private async Task RunAsync(string tag, Toolchain tools, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(tag, @"^v?[0-9A-Za-z.\-]+$")) throw new InvalidOperationException("Bad tag.");
        string work = Path.Combine(RustyFilesApp.BuildRoot, tag);
        RustyFilesApp.GuardNoLinks(work);
        Directory.CreateDirectory(work);

        // 1. Source of the tag (GitHub's archive of the tagged commit).
        Set("downloading", 0);
        Append($"Downloading the source of {tag} from {RustyFilesApp.RepoUrl} ...");
        string zip = Path.Combine(work, "source.zip");
        string url = $"https://codeload.github.com/{RustyFilesApp.Repo}/zip/refs/tags/{tag}";
        string sha = await RustyFilesInstaller.DownloadAsync(url, zip, 2L * 1024 * 1024 * 1024, p => Set("downloading", p), ct);
        Append($"Source archive SHA-256 {sha}");

        Set("extracting", 0);
        Append("Unpacking ...");
        string src = Path.Combine(work, "src");
        await Task.Run(() => RustyFilesInstaller.Extract(zip, src), ct);
        try { File.Delete(zip); } catch { }
        string? top = Directory.GetDirectories(src).FirstOrDefault(d => File.Exists(Path.Combine(d, "Cargo.toml")));
        if (top == null) throw new InvalidOperationException("The source archive has no Cargo.toml.");

        // 2. Build script: upstream's release command; output to build.log, exit code to exit.txt.
        string log = Path.Combine(work, "build.log");
        string exitFile = Path.Combine(work, "exit.txt");
        foreach (string f in new[] { log, exitFile }) { try { File.Delete(f); } catch { } }
        string script = Path.Combine(work, "build.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("title Building RustyFiles " + tag + " (MultiKey Dashboard)");
        sb.AppendLine($"cd /d \"{top}\"");
        sb.AppendLine($"echo Building RustyFiles {tag} with \"{tools.CargoPath}\". Close this window to stop.");
        sb.AppendLine($"\"{tools.CargoPath}\" build --release --locked -p rf-app -p rf-dialog -p rf-shellguard -p rf-elevate -p rf-launcher > \"{log}\" 2>&1");
        sb.AppendLine($"echo %ERRORLEVEL% > \"{exitFile}\"");
        File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));

        Set("building", 0);
        Append("cargo build --release --locked -p rf-app -p rf-dialog -p rf-shellguard -p rf-elevate -p rf-launcher");
        if (ModuleHost.Elevated)
        {
            string? err = UserLauncher.Open(script);
            if (err != null) throw new InvalidOperationException(err);
            Append("Started as the normal user in its own window (never with administrator rights).");
        }
        else
        {
            _process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = $"/d /c \"\"{script}\"\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = top
            });
        }

        // 3. Follow the log until exit.txt appears.
        long offset = 0;
        var startedAt = DateTime.UtcNow;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            offset = Follow(log, offset);
            if (File.Exists(exitFile))
            {
                await Task.Delay(300, ct);
                Follow(log, offset);
                break;
            }
            if (_process is { HasExited: true } && !File.Exists(exitFile)) throw new InvalidOperationException("The build stopped.");
            if (DateTime.UtcNow - startedAt > TimeSpan.FromHours(3)) throw new InvalidOperationException("The build took over 3 hours.");
            await Task.Delay(1000, ct);
        }
        string code = File.ReadAllText(exitFile).Trim();
        string release = Path.Combine(top, "target", "release");
        if (code != "0" || !File.Exists(Path.Combine(release, "rustyfiles.exe")))
        {
            throw new InvalidOperationException($"cargo exited with code {code}. See the log.");
        }
        OutputDir = release;
        Append("Build finished: " + release);
        Set("done", 1);
    }

    private long Follow(string log, long offset)
    {
        try
        {
            if (!File.Exists(log)) return offset;
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= offset) return offset;
            fs.Seek(offset, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string text = reader.ReadToEnd();
            int lastNl = text.LastIndexOf('\n');
            if (lastNl < 0) return offset;
            string complete = text[..(lastNl + 1)];
            var lines = complete.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            Append(lines);
            return offset + Encoding.UTF8.GetByteCount(complete);
        }
        catch
        {
            return offset;
        }
    }

    /// <summary>
    /// Installs the built programs as the managed copy (portable layout: <c>.portable</c> + <c>current\</c>, <c>data\</c> kept).
    /// There is no Update.exe in a source build, so RustyFiles' own updater does not replace it.
    /// </summary>
    public string InstallBuilt()
    {
        if (State != "done" || OutputDir.Length == 0) throw new InvalidOperationException("No finished build.");
        string staged = Path.Combine(RustyFilesApp.AppsRoot, "rustyfiles.staged");
        RustyFilesApp.GuardNoLinks(staged, OutputDir);
        if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true);
        string current = Path.Combine(staged, "current");
        Directory.CreateDirectory(current);
        foreach (string name in new[] { "rustyfiles.exe", "directlook.exe", "rustyfiles_dialog.dll", "rustyfiles-shellguard.exe", "rustyfiles-elevated.exe" })
        {
            string from = Path.Combine(OutputDir, name);
            if (File.Exists(from)) File.Copy(from, Path.Combine(current, name));
        }
        string license = Path.Combine(OutputDir, "..", "..", "LICENSE");
        if (File.Exists(license)) File.Copy(license, Path.Combine(current, "LICENSE"));
        File.WriteAllText(Path.Combine(staged, ".portable"), "");
        RustyFilesInstaller.SwapIn(staged);
        return Tag;
    }

    private void Set(string state, double progress)
    {
        State = state;
        Progress = progress;
        Changed?.Invoke();
    }

    private void Fail(string message)
    {
        Error = message;
        Append("Error: " + message);
        Set("failed", 0);
    }

    private void Append(params string[] lines)
    {
        if (lines.Length == 0) return;
        lock (_lock)
        {
            _log.AddRange(lines);
            if (_log.Count > 2000) _log.RemoveRange(0, _log.Count - 2000);
        }
        Lines?.Invoke(lines);
    }
}
