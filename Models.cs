namespace MultiKeyDashboard;

/// <summary>Root object persisted to config.json.</summary>
public sealed class AppConfig
{
    /// <summary>Settings file format version (see ConfigStore.CurrentSchema). 0 = saved by 2.0.x.</summary>
    public int Schema { get; set; }

    public List<DeviceConfig> Devices { get; set; } = new();
    public List<BindingConfig> Bindings { get; set; } = new();
    public bool Paused { get; set; }
    public AudioConfig Audio { get; set; } = new();

    /// <summary>Settings owned by feature modules, keyed by module id (see ModuleContext.GetSettings).</summary>
    public Dictionary<string, System.Text.Json.JsonElement> Modules { get; set; } = new();
}

/// <summary>Audio routing, mic monitoring and soundboard settings.</summary>
public sealed class AudioConfig
{
    /// <summary>Mirror whatever plays on the Windows default output to a second device.</summary>
    public bool DualOutputEnabled { get; set; }
    public string SecondaryOutputId { get; set; } = "";

    public HeadsetConfig Headset1 { get; set; } = new();
    public HeadsetConfig Headset2 { get; set; } = new();

    /// <summary>Hear Headset 2's mic in Headset 1.</summary>
    public MicRouteConfig Route2To1 { get; set; } = new();

    /// <summary>Hear Headset 1's mic in Headset 2.</summary>
    public MicRouteConfig Route1To2 { get; set; } = new();

    public SoundboardConfig Soundboard { get; set; } = new();
}

public sealed class HeadsetConfig
{
    public string OutputId { get; set; } = "";
    public string InputId { get; set; } = "";
}

public sealed class MicRouteConfig
{
    public bool Enabled { get; set; }
    /// <summary>0–100.</summary>
    public int Volume { get; set; } = 80;
}

public sealed class SoundboardConfig
{
    /// <summary>Mix the real mic plus soundboard sounds into a virtual cable.</summary>
    public bool Enabled { get; set; }
    /// <summary>The real microphone to pass through.</summary>
    public string MicId { get; set; } = "";
    /// <summary>Render device the mix is sent to, e.g. "CABLE Input (VB-Audio Virtual Cable)".</summary>
    public string CableId { get; set; } = "";
    /// <summary>0–100.</summary>
    public int MicVolume { get; set; } = 100;
    /// <summary>0–100, applied to every sound on top of its own volume.</summary>
    public int Volume { get; set; } = 80;
    /// <summary>Also play sounds in my own headphones.</summary>
    public bool MonitorEnabled { get; set; } = true;
    /// <summary>Empty means the Windows default output.</summary>
    public string MonitorId { get; set; } = "";
    /// <summary>Pages (tabs) of the soundboard, in display order. Older configs have none: see <see cref="Normalize"/>.</summary>
    public List<SoundCategory> Categories { get; set; } = new();
    /// <summary>All sounds in display order (each page shows its own sounds in this order).</summary>
    public List<SoundItem> Sounds { get; set; } = new();

    public const string DefaultCategoryId = "general";

    /// <summary>
    /// Makes older or hand-edited settings consistent: there is always at least one page, every sound
    /// belongs to an existing page, and values are in range. Safe to call any number of times.
    /// </summary>
    public void Normalize()
    {
        Categories ??= new List<SoundCategory>();
        Sounds ??= new List<SoundItem>();
        Categories.RemoveAll(c => c == null || string.IsNullOrWhiteSpace(c.Id));
        Categories = Categories.GroupBy(c => c.Id).Select(g => g.First()).ToList();
        foreach (var category in Categories)
        {
            category.Name = string.IsNullOrWhiteSpace(category.Name) ? "Page" : category.Name.Trim();
            if (category.Name.Length > 32) category.Name = category.Name[..32];
        }
        if (Categories.Count == 0) Categories.Add(new SoundCategory { Id = DefaultCategoryId, Name = "General" });

        Sounds.RemoveAll(s => s == null);
        string first = Categories[0].Id;
        foreach (var sound in Sounds)
        {
            if (string.IsNullOrEmpty(sound.Id)) sound.Id = Guid.NewGuid().ToString("N");
            sound.Name ??= "";
            sound.File ??= "";
            sound.Icon ??= "";
            sound.Color ??= "";
            if (string.IsNullOrEmpty(sound.Category) || !Categories.Any(c => c.Id == sound.Category)) sound.Category = first;
            sound.Volume = Math.Clamp(sound.Volume, 0, 150);
            sound.TrimStartMs = Math.Max(0, sound.TrimStartMs);
            sound.TrimEndMs = Math.Max(0, sound.TrimEndMs);
            if (sound.TrimEndMs > 0 && sound.TrimEndMs <= sound.TrimStartMs) sound.TrimEndMs = 0;
            sound.DurationMs = Math.Max(0, sound.DurationMs);
        }
    }
}

