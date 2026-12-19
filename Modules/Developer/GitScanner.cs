using System.IO;

namespace MultiKeyDashboard.Modules.Developer;

internal sealed class RepoStatus
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Upstream { get; set; } = "";
    public int Ahead { get; set; }
    public int Behind { get; set; }
    public int Changed { get; set; }
    public int Untracked { get; set; }
    public int Conflicts { get; set; }
    public string LastHash { get; set; } = "";
    public string LastSubject { get; set; } = "";
    public string LastAuthor { get; set; } = "";
    public long LastTime { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Finds git repositories under the user's folders (depth-limited) and reads their status read-only:
/// git --no-optional-locks, never fetch unless asked, run as the normal user (a repository's own
/// config, such as core.fsmonitor, must never run with the app's admin rights), fsmonitor off.
/// </summary>
internal static class GitScanner
{
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "dist", "build", "out", "target", "vendor", "packages", ".venv", "venv",
        "__pycache__", ".idea", ".vs", ".vscode", ".cache", ".gradle", ".next", ".nuxt", "AppData", "$RECYCLE.BIN", "System Volume Information"
    };

    private static readonly Dictionary<string, string> GitEnv = new()
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GCM_INTERACTIVE"] = "never",
        ["GIT_OPTIONAL_LOCKS"] = "0",
        ["LC_ALL"] = "C"
    };

    /// <summary>Full path of git.exe from PATH, or null.</summary>
    public static string? FindGit()
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = System.IO.Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"')), "git.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Bad PATH entry.
            }
        }
        return null;
    }

    public static List<string> FindRepos(IEnumerable<string> roots, int maxDepth, int limit = 300)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            Walk(new DirectoryInfo(root), 0);
        }
        return found;

        void Walk(DirectoryInfo dir, int depth)
        {
            if (found.Count >= limit) return;
            try
            {
                if (!seen.Add(dir.FullName)) return;
                string dotGit = System.IO.Path.Combine(dir.FullName, ".git");
                if (Directory.Exists(dotGit) || File.Exists(dotGit))
                {
                    found.Add(dir.FullName);
                    return; // Nested repos (submodules) belong to their parent here.
                }
                if (depth >= maxDepth) return;
                foreach (var sub in dir.EnumerateDirectories())
                {
                    if (SkipDirs.Contains(sub.Name) || sub.Name.StartsWith('.')) continue;
                    if ((sub.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    Walk(sub, depth + 1);
                }
            }
            catch
            {
                // No access: skip.
            }
        }
    }

    private static string Args(string repo, string rest) =>
        $"--no-optional-locks -c core.fsmonitor=false -c core.quotepath=false -C {UserProcess.Quote(repo)} {rest}";

    public static async Task<RepoStatus> StatusAsync(string git, string repo)
    {
        var s = new RepoStatus { Path = repo, Name = System.IO.Path.GetFileName(repo.TrimEnd('\\', '/')) };
        try
        {
            var (code, output) = await UserProcess.RunAsync(git, Args(repo, "status --porcelain=v2 --branch --untracked-files=normal"), repo, TimeSpan.FromSeconds(30), GitEnv);
            if (code != 0)
            {
                s.Error = FirstLine(output);
                return s;
            }
            foreach (string line in output.Split('\n'))
            {
                if (line.StartsWith("# branch.head ")) s.Branch = line[14..].Trim();
                else if (line.StartsWith("# branch.upstream ")) s.Upstream = line[18..].Trim();
                else if (line.StartsWith("# branch.ab "))
                {
                    var parts = line[12..].Trim().Split(' ');
                    if (parts.Length == 2)
                    {
                        int.TryParse(parts[0].TrimStart('+'), out int a);
                        int.TryParse(parts[1].TrimStart('-'), out int b);
                        s.Ahead = a;
                        s.Behind = b;
                    }
                }
                else if (line.StartsWith("1 ") || line.StartsWith("2 ")) s.Changed++;
                else if (line.StartsWith("u ")) { s.Conflicts++; s.Changed++; }
                else if (line.StartsWith("? ")) s.Untracked++;
            }
            if (s.Branch == "(detached)") s.Branch = "detached HEAD";

            var (logCode, log) = await UserProcess.RunAsync(git, Args(repo, "log -1 --format=%h%x1f%s%x1f%an%x1f%ct"), repo, TimeSpan.FromSeconds(15), GitEnv);
            if (logCode == 0)
            {
                var f = log.Trim().Split('\x1f');
                if (f.Length == 4)
                {
                    s.LastHash = f[0];
                    s.LastSubject = f[1];
                    s.LastAuthor = f[2];
                    long.TryParse(f[3], out long t);
                    s.LastTime = t;
                }
            }
        }
        catch (Exception ex)
        {
            s.Error = ex.Message;
        }
        return s;
    }

    /// <summary>git fetch (only when the user clicks). Never prompts for credentials.</summary>
    public static async Task<string?> FetchAsync(string git, string repo)
    {
        try
        {
            var (code, output) = await UserProcess.RunAsync(git, Args(repo, "fetch --prune --quiet"), repo, TimeSpan.FromSeconds(90), GitEnv);
            return code == 0 ? null : FirstLine(output);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static string FirstLine(string text)
    {
        string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "git failed.";
        return line.Length > 300 ? line[..300] : line;
    }
}
