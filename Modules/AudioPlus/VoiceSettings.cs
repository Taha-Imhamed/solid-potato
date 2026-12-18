namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>Immutable "Studio voice" settings for the audio thread (see <see cref="VoiceChain"/>).</summary>
public sealed class StudioParams
{
    public static readonly StudioParams Off = new();

    public bool Enabled { get; init; }
    /// <summary>Low cut (12 dB/octave), Hz; 0 = none.</summary>
    public float LowCutHz { get; init; }
    public float WarmthHz { get; init; } = 180f;
    public float WarmthDb { get; init; }
    public float PresenceHz { get; init; } = 4000f;
    public float PresenceDb { get; init; }
    public float AirHz { get; init; } = 10000f;
    public float AirDb { get; init; }
    /// <summary>De-esser amount, 0–1 (0 = off).</summary>
    public float DeEss { get; init; }
    public float CompThresholdDb { get; init; } = -20f;
    /// <summary>Compression ratio; 1 = no compression.</summary>
    public float CompRatio { get; init; } = 1f;
    public float MakeupDb { get; init; }
}

/// <summary>The "Studio voice" presets and their settings, in display order.</summary>
public static class StudioPresets
{
    public sealed record Preset(string Id, string Name, string Hint, StudioSettings Values);

    public static readonly Preset[] All =
    {
        new("clear", "Clear voice", "Cleaner and easier to understand: low cut, a lift around 4 kHz, light compression.",
            new StudioSettings { Preset = "clear", LowCutHz = 100, WarmthDb = 0, WarmthHz = 200, PresenceDb = 4, PresenceHz = 4000, AirDb = 2, DeEss = 40, CompThresholdDb = -22, CompRatio = 2.5, MakeupDb = 3 }),
        new("broadcast", "Broadcast", "Warm radio voice: fuller lows, firm compression, smooth highs.",
            new StudioSettings { Preset = "broadcast", LowCutHz = 70, WarmthDb = 4, WarmthHz = 150, PresenceDb = 3, PresenceHz = 3500, AirDb = 1.5, DeEss = 55, CompThresholdDb = -26, CompRatio = 4, MakeupDb = 6 }),
        new("podcast", "Podcast", "Close and natural: a little warmth, clear presence, open top end.",
            new StudioSettings { Preset = "podcast", LowCutHz = 85, WarmthDb = 2, WarmthHz = 180, PresenceDb = 2.5, PresenceHz = 4500, AirDb = 3, DeEss = 45, CompThresholdDb = -24, CompRatio = 3, MakeupDb = 5 })
    };

    public static bool IsKnown(string? id) => id == "off" || All.Any(p => p.Id == id);

