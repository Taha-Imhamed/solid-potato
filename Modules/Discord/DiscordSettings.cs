namespace MultiKeyDashboard.Modules.Discord;

/// <summary>A saved voice channel ("Copy Link" from Discord).</summary>
internal sealed class DiscordChannel
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The link as pasted: https://discord.com/channels/&lt;guild&gt;/&lt;channel&gt;.</summary>
    public string Link { get; set; } = "";
}

internal sealed class DiscordSettings
{
    /// <summary>Same combination as Discord's "Toggle mute" keybind.</summary>
    public string MuteCombo { get; set; } = DiscordKeys.DefaultMute;
    /// <summary>Same combination as Discord's "Toggle deafen" keybind.</summary>
    public string DeafenCombo { get; set; } = DiscordKeys.DefaultDeafen;
    /// <summary>Same combination as Discord's "Push to talk (normal)" keybind; empty = not used.</summary>
    public string PttCombo { get; set; } = "";
    /// <summary>Same combination as Discord's "Disconnect from voice" keybind; empty = not used.</summary>
    public string DisconnectCombo { get; set; } = "";

    /// <summary>Mute state as far as the app knows (toggles it sent, or a manual resync).</summary>
    public bool Muted { get; set; }
    public bool Deafened { get; set; }

    public List<DiscordChannel> Channels { get; set; } = new();
}

internal static class DiscordKeys
{
    public const string DefaultMute = "Ctrl+Shift+F9";
    public const string DefaultDeafen = "Ctrl+Shift+F10";
    public const string SuggestedPtt = "F13";
    public const string SuggestedDisconnect = "Ctrl+Shift+F8";
}
