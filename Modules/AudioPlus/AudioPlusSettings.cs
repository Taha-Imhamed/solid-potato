using System.IO;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>Stored in config.json under modules.audioplus. Every property has a safe default.</summary>
public sealed class AudioPlusSettings
{
    /// <summary>Per-app output rules, by exe file name, re-applied whenever the app plays sound.</summary>
    public List<RouteRule> Routes { get; set; } = new();

    public PttSettings Ptt { get; set; } = new();

    public MicFxSettings Fx { get; set; } = new();

    public RecorderSettings Recorder { get; set; } = new();

    public DuckSettings Duck { get; set; } = new();

    /// <summary>"Boost quiet mic".</summary>
    public BoostSettings Boost { get; set; } = new();

    /// <summary>"Studio voice" preset and values.</summary>
    public StudioSettings Studio { get; set; } = new();

    /// <summary>"Duo cam (OmeTV)".</summary>
    public DuoSettings Duo { get; set; } = new();

    /// <summary>Everything the mic processor needs: mic effects + boost + studio voice.</summary>
    public MicFxParams BuildFxParams() => Fx.ToParams() with
    {
        Boost = Boost.Enabled,
        BoostAuto = Boost.Mode == "auto",
        BoostGainDb = (float)Boost.GainDb,
        BoostTargetDb = (float)Boost.TargetDb,
        Studio = Studio.ToParams()
    };

    /// <summary>Clamps everything into range (hand-edited or older configs).</summary>
    public void Sanitize()
    {
        Routes ??= new List<RouteRule>();
        Routes.RemoveAll(r => r == null || string.IsNullOrWhiteSpace(r.Exe) || string.IsNullOrWhiteSpace(r.DeviceId));
        foreach (var rule in Routes)
        {
            rule.Exe = RouteRule.NormalizeExe(rule.Exe);
            rule.DeviceName ??= "";
            rule.AppName ??= "";
        }
        Routes = Routes.GroupBy(r => r.Exe).Select(g => g.Last()).ToList();

        Ptt ??= new PttSettings();
        Ptt.Target = string.IsNullOrWhiteSpace(Ptt.Target) ? "default" : Ptt.Target;
        Ptt.ReleaseDelayMs = Math.Clamp(Ptt.ReleaseDelayMs, 0, 1000);

        Fx ??= new MicFxSettings();
        Fx.Sanitize();

        Recorder ??= new RecorderSettings();
        Recorder.Sanitize();

        Duck ??= new DuckSettings();
        Duck.Sanitize();

        Boost ??= new BoostSettings();
        Boost.Sanitize();
        Studio ??= new StudioSettings();
        Studio.Sanitize();
        Duo ??= new DuoSettings();
        Duo.Sanitize();
    }
}

/// <summary>App audio recorder options (the last choices are remembered for the record hotkey).</summary>
public sealed class RecorderSettings
{
    /// <summary>Where recordings go; empty means Music\MultiKey Recordings.</summary>
    public string Folder { get; set; } = "";
    /// <summary>"app" (one app via process loopback) or "system" (everything on the default output).</summary>
    public string Source { get; set; } = "app";
    /// <summary>Lower-case exe of the app to record, e.g. "discord.exe".</summary>
    public string AppExe { get; set; } = "";
    public string AppName { get; set; } = "";
    /// <summary>Also record my microphone.</summary>
    public bool IncludeMic { get; set; }
    /// <summary>Capture device id; empty means the Windows default mic.</summary>
    public string MicId { get; set; } = "";
    /// <summary>Mic in its own file ("... (mic).wav") instead of mixed in.</summary>
    public bool MicSeparate { get; set; }
    /// <summary>Also save an MP3 next to the WAV (when Windows has an MP3 encoder).</summary>
    public bool Mp3 { get; set; } = true;

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "MultiKey Recordings");

    public string EffectiveFolder => string.IsNullOrWhiteSpace(Folder) ? DefaultFolder : Folder;

    public void Sanitize()
    {
        Folder = (Folder ?? "").Trim();
        if (Folder.Length > 0 && !Path.IsPathFullyQualified(Folder)) Folder = "";
        Source = Source == "system" ? "system" : "app";
        AppExe = RouteRule.NormalizeExe(AppExe);
        AppName ??= "";
        MicId ??= "";
    }
}

