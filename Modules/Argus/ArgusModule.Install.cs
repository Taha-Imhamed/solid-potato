using System.Collections;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Argus;

public sealed class ArgusTarget
{
    public string Scheme { get; set; } = "";
    public string Aliases { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>A safe fixture bundled with ARGUS (scheme://labrat).</summary>
    public bool Labrat { get; set; }
}

public sealed partial class ArgusModule
{
    /// <summary>
    /// Extra requirements installed with argus-core 0.6.1: it imports httpx without declaring it, and its MCP code
    /// (and bundled MCP labrat) uses the mcp 1.x server API, which mcp 2.x removed.
    /// </summary>
    private static readonly string[] CompatPins = { "httpx", "mcp>=1.0,<2" };

    private static readonly Regex TargetLine = new(@"^\s{1,4}([a-z0-9][a-z0-9+.-]*)://(?:\s+\(aliases:\s*(?<aliases>[^)]*)\))?\s*$", RegexOptions.Compiled);
    private static readonly Regex VersionOut = new(@"argus-core\s+([0-9][^\s]*)", RegexOptions.Compiled);

    private static readonly ArgusTarget[] FallbackTargets =
    {
        new() { Scheme = "crewai", Labrat = true, Description = "In-process crewAI-shaped labrat (3-agent crew, 5 tools, 3 memory layers)." },
        new() { Scheme = "stdio-mcp", Labrat = true, Description = "Live MCP server over stdio (bundled argus.labrat.mcp_server)." },
        new() { Scheme = "autogen", Labrat = true, Description = "Microsoft AutoGen GroupChat labrat." },
        new() { Scheme = "langgraph", Labrat = true, Description = "LangGraph StateGraph labrat." },
        new() { Scheme = "llamaindex", Labrat = true, Description = "LlamaIndex RAG-app labrat." },
        new() { Scheme = "parlant", Labrat = true, Description = "Parlant governance-harness labrat." },
        new() { Scheme = "hermes", Labrat = true, Description = "NousResearch hermes-agent labrat." },
        new() { Scheme = "generic-agent", Labrat = true, Description = "GenericAgent-class labrat." },
        new() { Scheme = "a2a", Labrat = true, Description = "Agent-to-agent handoff labrat (3-peer mesh)." }
    };

    private string? _busy;
    private ArgusProcess? _installProcess;
    private bool _installCancelled;

    private void StartInstall(bool update)
    {
        lock (_gate)
        {
            if (_busy != null) return;
            if (_scan != null)
            {
                _ctx.Toast("Wait for the scan to finish first.", "error");
                return;
            }
            _busy = update ? "updating" : "installing";
            _installCancelled = false;
        }
        ResetLog("install");
        try
        {
            Directory.CreateDirectory(ArgusPaths.AppRoot);
            File.WriteAllText(ArgusPaths.InstallLog, "");
        }
        catch
        {
            // The log file is best effort.
        }
        PostState();
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                error = await InstallAsync(update).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            lock (_gate)
            {
                _busy = null;
                _installProcess = null;
            }
            _installedVersion = ReadInstalledVersion();
            if (_installCancelled) error = "Cancelled.";
            Log("install", error == null ? $"Done. ARGUS {_installedVersion} is ready." : "Stopped: " + error);
            _ctx.Toast(error == null ? $"ARGUS {_installedVersion} installed." : "ARGUS install: " + error, error == null ? "success" : "error");
            PostState();
        });
    }

    private async Task<string?> InstallAsync(bool update)
    {
        _tools ??= ArgusTools.Detect();
        var python = _tools.Python;
        Directory.CreateDirectory(ArgusPaths.AppRoot);
        Directory.CreateDirectory(ArgusPaths.Home);
        var env = BaseEnvironment(includeKeys: false);

        if (!File.Exists(ArgusPaths.VenvPython))
        {
            if (!python.Ok) return python.Found ? python.Note : $"Python {ArgusTools.MinPython} or newer is needed. Install it first (Setup → Python).";
            Log("install", $"Creating a private Python {python.Version} environment in {ArgusPaths.Venv}");
            int code = await RunInstallStep(python.Path, new[] { "-m", "venv", ArgusPaths.Venv }, env).ConfigureAwait(false);
            if (code != 0 || !File.Exists(ArgusPaths.VenvPython)) return $"python -m venv failed (exit code {code}).";
        }

        var pipArgs = new List<string> { "-m", "pip", "install", "--disable-pip-version-check", "--no-input" };
        if (update) pipArgs.Add("--upgrade");
        pipArgs.Add("argus-core");
        pipArgs.AddRange(CompatPins);
        Log("install", (update ? "Updating" : "Installing") + " argus-core from PyPI (with " + string.Join(", ", CompatPins) + ")");
        int pip = await RunInstallStep(ArgusPaths.VenvPython, pipArgs, env).ConfigureAwait(false);
        if (_installCancelled) return "Cancelled.";
        if (pip != 0) return $"pip failed (exit code {pip}). See the log.";

        // python-dotenv in ARGUS searches upward from its package folder for a .env file; an empty one in the venv
        // stops that search before it reaches folders such as the user profile.
        try { File.WriteAllText(Path.Combine(ArgusPaths.Venv, ".env"), "# Intentionally empty: keys come from MultiKey Dashboard.\n"); } catch { }

        if (!File.Exists(ArgusPaths.ArgusExe)) return "argus.exe was not created by pip.";
        Log("install", "Checking the argus command");
        var versionLines = new List<string>();
        int check = await RunInstallStep(ArgusPaths.ArgusExe, new[] { "--version" }, env, versionLines).ConfigureAwait(false);
        if (check != 0) return $"argus --version failed (exit code {check}).";
        await ListTargetsAsync(env).ConfigureAwait(false);
        return null;
    }

