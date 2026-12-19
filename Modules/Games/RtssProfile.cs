using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// A RivaTuner Statistics Server profile (INI text: Profiles\Global or Profiles\&lt;exe&gt;.cfg). Edits change only
/// the lines they touch, keep every other line, comment, key order and the file's line endings.
/// Pure (unit-tested on sample profiles).
/// </summary>
internal sealed class RtssProfile
{
    private readonly List<string> _lines;
    private readonly string _newline;
    private readonly bool _trailingNewline;

    public RtssProfile(string text)
    {
        text ??= "";
        _newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
        _trailingNewline = text.Length == 0 || text.EndsWith('\n');
        _lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (_trailingNewline && _lines.Count > 0 && _lines[^1].Length == 0) _lines.RemoveAt(_lines.Count - 1);
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < _lines.Count; i++)
        {
            sb.Append(_lines[i]);
            if (i < _lines.Count - 1 || _trailingNewline) sb.Append(_newline);
        }
        return sb.ToString();
    }

    /// <summary>Index range of a section's body: (header line, end exclusive), or null.</summary>
    private (int Header, int End)? Section(string name)
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            if (!IsHeader(_lines[i], out string n) || !n.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            int end = i + 1;
            while (end < _lines.Count && !IsHeader(_lines[end], out _)) end++;
            return (i, end);
        }
        return null;
    }

    private static bool IsHeader(string line, out string name)
    {
        string t = line.Trim();
        if (t.Length > 2 && t[0] == '[' && t[^1] == ']')
        {
            name = t[1..^1].Trim();
            return true;
        }
        name = "";
        return false;
    }

    private static bool IsKey(string line, string key, out string value)
    {
        value = "";
        string t = line.TrimStart();
        if (t.StartsWith(';') || t.StartsWith('#')) return false;
        int eq = t.IndexOf('=');
        if (eq <= 0 || !t[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return false;
        value = t[(eq + 1)..].Trim();
        return true;
    }

    public string? Get(string section, string key)
    {
        if (Section(section) is not { } range) return null;
        for (int i = range.Header + 1; i < range.End; i++)
        {
            if (IsKey(_lines[i], key, out string value)) return value;
        }
        return null;
    }

    public void Set(string section, string key, string value)
    {
        if (Section(section) is not { } range)
        {
            if (_lines.Count > 0 && _lines[^1].Trim().Length > 0) _lines.Add("");
            _lines.Add($"[{section}]");
            _lines.Add($"{key}={value}");
            return;
        }
        for (int i = range.Header + 1; i < range.End; i++)
        {
            if (!IsKey(_lines[i], key, out _)) continue;
            string line = _lines[i];
            _lines[i] = line[..(line.IndexOf('=') + 1)] + value; // Keeps the key's spelling and indentation.
            return;
        }
        int insert = range.End;
        while (insert > range.Header + 1 && _lines[insert - 1].Trim().Length == 0) insert--;
        _lines.Insert(insert, $"{key}={value}");
    }

    /// <summary>[Framerate] Limit / LimitDenominator (newer RTSS stores 59.94 as 59940 / 1000). 0 = no limit.</summary>
    public double FramerateLimit
    {
        get
        {
            double limit = ParseNum(Get("Framerate", "Limit"));
            double denominator = ParseNum(Get("Framerate", "LimitDenominator"));
            if (denominator < 1) denominator = 1;
            return limit <= 0 ? 0 : Math.Round(limit / denominator, 3);
        }
    }

    /// <summary>Sets a whole-number limit (0 = off). LimitDenominator is reset to 1 when the file has it.</summary>
    public void SetFramerateLimit(int fps)
    {
        Set("Framerate", "Limit", Math.Clamp(fps, 0, 1000).ToString(CultureInfo.InvariantCulture));
        if (Get("Framerate", "LimitDenominator") != null) Set("Framerate", "LimitDenominator", "1");
    }

    private static double ParseNum(string? s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;

    // ---------- Names and macro targets ----------

    private static readonly Regex ExeName = new(@"^[A-Za-z0-9 _.()+\-\[\]]{1,120}\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// "" or "global" -> "Global"; "game" or "game.exe" -> "game.exe.cfg". Null for anything that is not a bare
    /// exe name (no folders, no "..", so a write can never leave the Profiles folder).
    /// </summary>
    public static string? FileNameFor(string? exe)
    {
        exe = (exe ?? "").Trim().Trim('"');
        if (exe.Length == 0 || exe.Equals("global", StringComparison.OrdinalIgnoreCase)) return "Global";
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        if (exe.Contains("..", StringComparison.Ordinal) || exe.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 || !ExeName.IsMatch(exe)) return null;
        return exe + ".cfg";
    }

    /// <summary>
    /// games.fpslimit targets: "60", "off" (or "0"), "141@game.exe", "off@game.exe". Returns null fps on a bad target.
    /// </summary>
    public static (int? Fps, string Exe, string? Error) ParseTarget(string? target)
    {
        string t = (target ?? "").Trim();
        string exe = "";
        int at = t.IndexOf('@');
        if (at >= 0)
        {
            exe = t[(at + 1)..].Trim();
            t = t[..at].Trim();
            if (FileNameFor(exe) is null or "Global") return (null, exe, $"\"{exe}\" is not a program name.");
        }
        if (t.Equals("off", StringComparison.OrdinalIgnoreCase) || t == "0") return (0, exe, null);
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps) && fps is >= 10 and <= 1000) return (fps, exe, null);
        return (null, exe, "Use a frame rate from 10 to 1000, or off (for example 60, off or 141@game.exe).");
    }
}
