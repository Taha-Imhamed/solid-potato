using System.IO;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Backup;

/// <summary>One file of the data folder that belongs in a backup.</summary>
internal sealed record CatalogFile(string Path, string FullPath, long Size, string Category);

/// <summary>A file holding values protected with Windows DPAPI: they only open on the PC and account that saved them.</summary>
internal sealed class ProtectedNote
{
    /// <summary>Path inside the data folder, with forward slashes.</summary>
    public string File { get; set; } = "";
    /// <summary>Where the values are, for example "modules.streaming.obsPassword". Never the values themselves.</summary>
    public List<string> Where { get; set; } = new();
    public int Count { get; set; }
}

/// <summary>
/// Decides which files of the data folder go into a backup, and which part ("category") each belongs to.
///
/// Never included: downloaded tools (tools\, apps\), caches, logs, backups\, WebView data, this module's
/// own state (backup\), temporary and damaged files, and any folder a module marks by putting a file
/// named ".nobackup" in it. The same rules decide what a restore may write, so a backup file can never
/// place a program into tools\ or apps\.
/// </summary>
internal static class BackupCatalog
{
    /// <summary>A module puts an empty file with this name in a folder to keep that folder out of backups.</summary>
    public const string ExcludeMarker = ".nobackup";

    public const string Settings = "settings";
    public const string Icons = "icons";
    public const string Sounds = "sounds";
    public const string Vault = "vault";
    public const string Clipboard = "clipboard";
    private const string ModulePrefix = "module:";

    private static readonly HashSet<string> NeverTopLevel = new(StringComparer.OrdinalIgnoreCase)
    {
        "tools", "apps", "backups", "backup", "WebView2", "EBWebView", "dpapi-selftest", "update-temp"
    };

    private static readonly HashSet<string> NeverFolder = new(StringComparer.OrdinalIgnoreCase)
    {
        "cache", "caches", "thumbs", "proxy", "logs", "temp", "tmp"
    };

    /// <summary>Caches and state that do not follow the naming above (path prefixes, lowercase, backslashes).</summary>
    private static readonly string[] NeverPrefix =
    {
        @"media\lyrics\", @"icons\games\deals\", @"files\scan.bin", @"vault\lockout.json", "overlay-snapshot.png"
    };

