using System.Globalization;

namespace MultiKeyDashboard.Modules.Rgb;

/// <summary>What the lights should show. Also the content of a saved profile.</summary>
internal sealed class RgbLook
{
    /// <summary>none (leave the devices alone), off, static, breathing, rainbow, cycle.</summary>
    public string Mode { get; set; } = "none";
    public string Color { get; set; } = "#6c7bff";
    /// <summary>Effect speed 1-100.</summary>
    public int Speed { get; set; } = 50;
    /// <summary>Overall brightness 0-100.</summary>
    public int Brightness { get; set; } = 100;
    /// <summary>Per-device colour / brightness, keyed by <see cref="RgbController.Key"/>.</summary>
    public Dictionary<string, RgbDeviceLook> Devices { get; set; } = new();

    public RgbLook Clone() => new()
    {
        Mode = Mode,
        Color = Color,
        Speed = Speed,
        Brightness = Brightness,
        Devices = Devices.ToDictionary(p => p.Key, p => p.Value.Clone())
    };

    public static readonly string[] Effects = { "static", "breathing", "rainbow", "cycle" };
    public static bool IsEffect(string mode) => Effects.Contains(mode);
}

internal sealed class RgbDeviceLook
{
    /// <summary>Own colour, or null to follow the "all devices" colour.</summary>
    public string? Color { get; set; }
    public int Brightness { get; set; } = 100;
    /// <summary>False: the app doesn't touch this device.</summary>
    public bool Enabled { get; set; } = true;

    public RgbDeviceLook Clone() => new() { Color = Color, Brightness = Brightness, Enabled = Enabled };
}

internal sealed class RgbProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public RgbLook Look { get; set; } = new();
}

internal sealed class RgbGameSync
{
    public bool Enabled { get; set; }
    public string Mode { get; set; } = "breathing";
    public string Color { get; set; } = "#ff3344";
    public int Speed { get; set; } = 55;
}

internal sealed class RgbMusicSync
{
    public bool Enabled { get; set; }
    /// <summary>1-100: higher reacts to quieter beats.</summary>
    public int Sensitivity { get; set; } = 60;
    /// <summary>Shift the hue on every beat instead of pulsing one colour.</summary>
    public bool HueOnBeat { get; set; } = true;
}

internal sealed class RgbSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;
    public bool AutoConnect { get; set; } = true;
    public RgbLook Look { get; set; } = new();
    /// <summary>The last lit look, for "toggle off".</summary>
    public RgbLook? LastLit { get; set; }
    public List<RgbProfile> Profiles { get; set; } = new();
    public RgbGameSync GameSync { get; set; } = new();
    /// <summary>The look before Game mode switched the lights, restored when it ends (kept across restarts).</summary>
    public RgbLook? GameRestore { get; set; }
    public RgbMusicSync MusicSync { get; set; } = new();
}

internal static class RgbColor
{
    /// <summary>Parses "#rrggbb", "rrggbb" or "#rgb". Returns null if invalid.</summary>
    public static (byte R, byte G, byte B)? Parse(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return null;
        return ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string? Normalize(string? hex) => Parse(hex) is { } c ? ToHex(c.R, c.G, c.B) : null;

    public static string ToHex(byte r, byte g, byte b) => $"#{r:x2}{g:x2}{b:x2}";

    public static (byte R, byte G, byte B) FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static (double H, double S, double V) ToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == rf) h = 60 * (((gf - bf) / d) % 6);
            else if (max == gf) h = 60 * ((bf - rf) / d + 2);
            else h = 60 * ((rf - gf) / d + 4);
        }
        return ((h + 360) % 360, max == 0 ? 0 : d / max, max);
    }
}
