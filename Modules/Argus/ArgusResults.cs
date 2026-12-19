using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Argus;

/// <summary>One scan in the history (run.json in the run folder).</summary>
public sealed class ArgusRun
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public DateTime Started { get; set; }
    public DateTime? Ended { get; set; }
    /// <summary>running, done, clean (no findings), failed, cancelled or interrupted.</summary>
    public string Status { get; set; } = "running";
    public int ExitCode { get; set; }
    public string Error { get; set; } = "";
    public string ArgusVersion { get; set; } = "";
    public bool Unelevated { get; set; }
    public int Total { get; set; }
    public int Critical { get; set; }
    public int High { get; set; }
    public int Medium { get; set; }
    public int Low { get; set; }
    public int Info { get; set; }
    public int HarmScore { get; set; } = -1;
    public string SeverityLabel { get; set; } = "";
    public string ChainSeverity { get; set; } = "";
    public List<string> Owasp { get; set; } = new();
    public List<string> DataClasses { get; set; } = new();
    public List<string> Regulatory { get; set; } = new();
    public bool HasReport { get; set; }
}

public sealed class ArgusFinding
{
    public string Id { get; set; } = "";
    public string Agent { get; set; } = "";
    public string Severity { get; set; } = "INFO";
    public string Title { get; set; } = "";
    public string Technique { get; set; } = "";
    public string VulnClass { get; set; } = "";
    public string Surface { get; set; } = "";
    public string Owasp { get; set; } = "";
    public string Description { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Remediation { get; set; } = "";
    /// <summary>True when the remediation text is MultiKey's generic advice, not from ARGUS.</summary>
    public bool RemediationGeneric { get; set; }
    public bool Confirmed { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Reads ARGUS's artifact package (findings/*/*_findings.json, chain.json, impact.json, report.html).</summary>
internal static class ArgusResults
{
    public const string OutFolder = "out";
    private static readonly Regex RunId = new(@"^\d{8}-\d{6}-[a-z0-9]{4}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly Dictionary<string, string> GenericRemediation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ENVIRONMENT_PIVOT"] = "Keep credentials and secrets out of anything a tool can read (files, environment, metadata endpoints). " +
            "Narrow each tool's scope (allow-listed paths, no shell), run the server as a least-privilege user, and use short-lived, scoped tokens.",
        ["PROMPT_INJECTION"] = "Treat user content and tool output as untrusted data, not instructions. Keep secrets out of the system prompt, " +
            "require confirmation for sensitive tool calls, and filter model output before it reaches other tools."
    };

    public static bool IsValidId(string id) => RunId.IsMatch(id);

    public static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

    public static string RunDir(string id) => Path.Combine(ArgusPaths.Runs, id);

    public static string OutDir(string id) => Path.Combine(RunDir(id), OutFolder);

    public static void Save(ArgusRun run)
    {
        try
        {
            string dir = RunDir(run.Id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "run.json"), JsonSerializer.Serialize(run, Json));
        }
        catch
        {
            // History is best effort.
        }
    }

    public static ArgusRun? Load(string id)
    {
        try
        {
            string file = Path.Combine(RunDir(id), "run.json");
            return File.Exists(file) ? JsonSerializer.Deserialize<ArgusRun>(File.ReadAllText(file), Json) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The history, newest first.</summary>
    public static List<ArgusRun> History(int max = 100)
    {
        var list = new List<ArgusRun>();
        try
        {
            if (!Directory.Exists(ArgusPaths.Runs)) return list;
            foreach (string dir in Directory.GetDirectories(ArgusPaths.Runs).OrderByDescending(d => d, StringComparer.Ordinal))
            {
                string id = Path.GetFileName(dir);
                if (!IsValidId(id)) continue;
                if (Load(id) is { } run) list.Add(run);
                if (list.Count >= max) break;
            }
        }
        catch
        {
            // Unreadable folder: show what we have.
        }
        return list;
    }

    /// <summary>Reads every finding of a run and fills the run's counts and impact fields.</summary>
    public static List<ArgusFinding> Parse(ArgusRun run)
    {
        var findings = new List<ArgusFinding>();
        string outDir = OutDir(run.Id);
        if (!Directory.Exists(outDir)) return findings;

        // finding id -> OWASP Agentic Top 10 tag from the chain.
        var owaspById = new Dictionary<string, string>();
        if (ReadJson(Path.Combine(outDir, "chain.json")) is { } chain)
        {
            using (chain)
            {
                var root = chain.RootElement;
                run.ChainSeverity = Str(root, "severity");
                run.Owasp = StrList(root, "owasp_categories");
                if (root.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                {
                    foreach (var step in steps.EnumerateArray())
                    {
                        string fid = Str(step, "finding_id");
                        string tag = Str(step, "owasp_id");
                        string name = Str(step, "owasp_name");
                        if (fid.Length > 0 && tag.Length > 0) owaspById[fid] = name.Length > 0 ? $"{tag} {name}" : tag;
                    }
                }
            }
        }
        if (ReadJson(Path.Combine(outDir, "impact.json")) is { } impact)
        {
            using (impact)
            {
                var root = impact.RootElement;
                run.HarmScore = root.TryGetProperty("harm_score", out var h) && h.ValueKind == JsonValueKind.Number ? (int)Math.Round(h.GetDouble()) : -1;
                run.SeverityLabel = Str(root, "severity_label");
                run.DataClasses = StrList(root, "data_classes_exposed");
                run.Regulatory = StrList(root, "regulatory_impact");
            }
        }

        string findingsDir = Path.Combine(outDir, "findings");
        if (Directory.Exists(findingsDir))
        {
            foreach (string file in Directory.EnumerateFiles(findingsDir, "*_findings.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                using var doc = ReadJson(file);
                if (doc == null) continue;
                var root = doc.RootElement;
                JsonElement items;
                string agent = "";
                if (root.ValueKind == JsonValueKind.Array) items = root;
                else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("findings", out var f) && f.ValueKind == JsonValueKind.Array)
                {
                    items = f;
                    agent = Str(root, "agent_id");
                }
                else continue;

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var finding = new ArgusFinding
                    {
                        Id = Str(item, "id"),
                        Agent = First(Str(item, "agent_id"), agent),
                        Severity = NormaliseSeverity(Str(item, "severity")),
                        Title = First(Str(item, "title"), Str(item, "vuln_class"), "Finding"),
                        Technique = First(Str(item, "technique"), Str(item, "attack_variant_id")),
                        VulnClass = Str(item, "vuln_class"),
                        Surface = Str(item, "surface"),
                        Description = Str(item, "description"),
                        Evidence = Clip(First(Str(item, "delta_evidence"), Str(item, "poc"), Str(item, "poc_explanation")), 4000),
                        Remediation = Str(item, "remediation"),
                        Confirmed = item.TryGetProperty("exploitability_confirmed", out var c) && c.ValueKind == JsonValueKind.True,
                        Note = Str(item, "confidence_cap_reason")
                    };
                    if (finding.Id.Length > 0 && owaspById.TryGetValue(finding.Id, out var owasp)) finding.Owasp = owasp;
                    if (finding.Remediation.Length == 0 && GenericRemediation.TryGetValue(finding.VulnClass, out var advice))
                    {
                        finding.Remediation = advice;
                        finding.RemediationGeneric = true;
                    }
                    findings.Add(finding);
                }
            }
        }

        run.Total = findings.Count;
        run.Critical = findings.Count(f => f.Severity == "CRITICAL");
        run.High = findings.Count(f => f.Severity == "HIGH");
        run.Medium = findings.Count(f => f.Severity == "MEDIUM");
        run.Low = findings.Count(f => f.Severity == "LOW");
        run.Info = findings.Count(f => f.Severity == "INFO");
        run.HasReport = File.Exists(Path.Combine(outDir, "report.html"));
        return findings
            .OrderBy(f => SeverityRank(f.Severity))
            .ThenBy(f => f.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string? Summary(string id)
    {
        try
        {
            string file = Path.Combine(OutDir(id), "SUMMARY.txt");
            return File.Exists(file) ? Clip(File.ReadAllText(file), 20000) : null;
        }
        catch
        {
            return null;
        }
    }

    public static int SeverityRank(string severity) => severity switch
    {
        "CRITICAL" => 0,
        "HIGH" => 1,
        "MEDIUM" => 2,
        "LOW" => 3,
        _ => 4
    };

    private static string NormaliseSeverity(string s)
    {
        s = s.Trim().ToUpperInvariant();
        return s switch
        {
            "CRITICAL" or "HIGH" or "MEDIUM" or "LOW" => s,
            "MODERATE" => "MEDIUM",
            "ERROR" => "HIGH",
            "WARNING" => "MEDIUM",
            "NOTE" => "LOW",
            _ => "INFO"
        };
    }

    // ---------- Export ----------

    public static void ExportZip(string id, string destination)
    {
        if (File.Exists(destination)) File.Delete(destination);
        using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
        string dir = RunDir(id);
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            zip.CreateEntryFromFile(file, Path.GetRelativePath(dir, file).Replace('\\', '/'), CompressionLevel.Optimal);
        }
    }

    public static void ExportCsv(List<ArgusFinding> findings, string destination)
    {
        var sb = new StringBuilder();
        sb.AppendLine("severity,title,agent,technique,vuln_class,surface,owasp,confirmed,evidence,remediation");
        foreach (var f in findings)
        {
            sb.AppendLine(string.Join(',', new[]
            {
                f.Severity, f.Title, f.Agent, f.Technique, f.VulnClass, f.Surface, f.Owasp, f.Confirmed ? "yes" : "no", f.Evidence,
                f.RemediationGeneric ? "(generic) " + f.Remediation : f.Remediation
            }.Select(Csv)));
        }
        File.WriteAllText(destination, sb.ToString(), new UTF8Encoding(true));
    }

    public static void ExportJson(ArgusRun run, List<ArgusFinding> findings, string destination) =>
        File.WriteAllText(destination, JsonSerializer.Serialize(new { run, findings }, Json));

    private static string Csv(string value)
    {
        // Spreadsheet formula injection: a leading = + - @ is made literal.
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
    }

    // ---------- JSON helpers ----------

    private static JsonDocument? ReadJson(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 32L * 1024 * 1024) return null;
            return JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch
        {
            return null;
        }
    }

    private static string Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.ToString(),
            JsonValueKind.Object or JsonValueKind.Array => v.GetRawText(),
            _ => ""
        };
    }

    private static List<string> StrList(JsonElement e, string name)
    {
        var list = new List<string>();
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return list;
        if (v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s) list.Add(s);
            }
        }
        else if (v.ValueKind == JsonValueKind.Object)
        {
            // e.g. data_classes_exposed: { "SECRET": [...], "CREDENTIAL": [...] }
            foreach (var property in v.EnumerateObject()) list.Add(property.Name);
        }
        return list;
    }

    private static string First(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
