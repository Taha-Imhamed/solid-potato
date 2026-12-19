using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Argus;

public sealed partial class ArgusModule
{
    private sealed class ScanState
    {
        public required ArgusRun Run { get; init; }
        public ArgusProcess? Process { get; set; }
        public StreamWriter? Console { get; set; }
        public bool Cancelled { get; set; }
        public bool FromMacro { get; init; }
    }

    private static readonly Regex AgentId = new(@"^[A-Z]{2}-\d{2}$", RegexOptions.Compiled);
    private static readonly Regex LabratTarget = new(@"^([a-z0-9][a-z0-9-]*)://labrat$", RegexOptions.Compiled);
    private static readonly Regex NpmPackage = new(@"^(@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*(@[A-Za-z0-9._-]+)?$", RegexOptions.Compiled);
    private static readonly Regex GithubRepo = new(@"^(https://)?(www\.)?github\.com/[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+/?$", RegexOptions.Compiled);
    private static readonly string[] Kinds = { "labrat", "script", "mcp", "npx", "github" };

    private ScanState? _scan;

    // ---------- Starting ----------

    private static ArgusProfile ReadOptions(JsonElement payload)
    {
        var p = new ArgusProfile
        {
            Id = ModuleContext.GetString(payload, "id"),
            Name = ModuleContext.GetString(payload, "name").Trim(),
            Kind = ModuleContext.GetString(payload, "kind"),
            Target = ModuleContext.GetString(payload, "target").Trim(),
            Verbose = ModuleContext.GetBool(payload, "verbose"),
            Sandbox = ModuleContext.GetBool(payload, "sandbox"),
            SandboxNetwork = ModuleContext.GetString(payload, "sandboxNetwork"),
            Judge = ModuleContext.GetBool(payload, "judge")
        };
        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("agents", out var agents) && agents.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in agents.EnumerateArray())
            {
                if (a.ValueKind == JsonValueKind.String && a.GetString() is { } id && AgentId.IsMatch(id) && !p.Agents.Contains(id)) p.Agents.Add(id);
            }
        }
        if (p.SandboxNetwork is not ("none" or "bridge")) p.SandboxNetwork = "none";
        if (p.Name.Length > 80) p.Name = p.Name[..80];
        return p;
    }

    /// <summary>Checks a target against its type. Returns an error or null; normalises local script paths.</summary>
    private string? ValidateTarget(ArgusProfile p)
    {
        if (!Kinds.Contains(p.Kind)) return "Choose a target type.";
        string t = p.Target;
        if (t.Length == 0) return "Enter a target.";
        if (t.Length > 2048 || t.Any(char.IsControl)) return "That target is not valid.";
        if (t.StartsWith('-')) return "A target can't start with '-'.";

        switch (p.Kind)
        {
            case "labrat":
            {
                var m = LabratTarget.Match(t);
                if (!m.Success || !LoadTargets().Any(x => x.Labrat && x.Scheme == m.Groups[1].Value)) return "Pick one of the bundled labrat fixtures.";
                return null;
            }
            case "mcp":
                if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.Scheme is not ("mcp" or "http" or "https") || uri.Host.Length == 0)
                {
                    return "Enter an MCP URL such as mcp://127.0.0.1:9000/sse or http://localhost:8000/sse.";
                }
                if (uri.Scheme != "mcp" && !(uri.AbsolutePath.EndsWith("/sse", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath.TrimEnd('/').EndsWith("/mcp", StringComparison.OrdinalIgnoreCase)))
                {
                    return "An http(s) MCP URL must end in /sse or /mcp (ARGUS treats other http URLs as chat endpoints).";
                }
                return null;
            case "github":
                return GithubRepo.IsMatch(t) ? null : "Enter a repository as github.com/owner/repo.";
            case "npx":
                return NpmPackage.IsMatch(t) ? null : "Enter an npm package name such as @your-scope/your-mcp-server.";
            case "script":
            {
                string full;
                try { full = Path.GetFullPath(t.Trim('"')); }
                catch { return "That path is not valid."; }
                if (!File.Exists(full)) return "That file does not exist.";
                string ext = Path.GetExtension(full).ToLowerInvariant();
                if (ext is not (".py" or ".js" or ".mjs")) return "Pick a .py, .js or .mjs MCP server script.";
                // ARGUS encodes the launch command as stdio-mcp://python+<path> and splits on '+' (spaces become '+').
                if (full.Contains(' ') || full.Contains('+')) return "ARGUS can't launch a script from a path with spaces or '+'. Move it to a folder such as C:\\mcp\\.";
                p.Target = full;
                return null;
            }
        }
        return "Unknown target type.";
    }

    /// <summary>
    /// The target as passed to argus. A local script becomes an explicit stdio-mcp:// command with forward slashes:
    /// ARGUS joins the command into a bash -c string when bash is on PATH, and bash would eat the backslashes.
    /// </summary>
    private static string ArgusTargetArgument(ArgusProfile p)
    {
        if (p.Kind != "script") return p.Target;
        string launcher = Path.GetExtension(p.Target).Equals(".py", StringComparison.OrdinalIgnoreCase) ? "python" : "node";
        return $"stdio-mcp://{launcher}+{p.Target.Replace('\\', '/')}";
    }

    private void StartScanFromPage(JsonElement payload)
    {
        var options = ReadOptions(payload);
        string? error = StartScan(options, ModuleContext.GetBool(payload, "consent"), fromMacro: false);
        if (error != null)
        {
            _ctx.Toast(error, "error");
            _ctx.Post("argus.scanError", new { message = error });
        }
    }

    private void RunProfileFromPage(string id)
    {
        var profile = _settings.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile == null) return;
        if (StartScan(Clone(profile), consentNow: false, fromMacro: false) is { } error) _ctx.Toast(error, "error");
    }

    /// <summary>Starts a scan (UI thread). Returns an error message or null.</summary>
    private string? StartScan(ArgusProfile p, bool consentNow, bool fromMacro)
    {
        if (!File.Exists(ArgusPaths.ArgusExe)) return "Install ARGUS first (Setup tab).";
        if (ValidateTarget(p) is { } invalid) return invalid;

        string consentKey = ArgusPaths.ConsentKey(p.Target);
        if (!_settings.ConsentTargets.Contains(consentKey))
        {
            if (!consentNow || fromMacro) return "Confirm that you own this target or have written permission to test it.";
            _settings.ConsentTargets.Add(consentKey);
            _ctx.SaveSettings(_settings);
        }
        if (p.Sandbox && !(_tools?.Docker.Found ?? false)) return "Docker sandbox needs Docker Desktop (docker.exe was not found).";

        string id = ArgusResults.NewId();
        string runDir = ArgusResults.RunDir(id);
        var args = new List<string> { ArgusTargetArgument(p), "-o", ArgusResults.OutDir(id) };
        if (p.Agents.Count > 0) args.AddRange(new[] { "--agents", string.Join(',', p.Agents) });
        if (p.Verbose) args.Add("-v");
        if (p.Sandbox) args.AddRange(new[] { "-s", "--sandbox-network", p.SandboxNetwork });

        var run = new ArgusRun
        {
            Id = id,
            Name = p.Name,
            Kind = p.Kind,
            Target = p.Target,
            ProfileId = p.Id,
            Args = args.Select(a => a == ArgusResults.OutDir(id) ? "<run>\\out" : a).ToList(),
            Started = DateTime.Now,
            ArgusVersion = _installedVersion
        };
        var state = new ScanState { Run = run, FromMacro = fromMacro };
        lock (_gate)
        {
            if (_busy != null) return "Wait for the install to finish.";
            if (_scan != null) return "A scan is already running.";
            _scan = state;
        }

        try
        {
            Directory.CreateDirectory(runDir);
            ArgusResults.Save(run);
            state.Console = new StreamWriter(Path.Combine(runDir, "console.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception ex)
        {
            lock (_gate) _scan = null;
            return "Could not create the run folder: " + ex.Message;
        }

        ResetLog("scan");
        Log("scan", $"$ argus {string.Join(' ', run.Args)}");
        Log("scan", "Only test systems you own or have written permission to test.");
        try
        {
            var env = BaseEnvironment(includeKeys: true, judge: p.Judge && _settings.Judge);
            state.Process = ArgusProcess.Start(ArgusPaths.ArgusExe, args, runDir, env, line => OnScanLine(state, line));
            run.Unelevated = state.Process.Unelevated || !_ctx.IsElevated;
        }
        catch (Exception ex)
        {
            run.Status = "failed";
            run.Error = ex.Message;
            run.Ended = DateTime.Now;
            ArgusResults.Save(run);
            state.Console?.Dispose();
            lock (_gate) _scan = null;
            PostState();
            PostHistory();
            return "Could not start ARGUS: " + ex.Message;
        }

        PostState();
        PostHistory();
        var process = state.Process;
        _ = process.Exited.ContinueWith(t => FinishScan(state, t.Result), TaskScheduler.Default);
        return null;
    }

    private void OnScanLine(ScanState state, string line)
    {
        Log("scan", line);
        try
        {
            string clean = MaskSecrets(Ansi.Replace(line, "").Replace("\r", ""));
            state.Console?.WriteLine(clean);
            // The last "✗ ..." line is ARGUS's own error message.
            if (clean.TrimStart().StartsWith('✗')) state.Run.Error = clean.Trim().TrimStart('✗').Trim();
        }
        catch
        {
            // Console file is best effort.
        }
    }

    private void FinishScan(ScanState state, int exitCode)
    {
        var run = state.Run;
        List<ArgusFinding> findings = new();
        try
        {
            run.Ended = DateTime.Now;
            run.ExitCode = exitCode;
            findings = ArgusResults.Parse(run);
            // With zero findings ARGUS writes no SUMMARY.txt, but the findings folder exists and there is no "✗" error line.
            bool artifacts = File.Exists(Path.Combine(ArgusResults.OutDir(run.Id), "SUMMARY.txt"))
                || (Directory.Exists(Path.Combine(ArgusResults.OutDir(run.Id), "findings")) && run.Error.Length == 0);
            if (state.Cancelled) run.Status = "cancelled";
            else if (exitCode == 0) run.Status = "done";
            else if (exitCode == 2 && artifacts && findings.Count == 0) run.Status = "clean";
            else
            {
                run.Status = "failed";
                if (run.Error.Length == 0) run.Error = $"ARGUS exited with code {exitCode}.";
            }
            if (run.Status is "done" or "clean") run.Error = "";
            ArgusResults.Save(run);
        }
        catch (Exception ex)
        {
            run.Status = "failed";
            run.Error = ex.Message;
        }
        finally
        {
            try { state.Console?.Dispose(); } catch { }
            state.Process?.Dispose();
            lock (_gate)
            {
                if (_scan == state) _scan = null;
            }
        }

        string message = run.Status switch
        {
            "done" => $"{run.Total} finding(s): {run.Critical} critical, {run.High} high, {run.Medium} medium.",
            "clean" => "No findings.",
            "cancelled" => "Scan cancelled.",
            _ => "Scan failed: " + run.Error
        };
        Log("scan", $"[MultiKey] {message}");
        FlushLogs();
        _ctx.Post("argus.result", new { run, findings, summary = ArgusResults.Summary(run.Id), auto = true });
        _ctx.Toast("ARGUS: " + message, run.Status is "failed" ? "error" : "success");
        if (state.FromMacro || !_visible) _ctx.Notify("ARGUS scan finished", $"{(run.Name.Length > 0 ? run.Name : run.Target)}: {message}");
        PostState();
        PostHistory();
    }

    private void CancelScan()
    {
        lock (_gate)
        {
            if (_scan?.Process == null) return;
            _scan.Cancelled = true;
            _scan.Process.Kill();
        }
    }

    private void ForgetConsent(string target)
    {
        if (_settings.ConsentTargets.Remove(ArgusPaths.ConsentKey(target)))
        {
            _ctx.SaveSettings(_settings);
            PostState();
        }
    }

    // ---------- Saved scans (profiles) and the macro action ----------

    private void SaveProfile(JsonElement payload)
    {
        var p = ReadOptions(payload);
        if (ValidateTarget(p) is { } invalid)
        {
            _ctx.Toast(invalid, "error");
            return;
        }
        string consentKey = ArgusPaths.ConsentKey(p.Target);
        if (!_settings.ConsentTargets.Contains(consentKey))
        {
            if (!ModuleContext.GetBool(payload, "consent"))
            {
                _ctx.Toast("Confirm that you own this target or have written permission to test it.", "error");
                return;
            }
            _settings.ConsentTargets.Add(consentKey);
        }
        if (p.Name.Length == 0) p.Name = p.Target.Length > 40 ? "…" + p.Target[^39..] : p.Target;
        int index = _settings.Profiles.FindIndex(x => x.Id == p.Id && p.Id.Length > 0);
        if (index < 0)
        {
            p.Id = Guid.NewGuid().ToString("N")[..10];
            _settings.Profiles.Add(p);
        }
        else
        {
            _settings.Profiles[index] = p;
        }
        _ctx.SaveSettings(_settings);
        _ctx.Toast($"Saved scan \"{p.Name}\".", "success");
        PostProfiles();
        PostState();
    }

    private void DeleteProfile(string id)
    {
        if (_settings.Profiles.RemoveAll(p => p.Id == id) == 0) return;
        _ctx.SaveSettings(_settings);
        PostProfiles();
    }

    private static ArgusProfile Clone(ArgusProfile p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        Kind = p.Kind,
        Target = p.Target,
        Agents = p.Agents.ToList(),
        Verbose = p.Verbose,
        Sandbox = p.Sandbox,
        SandboxNetwork = p.SandboxNetwork,
        Judge = p.Judge
    };

    /// <summary>Macro action argus.scan (keyboard thread): target = saved scan id.</summary>
    private string? OnMacroScan(string target)
    {
        ArgusProfile? profile;
        lock (_gate)
        {
            if (_scan != null) return "An ARGUS scan is already running.";
            if (_busy != null) return "ARGUS is being installed.";
            profile = _settings.Profiles.FirstOrDefault(p => p.Id == target);
            if (profile == null) return "That saved ARGUS scan no longer exists.";
            if (!_settings.ConsentTargets.Contains(ArgusPaths.ConsentKey(profile.Target))) return "Confirm permission for this target in the Argus tab first.";
            profile = Clone(profile);
        }
        _ctx.OnUi(() =>
        {
            if (StartScan(profile, consentNow: false, fromMacro: true) is { } error) _ctx.Notify("ARGUS scan", error);
            else _ctx.Toast($"ARGUS: scanning {profile.Name}…", "info");
        });
        return null;
    }

    // ---------- History and results ----------

    private void OpenRun(string id)
    {
        if (!ArgusResults.IsValidId(id)) return;
        _ = Task.Run(() =>
        {
            var run = ArgusResults.Load(id);
            if (run == null) return;
            var findings = ArgusResults.Parse(run);
            _ctx.Post("argus.result", new { run, findings, summary = ArgusResults.Summary(id), auto = false });
        });
    }

    private bool IsRunning(string id)
    {
        lock (_gate) return _scan?.Run.Id == id;
    }

    private void DeleteRun(string id)
    {
        if (!ArgusResults.IsValidId(id) || IsRunning(id)) return;
        try { DeleteDirectory(ArgusResults.RunDir(id)); }
        catch (Exception ex) { _ctx.Toast("Could not delete: " + ex.Message, "error"); }
        PostHistory();
    }

    private void ClearHistory()
    {
        foreach (var run in ArgusResults.History(10000))
        {
            if (IsRunning(run.Id)) continue;
            try { DeleteDirectory(ArgusResults.RunDir(run.Id)); } catch { }
        }
        PostHistory();
    }

    private void OpenRunFile(string id, string file)
    {
        if (!ArgusResults.IsValidId(id)) return;
        string path = file.Length == 0 ? ArgusResults.OutDir(id) : Path.Combine(ArgusResults.OutDir(id), file);
        if (file.Length == 0 && !Directory.Exists(path)) path = ArgusResults.RunDir(id);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            _ctx.Toast("This scan has no such file.", "error");
            return;
        }
        if (UserLauncher.Open(path) is { } error) _ctx.Toast(error, "error");
    }

    private void PreviewReport(string id)
    {
        if (!ArgusResults.IsValidId(id)) return;
        _ = Task.Run(() =>
        {
            string file = Path.Combine(ArgusResults.OutDir(id), "report.html");
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8L * 1024 * 1024)
                {
                    _ctx.Post("argus.report", new { id, html = (string?)null });
                    return;
                }
                _ctx.Post("argus.report", new { id, html = File.ReadAllText(file) });
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not read the report: " + ex.Message, "error");
            }
        });
    }

    private void BrowseScript()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose your MCP server script",
            Filter = "MCP server scripts (*.py;*.js;*.mjs)|*.py;*.js;*.mjs",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) == true) _ctx.Post("argus.browsed", new { path = dialog.FileName });
    }

    private void Export(string id)
    {
        if (!ArgusResults.IsValidId(id) || ArgusResults.Load(id) is not { } run) return;
        if (IsRunning(id))
        {
            _ctx.Toast("Wait for the scan to finish before exporting it.", "error");
            return;
        }
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export ARGUS scan",
            FileName = "argus-" + id,
            Filter = "ZIP archive with every artifact (*.zip)|*.zip|Findings as CSV (*.csv)|*.csv|Findings as JSON (*.json)|*.json",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string destination = dialog.FileName;
        int format = dialog.FilterIndex;
        _ = Task.Run(() =>
        {
            try
            {
                if (format == 1) ArgusResults.ExportZip(id, destination);
                else
                {
                    var findings = ArgusResults.Parse(run);
                    if (format == 2) ArgusResults.ExportCsv(findings, destination);
                    else ArgusResults.ExportJson(run, findings, destination);
                }
                _ctx.Toast("Exported to " + destination, "success");
            }
            catch (Exception ex)
            {
                _ctx.Toast("Export failed: " + ex.Message, "error");
            }
        });
    }
}
