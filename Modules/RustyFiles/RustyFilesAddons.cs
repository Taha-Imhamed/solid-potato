using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>
/// The author's add-ons (HyperDownload, HyperTask, inalterm, rustyeq), installed the way RustyFiles' own add-on store does it
/// (upstream crates/rf-app/src/addons.rs): the list is upstream's <c>addons.json</c>, each zip comes from the add-on's own GitHub
/// release and must match the SHA-256 and size listed there, and it is unpacked to
/// <c>&lt;RustyFiles data&gt;\addons\&lt;id&gt;\&lt;version&gt;\</c> with <c>installed.json</c> naming the version and program. The
/// managed copy is portable, so that is exactly where its own Settings › Add-ons page looks: both see the same add-ons.
/// </summary>
internal static class RustyFilesAddons
{
    public const string ManifestUrl = "https://raw.githubusercontent.com/gelenmedya/rustyfiles/main/addons.json";

    /// <summary>Only the author's add-ons, each from its own repository.</summary>
    private static readonly string[] Allowed = { "hyperdownload", "hypertask", "inalterm", "rustyeq" };

    public sealed record Addon(string Id, string Name, string Version, string Summary, string Source, bool Experimental,
        string Url, string Sha256, long Size);

    public sealed record Installed(string Version, string Exe);

    public static string Arch => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    public static string Root => Path.Combine(RustyFilesApp.ManagedDataDir, "addons");

    public static async Task<List<Addon>> FetchManifestAsync(CancellationToken ct)
    {
        using var http = RustyFilesInstaller.NewHttp(TimeSpan.FromSeconds(20));
        string json = await http.GetStringAsync(ManifestUrl, ct);
        if (json.Length > 1024 * 1024) throw new InvalidOperationException("The add-on list is unexpectedly large.");
        using var doc = JsonDocument.Parse(json);
        var list = new List<Addon>();
        foreach (var a in doc.RootElement.GetProperty("addons").EnumerateArray())
        {
            string id = Str(a, "id");
            if (!Allowed.Contains(id) || Str(a, "by") != "rustyfiles") continue;
            if (!a.TryGetProperty("files", out var files) || !files.TryGetProperty(Arch, out var file)) continue;
            string url = Str(file, "url");
            string sha = Str(file, "sha256").ToLowerInvariant();
            long size = file.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            string version = Str(a, "version");
            if (!url.StartsWith($"https://github.com/gelenmedya/{id}/releases/download/", StringComparison.Ordinal)) continue;
            if (!Regex.IsMatch(sha, "^[0-9a-f]{64}$") || size <= 0 || size > 200L * 1024 * 1024 || !ValidVersion(version)) continue;
            string summary = Str(a, "summary");
            if (summary.Length == 0) summary = DefaultSummary(id);
            list.Add(new Addon(id, Str(a, "name"), version, summary, Str(a, "source"),
                a.TryGetProperty("experimental", out var e) && e.ValueKind == JsonValueKind.True, url, sha, size));
        }
        return list;
    }

    private static string DefaultSummary(string id) => id switch
    {
        "hyperdownload" => "Download manager: many connections, resume, torrents. Its downloads show in RustyFiles.",
        "hypertask" => "A Windows task manager whose window never hangs.",
        "inalterm" => "A fast GPU terminal for Windows.",
        "rustyeq" => "System-wide tone control and parametric EQ.",
        _ => ""
    };

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool ValidVersion(string v) => Regex.IsMatch(v, @"^[0-9]+(\.[0-9]+){0,3}(-[0-9A-Za-z.]+)?$");

    public static Installed? GetInstalled(string id)
    {
        try
        {
            string file = Path.Combine(Root, id, "installed.json");
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string version = Str(doc.RootElement, "version"), exe = Str(doc.RootElement, "exe");
            if (!ValidVersion(version) || exe.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return null;
            return File.Exists(Path.Combine(Root, id, version, exe)) ? new Installed(version, exe) : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? ProgramPath(string id) =>
        GetInstalled(id) is { } i ? Path.Combine(Root, id, i.Version, i.Exe) : null;

    /// <summary>Downloads, verifies and unpacks an add-on; the previous version is removed once the new one is in use.</summary>
    public static async Task<string> InstallAsync(Addon addon, Action<double> progress, CancellationToken ct)
    {
        string dir = Path.Combine(Root, addon.Id);
        RustyFilesApp.GuardNoLinks(dir);
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, $"{addon.Version}.zip.download");
        string staged = Path.Combine(dir, addon.Version + ".new");
        try
        {
            string sha = await RustyFilesInstaller.DownloadAsync(addon.Url, zip, addon.Size + 1024, progress, ct);
            if (!sha.Equals(addon.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{addon.Name}: SHA-256 does not match the upstream list. Not installed.");
            }
            if (new FileInfo(zip).Length != addon.Size) throw new InvalidOperationException($"{addon.Name}: unexpected size.");
            RustyFilesInstaller.Extract(zip, staged);
            string exe = addon.Id + ".exe";
            if (!File.Exists(Path.Combine(staged, exe))) throw new InvalidOperationException($"{addon.Name}: {exe} is missing from the zip.");
            var report = RustyFilesInstaller.CheckSignatures(staged);

            var old = GetInstalled(addon.Id);
            string final = Path.Combine(dir, addon.Version);
            if (Directory.Exists(final)) Directory.Delete(final, recursive: true);
            Directory.Move(staged, final);
            File.WriteAllText(Path.Combine(dir, "installed.json"), JsonSerializer.Serialize(new { version = addon.Version, exe }));
            if (old != null && old.Version != addon.Version)
            {
                try { Directory.Delete(Path.Combine(dir, old.Version), recursive: true); } catch { /* in use: left for later */ }
            }
            return report.Summary;
        }
        finally
        {
            try { if (File.Exists(zip)) File.Delete(zip); } catch { }
            try { if (Directory.Exists(staged)) Directory.Delete(staged, recursive: true); } catch { }
        }
    }

    public static void Uninstall(string id)
    {
        if (!Allowed.Contains(id)) return;
        string dir = Path.Combine(Root, id);
        RustyFilesApp.GuardNoLinks(dir);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    public static bool IsAllowed(string id) => Allowed.Contains(id);
}