/// <summary>A soundboard page (tab).</summary>
public sealed class SoundCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
}

public sealed class SoundItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>File name inside %APPDATA%\MultiKeyDashboard\sounds.</summary>
    public string File { get; set; } = "";
    /// <summary>0–100.</summary>
    public int Volume { get; set; } = 100;
    /// <summary><see cref="SoundCategory.Id"/>; empty or unknown means the first page.</summary>
    public string Category { get; set; } = "";
    /// <summary>Icon name from wwwroot/icons.js; empty shows the default sound icon.</summary>
    public string Icon { get; set; } = "";
    /// <summary>Tile colour as "#rrggbb"; empty uses the theme accent.</summary>
    public string Color { get; set; } = "";
    /// <summary>Start playing this far into the file (0 = from the start).</summary>
    public int TrimStartMs { get; set; }
    /// <summary>Stop at this point in the file (0 = play to the end).</summary>
    public int TrimEndMs { get; set; }
    /// <summary>Repeat until stopped (pressing the sound again stops it).</summary>
    public bool Loop { get; set; }
    /// <summary>Length of the file, measured on import (0 = not known yet).</summary>
    public int DurationMs { get; set; }
}

/// <summary>A physical keyboard or numpad the user has configured.</summary>
public sealed class DeviceConfig
{
    /// <summary>Stable Windows hardware ID reported by the Interception driver.</summary>
    public string HardwareId { get; set; } = "";

    /// <summary>Friendly name, e.g. "Side Macro Keyboard".</summary>
    public string Name { get; set; } = "Unnamed device";

    /// <summary>"main" (always passes keys through) or "macro" (bindings are active).</summary>
    public string Role { get; set; } = "macro";
}

/// <summary>One key-to-action mapping for one specific device.</summary>
public sealed class BindingConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string HardwareId { get; set; } = "";
    public int ScanCode { get; set; }
    public bool E0 { get; set; }
    public bool Block { get; set; } = true;
    public string Name { get; set; } = "";
    /// <summary>
    /// "auto" (website favicon / app icon / action-type icon), an icon name from
    /// wwwroot/icons.js, or "img:&lt;file&gt;" for an uploaded picture. Older configs
    /// may hold an emoji, which the dashboard maps to an icon name.
    /// </summary>
    public string Icon { get; set; } = "auto";
    public string Category { get; set; } = "general";
    public ActionConfig Action { get; set; } = new();
}

/// <summary>The action a shortcut performs.</summary>
public sealed class ActionConfig
{
    /// <summary>"launch", "open", "media", "shortcut" or "sound" (Target = SoundItem.Id).</summary>
    public string Type { get; set; } = "launch";

    /// <summary>Executable path, URL, folder path, media command or key combination.</summary>
    public string Target { get; set; } = "";

    /// <summary>Human readable description shown in the dashboard.</summary>
    public string Label { get; set; } = "";
}

/// <summary>Immutable lookup key for a binding: device + physical key.</summary>
public readonly record struct BindingKey(string HardwareId, int ScanCode, bool E0);

/// <summary>Event payload describing a detected device.</summary>
public sealed class DeviceInfo
{
    public string HardwareId { get; set; } = "";
    public string Role { get; set; } = "macro";
}

/// <summary>Event payload describing a recorded key press.</summary>
public sealed class KeyCapture
{
    public string HardwareId { get; set; } = "";
    public int ScanCode { get; set; }
    public bool E0 { get; set; }
    public string KeyName { get; set; } = "";
}