    private static readonly HashSet<string> NeverExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".tmp", ".part", ".lock"
    };

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Lists the files to back up, sorted by path.</summary>
    public static List<CatalogFile> Scan(string dataDir, bool includeVault, bool includeClipboard)
    {
        var result = new List<CatalogFile>();
        string root = System.IO.Path.GetFullPath(dataDir).TrimEnd('\\');
        if (!Directory.Exists(root)) return result;
        Walk(root, root, result);
        result.RemoveAll(f => (f.Category == Vault && !includeVault) || (f.Category == Clipboard && !includeClipboard));
        result.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return result;
    }

    private static void Walk(string root, string dir, List<CatalogFile> result)
    {
        IEnumerable<FileSystemInfo> items;
        try
        {
            var info = new DirectoryInfo(dir);
            if (dir != root && File.Exists(System.IO.Path.Combine(dir, ExcludeMarker))) return;
            items = info.EnumerateFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (FileSystemInfo item in items)
        {
            try
            {
                // Links and junctions are not followed: they may point outside the data folder.
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string relative = item.FullName[(root.Length + 1)..];
                if (item is DirectoryInfo)
                {
                    if (!IsExcluded(relative + "\\")) Walk(root, item.FullName, result);
                }
                else if (item is FileInfo file && !IsExcluded(relative))
                {
                    result.Add(new CatalogFile(relative, file.FullName, file.Length, CategoryOf(relative)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file that vanished or cannot be read is left out.
            }
        }
    }

    /// <summary>True when a path (relative to the data folder) is never backed up or restored. A trailing slash marks a folder.</summary>
    public static bool IsExcluded(string relative)
    {
        string path = relative.Replace('/', '\\');
        bool isFolder = path.EndsWith('\\');
        string[] parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return true;
        if (NeverTopLevel.Contains(parts[0]) && (parts.Length > 1 || isFolder)) return true;

        int folders = isFolder ? parts.Length : parts.Length - 1;
        for (int i = 0; i < folders; i++)
        {
            if (NeverFolder.Contains(parts[i]) || parts[i].StartsWith(".restore-", StringComparison.OrdinalIgnoreCase)) return true;
        }

        string lower = path.ToLowerInvariant();
        foreach (string prefix in NeverPrefix)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        if (isFolder) return false;

        string name = parts[^1];
        if (name.Equals(ExcludeMarker, StringComparison.OrdinalIgnoreCase)) return true;
        if (NeverExtension.Contains(System.IO.Path.GetExtension(name))) return true;
        if (name.Contains(".damaged-", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The part of the app a file belongs to; restores can pick parts.</summary>
    public static string CategoryOf(string relative)
    {
        string path = relative.Replace('/', '\\');
        int slash = path.IndexOf('\\');
        if (slash < 0)
        {
            string lower = path.ToLowerInvariant();
            if (lower == "config.json" || lower == "config.json.bak" || (lower.StartsWith("config.schema-", StringComparison.Ordinal) && lower.EndsWith(".json", StringComparison.Ordinal)))
            {
                return Settings;
            }
            // A loose module file such as automations-history.json or remote-find.json.
            int cut = lower.IndexOfAny(new[] { '-', '.', '_' });
            return ModulePrefix + (cut > 0 ? lower[..cut] : lower);
        }

        string top = path[..slash].ToLowerInvariant();
        return top switch
        {
            "icons" => Icons,
            "sounds" => Sounds,
            "vault" => Vault,
            "clipboard" => Clipboard,
            _ => ModulePrefix + top
        };
    }

    public static string LabelOf(string category) => category switch
    {
        Settings => "Settings and keys",
        Icons => "Icons",
        Sounds => "Sounds",
        Vault => "Vault (encrypted with your PIN)",
        Clipboard => "Clipboard history and snippets",
        "module:screentime" => "Screen time",
        "module:audioplus" => "Audio extras",
        _ when category.StartsWith(ModulePrefix, StringComparison.Ordinal) && category.Length > ModulePrefix.Length
            => char.ToUpperInvariant(category[ModulePrefix.Length]) + category[(ModulePrefix.Length + 1)..],
        _ => category
    };

    /// <summary>Sort order for lists: settings first, then icons and sounds, then modules by name.</summary>
    public static int OrderOf(string category) => category switch
    {
        Settings => 0,
        Icons => 1,
        Sounds => 2,
        Vault => 8,
        Clipboard => 9,
        _ => 5
    };

    /// <summary>
    /// True when a path from a backup file is safe to use below the data folder: relative, no "..",
    /// no drive or stream names, no device names, and it resolves inside <paramref name="root"/>.
    /// </summary>
    public static bool IsSafeRelative(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 400) return false;
        if (relative.IndexOf('\0') >= 0 || relative.Contains(':')) return false;
        string path = relative.Replace('/', '\\');
        if (path.StartsWith('\\') || path.EndsWith('\\') || System.IO.Path.IsPathRooted(path)) return false;

        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        foreach (string part in path.Split('\\'))
        {
            if (part.Length == 0 || part == "." || part == "..") return false;
            if (part.EndsWith(' ') || part.EndsWith('.')) return false;
            if (part.IndexOfAny(invalid) >= 0) return false;
            string stem = part.Split('.')[0];
            if (DeviceNames.Contains(stem)) return false;
        }

        string fullRoot = System.IO.Path.GetFullPath(root).TrimEnd('\\') + "\\";
        string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(fullRoot, path));
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    // ----- DPAPI-protected values -----

    /// <summary>Start of every DPAPI blob (version 1 + the provider GUID).</summary>
    private static readonly byte[] DpapiHeader =
    {
        0x01, 0x00, 0x00, 0x00, 0xD0, 0x8C, 0x9D, 0xDF, 0x01, 0x15, 0xD1, 0x11, 0x8C, 0x7A, 0x00, 0xC0, 0x4F, 0xC2, 0x97, 0xEB
    };

    /// <summary>The same header as the start of a base64 string.</summary>
    private const string DpapiBase64 = "AQAAANCMnd8BFdERjHoAwE/Cl+s";
    private const string DpapiTag = "dpapi:";
    private const long MaxScanBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Finds values protected with Windows DPAPI (the OBS password, API keys, sign-in tokens, the vault's
    /// "stay unlocked" key). They cannot be read on another PC, so the user is told to enter them again there.
    /// Only places are reported, never values.
    /// </summary>
    public static List<ProtectedNote> FindProtected(IEnumerable<CatalogFile> files)
    {
        var notes = new List<ProtectedNote>();
        foreach (CatalogFile file in files)
        {
            try
            {
                ProtectedNote? note = Inspect(file);
                if (note != null) notes.Add(note);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable right now: the backup step reports files it cannot read.
            }
        }
        return notes;
    }

    private static ProtectedNote? Inspect(CatalogFile file)
    {
        if (file.Size < DpapiTag.Length) return null;
        string shown = file.Path.Replace('\\', '/');
        using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] head = new byte[DpapiHeader.Length];
        int got = stream.Read(head, 0, head.Length);
        if (got == head.Length && head.AsSpan().SequenceEqual(DpapiHeader))
        {
            return new ProtectedNote { File = shown, Count = 1, Where = { "the whole file" } };
        }

        if (file.Size > MaxScanBytes || !LooksLikeText(file.Path)) return null;
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string text = reader.ReadToEnd();
        if (!text.Contains(DpapiTag, StringComparison.Ordinal) && !text.Contains(DpapiBase64, StringComparison.Ordinal)) return null;

        var note = new ProtectedNote { File = shown };
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            Collect(document.RootElement, "", note);
        }
        catch (JsonException)
        {
            note.Count = CountOccurrences(text, DpapiTag) + CountOccurrences(text, DpapiBase64);
        }
        return note.Count > 0 ? note : null;
    }

    private static bool LooksLikeText(string path)
    {
        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension is ".json" or ".bak" or ".txt" or ".ini" or ".cfg" or ".xml" or ".yaml" or ".yml" or "";
    }

    private static void Collect(JsonElement element, string path, ProtectedNote note)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Collect(property.Value, path.Length == 0 ? property.Name : path + "." + property.Name, note);
                }
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Collect(item, path + "[" + index++ + "]", note);
                }
                break;
            case JsonValueKind.String:
                string value = element.GetString() ?? "";
                if (value.StartsWith(DpapiTag, StringComparison.Ordinal) || value.StartsWith(DpapiBase64, StringComparison.Ordinal))
                {
                    note.Count++;
                    if (note.Where.Count < 20) note.Where.Add(path);
                }
                break;
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
