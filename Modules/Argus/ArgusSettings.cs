using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Argus;

/// <summary>Argus settings, stored in config.json under modules.argus.</summary>
public sealed class ArgusSettings
{
    /// <summary>Saved scans; a macro key runs one by id (action argus.scan).</summary>
    public List<ArgusProfile> Profiles { get; set; } = new();

    /// <summary>Targets the user confirmed they own or may test (normalised, see <see cref="ArgusPaths.ConsentKey"/>).</summary>
    public List<string> ConsentTargets { get; set; } = new();

    /// <summary>LLM provider keys, DPAPI-encrypted (current user), base64. Name = environment variable.</summary>
    public Dictionary<string, string> Keys { get; set; } = new();

    /// <summary>Turn on the LLM judge (ARGUS_JUDGE=1) when a provider key is set.</summary>
    public bool Judge { get; set; }
}

public sealed class ArgusProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>labrat, script, mcp, npx or github.</summary>
    public string Kind { get; set; } = "labrat";
    public string Target { get; set; } = "";
    /// <summary>Agent ids for --agents; empty = ARGUS's default slate.</summary>
    public List<string> Agents { get; set; } = new();
    public bool Verbose { get; set; }
    public bool Sandbox { get; set; }
    public string SandboxNetwork { get; set; } = "none";
    public bool Judge { get; set; }
}

/// <summary>Where Argus keeps its files.</summary>
internal static class ArgusPaths
{
    /// <summary>
    /// The private Python environment and ARGUS's own home folder:
    /// %LOCALAPPDATA%\MultiKeyDashboard\apps\argus, or &lt;MKD_DATA_DIR&gt;\apps\argus in a test copy.
    /// </summary>
    public static string AppRoot => ModuleHost.IsTestInstance
        ? Path.Combine(ModuleHost.DataDirectory, "apps", "argus")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiKeyDashboard", "apps", "argus");

    public static string Venv => Path.Combine(AppRoot, "venv");
    public static string VenvPython => Path.Combine(Venv, "Scripts", "python.exe");
    public static string ArgusExe => Path.Combine(Venv, "Scripts", "argus.exe");
    /// <summary>USERPROFILE/HOME for the ARGUS process, so its ~/.argus state stays out of the user's profile.</summary>
    public static string Home => Path.Combine(AppRoot, "home");
    public static string InstallLog => Path.Combine(AppRoot, "install.log");
    public static string TargetsCache => Path.Combine(AppRoot, "targets.json");

    /// <summary>Scan history: &lt;data dir&gt;\argus\runs\&lt;run id&gt;.</summary>
    public static string Runs => Path.Combine(ModuleHost.DataDirectory, "argus", "runs");

    public static string ConsentKey(string target) => target.Trim().TrimEnd('/').ToLowerInvariant();
}

/// <summary>DPAPI (current user) for the provider keys. Values never leave this class except into a child environment.</summary>
internal static class ArgusVault
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Argus.v1");

    /// <summary>The provider keys the page may set: environment variable name and label.</summary>
    public static readonly (string Name, string Label)[] Allowed =
    {
        ("OPENAI_API_KEY", "OpenAI"),
        ("ANTHROPIC_API_KEY", "Anthropic"),
        ("GEMINI_API_KEY", "Google Gemini")
    };

    /// <summary>Provider variables removed from the inherited environment so only keys saved here reach ARGUS.</summary>
    public static readonly string[] Scrubbed =
    {
        "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "GEMINI_API_KEY", "GOOGLE_API_KEY",
        "AZURE_OPENAI_API_KEY", "AZURE_OPENAI_ENDPOINT", "ARGUS_JUDGE", "ARGUS_LLM_CHAIN", "ARGUS_JUDGE_MODELS"
    };

    public static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));

    public static string? Unprotect(string stored)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser));
        }
        catch
        {
            return null;
        }
    }
}
