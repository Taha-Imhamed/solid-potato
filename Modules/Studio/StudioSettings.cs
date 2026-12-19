using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>Everything the Studio module stores in config.json.</summary>
public sealed class StudioSettings
{
    public PrompterSettings Prompter { get; set; } = new();
    public CameraSettings Camera { get; set; } = new();

    public void Sanitize()
    {
        Prompter ??= new PrompterSettings();
        Camera ??= new CameraSettings();
        Prompter.Sanitize();
        Camera.Sanitize();
    }
}

/// <summary>The teleprompter window: look, speed and where it was last placed.</summary>
public sealed class PrompterSettings
{
    public string ScriptId { get; set; } = "";
    public int Wpm { get; set; } = 140;
    public double FontSize { get; set; } = 44;
    public double LineSpacing { get; set; } = 1.4;
    public double Margin { get; set; } = 48;
    public string TextColor { get; set; } = "#FFFFFF";
    /// <summary>0 (fully see-through) to 1 (solid).</summary>
    public double BackOpacity { get; set; } = 0.82;
    public bool Mirror { get; set; }
    public bool Guide { get; set; } = true;
    public bool Highlight { get; set; }
    /// <summary>Seconds counted down before the text starts to move (0 = none).</summary>
    public int Countdown { get; set; } = 3;
    /// <summary>Keep the window out of screen recordings and screen shares.</summary>
    public bool HideFromCapture { get; set; } = true;
    public bool ClickThrough { get; set; }
    public bool Wheel { get; set; } = true;
    public double? X { get; set; }
    public double? Y { get; set; }
    public double Width { get; set; } = 760;
    public double Height { get; set; } = 380;

    public void Sanitize()
    {
        ScriptId ??= "";
        Wpm = Math.Clamp(Wpm, 40, 400);
        FontSize = Clamp(FontSize, 16, 160, 44);
        LineSpacing = Clamp(LineSpacing, 1.0, 3.0, 1.4);
        Margin = Clamp(Margin, 0, 400, 48);
        BackOpacity = Clamp(BackOpacity, 0, 1, 0.82);
        Countdown = Math.Clamp(Countdown, 0, 10);
        TextColor = StudioColor.Normalize(TextColor, "#FFFFFF");
        Width = Clamp(Width, 320, 8000, 760);
        Height = Clamp(Height, 160, 8000, 380);
        if (X is double x && !double.IsFinite(x)) X = null;
        if (Y is double y && !double.IsFinite(y)) Y = null;
    }

    private static double Clamp(double v, double min, double max, double fallback) =>
        double.IsNaN(v) || double.IsInfinity(v) ? fallback : Math.Clamp(v, min, max);
}

/// <summary>The background blur / removal camera.</summary>
public sealed class CameraSettings
{
    /// <summary>"camera" or "file".</summary>
    public string Source { get; set; } = "camera";
    public string CameraId { get; set; } = "";
    public string FilePath { get; set; } = "";
    /// <summary>blur, image, color, remove or none.</summary>
    public string Effect { get; set; } = "blur";
    public int BlurStrength { get; set; } = 60;
    public string Color { get; set; } = "#00B140";
    public string ImagePath { get; set; } = "";
    public int EdgeSmooth { get; set; } = 50;
    public int Temporal { get; set; } = 50;
    public bool Mirror { get; set; }
    public bool AutoFrame { get; set; }
    public string ObsHost { get; set; } = "127.0.0.1";
    public int ObsPort { get; set; } = 4455;
    /// <summary>The OBS WebSocket password, DPAPI-encrypted for the current Windows user.</summary>
    public string ObsPasswordProtected { get; set; } = "";
    /// <summary>OBS answered here once, so it is worth trying again without being asked.</summary>
    public bool ObsKnown { get; set; }
    /// <summary>Go back to the scene that was live before when the virtual camera stops.</summary>
    public bool RestoreScene { get; set; } = true;
    /// <summary>Loopback port of the feed server (for the OBS browser source).</summary>
    public int FeedPort { get; set; } = 47384;
    /// <summary>Random path part of the feed address, so other local programs and web pages can't guess it.</summary>
    public string FeedToken { get; set; } = "";

    public static readonly string[] Effects = { "blur", "image", "color", "remove", "none" };

    public void Sanitize()
    {
        Source = Source == "file" ? "file" : "camera";
        CameraId ??= "";
        FilePath ??= "";
        ImagePath ??= "";
        Effect = Effects.Contains(Effect) ? Effect : "blur";
        BlurStrength = Math.Clamp(BlurStrength, 0, 100);
        EdgeSmooth = Math.Clamp(EdgeSmooth, 0, 100);
        Temporal = Math.Clamp(Temporal, 0, 100);
        Color = StudioColor.Normalize(Color, "#00B140");
        ObsHost = string.IsNullOrWhiteSpace(ObsHost) ? "127.0.0.1" : ObsHost.Trim();
        if (ObsHost.Length > 253 || ObsHost.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@' or '?' or '#')) ObsHost = "127.0.0.1";
        ObsPort = ObsPort is > 0 and < 65536 ? ObsPort : 4455;
        ObsPasswordProtected ??= "";
        FeedPort = FeedPort is >= 1024 and < 65536 ? FeedPort : 47384;
        if (string.IsNullOrEmpty(FeedToken) || FeedToken.Length != 32 || !FeedToken.All(Uri.IsHexDigit))
            FeedToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }
}

internal static class StudioColor
{
    /// <summary>"#RRGGBB" in upper case, or the fallback when the text isn't a colour.</summary>
    public static string Normalize(string? value, string fallback)
    {
        string s = (value ?? "").Trim().TrimStart('#');
        if (s.Length == 3 && s.All(Uri.IsHexDigit)) s = string.Concat(s.Select(c => new string(c, 2)));
        return s.Length == 6 && s.All(Uri.IsHexDigit) ? "#" + s.ToUpperInvariant() : fallback;
    }

