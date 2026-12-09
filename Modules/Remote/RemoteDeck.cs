using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>The phone's button deck: pages (tabs) and folders of buttons in a fixed grid, like a Stream Deck.</summary>
public sealed class DeckConfig
{
    public int Cols { get; set; } = 4;
    public int Rows { get; set; } = 5;
    public List<DeckPage> Pages { get; set; } = new();
}

public sealed class DeckPage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Folder pages are opened by a folder button (with a back button) instead of being a tab.</summary>
    public bool Folder { get; set; }
    public List<DeckButton> Buttons { get; set; } = new();
}

public sealed class DeckButton
{
    public string Id { get; set; } = "";
    /// <summary>Grid position: row * cols + col.</summary>
    public int Slot { get; set; }
    public string Label { get; set; } = "";
    /// <summary>"auto", an icon name, or "img:&lt;file&gt;" (uploaded picture).</summary>
    public string Icon { get; set; } = "auto";
    /// <summary>"#rrggbb" or "" (default).</summary>
    public string Color { get; set; } = "";
    /// <summary>"binding" (a saved shortcut), "action" (type + target), "folder" or "power".</summary>
    public string Kind { get; set; } = "binding";
    public string BindingId { get; set; } = "";
    public string ActionType { get; set; } = "";
    public string ActionTarget { get; set; } = "";
    public string FolderId { get; set; } = "";
    /// <summary>shutdown, restart, sleep, hibernate, lock, logoff or cancel.</summary>
    public string Power { get; set; } = "";
    /// <summary>Seconds before a power action runs (0 = now).</summary>
    public int Delay { get; set; }
}

