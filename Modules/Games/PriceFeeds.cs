using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Games;

internal sealed class SteamPrice
{
    public string Currency { get; set; } = "";
    /// <summary>Prices in the currency's minor unit / 100 (Steam reports them x100).</summary>
    public double Initial { get; set; }
    public double Final { get; set; }
    public int Discount { get; set; }
    public string FinalFormatted { get; set; } = "";
    public string InitialFormatted { get; set; } = "";
    /// <summary>Free to play or no price in this country.</summary>
    public bool NoPrice { get; set; }
}

internal sealed class CsSearchResult
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Thumb { get; set; } = "";
    public double Cheapest { get; set; }
    public string SteamAppId { get; set; } = "";
}

internal sealed class CsPrice
{
    public string Title { get; set; } = "";
    public string Thumb { get; set; } = "";
    public double Price { get; set; }
    public double Retail { get; set; }
    public int Savings { get; set; }
    public string StoreId { get; set; } = "";
    public string DealId { get; set; } = "";
    public double CheapestEver { get; set; }
}

/// <summary>Stored per watched game: the latest price and our own price history samples.</summary>
internal sealed class PriceRecord
{
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string? ImageUrl { get; set; }
    public double Price { get; set; }
    /// <summary>Normal price (Steam initial / CheapShark retail).</summary>
    public double Regular { get; set; }
    public int Discount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Formatted { get; set; } = "";
    public string RegularFormatted { get; set; } = "";
    public string StoreId { get; set; } = "";
    public string DealId { get; set; } = "";
    public double CheapestEver { get; set; }
    public bool NoPrice { get; set; }
    public long Updated { get; set; }
    /// <summary>[unix seconds, price] pairs, oldest first.</summary>
    public List<double[]> History { get; set; } = new();
    /// <summary>Price we last notified at; null when the alert condition is not met.</summary>
    public double? LastNotified { get; set; }
}

internal sealed class PriceData
{
    public Dictionary<string, PriceRecord> Records { get; set; } = new();
    /// <summary>Wishlist app ids in wishlist order.</summary>
    public List<int> Wishlist { get; set; } = new();
    public string WishlistOwner { get; set; } = "";
    public string WishlistError { get; set; } = "";
}