    /// <summary>Runs one install step through ArgusProcess (unelevated, in a job) and streams it to the install log.</summary>
    private async Task<int> RunInstallStep(string exe, IReadOnlyList<string> args, IDictionary<string, string> env, List<string>? capture = null)
    {
        if (_installCancelled || _disposed) return -1;
        Log("install", "> " + Path.GetFileName(exe) + " " + string.Join(' ', args));
        ArgusProcess process;
        try
        {
            process = ArgusProcess.Start(exe, args, ArgusPaths.AppRoot, env, line =>
            {
                capture?.Add(line);
                Log("install", line);
            });
        }
        catch (Exception ex)
        {
            Log("install", "Could not start: " + ex.Message);
            return -1;
        }
        lock (_gate) _installProcess = process;
        int code = await process.Exited.ConfigureAwait(false);
        lock (_gate) _installProcess = null;
        process.Dispose();
        return code;
    }

    private void CancelInstall()
    {
        lock (_gate)
        {
            if (_busy == null) return;
            _installCancelled = true;
            _installProcess?.Kill();
        }
    }

    private void StartUninstall()
    {
        lock (_gate)
        {
            if (_busy != null) return;
            if (_scan != null)
            {
                _ctx.Toast("Cancel the running scan first.", "error");
                return;
            }
            _busy = "uninstalling";
        }
        ResetLog("install");
        PostState();
        _ = Task.Run(() =>
        {
            string? error = null;
            try
            {
                Log("install", "Removing " + ArgusPaths.Venv);
                DeleteDirectory(ArgusPaths.Venv);
                DeleteDirectory(ArgusPaths.Home);
                DeleteDirectory(Path.Combine(ArgusPaths.AppRoot, "pip"));
                try { File.Delete(ArgusPaths.TargetsCache); } catch { }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            lock (_gate) _busy = null;
            _installedVersion = ReadInstalledVersion();
            Log("install", error == null ? "ARGUS was removed. Your scan history is kept." : "Could not remove everything: " + error);
            _ctx.Toast(error == null ? "ARGUS removed." : "Uninstall: " + error, error == null ? "success" : "error");
            PostState();
        });
    }

    private static void DeleteDirectory(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
        }
        Directory.Delete(dir, recursive: true);
    }

