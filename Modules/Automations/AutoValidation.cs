using System.Text.Json;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>Checks rules that come from outside (the page, an imported file) before the engine sees them.</summary>
internal static class AutoValidation
{
    public const string Format = "multikey-automations";
    public const int MaxRules = 200;
    public const int MaxSteps = 30;
    public const int MaxConditions = 20;
    public const int MaxImportBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string NewId() => "r" + Guid.NewGuid().ToString("N")[..10];

    private static string Cut(string? value, int max)
    {
        value = (value ?? "").Trim();
        return value.Length <= max ? value : value[..max];
    }

    private static List<int> CleanDays(List<int>? days) =>
        (days ?? new List<int>()).Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList();

    /// <summary>Trims and clamps a rule in place. Never throws; run <see cref="Validate"/> afterwards.</summary>
    public static void Normalize(AutoRule rule)
    {
        rule.Id = Cut(rule.Id, 40);
        rule.Name = Cut(rule.Name, 80);
        rule.Match = string.Equals(rule.Match, "any", StringComparison.OrdinalIgnoreCase) ? "any" : "all";
        rule.CooldownSeconds = Math.Clamp(rule.CooldownSeconds, 0, 86400);
        rule.StepDelaySeconds = double.IsFinite(rule.StepDelaySeconds) ? Math.Clamp(rule.StepDelaySeconds, 0, 3600) : 0;

        var t = rule.Trigger ??= new AutoTrigger();
        t.Type = Cut(t.Type, 40).ToLowerInvariant();
        t.Target = Cut(t.Target, 400);
        t.Label = Cut(t.Label, 120);
        t.Kind = Cut(t.Kind, 20).ToLowerInvariant();
        t.Time = Cut(t.Time, 5);
        t.Days = CleanDays(t.Days);
        t.Offset = Math.Clamp(t.Offset, -720, 720);
        if (t.Type.StartsWith("app.", StringComparison.Ordinal)) t.Target = AutoTypes.NormalizeExe(t.Target);

        rule.Conditions ??= new List<AutoCondition>();
        foreach (var c in rule.Conditions)
        {
            c.Type = Cut(c.Type, 40).ToLowerInvariant();
            c.Target = Cut(c.Target, 400);
            c.Label = Cut(c.Label, 120);
            c.From = Cut(c.From, 5);
            c.To = Cut(c.To, 5);
            c.Days = CleanDays(c.Days);
            if (c.Type.StartsWith("app.", StringComparison.Ordinal)) c.Target = AutoTypes.NormalizeExe(c.Target);
        }

        rule.Steps ??= new List<AutoStep>();
        foreach (var s in rule.Steps)
        {
            s.Type = Cut(s.Type, 100);
            s.Target = Cut(s.Target, 2000);
            s.Label = Cut(s.Label, 160);
        }
    }

    /// <summary>Null when the rule can be saved, or what is wrong with it.</summary>
    public static string? Validate(AutoRule rule)
    {
        if (rule.Name.Length == 0) return "The rule needs a name.";

        var t = rule.Trigger;
        if (!AutoTypes.Triggers.Contains(t.Type)) return $"Unknown trigger \"{t.Type}\".";
        if (AutoTypes.TriggerNeedsTarget(t.Type) && t.Target.Length == 0)
        {
            return t.Type.StartsWith("app.", StringComparison.Ordinal) ? "Choose an app for the trigger."
                : t.Type.StartsWith("net.", StringComparison.Ordinal) ? "Enter the Wi-Fi network name for the trigger."
                : "Choose a device for the trigger.";
        }
        switch (t.Type)
        {
            case "time.at":
                if (!AutoScheduler.TryParseTime(t.Time, out _)) return "The trigger time must look like 23:00.";
                break;
            case "time.every":
                if (t.Minutes is < 1 or > 1440) return "\"Every N minutes\" needs 1 to 1440 minutes.";
                break;
            case "idle.start":
                if (t.Minutes is < 1 or > 1440) return "The idle time must be 1 to 1440 minutes.";
                break;
            case "idle.end":
                if (t.Minutes is < 0 or > 1440) return "The idle time must be 0 to 1440 minutes.";
                break;
            case "power.batterybelow":
                if (t.Percent is < 1 or > 99) return "The battery level must be 1 to 99 percent.";
                break;
            case "device.connect":
            case "device.disconnect":
                if (t.Kind is not ("audio" or "bluetooth")) return "The device trigger needs a Bluetooth or an audio device.";
                break;
        }

        if (rule.Conditions.Count > MaxConditions) return $"A rule can have at most {MaxConditions} conditions.";
        foreach (var c in rule.Conditions)
        {
            if (!AutoTypes.Conditions.Contains(c.Type)) return $"Unknown condition \"{c.Type}\".";
            switch (c.Type)
            {
                case "time.window":
                    if (!AutoScheduler.TryParseTime(c.From, out _) || !AutoScheduler.TryParseTime(c.To, out _))
                    {
                        return "A time window needs a start and an end like 18:00.";
                    }
                    break;
                case "weekday":
                    if (c.Days.Count == 0) return "Choose at least one weekday for the condition.";
                    break;
                case "app.running":
                case "app.notrunning":
                    if (c.Target.Length == 0) return "Choose an app for the condition.";
                    break;
                case "device.connected":
                    if (c.Target.Length == 0 && c.Label.Length == 0) return "Choose a device for the condition.";
                    break;
                case "net.wifi":
                    if (c.Target.Length == 0) return "Enter the Wi-Fi network name for the condition.";
                    break;
            }
        }

        if (rule.Steps.Count == 0) return "Add at least one action.";
        if (rule.Steps.Count > MaxSteps) return $"A rule can have at most {MaxSteps} actions.";
        for (int i = 0; i < rule.Steps.Count; i++)
        {
            var s = rule.Steps[i];
            if (s.Type.Length == 0) return $"Action {i + 1} has no type.";
            switch (s.Type)
            {
                case AutoTypes.Notify:
                    if (s.Target.Length == 0) return $"Action {i + 1}: enter the notification text.";
                    break;
                case AutoTypes.Wait:
                    if (!double.TryParse(s.Target, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double seconds) || seconds is < 0 or > 3600)
                    {
                        return $"Action {i + 1}: wait 0 to 3600 seconds.";
                    }
                    break;
                case AutoTypes.Open:
                    if (s.Target.Length == 0) return $"Action {i + 1}: enter what to open.";
                    break;
                case AutoTypes.RunRule:
                case AutoTypes.EnableRule:
                case AutoTypes.DisableRule:
                    if (s.Target.Length == 0) return $"Action {i + 1}: choose a rule.";
                    break;
                default:
                    if (s.Type.StartsWith("auto.", StringComparison.Ordinal) && !AutoTypes.BuiltInSteps.Contains(s.Type))
                    {
                        return $"Action {i + 1}: unknown built-in action \"{s.Type}\".";
                    }
                    break;
            }
        }
        return null;
    }

