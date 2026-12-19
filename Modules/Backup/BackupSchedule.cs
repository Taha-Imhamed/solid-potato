using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>A backup in the sync folder that another PC wrote.</summary>
internal sealed class SyncCandidate
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public string AppVersion { get; set; } = "";
    public string Machine { get; set; } = "";
    public string ConfigHash { get; set; } = "";
}

/// <summary>An automatic copy kept in the data folder's backups folder.</summary>
internal sealed class SafetyCopy
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>"before-update", "before-restore" or "backup".</summary>
    public string Kind { get; set; } = "";
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
}

/// <summary>
/// Automatic backups to a folder (daily or weekly, keeping the newest N of this PC), the single
/// "sync" backup per PC, and finding a newer backup from another PC. The folder can be one that the
/// user's own OneDrive client syncs: there is no cloud API and no sign-in here.
/// </summary>
internal static class BackupSchedule
{
    public static TimeSpan IntervalOf(string interval) => interval == "daily" ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7);

    public static bool IsDue(DateTime? lastUtc, string interval, DateTime nowUtc) =>
        lastUtc == null || nowUtc - lastUtc.Value >= IntervalOf(interval) || lastUtc.Value > nowUtc.AddDays(1);

    private static string Short(string machine) => machine.Length >= 8 ? machine[..8] : machine.PadRight(8, '0');

    public static string AutoPattern(string machine) => $"MultiKey-auto-{Short(machine)}-*{BackupArchive.Extension}";

    public static string AutoName(string machine, DateTime local) =>
        $"MultiKey-auto-{Short(machine)}-{local.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{BackupArchive.Extension}";

    public static string ManualName(DateTime local) =>
        $"MultiKey-backup-{local.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}{BackupArchive.Extension}";

    /// <summary>One file per PC, replaced each time, so the folder does not fill up.</summary>
    public static string SyncName(string machine) => $"MultiKey-sync-{Short(machine)}{BackupArchive.Extension}";

    /// <summary>
    /// Writes an automatic backup into <paramref name="folder"/> and deletes this PC's older ones beyond
    /// <paramref name="keep"/>. Backups of other PCs in the same folder are never deleted.
    /// </summary>
    public static string RunAuto(string dataDir, string folder, BackupOptions options, int keep, string appVersion, int schema,
        DateTime nowLocal, string? machine = null, CancellationToken cancel = default)
    {
        machine ??= BackupArchive.MachineId;
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, AutoName(machine, nowLocal));
        options.Kind = "auto";
        BackupArchive.Create(dataDir, path, options, appVersion, schema, null, cancel, machine);
        BackupArchive.Prune(folder, AutoPattern(machine), Math.Clamp(keep, 1, 365));
        return path;
    }

    /// <summary>Writes (replaces) this PC's sync backup in <paramref name="folder"/>.</summary>
    public static string WriteSync(string dataDir, string folder, BackupOptions options, string appVersion, int schema,
        string? machine = null, CancellationToken cancel = default)
    {
        machine ??= BackupArchive.MachineId;
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, SyncName(machine));
        options.Kind = "sync";
        BackupArchive.Create(dataDir, path, options, appVersion, schema, null, cancel, machine);
        return path;
    }

    /// <summary>
    /// The newest backup in the folder that another PC made after <paramref name="seenUtc"/>, or null.
    /// Only the readable summary of each file is read; nothing is restored.
    /// </summary>
    public static SyncCandidate? FindNewerFromOtherPc(string folder, string myMachine, DateTime seenUtc)
    {
        SyncCandidate? best = null;
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            foreach (string path in Directory.EnumerateFiles(folder, "*" + BackupArchive.Extension))
            {
                BackupHint? hint = BackupArchive.ReadHint(path);
                if (hint == null || string.IsNullOrEmpty(hint.Machine) || hint.Machine == myMachine) continue;
                if (!DateTime.TryParse(hint.Created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime created)) continue;
                created = created.ToUniversalTime();
                if (created <= seenUtc) continue;
                if (best == null || created > best.CreatedUtc)
                {
                    best = new SyncCandidate
                    {
                        Path = path,
                        Name = System.IO.Path.GetFileName(path),
                        CreatedUtc = created,
                        AppVersion = hint.AppVersion,
                        Machine = hint.Machine,
                        ConfigHash = hint.ConfigHash
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return best;
    }

    /// <summary>The automatic copies in &lt;data&gt;\backups: before-update-*, before-restore-* and backups saved there.</summary>
    public static List<SafetyCopy> ListSafetyCopies(string dataDir)
    {
        var list = new List<SafetyCopy>();
        try
        {
            var folder = new DirectoryInfo(Path.Combine(dataDir, BackupArchive.BackupsFolder));
            if (!folder.Exists) return list;
            foreach (FileInfo file in folder.GetFiles())
            {
                string? kind = KindOf(file.Name);
                if (kind == null) continue;
                list.Add(new SafetyCopy { Name = file.Name, Path = file.FullName, Kind = kind, Size = file.Length, ModifiedUtc = file.LastWriteTimeUtc });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return list.OrderByDescending(c => c.ModifiedUtc).ToList();
    }

    private static string? KindOf(string name)
    {
        string lower = name.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            if (lower.StartsWith("before-update-", StringComparison.Ordinal)) return "before-update";
            if (lower.StartsWith("before-restore-", StringComparison.Ordinal)) return "before-restore";
            return null;
        }
        return lower.EndsWith(BackupArchive.Extension, StringComparison.Ordinal) ? "backup" : null;
    }

    /// <summary>The full path of a safety copy by file name, or null when the name is not one of them.</summary>
    public static string? ResolveSafetyCopy(string dataDir, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || KindOf(name) == null) return null;
        string path = Path.Combine(dataDir, BackupArchive.BackupsFolder, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The user's OneDrive folder: the path only, from the environment or the registry. Nothing in it is
    /// read. Returns null when OneDrive is not set up.
    /// </summary>
    public static string? FindOneDriveFolder()
    {
        foreach (string name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value) && Directory.Exists(value)) return value;
        }
        foreach (string key in new[] { @"Software\Microsoft\OneDrive", @"Software\Microsoft\OneDrive\Accounts\Personal", @"Software\Microsoft\OneDrive\Accounts\Business1" })
        {
            try
            {
                using RegistryKey? registry = Registry.CurrentUser.OpenSubKey(key);
                if (registry?.GetValue("UserFolder") is string value && !string.IsNullOrWhiteSpace(value) && Directory.Exists(value)) return value;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }
        return null;
    }

    /// <summary>&lt;OneDrive&gt;\Apps\MultiKey Dashboard.</summary>
    public static string OneDriveAppFolder(string oneDrive) => Path.Combine(oneDrive, "Apps", "MultiKey Dashboard");
}