    public static Preset? Find(string? id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>"Boost quiet mic" as stored.</summary>
public sealed class BoostSettings
{
    public bool Enabled { get; set; }
    /// <summary>"manual" (fixed gain) or "auto" (auto level).</summary>
    public string Mode { get; set; } = "manual";
    /// <summary>Fixed boost, 0–24 dB.</summary>
    public double GainDb { get; set; } = 6;
    /// <summary>Auto level target, dBFS RMS (-30 .. -10).</summary>
    public double TargetDb { get; set; } = -18;

    public void Sanitize()
    {
        Mode = Mode == "auto" ? "auto" : "manual";
        GainDb = Math.Round(Math.Clamp(double.IsFinite(GainDb) ? GainDb : 6, 0, 24) * 2) / 2;
        TargetDb = Math.Round(Math.Clamp(double.IsFinite(TargetDb) ? TargetDb : -18, -30, -10));
    }

    public BoostSettings Clone() => (BoostSettings)MemberwiseClone();
}

/// <summary>"Studio voice" as stored: the chosen preset and its (possibly tweaked) values.</summary>
public sealed class StudioSettings
{
    /// <summary>"off", "clear", "broadcast" or "podcast".</summary>
    public string Preset { get; set; } = "off";
    public double LowCutHz { get; set; } = 90;
    public double WarmthDb { get; set; }
    public double WarmthHz { get; set; } = 180;
    public double PresenceDb { get; set; }
    public double PresenceHz { get; set; } = 4000;
    public double AirDb { get; set; }
    /// <summary>De-esser, 0–100.</summary>
    public double DeEss { get; set; }
    public double CompThresholdDb { get; set; } = -22;
    public double CompRatio { get; set; } = 2.5;
    public double MakeupDb { get; set; }

    /// <summary>True when the values differ from the preset's own.</summary>
    public bool Modified => StudioPresets.Find(Preset) is { } p && !SameValues(p.Values);

    public void Sanitize()
    {
        Preset = StudioPresets.IsKnown(Preset) ? Preset : "off";
        LowCutHz = Clamp(LowCutHz, 0, 200, 90);
        WarmthDb = Clamp(WarmthDb, -6, 8, 0);
        WarmthHz = Clamp(WarmthHz, 80, 300, 180);
        PresenceDb = Clamp(PresenceDb, -4, 8, 0);
        PresenceHz = Clamp(PresenceHz, 2500, 6000, 4000);
        AirDb = Clamp(AirDb, -4, 8, 0);
        DeEss = Clamp(DeEss, 0, 100, 0);
        CompThresholdDb = Clamp(CompThresholdDb, -40, -6, -22);
        CompRatio = Clamp(CompRatio, 1, 8, 2.5);
        MakeupDb = Clamp(MakeupDb, 0, 12, 0);
    }

    private static double Clamp(double v, double min, double max, double fallback) =>
        Math.Round(Math.Clamp(double.IsFinite(v) ? v : fallback, min, max), 1);

    private bool SameValues(StudioSettings o) =>
        Near(LowCutHz, o.LowCutHz) && Near(WarmthDb, o.WarmthDb) && Near(WarmthHz, o.WarmthHz) && Near(PresenceDb, o.PresenceDb)
        && Near(PresenceHz, o.PresenceHz) && Near(AirDb, o.AirDb) && Near(DeEss, o.DeEss) && Near(CompThresholdDb, o.CompThresholdDb)
        && Near(CompRatio, o.CompRatio) && Near(MakeupDb, o.MakeupDb);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.05;

    /// <summary>A copy with a preset's values (or just "off").</summary>
    public static StudioSettings FromPreset(string id)
    {
        var preset = StudioPresets.Find(id);
        if (preset == null) return new StudioSettings { Preset = "off" };
        var copy = preset.Values.Clone();
        copy.Preset = id;
        return copy;
    }

    public StudioSettings Clone() => (StudioSettings)MemberwiseClone();

    public StudioParams ToParams() => Preset == "off" ? StudioParams.Off : new StudioParams
    {
        Enabled = true,
        LowCutHz = (float)LowCutHz,
        WarmthDb = (float)WarmthDb,
        WarmthHz = (float)WarmthHz,
        PresenceDb = (float)PresenceDb,
        PresenceHz = (float)PresenceHz,
        AirDb = (float)AirDb,
        DeEss = (float)(DeEss / 100.0),
        CompThresholdDb = (float)CompThresholdDb,
        CompRatio = (float)CompRatio,
        MakeupDb = (float)MakeupDb
    };
}

/// <summary>"Duo cam (OmeTV)" as stored. The OBS password is kept DPAPI-encrypted (current user).</summary>
public sealed class DuoSettings
{
    public string ObsHost { get; set; } = "127.0.0.1";
    public int ObsPort { get; set; } = 4455;
    /// <summary>Connected to OBS successfully at least once: reconnect quietly while the Audio view is open.</summary>
    public bool ObsKnown { get; set; }
    /// <summary>Base64 DPAPI blob; empty = no password.</summary>
    public string ObsPasswordProtected { get; set; } = "";
    /// <summary>Webcam name as Windows lists it; empty = no webcam (friend only).</summary>
    public string Camera { get; set; } = "";
    /// <summary>"side" (side by side) or "pip" (friend full screen, me in a corner).</summary>
    public string Layout { get; set; } = "side";
    /// <summary>Me on the left in side-by-side (friend on the right).</summary>
    public bool MeLeft { get; set; } = true;
    /// <summary>Go back to the scene that was live before "Start Duo" when stopping.</summary>
    public bool RestoreScene { get; set; } = true;
    /// <summary>My voice in the cable mix, 0–150 %.</summary>
    public int MeVolume { get; set; } = 100;
    /// <summary>Friend's voice (Discord) in the cable mix, 0–150 %.</summary>
    public int FriendVolume { get; set; } = 100;

    public void Sanitize()
    {
        ObsHost = string.IsNullOrWhiteSpace(ObsHost) ? "127.0.0.1" : ObsHost.Trim();
        if (ObsHost.Length > 253 || ObsHost.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@' or '?' or '#')) ObsHost = "127.0.0.1";
        ObsPort = ObsPort is > 0 and < 65536 ? ObsPort : 4455;
        ObsPasswordProtected ??= "";
        Camera = (Camera ?? "").Trim();
        Layout = Layout == "pip" ? "pip" : "side";
        MeVolume = Math.Clamp(MeVolume, 0, 150);
        FriendVolume = Math.Clamp(FriendVolume, 0, 150);
    }

    public DuoSettings Clone() => (DuoSettings)MemberwiseClone();
}
