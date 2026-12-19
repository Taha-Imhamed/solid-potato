using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>Settings stored in config.json under "streaming". Secrets are DPAPI-encrypted (current user).</summary>
public sealed class StreamingSettings
{
    // OBS
    public string ObsHost { get; set; } = "127.0.0.1";
    public int ObsPort { get; set; } = 4455;
    public string ObsPassword { get; set; } = "";
    /// <summary>Connect at app start (set when the user connects, cleared when they disconnect).</summary>
    public bool ObsAutoConnect { get; set; }

    // Overlays
    public bool OverlayEnabled { get; set; }
    public int OverlayPort { get; set; } = 8790;
    public string NpStyle { get; set; } = "card";
    public string NpPosition { get; set; } = "bl";
    public string Accent { get; set; } = "6c7bff";
    public bool NpHidePaused { get; set; } = true;
    public string KeysPosition { get; set; } = "bc";
    public int ChatFade { get; set; } = 30;
    public bool ChatBubbles { get; set; } = true;

    // Twitch
    public string TwitchChannel { get; set; } = "";
    public bool ChatAutoConnect { get; set; }
    public string TwitchClientId { get; set; } = "";
    public string TwitchClientSecret { get; set; } = "";
}

/// <summary>DPAPI (CurrentUser) for secrets at rest in config.json.</summary>
internal static class SecretBox
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Streaming.v1");

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        byte[] data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(data);
    }

    public static string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored) || !stored.StartsWith("dpapi:", StringComparison.Ordinal)) return "";
        try
        {
            byte[] data = ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch
        {
            return ""; // Another user or machine: treat as not set.
        }
    }
}
