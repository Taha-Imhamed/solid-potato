using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Argus;

/// <summary>One detected helper program (Python, Node, Git, Docker).</summary>
public sealed class ArgusTool
{
    public bool Found { get; set; }
    public string Path { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Found and new enough to use.</summary>
    public bool Ok { get; set; }
    public string Note { get; set; } = "";
}

public sealed class ArgusToolSet
{
    public ArgusTool Python { get; set; } = new();
    public ArgusTool Node { get; set; } = new();
    public ArgusTool Npx { get; set; } = new();
    public ArgusTool Git { get; set; } = new();
    public ArgusTool Docker { get; set; } = new();
    public bool Winget { get; set; }
}

/// <summary>Finds Python and the optional helpers, and reads the latest ARGUS version from PyPI.</summary>
internal static class ArgusTools
{
    /// <summary>Oldest Python that the PyPI release (and the mcp 1.x pin) supports.</summary>
    public static readonly Version MinPython = new(3, 10);
    /// <summary>Newest Python line known to have wheels for every dependency.</summary>
    public static readonly Version MaxTestedPython = new(3, 13);

    public const string PypiUrl = "https://pypi.org/pypi/argus-core/json";
    public const string PythonDownloadUrl = "https://www.python.org/downloads/windows/";
    public const string NodeDownloadUrl = "https://nodejs.org/en/download";

    private static readonly HttpClient Http = CreateHttp();
    private static readonly Regex PyListPath = new(@"(?<path>[A-Za-z]:\\[^\r\n*]*?python(w)?\.exe)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex VersionNumber = new(@"(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.Compiled);

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard-Argus/1.0");
        return client;
    }

    /// <summary>
    /// PATH as the user has it now: the machine and user values from the registry (so a Python or Node
    /// installed after the app started is found), followed by this process's PATH.
    /// </summary>
    public static string FreshPath()
    {
        var parts = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            foreach (string part in Environment.ExpandEnvironmentVariables(value).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!parts.Contains(part, StringComparer.OrdinalIgnoreCase)) parts.Add(part);
            }
        }
        try { Add(Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine)); } catch { }
        try { Add(Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User)); } catch { }
        Add(Environment.GetEnvironmentVariable("PATH"));
        return string.Join(';', parts);
    }

    public static string? FindOnPath(string file, string? path = null)
    {
        foreach (string dir in (path ?? FreshPath()).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = System.IO.Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Bad PATH entry.
            }
        }
        return null;
    }

    /// <summary>Runs a version probe hidden and returns its output (stdout + stderr), or null.</summary>
    public static string? Capture(string exe, IEnumerable<string> args, int timeoutMs = 8000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return null;
            }
            return (stdout.Result + "\n" + stderr.Result).Trim();
        }
        catch
        {
            return null;
        }
    }

    public static ArgusToolSet Detect()
    {
        string path = FreshPath();
        var set = new ArgusToolSet { Python = DetectPython(path) };

        string? node = FindOnPath("node.exe", path);
        if (node != null)
        {
            string version = Capture(node, new[] { "--version" }) ?? "";
            set.Node = new ArgusTool { Found = true, Ok = true, Path = node, Version = version.TrimStart('v').Split('\n')[0].Trim() };
        }
        string? npx = FindOnPath("npx.cmd", path);
        if (npx != null) set.Npx = new ArgusTool { Found = true, Ok = true, Path = npx };

        string? git = FindOnPath("git.exe", path);
        if (git != null)
        {
            string version = Capture(git, new[] { "--version" }) ?? "";
            set.Git = new ArgusTool { Found = true, Ok = true, Path = git, Version = VersionNumber.Match(version).Value };
        }
        string? docker = FindOnPath("docker.exe", path);
        if (docker != null)
        {
            string version = Capture(docker, new[] { "--version" }) ?? "";
            set.Docker = new ArgusTool { Found = true, Ok = true, Path = docker, Version = VersionNumber.Match(version).Value };
        }
        set.Winget = WingetPath() != null;
        return set;
    }

    public static string? WingetPath()
    {
        string alias = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : FindOnPath("winget.exe");
    }

    /// <summary>The best installed Python: newest supported (3.10 to 3.13) first, then any newer one.</summary>
    private static ArgusTool DetectPython(string path)
    {
        var candidates = new List<string>();
        void Add(string? exe)
        {
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;
            // The Microsoft Store alias opens the Store instead of running Python.
            if (exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)) return;
            if (!candidates.Contains(exe, StringComparer.OrdinalIgnoreCase)) candidates.Add(exe);
        }

        string? py = FindOnPath("py.exe", path);
        if (py == null)
        {
            string windowsPy = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            if (File.Exists(windowsPy)) py = windowsPy;
        }
        if (py != null && Capture(py, new[] { "-0p" }) is { } list)
        {
            foreach (Match m in PyListPath.Matches(list)) Add(m.Groups["path"].Value.Trim());
        }
        foreach (string dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { Add(System.IO.Path.Combine(dir, "python.exe")); } catch { }
        }
        foreach (string root in new[]
                 {
                     System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                 })
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root, "Python3*")) Add(System.IO.Path.Combine(dir, "python.exe"));
            }
            catch
            {
                // Not readable.
            }
        }

        ArgusTool? best = null;
        Version? bestVersion = null;
        int bestRank = -1;
        foreach (string exe in candidates)
        {
            string? output = Capture(exe, new[] { "-c", "import sys;print('%d.%d.%d' % sys.version_info[:3])" });
            if (output == null) continue;
            var m = VersionNumber.Match(output);
            if (!m.Success) continue;
            var v = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
            var line = new Version(v.Major, v.Minor);
            int rank = line < MinPython ? 0 : line <= MaxTestedPython ? 2 : 1;
            if (rank > bestRank || (rank == bestRank && bestVersion != null && v > bestVersion))
            {
                bestRank = rank;
                bestVersion = v;
                best = new ArgusTool
                {
                    Found = true,
                    Path = exe,
                    Version = v.ToString(3),
                    Ok = rank > 0,
                    Note = rank == 0 ? $"Python {v.ToString(2)} is too old: ARGUS needs {MinPython} or newer."
                        : rank == 1 ? $"Python {v.ToString(2)} is newer than tested ({MaxTestedPython}); install may fail if a dependency has no wheel yet."
                        : ""
                };
            }
        }
        return best ?? new ArgusTool { Note = "Python was not found." };
    }

    /// <summary>The latest argus-core version on PyPI.</summary>
    public static async Task<string> LatestVersionAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync(PypiUrl, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.GetProperty("info").GetProperty("version").GetString() ?? "";
    }

    /// <summary>Compares dotted versions numerically (1.10 &gt; 1.9). Non-numeric parts compare as 0.</summary>
    public static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length && int.TryParse(new string(pa[i].TakeWhile(char.IsDigit).ToArray()), out int xa) ? xa : 0;
            int y = i < pb.Length && int.TryParse(new string(pb[i].TakeWhile(char.IsDigit).ToArray()), out int yb) ? yb : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }
}
