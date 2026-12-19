using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Developer;

/// <summary>A saved local dev server command.</summary>
public sealed class ServerDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Cwd { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>KEY=VALUE per line.</summary>
    public string Env { get; set; } = "";
    /// <summary>Optional URL to open instead of the detected one.</summary>
    public string Url { get; set; } = "";
}

/// <summary>
/// Runs saved commands (npm run dev, python -m http.server ...) as the normal user in Job Objects,
/// keeps the last lines of output, and detects the URL from the output or from the ports the
/// process tree listens on.
/// </summary>
internal sealed class ServerManager : IDisposable
{
    public const int MaxLines = 500;
    private static readonly Regex Ansi = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);
    private static readonly Regex UrlRegex = new(@"https?://(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\]|[a-zA-Z0-9.-]+):\d{2,5}[^\s'""<>)\]]*", RegexOptions.Compiled);

    private readonly object _lock = new();
    private readonly Dictionary<string, Running> _running = new();

    /// <summary>(serverId, new lines) from a background thread.</summary>
    public event Action<string, IReadOnlyList<string>>? Output;
    /// <summary>A server started, stopped or found its URL.</summary>
    public event Action<string>? Changed;

    private sealed class Running
    {
        public required UserProcess Process;
        public required DateTime Started;
        public readonly LinkedList<string> Lines = new();
        public string Url = "";
        public bool Stopping;
        public int? ExitCode;
        public DateTime? Exited;
    }

    public object Status(string id)
    {
        lock (_lock)
        {
            if (!_running.TryGetValue(id, out var r)) return new { id, running = false, url = "", pid = 0, exitCode = (int?)null, started = (string?)null };
            bool alive = r.ExitCode == null;
            return new
            {
                id,
                running = alive,
                url = r.Url,
                pid = alive ? r.Process.Pid : 0,
                exitCode = r.ExitCode,
                stopped = r.Stopping,
                started = r.Started.ToString("o"),
                processes = alive ? r.Process.ProcessIds().Length : 0
            };
        }
    }

    public List<string> Log(string id)
    {
        lock (_lock) return _running.TryGetValue(id, out var r) ? r.Lines.ToList() : new List<string>();
    }

    public bool IsRunning(string id)
    {
        lock (_lock) return _running.TryGetValue(id, out var r) && r.ExitCode == null;
    }

    public string? Start(ServerDef def)
    {
        if (string.IsNullOrWhiteSpace(def.Command)) return "The command is empty.";
        if (IsRunning(def.Id)) return null;
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Many tools only colour or flush when told; keep logs readable.
            ["FORCE_COLOR"] = "0",
            ["PYTHONUNBUFFERED"] = "1",
            ["BROWSER"] = "none"
        };
        foreach (string line in (def.Env ?? "").Split('\n'))
        {
            string t = line.Trim();
            int eq = t.IndexOf('=');
            if (t.Length == 0 || t.StartsWith('#') || eq <= 0) continue;
            env[t[..eq].Trim()] = t[(eq + 1)..].Trim();
        }

        string cwd = string.IsNullOrWhiteSpace(def.Cwd) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Environment.ExpandEnvironmentVariables(def.Cwd.Trim().Trim('"'));
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        UserProcess proc;
        try
        {
            proc = UserProcess.Start($"\"{cmd}\" /d /s /c \"{def.Command}\"", cwd, env);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }

        var running = new Running { Process = proc, Started = DateTime.Now };
        lock (_lock)
        {
            if (_running.TryGetValue(def.Id, out var old)) old.Process.Dispose();
            _running[def.Id] = running;
        }
        AddLines(def.Id, running, new[] { $"> {def.Command}", $"  in {cwd} (pid {proc.Pid})" });
        proc.Exited += code =>
        {
            lock (_lock)
            {
                running.ExitCode = code;
                running.Exited = DateTime.Now;
            }
            // Children may still hold the pipe; the job dies with its main process.
            proc.Kill();
            AddLines(def.Id, running, new[] { running.Stopping ? "[stopped]" : $"[exited with code {code}]" });
            Raise(def.Id);
        };
        var reader = new Thread(() => ReadLoop(def.Id, running)) { IsBackground = true, Name = "Server log " + def.Name };
        reader.Start();
        Raise(def.Id);
        return null;
    }

    private void ReadLoop(string id, Running running)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var buffer = new byte[8192];
        var chars = new char[8192 + 16];
        var pending = new StringBuilder();
        try
        {
            int n;
            while ((n = running.Process.Output.Read(buffer, 0, buffer.Length)) > 0)
            {
                int c = decoder.GetChars(buffer, 0, n, chars, 0);
                pending.Append(chars, 0, c);
                string text = pending.ToString();
                int last = Math.Max(text.LastIndexOf('\n'), text.LastIndexOf('\r'));
                if (last < 0)
                {
                    if (pending.Length > 4000) { AddLines(id, running, new[] { Clean(text) }); pending.Clear(); }
                    continue;
                }
                pending.Clear();
                pending.Append(text[(last + 1)..]);
                var lines = text[..last].Split('\n').Select(l => Clean(l.Split('\r').LastOrDefault(s => s.Length > 0) ?? "")).ToList();
                AddLines(id, running, lines);
            }
            if (pending.Length > 0) AddLines(id, running, new[] { Clean(pending.ToString()) });
        }
        catch
        {
            // Pipe closed.
        }
    }

    private static string Clean(string line)
    {
        line = Ansi.Replace(line, "");
        return line.Length > 2000 ? line[..2000] + "…" : line;
    }

    private void AddLines(string id, Running running, IReadOnlyList<string> lines)
    {
        bool urlFound = false;
        lock (_lock)
        {
            foreach (string l in lines)
            {
                running.Lines.AddLast(l);
                if (running.Url.Length == 0)
                {
                    var m = UrlRegex.Match(l);
                    if (m.Success)
                    {
                        running.Url = NormalizeUrl(m.Value.TrimEnd('.', ',', ';'));
                        urlFound = true;
                    }
                }
            }
            while (running.Lines.Count > MaxLines) running.Lines.RemoveFirst();
        }
        try { Output?.Invoke(id, lines); } catch { }
        if (urlFound) Raise(id);
    }

    private static string NormalizeUrl(string url) =>
        url.Replace("://0.0.0.0:", "://localhost:").Replace("://[::]:", "://localhost:").Replace("://[::1]:", "://localhost:");

    /// <summary>Fills in URLs from listening ports for servers that never printed one.</summary>
    public void DetectFromPorts(IReadOnlyList<PortEntry> ports)
    {
        List<(string Id, Running R)> candidates;
        lock (_lock) candidates = _running.Where(k => k.Value.ExitCode == null && k.Value.Url.Length == 0).Select(k => (k.Key, k.Value)).ToList();
        foreach (var (id, r) in candidates)
        {
            var pids = new HashSet<int>(r.Process.ProcessIds());
            var listen = ports.Where(p => p.Proto.StartsWith("TCP") && p.State == "Listen" && pids.Contains(p.Pid)).OrderBy(p => p.LocalPort).FirstOrDefault();
            if (listen == null) continue;
            lock (_lock) r.Url = $"http://localhost:{listen.LocalPort}/";
            Raise(id);
        }
    }

    public bool AnyRunning
    {
        get { lock (_lock) return _running.Values.Any(r => r.ExitCode == null); }
    }

    public void Stop(string id)
    {
        Running? r;
        lock (_lock) _running.TryGetValue(id, out r);
        if (r == null || r.ExitCode != null) return;
        r.Stopping = true;
        r.Process.Kill();
    }

    public void Forget(string id)
    {
        Running? r;
        lock (_lock)
        {
            _running.TryGetValue(id, out r);
            _running.Remove(id);
        }
        r?.Process.Dispose();
    }

    private void Raise(string id)
    {
        try { Changed?.Invoke(id); } catch { }
    }

    public void Dispose()
    {
        List<Running> all;
        lock (_lock)
        {
            all = _running.Values.ToList();
            _running.Clear();
        }
        foreach (var r in all) r.Process.Dispose();
    }
}
