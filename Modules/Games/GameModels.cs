namespace MultiKeyDashboard.Modules.Games;

/// <summary>A detected or manually added game.</summary>
public sealed class GameEntry
{
    /// <summary>"steam:&lt;appid&gt;", "epic:&lt;AppName&gt;", "xbox:&lt;PackageFamilyName&gt;", "manual:&lt;id&gt;".</summary>
    public string Id { get; set; } = "";
    /// <summary>steam, epic, xbox or manual.</summary>
    public string Platform { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>What UserLauncher.Open receives: steam://rungameid/..., com.epicgames.launcher://..., shell:AppsFolder\..., or an exe.</summary>
    public string LaunchUri { get; set; } = "";
    public string InstallDir { get; set; } = "";
    /// <summary>Main executable, when known (Epic, Xbox, manual).</summary>
    public string? ExePath { get; set; }
    public long SizeBytes { get; set; }
    /// <summary>Unix seconds, 0 if unknown.</summary>
    public long LastPlayed { get; set; }
    public int PlaytimeMinutes { get; set; }
    public string? CoverUrl { get; set; }
    /// <summary>portrait (box art), landscape (header), icon (logo on a placeholder) or none.</summary>
    public string CoverKind { get; set; } = "none";
    /// <summary>Local file behind CoverUrl (for the WPF search popup).</summary>
    public string? CoverFile { get; set; }
    /// <summary>Square logo/icon (Xbox StoreLogo, exe icon), for placeholders and search.</summary>
    public string? IconUrl { get; set; }
    public string? IconFile { get; set; }
    /// <summary>Process names (no extension) that belong to the game, for auto Game mode.</summary>
    public List<string> ExeNames { get; set; } = new();
    /// <summary>Background accent for placeholder cards (hex), derived from the name.</summary>
    public string Tint { get; set; } = "";
}

/// <summary>Game mode on/off for other modules (e.g. RGB lighting). Raised on any thread.</summary>
public static class GameModeSignal
{
    public static bool IsActive { get; private set; }

    public static event Action<bool>? ActiveChanged;

    internal static void Publish(bool active)
    {
        IsActive = active;
        try { ActiveChanged?.Invoke(active); } catch { }
    }
}

/// <summary>Shared, read-only view of the game library for other modules (the Launcher search uses it).</summary>
public static class GameCatalog
{
    private static volatile IReadOnlyList<GameEntry> _games = Array.Empty<GameEntry>();

    public static IReadOnlyList<GameEntry> Games => _games;

    /// <summary>Raised (any thread) after the library changed.</summary>
    public static event Action? Changed;

    internal static void Publish(IReadOnlyList<GameEntry> games)
    {
        _games = games;
        try { Changed?.Invoke(); } catch { }
    }

    public static string PlatformLabel(string platform) => platform switch
    {
        "steam" => "Steam",
        "epic" => "Epic Games",
        "xbox" => "Xbox",
        _ => "Other"
    };
}

internal sealed class ManualGame
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
}

internal sealed class GameModeOptions
{
    /// <summary>Process names (without .exe) to close when Game mode turns on.</summary>
    public List<string> CloseApps { get; set; } = new();
    /// <summary>Kill apps that are still running 5 s after a polite close request.</summary>
    public bool ForceClose { get; set; }
    /// <summary>"auto" (Ultimate, else High performance), "none", or a scheme GUID.</summary>
    public string PowerPlan { get; set; } = "auto";
    public bool SilenceNotifications { get; set; } = true;
    /// <summary>Turn on when a detected game starts and off when it exits (needs administrator).</summary>
    public bool AutoOnGameStart { get; set; }
}

/// <summary>What Game mode changed, so it can be undone - also after an app restart.</summary>
internal sealed class GameModeState
{
    public bool Active { get; set; }
    public long Since { get; set; }
    /// <summary>"manual", "key" or "auto".</summary>
    public string Reason { get; set; } = "";
    public string? AutoGameId { get; set; }
    public string? PreviousScheme { get; set; }
    public string? AppliedScheme { get; set; }
    public bool ToastsChanged { get; set; }
    /// <summary>NOC_GLOBAL_SETTING_TOASTS_ENABLED before Game mode; null when the value did not exist.</summary>
    public int? PreviousToasts { get; set; }
    public List<string> ClosedApps { get; set; } = new();
}

internal sealed class GamesSettings
{
    public List<ManualGame> ManualGames { get; set; } = new();
    /// <summary>Last time each game was started from the dashboard (unix seconds).</summary>
    public Dictionary<string, long> Launched { get; set; } = new();
    public GameModeOptions GameMode { get; set; } = new();
    public GameModeState GameModeState { get; set; } = new();
    public string Sort { get; set; } = "recent";
    public DealsSettings Deals { get; set; } = new();
    public PriceSettings Prices { get; set; } = new();
    public CrosshairSettings Crosshair { get; set; } = new();
    public FpsSettings Fps { get; set; } = new();
    public ControllerSettings Controller { get; set; } = new();
}