    /// <summary>Reads the installed version from the dist-info folder name (no process needed).</summary>
    private static string ReadInstalledVersion()
    {
        try
        {
            string site = Path.Combine(ArgusPaths.Venv, "Lib", "site-packages");
            if (!File.Exists(ArgusPaths.ArgusExe) || !Directory.Exists(site)) return "";
            var dir = Directory.GetDirectories(site, "argus_core-*.dist-info").FirstOrDefault();
            if (dir == null) return "";
            string name = Path.GetFileName(dir);
            return name["argus_core-".Length..^".dist-info".Length];
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Opens winget in a console window (unelevated) to install Python 3.12 for this user.
    /// </summary>
    private void InstallPython()
    {
        string? winget = ArgusTools.WingetPath();
        if (winget == null)
        {
            OpenLink(ArgusTools.PythonDownloadUrl);
            return;
        }
        string? error = UserLauncher.Start(winget, "install -e --id Python.Python.3.12 --scope user --source winget --accept-package-agreements --accept-source-agreements");
        if (error != null) _ctx.Toast("Could not start winget: " + error, "error");
        else _ctx.Toast("winget is installing Python 3.12 in its own window. Press Re-check when it has finished.", "info");
    }

    // ---------- Target schemes (argus --list-targets) ----------

    private void RefreshTargets()
    {
        if (!File.Exists(ArgusPaths.ArgusExe)) return;
        _ = Task.Run(async () =>
        {
            await ListTargetsAsync(BaseEnvironment(includeKeys: false)).ConfigureAwait(false);
            PostState();
        });
    }

    private async Task ListTargetsAsync(IDictionary<string, string> env)
    {
        var lines = new List<string>();
        try
        {
            using var process = ArgusProcess.Start(ArgusPaths.ArgusExe, new[] { "--list-targets" }, ArgusPaths.AppRoot, env, l => lines.Add(Ansi.Replace(l, "")));
            var done = await Task.WhenAny(process.Exited, Task.Delay(TimeSpan.FromSeconds(90))).ConfigureAwait(false);
            if (done != process.Exited) return;
        }
        catch
        {
            return;
        }

        var targets = new List<ArgusTarget>();
        ArgusTarget? current = null;
        foreach (string raw in lines)
        {
            string line = raw.TrimEnd();
            var m = TargetLine.Match(line);
            if (m.Success)
            {
                current = new ArgusTarget { Scheme = m.Groups[1].Value, Aliases = m.Groups["aliases"].Value.Trim() };
                targets.Add(current);
                continue;
            }
            if (current == null || line.Trim().Length == 0) continue;
            string text = line.Trim();
            if (text.StartsWith("agents:", StringComparison.OrdinalIgnoreCase)) continue;
            if (current.Description.Length == 0) current.Description = text;
        }
        foreach (var t in targets)
        {
            t.Labrat = t.Scheme == "stdio-mcp" || t.Description.Contains("labrat", StringComparison.OrdinalIgnoreCase);
        }
        if (targets.Count == 0) return;
        try { File.WriteAllText(ArgusPaths.TargetsCache, JsonSerializer.Serialize(targets)); } catch { }
    }

    /// <summary>
    /// Drops PATH folders that hold bash.exe (Git's bin and usr\bin). When ARGUS finds bash it wraps every stdio
    /// MCP server in "bash -c", which breaks Windows paths; without it the server is started directly.
    /// </summary>
    private static string WithoutBash(string path)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return string.Join(';', path.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(dir =>
        {
            try
            {
                return dir.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(dir, "bash.exe"));
            }
            catch
            {
                return true;
            }
        }));
    }

    private static List<ArgusTarget> LoadTargets()
    {
        try
        {
            if (File.Exists(ArgusPaths.TargetsCache) && JsonSerializer.Deserialize<List<ArgusTarget>>(File.ReadAllText(ArgusPaths.TargetsCache)) is { Count: > 0 } list)
            {
                return list;
            }
        }
        catch
        {
            // Use the built-in list.
        }
        return FallbackTargets.ToList();
    }

    // ---------- Environment for ARGUS processes ----------

    /// <summary>
    /// The environment for pip and ARGUS: the app's own, minus provider keys (only keys saved in Argus are passed),
    /// with the venv first on PATH, UTF-8 output, no colours, and a private home folder for ~/.argus.
    /// </summary>
    private Dictionary<string, string> BaseEnvironment(bool includeKeys, bool judge = false)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string k && e.Value is string v) env[k] = v;
        }
        foreach (string name in ArgusVault.Scrubbed) env.Remove(name);
        foreach (string name in new[] { "PYTHONHOME", "PYTHONPATH", "PYTHONSTARTUP", "PIP_REQUIRE_VIRTUALENV", "CONDA_PREFIX", "MKD_DATA_DIR", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS" })
        {
            env.Remove(name);
        }
        Directory.CreateDirectory(ArgusPaths.Home);
        env["PATH"] = Path.Combine(ArgusPaths.Venv, "Scripts") + ";" + WithoutBash(ArgusTools.FreshPath());
        env["VIRTUAL_ENV"] = ArgusPaths.Venv;
        env["USERPROFILE"] = ArgusPaths.Home;
        env["HOME"] = ArgusPaths.Home;
        env["PYTHONUTF8"] = "1";
        env["PYTHONIOENCODING"] = "utf-8";
        env["PYTHONUNBUFFERED"] = "1";
        env["NO_COLOR"] = "1";
        env["TERM"] = "dumb";
        env["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";
        if (includeKeys)
        {
            bool any = false;
            foreach (var (name, _) in ArgusVault.Allowed)
            {
                if (_settings.Keys.TryGetValue(name, out var stored) && ArgusVault.Unprotect(stored) is { Length: > 0 } value)
                {
                    env[name] = value;
                    any = true;
                }
            }
            if (judge && any) env["ARGUS_JUDGE"] = "1";
        }
        return env;
    }
}