/// <summary>Steam and CheapShark parsing plus the alert and history rules. Pure functions (unit-tested).</summary>
internal static class PriceFeeds
{
    public const int MaxHistory = 120;
    private static readonly Regex SteamId64 = new(@"^7656119\d{10}$", RegexOptions.Compiled);
    private static readonly Regex ProfilesUrl = new(@"steamcommunity\.com/profiles/(7656119\d{10})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex IdUrl = new(@"steamcommunity\.com/id/([A-Za-z0-9_-]{2,32})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Vanity = new(@"^[A-Za-z0-9_-]{2,32}$", RegexOptions.Compiled);
    private static readonly Regex XmlId = new(@"<steamID64>\s*(7656119\d{10})\s*</steamID64>", RegexOptions.Compiled);

    /// <summary>What the user typed: SteamID64, a profile URL or a custom URL name. Returns (id64, vanity) or an error.</summary>
    public static (string? Id64, string? Vanity, string? Error) ParseProfileInput(string input)
    {
        input = (input ?? "").Trim().TrimEnd('/');
        if (input.Length == 0) return (null, null, "Enter your Steam profile name, link or SteamID64.");
        if (SteamId64.IsMatch(input)) return (input, null, null);
        var m = ProfilesUrl.Match(input);
        if (m.Success) return (m.Groups[1].Value, null, null);
        m = IdUrl.Match(input);
        if (m.Success) return (null, m.Groups[1].Value, null);
        if (Vanity.IsMatch(input)) return (null, input, null);
        return (null, null, "That doesn't look like a Steam profile name, link or SteamID64.");
    }

    /// <summary>steamcommunity.com/id/&lt;name&gt;/?xml=1 (no API key needed).</summary>
    public static string? ParseProfileXml(string xml)
    {
        var m = XmlId.Match(xml ?? "");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>IWishlistService/GetWishlist/v1: {"response":{"items":[{"appid","priority","date_added"}]}}; {} when private or empty.</summary>
    public static List<int> ParseWishlist(JsonElement root, out bool hasItemsField)
    {
        var items = root.Path("response", "items");
        hasItemsField = items.ValueKind == JsonValueKind.Array;
        return items.Items()
            .Select(i => (appid: (int)i.Num("appid"), priority: i.Num("priority", int.MaxValue)))
            .Where(i => i.appid > 0)
            .OrderBy(i => i.priority == 0 ? int.MaxValue : i.priority)
            .Select(i => i.appid)
            .Distinct()
            .ToList();
    }

    /// <summary>store.steampowered.com/api/appdetails?appids=a,b&amp;filters=price_overview.</summary>
    public static Dictionary<int, SteamPrice> ParseAppDetails(JsonElement root)
    {
        var result = new Dictionary<int, SteamPrice>();
        if (root.ValueKind != JsonValueKind.Object) return result;
        foreach (var app in root.EnumerateObject())
        {
            if (!int.TryParse(app.Name, out int id)) continue;
            if (app.Value.Prop("success").ValueKind != JsonValueKind.True) continue;
            var po = app.Value.Path("data", "price_overview");
            if (po.ValueKind != JsonValueKind.Object)
            {
                result[id] = new SteamPrice { NoPrice = true };
                continue;
            }
            result[id] = new SteamPrice
            {
                Currency = po.Str("currency"),
                Initial = po.Num("initial") / 100.0,
                Final = po.Num("final") / 100.0,
                Discount = (int)po.Num("discount_percent"),
                FinalFormatted = po.Str("final_formatted"),
                InitialFormatted = po.Str("initial_formatted")
            };
        }
        return result;
    }

    /// <summary>IStoreBrowseService/GetItems/v1 (no key): names and capsule art for app ids.</summary>
    public static Dictionary<int, (string Name, string Image)> ParseStoreItems(JsonElement root)
    {
        var result = new Dictionary<int, (string, string)>();
        foreach (var item in root.Path("response", "store_items").Items())
        {
            int id = (int)item.Num("id");
            string name = item.Str("name");
            if (id <= 0 || name.Length == 0) continue;
            string image = "";
            var assets = item.Prop("assets");
            string format = assets.Str("asset_url_format");
            string file = assets.Str("header").Length > 0 ? assets.Str("header") : assets.Str("small_capsule");
            if (format.Length > 0 && file.Length > 0)
                image = "https://shared.fastly.steamstatic.com/store_item_assets/" + format.Replace("${FILENAME}", file);
            result[id] = (name, image);
        }
        return result;
    }

    public static string StoreItemsUrl(IEnumerable<int> appIds, string country)
    {
        var input = new
        {
            ids = appIds.Select(id => new { appid = id }),
            context = new { language = "english", country_code = country.ToUpperInvariant() },
            data_request = new { include_assets = true }
        };
        return "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(JsonSerializer.Serialize(input));
    }

    /// <summary>CheapShark /games?title=: [{gameID, steamAppID, cheapest, external, thumb}].</summary>
    public static List<CsSearchResult> ParseCheapSharkSearch(JsonElement root) =>
        root.Items().Select(g => new CsSearchResult
        {
            Id = g.Str("gameID"),
            Title = g.Str("external"),
            Thumb = g.Str("thumb"),
            Cheapest = g.Num("cheapest"),
            SteamAppId = g.Str("steamAppID")
        }).Where(g => g.Id.Length > 0 && g.Title.Length > 0).ToList();

    /// <summary>CheapShark /games?ids=a,b: {"id":{"info":{title,thumb},"cheapestPriceEver":{price},"deals":[{storeID,dealID,price,retailPrice,savings}]}}.</summary>
    public static Dictionary<string, CsPrice> ParseCheapSharkGames(JsonElement root)
    {
        var result = new Dictionary<string, CsPrice>();
        if (root.ValueKind != JsonValueKind.Object) return result;
        foreach (var game in root.EnumerateObject())
        {
            var deals = game.Value.Prop("deals").Items().ToList();
            var best = deals.OrderBy(d => d.Num("price", double.MaxValue)).FirstOrDefault();
            var info = game.Value.Prop("info");
            var price = new CsPrice
            {
                Title = info.Str("title"),
                Thumb = info.Str("thumb"),
                CheapestEver = game.Value.Prop("cheapestPriceEver").Num("price")
            };
            if (best.ValueKind == JsonValueKind.Object)
            {
                price.Price = best.Num("price");
                price.Retail = best.Num("retailPrice");
                price.Savings = (int)Math.Round(best.Num("savings"));
                price.StoreId = best.Str("storeID");
                price.DealId = best.Str("dealID");
            }
            result[game.Name] = price;
        }
        return result;
    }

    /// <summary>Adds a sample when the price changed or the last one is a day old; keeps the newest <see cref="MaxHistory"/>.</summary>
    public static void AddSample(List<double[]> history, long time, double price)
    {
        if (price < 0 || double.IsNaN(price)) return;
        var last = history.Count > 0 ? history[^1] : null;
        if (last != null && Math.Abs(last[1] - price) < 0.005 && time - (long)last[0] < 86400) return;
        history.Add(new[] { (double)time, Math.Round(price, 2) });
        if (history.Count > MaxHistory) history.RemoveRange(0, history.Count - MaxHistory);
    }

    /// <summary>Is the alert condition met: discount at least <paramref name="minDiscount"/> % or price at or below a target.</summary>
    public static bool AlertCondition(double price, int discount, double target, int minDiscount) =>
        price >= 0 && ((minDiscount > 0 && discount >= minDiscount) || (target > 0 && price <= target + 0.0001));

    /// <summary>
    /// Updates <see cref="PriceRecord.LastNotified"/> and returns true when a notification is due: the condition is
    /// newly met, or the price dropped further since the last notification.
    /// </summary>
    public static bool ShouldNotify(PriceRecord record, double target, int minDiscount)
    {
        if (record.NoPrice || !AlertCondition(record.Price, record.Discount, target, minDiscount))
        {
            record.LastNotified = null;
            return false;
        }
        if (record.LastNotified is double last && record.Price >= last - 0.005) return false;
        record.LastNotified = record.Price;
        return true;
    }
}
