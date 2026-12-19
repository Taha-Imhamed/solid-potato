using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.RustyFiles;

/// <summary>
/// Reads what RustyFiles stores (read-only, except the theme): pinned folders from <c>settings.toml</c> (<c>pinned = [...]</c>,
/// absent = upstream's default known folders), recent folders from <c>folder_history.json</c>
/// (<c>[{ "path", "last_ms", "count" }]</c>), and writes the "MultiKey" colour theme folder (<c>themes\MultiKey\theme.toml</c>,
/// upstream docs/themes.md).
/// </summary>
internal static class RustyFilesData
{
    public sealed record Place(string Id, string Name, string Path, string Icon);

    public sealed record DriveTile(string Path, string Name, string Label, string Kind, long Total, long Free);

    public static List<Place> KnownPlaces()
    {
        var list = new List<Place>();
        void Add(string id, string name, string icon)
        {
            string? p = RustyFilesApp.ResolveTarget(id);
            if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) list.Add(new Place(id, name, p, icon));
        }
        Add("home", "Home", "home");
        Add("downloads", "Downloads", "download");
        Add("desktop", "Desktop", "monitor");
        Add("documents", "Documents", "file-text");
        return list;
    }

    /// <summary>Ready drives with their free space. Can take a moment for network drives: call off the UI thread.</summary>
    public static List<DriveTile> Drives()
    {
        var list = new List<DriveTile>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                if (!d.IsReady) continue;
                string label = d.VolumeLabel;
                string kind = d.DriveType switch { DriveType.Removable => "Removable", DriveType.Network => "Network", _ => "Local disk" };
                list.Add(new DriveTile(d.Name, d.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(label) ? kind : label, kind, d.TotalSize, d.AvailableFreeSpace));
            }
            catch
            {
                // A drive that went away while we looked.
            }
        }
        return list;
    }

    /// <summary>The user's pinned folders (null when RustyFiles uses its defaults or has no settings yet).</summary>
    public static List<string>? Pinned()
    {
        string? dir = RustyFilesApp.SettingsDir;
        if (dir == null) return null;
        string file = Path.Combine(dir, "settings.toml");
        try
        {
            if (!File.Exists(file)) return null;
            return ParseTopLevelStringArray(File.ReadAllText(file), "pinned");
        }
        catch
        {
            return null;
        }
    }

    public sealed record Recent(string Path, string Name, DateTime When, int Count);

    /// <summary>The most recently visited folders RustyFiles recorded.</summary>
    public static List<Recent> RecentFolders(int max)
    {
        var list = new List<Recent>();
        string? dir = RustyFilesApp.LocalDataDir;
        if (dir == null) return list;
        string file = Path.Combine(dir, "folder_history.json");
        try
        {
            if (!File.Exists(file)) return list;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            foreach (var v in doc.RootElement.EnumerateArray())
            {
                string path = v.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
                if (path.Length == 0) continue;
                long ms = v.TryGetProperty("last_ms", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt64() : 0;
                int count = v.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                list.Add(new Recent(path, DisplayName(path), DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime, count));
            }
        }
        catch
        {
            return list;
        }
        return list
            .OrderByDescending(r => r.When)
            // Local folders that are gone are dropped; network paths are not probed (an offline share would hang).
            .Where(r => r.Path.StartsWith(@"\\", StringComparison.Ordinal) || SafeExists(r.Path))
            .Take(max)
            .ToList();
    }

    public static string DisplayName(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static bool SafeExists(string path)
    {
        try { return Directory.Exists(path); }
        catch { return false; }
    }

    // ---------- settings.toml (minimal, read-only TOML) ----------

    /// <summary>The top-level (before the first [table]) array of strings <paramref name="key"/> = [ "...", '...' ].</summary>
    public static List<string>? ParseTopLevelStringArray(string toml, string key)
    {
        string head = TopLevelPart(toml);
        var m = Regex.Match(head, @"(?m)^\s*" + Regex.Escape(key) + @"\s*=\s*\[");
        if (!m.Success) return null;
        var list = new List<string>();
        int i = m.Index + m.Length;
        while (i < head.Length)
        {
            char c = head[i];
            if (c == ']') return list;
            if (c == '#') { while (i < head.Length && head[i] != '\n') i++; continue; }
            if (c == '"' || c == '\'')
            {
                var (value, next) = ReadString(head, i);
                if (value == null) return list;
                list.Add(value);
                i = next;
                continue;
            }
            i++;
        }
        return list;
    }

    /// <summary>
    /// The part of the file before the first table header. A header is a <c>[name]</c> or <c>[[name]]</c> line at column 0 (how
    /// the toml crate writes them); indented lines that start with "[" are items of a multi-line array, not headers.
    /// </summary>
    private static string TopLevelPart(string toml)
    {
        var m = Regex.Match(toml, @"(?m)^\[{1,2}[A-Za-z0-9_\-.""' ]+\]{1,2}[ \t]*(#.*)?\r?$");
        return m.Success ? toml[..m.Index] : toml;
    }

    private static (string? value, int next) ReadString(string s, int i)
    {
        char quote = s[i];
        bool multi = i + 2 < s.Length && s[i + 1] == quote && s[i + 2] == quote;
        if (multi) return (null, s.Length); // Not used for paths.
        var sb = new StringBuilder();
        i++;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == quote) return (sb.ToString(), i + 1);
            if (c == '\n') return (null, i);
            if (quote == '"' && c == '\\' && i + 1 < s.Length)
            {
                char e = s[i + 1];
                switch (e)
                {
                    case '\\': sb.Append('\\'); i += 2; continue;
                    case '"': sb.Append('"'); i += 2; continue;
                    case 'n': sb.Append('\n'); i += 2; continue;
                    case 't': sb.Append('\t'); i += 2; continue;
                    case 'r': sb.Append('\r'); i += 2; continue;
                    case 'b': sb.Append('\b'); i += 2; continue;
                    case 'f': sb.Append('\f'); i += 2; continue;
                    case 'u' when i + 5 < s.Length:
                        sb.Append((char)Convert.ToInt32(s.Substring(i + 2, 4), 16)); i += 6; continue;
                    case 'U' when i + 9 < s.Length:
                        sb.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 2, 8), 16))); i += 10; continue;
                    default: sb.Append(e); i += 2; continue;
                }
            }
            sb.Append(c);
            i++;
        }
        return (null, i);
    }

    // ---------- The MultiKey theme ----------

    public const string ThemeName = "MultiKey";

    /// <summary>
    /// MultiKey's look as a RustyFiles theme folder: light = white surfaces with a blue accent, dark = black with a green accent.
    /// Only keys from upstream's list (themes.rs COLOR_KEYS) are used.
    /// </summary>
    public const string ThemeToml = """
        # MultiKey: written by MultiKey Dashboard so RustyFiles matches the dashboard.
        # Light: white surfaces, blue accent. Dark: black, green accent.
        # For the colours exactly as written, choose Settings > Appearance > Background material > Solid in RustyFiles.

        [light]
        window_bg = "#F6F8FB"
        titlebar_bg = "#F6F8FB"
        sidebar_bg = "#F1F4F9"
        content_bg = "#FFFFFF"
        card_bg = "#FFFFFF"
        bar_bg = "#F6F8FB"
        tile_bg = "#FFFFFF"
        tile_hover = "#EEF2F8"
        border = "#0F172A1F"
        divider = "#0F172A14"
        text = "#0F172A"
        text_secondary = "#475569"
        text_tertiary = "#64748B"
        accent = "#2563EB"
        accent_text = "#FFFFFF"
        hover = "#2563EB0F"
        pressed = "#2563EB1F"
        selection = "#2563EB24"
        selection_border = "#2563EB"
        tab_active = "#FFFFFF"
        danger = "#DC2626"

        [dark]
        window_bg = "#000000"
        titlebar_bg = "#000000"
        sidebar_bg = "#050605"
        content_bg = "#0A0B0A"
        card_bg = "#111311"
        bar_bg = "#000000"
        tile_bg = "#111311"
        tile_hover = "#1A1D1A"
        border = "#FFFFFF1F"
        divider = "#FFFFFF14"
        text = "#F2F5F2"
        text_secondary = "#B4BBB4"
        text_tertiary = "#858C85"
        accent = "#22C55E"
        accent_text = "#03140A"
        hover = "#22C55E14"
        pressed = "#22C55E26"
        selection = "#22C55E33"
        selection_border = "#22C55E"
        tab_active = "#0A0B0A"
        danger = "#F87171"
        """;

    public static string? ThemeFile => RustyFilesApp.SettingsDir is { } d ? Path.Combine(d, "themes", ThemeName, "theme.toml") : null;

    public static bool ThemeInstalled => ThemeFile is { } f && File.Exists(f);

    /// <summary>Whether settings.toml selects our theme folder (<c>theme_folder = "MultiKey"</c>).</summary>
    public static bool ThemeSelected()
    {
        string? dir = RustyFilesApp.SettingsDir;
        if (dir == null) return false;
        try
        {
            string file = Path.Combine(dir, "settings.toml");
            if (!File.Exists(file)) return false;
            var m = Regex.Match(TopLevelPart(File.ReadAllText(file)), @"(?m)^\s*theme_folder\s*=\s*[""']([^""']*)[""']");
            return m.Success && m.Groups[1].Value == ThemeName;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the theme folder and, with <paramref name="select"/>, points RustyFiles at it (or back at no theme folder). Only the
    /// one top-level <c>theme_folder</c> line of settings.toml is written or replaced; every other line stays as it is. RustyFiles'
    /// settings have serde defaults, so a file holding only that line is valid. Returns an error or null.
    /// </summary>
    public static string? ApplyTheme(bool select)
    {
        string? dir = RustyFilesApp.SettingsDir;
        string? themeFile = ThemeFile;
        if (dir == null || themeFile == null) return "Install RustyFiles first.";
        try
        {
            if (select)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(themeFile)!);
                File.WriteAllText(themeFile, ThemeToml.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));
            }
            string settings = Path.Combine(dir, "settings.toml");
            string text = File.Exists(settings) ? File.ReadAllText(settings) : "";
            string line = $"theme_folder = \"{(select ? ThemeName : "")}\"";
            string head = TopLevelPart(text);
            var m = Regex.Match(head, @"(?m)^[ \t]*theme_folder[ \t]*=.*$");
            string updated = m.Success
                ? text[..m.Index] + line + text[(m.Index + m.Length)..]
                : line + "\n" + text;
            if (!m.Success && !select) return null; // Nothing selected, nothing to undo.
            // A theme_folder line we did not see as top-level: never write a second one (a duplicate key would make RustyFiles
            // reject the whole file and start from defaults).
            if (!m.Success && Regex.IsMatch(text, @"(?m)^[ \t]*theme_folder[ \t]*="))
            {
                return "RustyFiles' settings file has an unexpected layout; choose the theme in RustyFiles › Settings › Appearance › Theme folder.";
            }
            Directory.CreateDirectory(dir);
            string temp = settings + ".multikey.tmp";
            File.WriteAllText(temp, updated, new UTF8Encoding(false));
            File.Move(temp, settings, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
