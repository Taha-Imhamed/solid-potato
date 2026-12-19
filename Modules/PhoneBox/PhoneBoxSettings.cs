namespace MultiKeyDashboard.Modules.PhoneBox;

/// <summary>PhoneBox tab settings, stored under "phonebox" in config.json.</summary>
public sealed class PhoneBoxSettings
{
    /// <summary>Start the PhoneBox agent when MultiKey starts (only when it is installed and not already running).</summary>
    public bool StartWithMultiKey { get; set; }

    /// <summary>Publish MultiKey data to the phone panel through PhoneBox's push API.</summary>
    public bool Bridge { get; set; }

    public bool BridgeNowPlaying { get; set; } = true;
    public bool BridgeMacros { get; set; } = true;
    public bool BridgeAudio { get; set; } = true;
}
