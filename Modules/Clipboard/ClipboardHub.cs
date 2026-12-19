namespace MultiKeyDashboard.Modules.Clipboard;

/// <summary>A clipboard history entry as other modules see it (no image bytes, no file contents).</summary>
/// <param name="Id">Stable entry id.</param>
/// <param name="Kind">text, link, image or files.</param>
/// <param name="Text">The text for text and link entries; null for image and files entries.</param>
/// <param name="Time">When it was copied (UTC).</param>
/// <param name="SourceApp">Process name of the app that copied it (e.g. "chrome"), the SetText source (e.g. "phone"), or null.</param>
public sealed record ClipboardItem(string Id, string Kind /* text|link|image|files */, string? Text, DateTime Time, string? SourceApp);

/// <summary>
/// Shared clipboard API for other modules (e.g. the phone remote). Thread-safe.
/// Entries the history skipped (password managers, ignored apps, paused history) never appear here.
/// </summary>
public static class ClipboardHub
{
    private static volatile ClipboardModule? _module;

    /// <summary>True while the Clipboard module is started.</summary>
    public static bool IsAvailable => _module != null;

    /// <summary>
    /// Raised on any thread after an entry is recorded: a new copy, a copy of something already in the
    /// history (same id, moved to the top), or <see cref="SetText"/> (SourceApp = its source).
    /// Handlers that sync to another device should ignore items whose SourceApp is their own source to avoid echo loops.
    /// </summary>
    public static event Action<ClipboardItem>? Added;

    /// <summary>Newest first. Text is only filled for text and link entries.</summary>
    public static IReadOnlyList<ClipboardItem> Recent(int max) =>
        _module?.Recent(max) ?? (IReadOnlyList<ClipboardItem>)Array.Empty<ClipboardItem>();

    /// <summary>
    /// Puts text on the PC clipboard (marshalled to the UI thread; returns immediately) and records it as an
    /// entry with SourceApp = <paramref name="source"/> (unless the history is paused). Does nothing if the module isn't started.
    /// </summary>
    public static void SetText(string text, string source = "phone") => _module?.SetTextFromHub(text, source);

    internal static void Attach(ClipboardModule module) => _module = module;

    internal static void Detach(ClipboardModule module)
    {
        if (ReferenceEquals(_module, module)) _module = null;
    }

    internal static void RaiseAdded(ClipboardItem item)
    {
        var handlers = Added;
        if (handlers == null) return;
        foreach (Action<ClipboardItem> handler in handlers.GetInvocationList())
        {
            try { handler(item); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("ClipboardHub.Added handler: " + ex.Message); }
        }
    }
}
