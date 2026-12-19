using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Creator;

/// <summary>One caption: times in seconds.</summary>
internal sealed class Caption
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = "";
}

/// <summary>One marker: seconds from the start of the recording.</summary>
internal sealed class Marker
{
    public double T { get; set; }
    public string Label { get; set; } = "";
}

/// <summary>Burn-in look. Sizes are relative so they fit any resolution.</summary>
internal sealed class CaptionStyle
{
    /// <summary>clean, boxed or shorts.</summary>
    public string Preset { get; set; } = "clean";
    /// <summary>Font size as a percentage of the shorter video side.</summary>
    public double Size { get; set; } = 4.5;
    public double Outline { get; set; } = 2;
    /// <summary>bottom, middle or top.</summary>
    public string Position { get; set; } = "bottom";
    public bool Bold { get; set; }
    public bool Uppercase { get; set; }
    /// <summary>white or yellow.</summary>
    public string Color { get; set; } = "white";
}

/// <summary>Text formats: SRT, WebVTT, ASS, whisper JSON, YouTube chapters, CSV and EDL. Pure functions.</summary>
internal static class CreatorText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string F(double v) => v.ToString("0.###", Inv);

    // ---------- Captions ----------

    public static List<Caption> Clean(IEnumerable<Caption>? items)
    {
        var list = new List<Caption>();
        foreach (var c in items ?? Enumerable.Empty<Caption>())
        {
            string text = (c.Text ?? "").Replace("\r", "").Trim();
            if (text.Length == 0 || double.IsNaN(c.Start) || double.IsNaN(c.End)) continue;
            double start = Math.Max(0, c.Start);
            double end = Math.Max(start + 0.05, c.End);
            list.Add(new Caption { Start = start, End = end, Text = text.Length > 2000 ? text[..2000] : text });
        }
        return list.OrderBy(c => c.Start).Take(20000).ToList();
    }

    private static string Stamp(double seconds, char separator)
    {
        long ms = (long)Math.Round(Math.Max(0, seconds) * 1000);
        return string.Format(Inv, "{0:00}:{1:00}:{2:00}{3}{4:000}", ms / 3600000, ms / 60000 % 60, ms / 1000 % 60, separator, ms % 1000);
    }

    public static string ToSrt(IReadOnlyList<Caption> items)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < items.Count; i++)
        {
            sb.Append(i + 1).Append("\r\n");
            sb.Append(Stamp(items[i].Start, ',')).Append(" --> ").Append(Stamp(items[i].End, ',')).Append("\r\n");
            // A blank line ends a cue, so text never contains one.
            sb.Append(Regex.Replace(items[i].Text, @"\n\s*\n", "\n").Replace("\n", "\r\n")).Append("\r\n\r\n");
        }
        return sb.ToString();
    }

    public static string ToVtt(IReadOnlyList<Caption> items)
    {
        var sb = new StringBuilder("WEBVTT\n\n");
        for (int i = 0; i < items.Count; i++)
        {
            sb.Append(i + 1).Append('\n');
            sb.Append(Stamp(items[i].Start, '.')).Append(" --> ").Append(Stamp(items[i].End, '.')).Append('\n');
            string text = Regex.Replace(items[i].Text, @"\n\s*\n", "\n").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            sb.Append(text).Append("\n\n");
        }
        return sb.ToString();
    }

    private static readonly Regex SrtTime = new(@"(\d+):(\d\d):(\d\d)[,.](\d{1,3})\s*-->\s*(\d+):(\d\d):(\d\d)[,.](\d{1,3})", RegexOptions.Compiled);

    /// <summary>Reads an .srt (or simple .vtt) file's cues.</summary>
    public static List<Caption> ParseSrt(string text)
    {
        var list = new List<Caption>();
        Caption? current = null;
        foreach (string raw in text.Replace("\r", "").Split('\n'))
        {
            var m = SrtTime.Match(raw);
            if (m.Success)
            {
                double T(int g) => int.Parse(m.Groups[g].Value, Inv) * 3600 + int.Parse(m.Groups[g + 1].Value, Inv) * 60 +
                                   int.Parse(m.Groups[g + 2].Value, Inv) + int.Parse(m.Groups[g + 3].Value.PadRight(3, '0'), Inv) / 1000.0;
                current = new Caption { Start = T(1), End = T(5) };
                list.Add(current);
            }
            else if (raw.Trim().Length == 0)
            {
                current = null;
            }
            else if (current != null)
            {
                current.Text = current.Text.Length == 0 ? raw.Trim() : current.Text + "\n" + raw.Trim();
            }
        }
        return Clean(list);
    }

    /// <summary>Reads whisper-cli's -oj output. Returns the captions and the detected language.</summary>
    public static (List<Caption> Items, string Language) ParseWhisperJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string language = root.TryGetProperty("result", out var result) ? ModuleContext.GetString(result, "language") : "";
        var list = new List<Caption>();
        if (root.TryGetProperty("transcription", out var transcription) && transcription.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in transcription.EnumerateArray())
            {
                if (!item.TryGetProperty("offsets", out var offsets)) continue;
                string text = ModuleContext.GetString(item, "text").Trim();
                // Whisper marks silence and music in brackets; they are not speech.
                if (text.Length == 0 || text is "[BLANK_AUDIO]" or "[ Silence ]" or "[SILENCE]") continue;
                list.Add(new Caption
                {
                    Start = ModuleContext.GetDouble(offsets, "from") / 1000.0,
                    End = ModuleContext.GetDouble(offsets, "to") / 1000.0,
                    Text = text
                });
            }
        }
        return (Clean(list), language);
    }

    private static string AssTime(double seconds)
    {
        long cs = (long)Math.Round(Math.Max(0, seconds) * 100);
        return string.Format(Inv, "{0}:{1:00}:{2:00}.{3:00}", cs / 360000, cs / 6000 % 60, cs / 100 % 60, cs % 100);
    }

    /// <summary>An .ass subtitle file sized for a width × height video.</summary>
    public static string ToAss(IReadOnlyList<Caption> items, CaptionStyle style, int width, int height)
    {
        width = Math.Max(16, width);
        height = Math.Max(16, height);
        int shortSide = Math.Min(width, height);
        bool shorts = style.Preset == "shorts";
        bool boxed = style.Preset == "boxed";
        string font = shorts ? "Arial Black" : "Segoe UI";
        int size = (int)Math.Round(shortSide * Math.Clamp(style.Size, 2, 14) / 100.0);
        double outline = Math.Clamp(style.Outline, 0, 12) * shortSide / 1080.0;
        bool bold = style.Bold || shorts;
        string primary = style.Color == "yellow" ? "&H0000E6FF" : "&H00FFFFFF";   // AABBGGRR
        string back = boxed ? "&H78000000" : "&H96000000";
        int alignment = style.Position switch { "top" => 8, "middle" => 5, _ => 2 };
        int marginV = style.Position == "middle" ? 0 : (int)Math.Round(height * (shorts && style.Position == "bottom" ? 0.2 : 0.06));
        int marginH = (int)Math.Round(width * 0.06);
        int borderStyle = boxed ? 3 : 1;
        double shadow = boxed ? 0 : shorts ? outline * 0.6 : 0;

        var sb = new StringBuilder();
        sb.Append("[Script Info]\nScriptType: v4.00+\nWrapStyle: 0\nScaledBorderAndShadow: yes\n");
        sb.Append(Inv, $"PlayResX: {width}\nPlayResY: {height}\n\n");
        sb.Append("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
        sb.Append(Inv, $"Style: Default,{font},{size},{primary},&H000000FF,&H00000000,{back},{(bold ? -1 : 0)},0,0,0,100,100,0,0,{borderStyle},{F(outline)},{F(shadow)},{alignment},{marginH},{marginH},{marginV},1\n\n");
        sb.Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
        foreach (var c in items)
        {
            string text = style.Uppercase || shorts ? c.Text.ToUpper(CultureInfo.CurrentCulture) : c.Text;
            text = text.Replace("\\", "/").Replace("{", "(").Replace("}", ")").Replace("\n", "\\N");
            sb.Append(Inv, $"Dialogue: 0,{AssTime(c.Start)},{AssTime(c.End)},Default,,0,0,0,,{text}\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// A Windows path as the value of an ffmpeg filter option, unquoted. Two levels of escaping: the option
    /// value (\ : ') and then the filter graph (\ ' [ ] , ;). Backslashes become forward slashes first.
    /// </summary>
    public static string FilterPath(string path)
    {
        string value = path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");
        var sb = new StringBuilder(value.Length + 16);
        foreach (char c in value)
        {
            if (c is '\\' or '\'' or '[' or ']' or ',' or ';') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------- Markers ----------

    public static List<Marker> Clean(IEnumerable<Marker>? markers)
    {
        var list = new List<Marker>();
        foreach (var m in markers ?? Enumerable.Empty<Marker>())
        {
            if (double.IsNaN(m.T) || double.IsInfinity(m.T)) continue;
            string label = Regex.Replace(m.Label ?? "", @"[\r\n\t]+", " ").Trim();
            list.Add(new Marker { T = Math.Round(Math.Max(0, m.T), 3), Label = label.Length > 120 ? label[..120] : label });
        }
        return list.OrderBy(m => m.T).Take(2000).ToList();
    }

    public static string Clock(double seconds, bool hours)
    {
        long s = (long)Math.Floor(Math.Max(0, seconds));
        return hours
            ? string.Format(Inv, "{0}:{1:00}:{2:00}", s / 3600, s / 60 % 60, s % 60)
            : string.Format(Inv, "{0:00}:{1:00}", s / 60, s % 60);
    }

    /// <summary>
    /// YouTube chapter lines ("00:00 Intro"). YouTube needs the first chapter at 00:00, at least three chapters,
    /// each at least 10 seconds long and in ascending order: a first chapter is added when missing, and anything
    /// else that breaks the rules is returned as a warning.
    /// </summary>
    public static (string Text, List<string> Warnings) ToChapters(IReadOnlyList<Marker> markers, double duration)
    {
        var warnings = new List<string>();
        var list = markers.OrderBy(m => m.T).Select(m => new Marker { T = Math.Floor(m.T), Label = m.Label }).ToList();
        if (list.Count == 0 || list[0].T > 0) list.Insert(0, new Marker { T = 0, Label = "Intro" });
        bool hours = list[^1].T >= 3600 || duration >= 3600;
        var sb = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            string label = list[i].Label.Length > 0 ? list[i].Label : i == 0 ? "Intro" : $"Chapter {i + 1}";
            sb.Append(Clock(list[i].T, hours)).Append(' ').Append(label).Append('\n');
            double next = i + 1 < list.Count ? list[i + 1].T : duration > 0 ? duration : double.MaxValue;
            if (next - list[i].T < 10) warnings.Add($"\"{label}\" is shorter than 10 seconds. YouTube ignores chapters when one is that short.");
        }
        if (list.Count < 3) warnings.Add("YouTube needs at least 3 chapters.");
        return (sb.ToString().TrimEnd('\n'), warnings);
    }

    private static string Timecode(double seconds, double fps)
    {
        int rate = Math.Max(1, (int)Math.Round(fps));
        long frames = (long)Math.Round(Math.Max(0, seconds) * rate);
        return string.Format(Inv, "{0:00}:{1:00}:{2:00}:{3:00}", frames / (rate * 3600L), frames / (rate * 60L) % 60, frames / rate % 60, frames % rate);
    }

    private static string Csv(string value) => value.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    /// <summary>Marker list as CSV: number, time in seconds, timecode, label.</summary>
    public static string ToCsv(IReadOnlyList<Marker> markers, double fps)
    {
        var sb = new StringBuilder("Number,Seconds,Timecode,Label\r\n");
        for (int i = 0; i < markers.Count; i++)
        {
            sb.Append(Inv, $"{i + 1},{markers[i].T.ToString("0.000", Inv)},{Timecode(markers[i].T, fps)},{Csv(markers[i].Label)}\r\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// A CMX 3600 EDL with one one-frame event per marker, in the form DaVinci Resolve imports as timeline
    /// markers (Timelines &gt; Import &gt; Timeline Markers from EDL); Premiere Pro and others read it as cuts.
    /// </summary>
    public static string ToEdl(IReadOnlyList<Marker> markers, double fps, string title)
    {
        int rate = Math.Max(1, (int)Math.Round(fps));
        var sb = new StringBuilder();
        sb.Append("TITLE: ").Append(Regex.Replace(title, @"[\r\n]+", " ")).Append("\r\nFCM: NON-DROP FRAME\r\n\r\n");
        for (int i = 0; i < markers.Count; i++)
        {
            string from = Timecode(markers[i].T, rate);
            string to = Timecode(markers[i].T + 1.0 / rate, rate);
            string label = markers[i].Label.Length > 0 ? markers[i].Label : $"Marker {i + 1}";
            sb.Append(Inv, $"{i + 1:000}  001      V     C        {from} {to} {from} {to}  \r\n");
            sb.Append(" |C:ResolveColorBlue |M:").Append(label.Replace("|", "/")).Append(" |D:1\r\n\r\n");
        }
        return sb.ToString();
    }

    /// <summary>A file-name-safe version of a label (may be empty).</summary>
    public static string SafeName(string? name, int max = 60)
    {
        var sb = new StringBuilder();
        foreach (char c in (name ?? "").Trim())
        {
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0 && !char.IsControl(c)) sb.Append(c);
        }
        string clean = sb.ToString().Trim().Trim('.');
        return clean.Length > max ? clean[..max].Trim() : clean;
    }
}
