using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>A free game (or giveaway) from Epic's promotions feed or GamerPower.</summary>
internal sealed class FreeGame
{
    /// <summary>"epic:&lt;offer id&gt;" or "gp:&lt;giveaway id&gt;".</summary>
    public string Id { get; set; } = "";
    /// <summary>epic or gamerpower.</summary>
    public string Source { get; set; } = "";
    /// <summary>steam, epic, gog, itch or other.</summary>
    public string Store { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Remote image URL.</summary>
    public string Image { get; set; } = "";
    /// <summary>Cached copy (https://icons.local/games/deals/...), when downloaded.</summary>
    public string? ImageUrl { get; set; }
    /// <summary>Normal price text ("$19.99"), "" if unknown.</summary>
    public string Worth { get; set; } = "";
    /// <summary>Unix seconds; 0 = unknown.</summary>
    public long Start { get; set; }
    public long End { get; set; }
    /// <summary>current or upcoming.</summary>
    public string Status { get; set; } = "current";
    /// <summary>Where "Claim" goes.</summary>
    public string Url { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>game, dlc or other (GamerPower "Early Access" etc).</summary>
    public string Kind { get; set; } = "game";
    public string Platforms { get; set; } = "";
}

/// <summary>Parsers for the two free-game feeds. Pure functions (unit-tested against live samples).</summary>
internal static class FreeGamesFeed
{
    /// <summary>
    /// Epic's documented endpoint. Its host stopped resolving in public DNS (NXDOMAIN, Dec 2026), so the
    /// Akamai alias that serves the same JSON is tried next.
    /// </summary>
    public static readonly string[] EpicUrls =
    {
        "https://store-site-backend-static.epicgames.com/freeGamesPromotions?locale=en-US",
        "https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=en-US"
    };

    /// <summary>PC games only; the store filter is applied locally so changing it needs no new request.</summary>
    public const string GamerPowerUrl = "https://www.gamerpower.com/api/giveaways?type=game&platform=pc";

    private const string EpicFreePage = "https://store.epicgames.com/en-US/free-games";
    private static readonly Regex Hex32 = new("^[0-9a-f]{32}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex GiveawaySuffix = new(@"\s*(\([^)]*\))?\s*(Key\s+)?Giveaway\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonAlnum = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

    public static List<FreeGame> ParseEpic(JsonElement root, DateTimeOffset now)
    {
        var list = new List<FreeGame>();
        foreach (var el in root.Path("data", "Catalog", "searchStore", "elements").Items())
        {
            var promos = el.Prop("promotions");
            if (promos.ValueKind != JsonValueKind.Object) continue;

            var current = FreeWindows(promos.Prop("promotionalOffers"));
            var upcoming = FreeWindows(promos.Prop("upcomingPromotionalOffers"));
            double discountPrice = el.Path("price", "totalPrice").Num("discountPrice", -1);

            (long start, long end)? window = null;
            string status = "";
            long t = now.ToUnixTimeSeconds();
            var live = current.Where(w => (w.start == 0 || w.start <= t) && (w.end == 0 || w.end > t)).ToList();
            if (live.Count > 0 && discountPrice == 0)
            {
                window = live[0];
                status = "current";
            }
            else if (upcoming.Count > 0)
            {
                window = upcoming.OrderBy(w => w.start).First();
                status = "upcoming";
            }
            if (window == null) continue;

            string title = el.Str("title").Trim();
            if (title.Length == 0) continue;
            string? slug = EpicSlug(el);
            bool mystery = title.Contains("Mystery Game", StringComparison.OrdinalIgnoreCase);
            string worth = el.Path("price", "totalPrice", "fmtPrice").Str("originalPrice");
            if (worth is "0" or "$0.00") worth = "";

            list.Add(new FreeGame
            {
                Id = "epic:" + el.Str("id"),
                Source = "epic",
                Store = "epic",
                Title = title,
                Image = EpicImage(el),
                Worth = worth,
                Start = window.Value.start,
                End = window.Value.end,
                Status = status,
                Url = slug != null && !mystery ? "https://store.epicgames.com/en-US/p/" + Uri.EscapeDataString(slug).Replace("%2F", "/") : EpicFreePage,
                Description = Trim(el.Str("description"), 240),
                Kind = el.Str("offerType") switch
                {
                    "ADD_ON" or "DLC" => "dlc",
                    "BASE_GAME" or "BUNDLE" or "EDITION" => "game",
                    _ => "game" // OTHERS: Epic uses it for the holiday mystery games
                },
                Platforms = "PC, Epic Games Store"
            });
        }
        return list;
    }

    /// <summary>Promotion windows with a 0 % discount setting (Epic's marker for "free").</summary>
    private static List<(long start, long end)> FreeWindows(JsonElement groups)
    {
        var result = new List<(long, long)>();
        foreach (var group in groups.Items())
        {
            foreach (var offer in group.Prop("promotionalOffers").Items())
            {
                var setting = offer.Prop("discountSetting");
                if (setting.Num("discountPercentage", -1) != 0) continue;
                result.Add((ParseIso(offer.Str("startDate")), ParseIso(offer.Str("endDate"))));
            }
        }
        return result;
    }

    private static string? EpicSlug(JsonElement el)
    {
        foreach (string list in new[] { "offerMappings", "catalogNs" })
        {
            var mappings = list == "catalogNs" ? el.Path("catalogNs", "mappings") : el.Prop(list);
            foreach (var m in mappings.Items())
            {
                string slug = m.Str("pageSlug");
                if (slug.Length > 0 && m.Str("pageType") == "productHome") return slug;
            }
        }
        string product = el.Str("productSlug");
        if (product.Length > 0 && product != "[]")
        {
            int home = product.IndexOf("/home", StringComparison.Ordinal);
            return home > 0 ? product[..home] : product;
        }
        string urlSlug = el.Str("urlSlug");
        return urlSlug.Length > 0 && !Hex32.IsMatch(urlSlug) ? urlSlug : null;
    }

    private static string EpicImage(JsonElement el)
    {
        var images = el.Prop("keyImages").Items().ToList();
        foreach (string type in new[] { "OfferImageWide", "DieselStoreFrontWide", "Thumbnail", "OfferImageTall" })
        {
            var hit = images.FirstOrDefault(i => i.Str("type") == type);
            string url = hit.ValueKind == JsonValueKind.Object ? hit.Str("url") : "";
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        }
        return "";
    }

    public static List<FreeGame> ParseGamerPower(JsonElement root)
    {
        var list = new List<FreeGame>();
        // No giveaways: {"status":0,"status_message":"..."} with HTTP 201.
        foreach (var g in root.Items())
        {
            if (!g.Str("status").Equals("Active", StringComparison.OrdinalIgnoreCase)) continue;
            string platforms = g.Str("platforms");
            string url = g.Str("open_giveaway_url");
            if (url.Length == 0) url = g.Str("gamerpower_url");
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
            string worth = g.Str("worth");
            string type = g.Str("type");
            list.Add(new FreeGame
            {
                Id = "gp:" + g.Str("id"),
                Source = "gamerpower",
                Store = StoreFromPlatforms(platforms),
                Title = CleanGiveawayTitle(g.Str("title")),
                Image = g.Str("image").Length > 0 ? g.Str("image") : g.Str("thumbnail"),
                Worth = worth is "N/A" or "$0.00" ? "" : worth,
                Start = ParseGamerPowerDate(g.Str("published_date")),
                End = ParseGamerPowerDate(g.Str("end_date")),
                Status = "current",
                Url = url,
                Description = Trim(g.Str("description"), 240),
                Kind = type.Equals("Game", StringComparison.OrdinalIgnoreCase) ? "game" : type.Equals("DLC", StringComparison.OrdinalIgnoreCase) ? "dlc" : "other",
                Platforms = platforms
            });
        }
        return list;
    }

    public static string StoreFromPlatforms(string platforms)
    {
        if (platforms.Contains("Steam", StringComparison.OrdinalIgnoreCase)) return "steam";
        if (platforms.Contains("Epic", StringComparison.OrdinalIgnoreCase)) return "epic";
        if (platforms.Contains("GOG", StringComparison.OrdinalIgnoreCase)) return "gog";
        if (platforms.Contains("Itch", StringComparison.OrdinalIgnoreCase)) return "itch";
        return "other";
    }

    /// <summary>"Zi (Epic Games) Giveaway" -> "Zi"; "Dwarven Realms (Steam) Key Giveaway" -> "Dwarven Realms".</summary>
    public static string CleanGiveawayTitle(string title)
    {
        string clean = GiveawaySuffix.Replace(title.Trim(), "").Trim();
        return clean.Length > 0 ? clean : title.Trim();
    }

    /// <summary>
    /// Epic's own feed first; GamerPower entries for Epic that repeat an Epic title are dropped.
    /// Expired entries are removed; current before upcoming, then by end date.
    /// </summary>
    public static List<FreeGame> Merge(IEnumerable<FreeGame> epic, IEnumerable<FreeGame> gamerPower, DateTimeOffset now)
    {
        long t = now.ToUnixTimeSeconds();
        var result = epic.ToList();
        var epicTitles = new HashSet<string>(result.Select(g => Normalize(g.Title)));
        foreach (var g in gamerPower)
        {
            if (g.Store == "epic" && epicTitles.Contains(Normalize(g.Title))) continue;
            if (result.Any(r => r.Id == g.Id)) continue;
            result.Add(g);
        }
        return result
            .Where(g => g.End == 0 || g.End > t)
            .OrderBy(g => g.Status == "current" ? 0 : 1)
            .ThenBy(g => g.Source == "epic" ? 0 : 1)
            .ThenBy(g => g.End == 0 ? long.MaxValue : g.End)
            .ToList();
    }

    public static string Normalize(string title) => NonAlnum.Replace(title.ToLowerInvariant(), "");

    public static long ParseIso(string s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToUnixTimeSeconds() : 0;

    /// <summary>"2026-12-14 23:59:00" (treated as UTC) or "N/A".</summary>
    public static long ParseGamerPowerDate(string s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? new DateTimeOffset(d, TimeSpan.Zero).ToUnixTimeSeconds() : 0;

    private static string Trim(string s, int max)
    {
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length > max ? s[..(max - 1)].TrimEnd() + "…" : s;
    }
}