/// <summary>Validation of decks coming from the dashboard page, and of the icon drawings sent with them.</summary>
internal static class RemoteDeckRules
{
    public static readonly (int Cols, int Rows)[] Sizes = { (3, 3), (3, 4), (3, 5), (4, 4), (4, 5), (4, 6), (5, 5), (5, 6) };
    public static readonly string[] Kinds = { "binding", "action", "folder", "power" };
    public static readonly string[] PowerActions = { "shutdown", "restart", "sleep", "hibernate", "lock", "logoff", "cancel" };
    private const int MaxPages = 40;

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,40}$", RegexOptions.Compiled);
    private static readonly Regex IconName = new("^[a-z0-9-]{1,40}$", RegexOptions.Compiled);
    private static readonly Regex ColorPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly Regex ActionTypePattern = new("^[a-z][a-z0-9_.-]{0,39}$", RegexOptions.Compiled);

    // Icon drawings: only the basic SVG shapes with plain attributes (no script, no URLs, no styles).
    private static readonly Regex SvgShapes = new(
        @"^(\s*<(path|circle|rect|line|polyline|polygon|ellipse)(\s+[a-z][a-z-]{0,20}=""[0-9A-Za-z .,#%-]{0,1500}"")*\s*/>)*\s*$",
        RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));
    private static readonly Regex SvgAttribute = new(@"\s([a-z][a-z-]{0,20})=""", RegexOptions.Compiled);
    private static readonly HashSet<string> SvgAttributes = new(StringComparer.Ordinal)
    {
        "d", "cx", "cy", "r", "rx", "ry", "x", "y", "x1", "x2", "y1", "y2", "width", "height", "points", "fill", "stroke",
        "stroke-width", "stroke-linecap", "stroke-linejoin", "opacity", "fill-opacity", "transform"
    };

    /// <summary>Cleans a deck from the page. Returns null and an error when it can't be used.</summary>
    public static DeckConfig? Normalize(DeckConfig? input, Func<string, bool> bindingExists, Func<string, bool> customIconExists, out string? error)
    {
        error = null;
        if (input == null)
        {
            error = "No deck.";
            return null;
        }
        if (!Sizes.Contains((input.Cols, input.Rows)))
        {
            error = "Unsupported grid size.";
            return null;
        }
        if (input.Pages.Count > MaxPages)
        {
            error = $"Up to {MaxPages} pages and folders.";
            return null;
        }

        int capacity = input.Cols * input.Rows;
        var deck = new DeckConfig { Cols = input.Cols, Rows = input.Rows };
        var pageIds = new HashSet<string>(StringComparer.Ordinal);
        var buttonIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in input.Pages)
        {
            if (page == null || !IdPattern.IsMatch(page.Id ?? "") || !pageIds.Add(page.Id!)) continue;
            var clean = new DeckPage { Id = page.Id!, Name = Trim(page.Name, 40, page.Folder ? "Folder" : "Page"), Folder = page.Folder };
            var slots = new HashSet<int>();
            foreach (var b in page.Buttons ?? new())
            {
                if (b == null || !IdPattern.IsMatch(b.Id ?? "") || !buttonIds.Add(b.Id!)) continue;
                if (b.Slot < 0 || b.Slot >= capacity || !slots.Add(b.Slot))
                {
                    error = $"\"{clean.Name}\" has more buttons than the {input.Cols} × {input.Rows} grid holds.";
                    return null;
                }
                if (!Kinds.Contains(b.Kind)) continue;
                var button = new DeckButton
                {
                    Id = b.Id!,
                    Slot = b.Slot,
                    Kind = b.Kind,
                    Label = Trim(b.Label, 40, ""),
                    Color = ColorPattern.IsMatch(b.Color ?? "") ? b.Color!.ToLowerInvariant() : "",
                    Icon = CleanIcon(b.Icon, customIconExists)
                };
                switch (b.Kind)
                {
                    case "binding":
                        button.BindingId = (b.BindingId ?? "").Length <= 100 ? b.BindingId ?? "" : "";
                        break;
                    case "action":
                        if (!ActionTypePattern.IsMatch(b.ActionType ?? ""))
                        {
                            error = $"Button \"{button.Label}\": the action type \"{b.ActionType}\" is not valid.";
                            return null;
                        }
                        button.ActionType = b.ActionType!;
                        button.ActionTarget = (b.ActionTarget ?? "").Length <= 2000 ? b.ActionTarget ?? "" : "";
                        break;
                    case "folder":
                        button.FolderId = IdPattern.IsMatch(b.FolderId ?? "") ? b.FolderId! : "";
                        break;
                    case "power":
                        button.Power = PowerActions.Contains(b.Power) ? b.Power : "lock";
                        button.Delay = Math.Clamp(b.Delay, 0, RemotePower.MaxDelaySeconds);
                        break;
                }
                clean.Buttons.Add(button);
            }
            clean.Buttons.Sort((a, c) => a.Slot.CompareTo(c.Slot));
            deck.Pages.Add(clean);
        }

        // Folder buttons must point at folder pages; folders nobody opens are dropped.
        var folders = deck.Pages.Where(p => p.Folder).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in deck.Pages.SelectMany(p => p.Buttons).Where(b => b.Kind == "folder"))
        {
            if (!folders.Contains(b.FolderId)) b.FolderId = "";
            else used.Add(b.FolderId);
        }
        deck.Pages.RemoveAll(p => p.Folder && !used.Contains(p.Id));
        return deck;
    }

    private static string Trim(string? value, int max, string fallback)
    {
        string v = (value ?? "").Trim();
        v = new string(v.Where(c => !char.IsControl(c)).ToArray());
        if (v.Length > max) v = v[..max];
        return v.Length == 0 ? fallback : v;
    }

    private static string CleanIcon(string? icon, Func<string, bool> customIconExists)
    {
        string v = icon ?? "auto";
        if (v == "auto") return v;
        if (v.StartsWith("img:", StringComparison.Ordinal))
        {
            string file = v[4..];
            return IconService.IsSafeFileName(file) && customIconExists(v) ? v : "auto";
        }
        return IconName.IsMatch(v) ? v : "auto";
    }

    /// <summary>Keeps only well-formed, harmless icon drawings for icon names the deck uses.</summary>
    public static Dictionary<string, string> CleanIcons(JsonElement icons, ISet<string> wanted)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (icons.ValueKind != JsonValueKind.Object) return result;
        foreach (var p in icons.EnumerateObject())
        {
            if (result.Count >= 200) break;
            if (!wanted.Contains(p.Name) || !IconName.IsMatch(p.Name) || p.Value.ValueKind != JsonValueKind.String) continue;
            string svg = p.Value.GetString() ?? "";
            if (svg.Length > 4000) continue;
            try
            {
                if (!SvgShapes.IsMatch(svg)) continue;
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }
            if (SvgAttribute.Matches(svg).Any(m => !SvgAttributes.Contains(m.Groups[1].Value))) continue;
            result[p.Name] = svg;
        }
        return result;
    }
}
