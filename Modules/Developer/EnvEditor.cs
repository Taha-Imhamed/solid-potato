using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Developer;

internal sealed class EnvVar
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    /// <summary>REG_EXPAND_SZ (values with %OTHER% references) rather than REG_SZ.</summary>
    public bool Expand { get; set; }
}

internal sealed record EnvChange(string Name, string Op, string? Old, string? New, bool Expand);

/// <summary>
/// Reads and writes the persistent environment (HKCU\Environment and HKLM\...\Session Manager\Environment),
/// only touching the values that changed, with a full snapshot backup before every write and a
/// WM_SETTINGCHANGE "Environment" broadcast after it.
/// </summary>
internal static class EnvEditor
{
    private const string SystemKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const int KeepBackups = 30;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private static RegistryKey? Open(string scope, bool write) => scope == "system"
        ? Registry.LocalMachine.OpenSubKey(SystemKey, write)
        : (write ? Registry.CurrentUser.CreateSubKey("Environment", true) : Registry.CurrentUser.OpenSubKey("Environment", false));

    public static List<EnvVar> Read(string scope)
    {
        var list = new List<EnvVar>();
        using var key = Open(scope, false);
        if (key == null) return list;
        foreach (string name in key.GetValueNames())
        {
            if (name.Length == 0) continue;
            var kind = key.GetValueKind(name);
            if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString)) continue;
            string value = key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
            list.Add(new EnvVar { Name = name, Value = value, Expand = kind == RegistryValueKind.ExpandString });
        }
        return list.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string? Validate(IEnumerable<EnvVar> set, IEnumerable<string> remove)
    {
        foreach (var v in set)
        {
            if (string.IsNullOrWhiteSpace(v.Name)) return "A variable name is empty.";
            if (v.Name.Length > 255 || v.Name.Contains('=') || v.Name.Contains('\0') || v.Name.Trim() != v.Name)
                return $"\"{v.Name}\" is not a valid variable name (no '=', no leading or trailing spaces).";
            if (v.Value.Length > 32767 || v.Value.Contains('\0')) return $"The value of {v.Name} is too long.";
        }
        foreach (var n in remove) if (string.IsNullOrWhiteSpace(n)) return "A variable to delete has no name.";
        return null;
    }

    /// <summary>What a save would change (no writes).</summary>
    public static List<EnvChange> Diff(string scope, IReadOnlyList<EnvVar> set, IReadOnlyList<string> remove)
    {
        var current = Read(scope).ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var changes = new List<EnvChange>();
        foreach (var v in set)
        {
            if (!current.TryGetValue(v.Name, out var old)) changes.Add(new EnvChange(v.Name, "add", null, v.Value, v.Expand));
            else if (old.Value != v.Value || old.Expand != v.Expand) changes.Add(new EnvChange(old.Name, "change", old.Value, v.Value, v.Expand));
        }
        foreach (var name in remove)
        {
            if (current.TryGetValue(name, out var old) && !set.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                changes.Add(new EnvChange(old.Name, "remove", old.Value, null, old.Expand));
        }
        return changes;
    }

    /// <summary>Backs up the scope, applies the changes and broadcasts. Returns the backup file name.</summary>
    public static string Apply(string scope, IReadOnlyList<EnvChange> changes, string backupDir)
    {
        string backup = Backup(scope, backupDir);
        using (var key = Open(scope, true) ?? throw new UnauthorizedAccessException("Cannot open the environment key for writing."))
        {
            foreach (var c in changes)
            {
                if (c.Op == "remove") key.DeleteValue(c.Name, false);
                else key.SetValue(c.Name, c.New ?? "", c.Expand ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            }
        }
        Broadcast();
        return backup;
    }

    public static string Backup(string scope, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        string file = $"{scope}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json";
        File.WriteAllText(Path.Combine(backupDir, file), JsonSerializer.Serialize(new { scope, saved = DateTime.Now, variables = Read(scope) }, Json));
        foreach (var old in new DirectoryInfo(backupDir).GetFiles(scope + "-*.json").OrderByDescending(f => f.Name).Skip(KeepBackups))
        {
            try { old.Delete(); } catch { }
        }
        return file;
    }

    public static List<object> ListBackups(string backupDir)
    {
        var list = new List<object>();
        if (!Directory.Exists(backupDir)) return list;
        foreach (var f in new DirectoryInfo(backupDir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(60))
        {
            string scope = f.Name.StartsWith("system-", StringComparison.Ordinal) ? "system" : "user";
            list.Add(new { file = f.Name, scope, saved = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") });
        }
        return list;
    }

    /// <summary>The changes that turn the current scope back into the backup snapshot.</summary>
    public static (string Scope, List<EnvChange> Changes) RestorePlan(string backupDir, string file)
    {
        if (!IconService.IsSafeFileName(file) || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Bad backup name.");
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(backupDir, file)));
        string scope = doc.RootElement.GetProperty("scope").GetString() == "system" ? "system" : "user";
        var vars = doc.RootElement.GetProperty("variables").Deserialize<List<EnvVar>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        var keep = new HashSet<string>(vars.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        var remove = Read(scope).Where(v => !keep.Contains(v.Name)).Select(v => v.Name).ToList();
        return (scope, Diff(scope, vars, remove));
    }

    public static void Broadcast()
    {
        // Explorer and new terminals reload the environment on this message.
        DevNative.SendMessageTimeout(DevNative.HWND_BROADCAST, DevNative.WM_SETTINGCHANGE, UIntPtr.Zero, "Environment",
            DevNative.SMTO_ABORTIFHUNG, 3000, out _);
    }

    /// <summary>For the PATH editor: does each entry exist (after expanding %VARS%)?</summary>
    public static List<bool> CheckPaths(IEnumerable<string> entries) => entries.Select(e =>
    {
        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(e.Trim().Trim('"'));
            return expanded.Length > 0 && (Directory.Exists(expanded) || File.Exists(expanded));
        }
        catch
        {
            return false;
        }
    }).ToList();
}
