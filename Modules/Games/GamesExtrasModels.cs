namespace MultiKeyDashboard.Modules.Games;

// Settings for the Games extras (free games, price watch, crosshair, FPS limit, controller).
// Stored inside GamesSettings (config.json). Bulky data (deal lists, price history) lives in
// DataDirectory\games\*.json instead, see FreeGames.cs and PriceWatch.cs.

internal sealed class DealsSettings
{
    /// <summary>Check for free games in the background.</summary>
    public bool Enabled { get; set; } = true;
    public int IntervalHours { get; set; } = 6;
    /// <summary>Tray notification for new free games.</summary>
    public bool Notify { get; set; } = true;
    public bool Epic { get; set; } = true;
    public bool GamerPower { get; set; } = true;
    /// <summary>Stores shown from GamerPower: steam, epic, gog, itch, other.</summary>
    public List<string> Stores { get; set; } = new() { "steam", "epic", "gog", "itch", "other" };
    /// <summary>Unix seconds of the last successful check.</summary>
    public long LastCheck { get; set; }
    /// <summary>Deal ids already announced (so a notification is only shown once).</summary>
    public List<string> Seen { get; set; } = new();
}

internal sealed class WatchItem
{
    /// <summary>CheapShark gameID.</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Thumb { get; set; } = "";
    public string SteamAppId { get; set; } = "";
    /// <summary>Notify when the best price is at or below this (USD). 0 = no target.</summary>
    public double Target { get; set; }
    public long Added { get; set; }
}

internal sealed class PriceSettings
{
    public bool Enabled { get; set; } = true;
    public bool Notify { get; set; } = true;
    /// <summary>Notify when a discount reaches this percentage.</summary>
    public int MinDiscount { get; set; } = 50;
    /// <summary>What the user typed: vanity name, SteamID64 or profile URL.</summary>
    public string SteamProfile { get; set; } = "";
    /// <summary>Resolved SteamID64.</summary>
    public string SteamId { get; set; } = "";
    /// <summary>Two-letter store country for Steam prices ("" = this PC's region).</summary>
    public string Country { get; set; } = "";
    public List<WatchItem> Watch { get; set; } = new();
    public long LastCheck { get; set; }
}

internal sealed class CrosshairStyle
{
    /// <summary>cross, dot, circle or t.</summary>
    public string Style { get; set; } = "cross";
    /// <summary>Arm length (or circle radius) in pixels.</summary>
    public int Size { get; set; } = 8;
    public int Gap { get; set; } = 4;
    public int Thickness { get; set; } = 2;
    public string Color { get; set; } = "#3DDC97";
    /// <summary>Outline width in pixels, 0 = none.</summary>
    public int Outline { get; set; } = 1;
    public string OutlineColor { get; set; } = "#000000";
    /// <summary>10-100.</summary>
    public int Opacity { get; set; } = 100;
    /// <summary>Adds a centre dot to cross, circle and T.</summary>
    public bool CenterDot { get; set; }

    public CrosshairStyle Clone() => (CrosshairStyle)MemberwiseClone();

    public void Clamp()
    {
        Style = Style is "cross" or "dot" or "circle" or "t" ? Style : "cross";
        Size = Math.Clamp(Size, 1, 60);
        Gap = Math.Clamp(Gap, 0, 40);
        Thickness = Math.Clamp(Thickness, 1, 12);
        Outline = Math.Clamp(Outline, 0, 4);
        Opacity = Math.Clamp(Opacity, 10, 100);
        if (!IsHex(Color)) Color = "#3DDC97";
        if (!IsHex(OutlineColor)) OutlineColor = "#000000";
    }

    private static bool IsHex(string? s) =>
        s is { Length: 7 } && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);
}

internal sealed class CrosshairPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public CrosshairStyle Style { get; set; } = new();
}

internal sealed class CrosshairSettings
{
    public CrosshairStyle Style { get; set; } = new();
    public List<CrosshairPreset> Presets { get; set; } = new();
    /// <summary>"monitor" (centre of <see cref="Monitor"/>) or "game" (centre of the foreground window).</summary>
    public string Anchor { get; set; } = "monitor";
    /// <summary>Screen device name (\\.\DISPLAY1) or "" for the primary monitor.</summary>
    public string Monitor { get; set; } = "";
    /// <summary>Show the crosshair again when the app starts if it was on.</summary>
    public bool Visible { get; set; }
}

internal sealed class PadBinding
{
    /// <summary>"key:&lt;vk&gt;" or "mouse:left|right|middle|x1|x2".</summary>
    public string Input { get; set; } = "";
    /// <summary>A, B, X, Y, LB, RB, BACK, START, GUIDE, LS, RS, DUP, DDOWN, DLEFT, DRIGHT, LT, RT, LS_UP, LS_DOWN, LS_LEFT, LS_RIGHT, RS_UP, ...</summary>
    public string Output { get; set; } = "";
}

internal sealed class PadProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Process name (without .exe) that must be in the foreground, "" = any window.</summary>
    public string GameExe { get; set; } = "";
    public List<PadBinding> Bindings { get; set; } = new();
    /// <summary>Mouse movement drives the right stick.</summary>
    public bool MouseStick { get; set; } = true;
    /// <summary>Mouse speed multiplier for the right stick (0.1 - 5).</summary>
    public double Sensitivity { get; set; } = 1.0;
    /// <summary>Response curve exponent (0.3 - 3); 1 = linear, &lt;1 = more sensitive to small moves.</summary>
    public double Curve { get; set; } = 0.8;
    /// <summary>Pushes small stick values past the game's own dead zone (0 - 0.5).</summary>
    public double AntiDeadzone { get; set; } = 0.15;
    public bool InvertY { get; set; }
    /// <summary>Keep the cursor still and use its movement only for the stick.</summary>
    public bool LockCursor { get; set; } = true;
}

internal sealed class ControllerSettings
{
    public List<PadProfile> Profiles { get; set; } = new();
    public string ActiveProfile { get; set; } = "";
    /// <summary>Virtual-key code of the panic key that always turns the controller off (default F12).</summary>
    public int PanicKey { get; set; } = 0x7B;
    /// <summary>Only map input while the profile's game is the foreground window.</summary>
    public bool OnlyInGame { get; set; } = true;
}

internal sealed class FpsSettings
{
    /// <summary>Last limit set per profile ("" = global), so "off" can be undone from the UI.</summary>
    public Dictionary<string, int> LastLimits { get; set; } = new();
}