/// <summary>Lower other apps while a soundboard clip plays.</summary>
public sealed class DuckSettings
{
    public bool Enabled { get; set; }
    /// <summary>Other apps play at this % of their own volume while ducked.</summary>
    public int Amount { get; set; } = 30;
    /// <summary>Fade down / back up time.</summary>
    public int FadeMs { get; set; } = 300;
    /// <summary>Wait this long after the last clip before coming back up (avoids pumping between clips).</summary>
    public int HoldMs { get; set; } = 400;
    /// <summary>"all" or "selected".</summary>
    public string Mode { get; set; } = "all";
    /// <summary>Exe names ducked in "selected" mode.</summary>
    public List<string> Apps { get; set; } = new();
    /// <summary>Also lower my own mic in the soundboard's cable mix.</summary>
    public bool DuckMic { get; set; }
    /// <summary>The mic plays at this % while ducked.</summary>
    public int MicAmount { get; set; } = 40;

    public void Sanitize()
    {
        Amount = Math.Clamp(Amount, 0, 100);
        FadeMs = Math.Clamp(FadeMs, 20, 3000);
        HoldMs = Math.Clamp(HoldMs, 0, 3000);
        Mode = Mode == "selected" ? "selected" : "all";
        Apps = (Apps ?? new List<string>()).Select(RouteRule.NormalizeExe).Where(a => a.Length > 0).Distinct().Take(100).ToList();
        MicAmount = Math.Clamp(MicAmount, 0, 100);
    }

    public DuckSettings Clone()
    {
        var copy = (DuckSettings)MemberwiseClone();
        copy.Apps = new List<string>(Apps);
        return copy;
    }
}

public sealed class RouteRule
{
    /// <summary>Lower-case exe file name, e.g. "discord.exe".</summary>
    public string Exe { get; set; } = "";
    /// <summary>MMDevice id of the output.</summary>
    public string DeviceId { get; set; } = "";
    /// <summary>Last known device name, shown while the device is unplugged.</summary>
    public string DeviceName { get; set; } = "";
    /// <summary>Last known app name.</summary>
    public string AppName { get; set; } = "";

    public static string NormalizeExe(string? exe) => Path.GetFileName((exe ?? "").Trim()).ToLowerInvariant();
}

public sealed class PttSettings
{
    /// <summary>Keep the mic muted except while a push-to-talk key is held.</summary>
    public bool PttMode { get; set; }
    /// <summary>Capture device id, or "default" (the Windows default communications mic).</summary>
    public string Target { get; set; } = "default";
    /// <summary>Keep the mic open this long after the key is released (so last words aren't cut).</summary>
    public int ReleaseDelayMs { get; set; } = 150;
    /// <summary>A short click in my headphones when the mic opens and closes.</summary>
    public bool ClickSound { get; set; }
}

/// <summary>Mic processing as stored; converted to the immutable <see cref="MicFxParams"/> for the audio thread.</summary>
public sealed class MicFxSettings
{
    public bool HighPass { get; set; }
    public int HighPassHz { get; set; } = 90;

    public bool Denoise { get; set; }
    /// <summary>0–100.</summary>
    public int DenoiseStrength { get; set; } = 50;

    public bool Gate { get; set; }
    public int GateThresholdDb { get; set; } = -45;
    public int GateAttackMs { get; set; } = 5;
    public int GateHoldMs { get; set; } = 150;
    public int GateReleaseMs { get; set; } = 150;
    public int GateRangeDb { get; set; } = -40;
    public bool GateAdaptive { get; set; }

    public string Preset { get; set; } = "off";
    /// <summary>0–100.</summary>
    public int Mix { get; set; } = 100;

    public void Sanitize()
    {
        HighPassHz = Math.Clamp(HighPassHz, 40, 250);
        DenoiseStrength = Math.Clamp(DenoiseStrength, 0, 100);
        GateThresholdDb = Math.Clamp(GateThresholdDb, -80, -10);
        GateAttackMs = Math.Clamp(GateAttackMs, 1, 100);
        GateHoldMs = Math.Clamp(GateHoldMs, 0, 1000);
        GateReleaseMs = Math.Clamp(GateReleaseMs, 10, 1000);
        GateRangeDb = Math.Clamp(GateRangeDb, -80, -6);
        Preset = VoicePresets.IsKnown(Preset) ? Preset : "off";
        Mix = Math.Clamp(Mix, 0, 100);
    }

    public MicFxParams ToParams() => new()
    {
        HighPass = HighPass,
        HighPassHz = HighPassHz,
        Denoise = Denoise,
        DenoiseStrength = DenoiseStrength / 100f,
        Gate = Gate,
        GateThresholdDb = GateThresholdDb,
        GateAttackMs = GateAttackMs,
        GateHoldMs = GateHoldMs,
        GateReleaseMs = GateReleaseMs,
        GateRangeDb = GateRangeDb,
        GateAdaptive = GateAdaptive,
        Preset = Preset,
        Mix = Mix / 100f
    };

    public MicFxSettings Clone() => (MicFxSettings)MemberwiseClone();
}