    public static (byte R, byte G, byte B) Parse(string value)
    {
        string s = Normalize(value, "#000000");
        return (Convert.ToByte(s.Substring(1, 2), 16), Convert.ToByte(s.Substring(3, 2), 16), Convert.ToByte(s.Substring(5, 2), 16));
    }
}

/// <summary>Per-user DPAPI encryption for the stored OBS password (the same scheme as Audio's Duo cam).</summary>
internal static class StudioSecret
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.AudioPlus.Obs");

    public static string Protect(string secret)
    {
        if (string.IsNullOrEmpty(secret)) return "";
        byte[] data = Encoding.UTF8.GetBytes(secret);
        try { return Convert.ToBase64String(ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public static string Unprotect(string blob)
    {
        if (string.IsNullOrEmpty(blob)) return "";
        try
        {
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(blob), Entropy, DataProtectionScope.CurrentUser);
            string s = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return s;
        }
        catch
        {
            return ""; // Another user or machine: ask again.
        }
    }
}

/// <summary>One teleprompter script.</summary>
public sealed class PrompterScript
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.UtcNow;
}

/// <summary>The scripts, kept in &lt;data&gt;\studio\scripts.json. UI thread only.</summary>
internal sealed class ScriptStore
{
    public const int MaxScripts = 500;
    public const int MaxTextLength = 400_000;
    private const long MaxImportBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };

    private readonly string _file;

    public ScriptStore(string dataDirectory)
    {
        string dir = Path.Combine(dataDirectory, "studio");
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "scripts.json");
        Load();
    }

    public List<PrompterScript> Scripts { get; private set; } = new();

    public PrompterScript? Find(string id) => Scripts.FirstOrDefault(s => s.Id == id);

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
                Scripts = JsonSerializer.Deserialize<List<PrompterScript>>(File.ReadAllText(_file), Json) ?? new();
        }
        catch
        {
            // A damaged file: keep it aside and start empty.
            try { File.Copy(_file, _file + ".bad", overwrite: true); } catch { }
            Scripts = new();
        }
        Scripts.RemoveAll(s => s == null || string.IsNullOrEmpty(s.Id));
        foreach (var s in Scripts)
        {
            s.Title ??= "";
            s.Text ??= "";
        }
    }

    private void Save()
    {
        string temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Scripts, Json));
        File.Move(temp, _file, overwrite: true);
    }

    /// <summary>Creates (empty id) or updates a script. Returns it, or throws with a message for the user.</summary>
    public PrompterScript Upsert(string id, string title, string text)
    {
        text = Clean(text);
        title = (title ?? "").Trim();
        if (title.Length > 120) title = title[..120];
        if (title.Length == 0) title = "Untitled script";
        var script = string.IsNullOrEmpty(id) ? null : Find(id);
        if (script == null)
        {
            if (Scripts.Count >= MaxScripts) throw new InvalidOperationException($"There are already {MaxScripts} scripts. Delete some first.");
            script = new PrompterScript { Id = Guid.NewGuid().ToString("N") };
            Scripts.Insert(0, script);
        }
        script.Title = title;
        script.Text = text;
        script.Updated = DateTime.UtcNow;
        Save();
        return script;
    }

    public bool Delete(string id)
    {
        if (Scripts.RemoveAll(s => s.Id == id) == 0) return false;
        Save();
        return true;
    }

    public static string Clean(string? text)
    {
        text = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");
        return text.Length > MaxTextLength ? text[..MaxTextLength] : text;
    }

    public static int CountWords(string text)
    {
        int words = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            bool w = !char.IsWhiteSpace(c);
            if (w && !inWord) words++;
            inWord = w;
        }
        return words;
    }

    /// <summary>The text of a .txt, .md or .docx file (docx: the text of word/document.xml only).</summary>
    public static string ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("The file is gone.");
        if (info.Length > MaxImportBytes) throw new InvalidOperationException("That file is too large for a script (8 MB at most).");
        return info.Extension.ToLowerInvariant() == ".docx" ? ReadDocx(path) : Clean(File.ReadAllText(path));
    }

    private static string ReadDocx(string path)
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("That is not a Word document (word/document.xml is missing).");
        if (entry.Length > 64 * 1024 * 1024) throw new InvalidDataException("The document is too large.");
        var sb = new StringBuilder();
        using var stream = entry.Open();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        using var reader = XmlReader.Create(stream, settings);
        bool inText = false;
        while (reader.Read())
        {
            if (sb.Length > MaxTextLength) break;
            if (reader.NodeType == XmlNodeType.Element && reader.NamespaceURI == w)
            {
                switch (reader.LocalName)
                {
                    case "t": inText = !reader.IsEmptyElement; break;
                    case "tab": sb.Append("    "); break;
                    case "br" or "cr": sb.Append('\n'); break;
                    case "p" when reader.IsEmptyElement: sb.Append('\n'); break; // an empty paragraph is a blank line
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.NamespaceURI == w)
            {
                if (reader.LocalName == "t") inText = false;
                else if (reader.LocalName == "p") sb.Append('\n');
            }
            else if (inText && reader.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                sb.Append(reader.Value);
            }
        }
        return Clean(sb.ToString().TrimEnd('\n'));
    }
}