    /// <summary>True for steps whose target is a rule id.</summary>
    public static bool IsRuleStep(string type) => type is AutoTypes.RunRule or AutoTypes.EnableRule or AutoTypes.DisableRule
        or "automations.run" or "automations.enable" or "automations.disable" or "automations.toggle";

    public sealed class ExportFile
    {
        public string Format { get; set; } = AutoValidation.Format;
        public int Version { get; set; } = 1;
        public List<AutoRule> Rules { get; set; } = new();
    }

    public static string Export(IEnumerable<AutoRule> rules) =>
        JsonSerializer.Serialize(new ExportFile { Rules = rules.ToList() }, Json);

    public static AutoRule Clone(AutoRule rule) =>
        JsonSerializer.Deserialize<AutoRule>(JsonSerializer.Serialize(rule, Json), Json)!;

    /// <summary>
    /// Reads rules from exported JSON (the export object, or a bare array of rules). Good rules are returned
    /// turned off and with fresh ids; each rejected rule adds a line to <paramref name="errors"/>.
    /// </summary>
    public static List<AutoRule> Import(string? json, int existingCount, List<string> errors)
    {
        var result = new List<AutoRule>();
        if (string.IsNullOrWhiteSpace(json))
        {
            errors.Add("The file is empty.");
            return result;
        }
        if (json.Length > MaxImportBytes)
        {
            errors.Add("The file is too large (1 MB at most).");
            return result;
        }

        JsonElement list;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String
                    && format.GetString() != Format)
                {
                    errors.Add("This is not a MultiKey automations file.");
                    return result;
                }
                if (root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number
                    && version.TryGetInt32(out int v) && v > 1)
                {
                    errors.Add("This file was made by a newer version of MultiKey Dashboard.");
                    return result;
                }
                if (!root.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
                {
                    errors.Add("The file has no \"rules\" list.");
                    return result;
                }
                list = rules.Clone();
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                list = root.Clone();
            }
            else
            {
                errors.Add("The file must contain a list of rules.");
                return result;
            }
        }
        catch (JsonException ex)
        {
            errors.Add("Not valid JSON: " + ex.Message);
            return result;
        }

        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        int index = 0;
        foreach (var item in list.EnumerateArray())
        {
            index++;
            if (existingCount + result.Count >= MaxRules)
            {
                errors.Add($"Only {MaxRules} rules are allowed; the rest were skipped.");
                break;
            }
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Rule {index}: not an object.");
                continue;
            }

            AutoRule? rule;
            try
            {
                rule = item.Deserialize<AutoRule>(Json);
            }
            catch (JsonException ex)
            {
                errors.Add($"Rule {index}: {ex.Message}");
                continue;
            }
            if (rule == null)
            {
                errors.Add($"Rule {index}: empty.");
                continue;
            }

            // A null list in the file would break Normalize's loops: treat it as empty.
            rule.Conditions = (rule.Conditions ?? new List<AutoCondition>()).Where(c => c != null).ToList();
            rule.Steps = (rule.Steps ?? new List<AutoStep>()).Where(s => s != null).ToList();
            Normalize(rule);
            string? problem = Validate(rule);
            if (problem != null)
            {
                errors.Add($"Rule {index}{(rule.Name.Length > 0 ? $" ({rule.Name})" : "")}: {problem}");
                continue;
            }

            string newId = NewId();
            if (rule.Id.Length > 0) idMap[rule.Id] = newId;
            rule.Id = newId;
            rule.Enabled = false;
            result.Add(rule);
        }

        // Steps that point at another imported rule follow it to its new id.
        foreach (var step in result.SelectMany(r => r.Steps))
        {
            if (IsRuleStep(step.Type) && idMap.TryGetValue(step.Target, out string? mapped)) step.Target = mapped;
        }

        if (index == 0) errors.Add("The file has no rules.");
        return result;
    }
}
