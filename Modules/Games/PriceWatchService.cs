using System.Globalization;
using System.IO;
using System.Text.Json;

using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Price drops: (A) the user's public Steam wishlist (IWishlistService, no key) priced with Steam's appdetails
/// in batches, and (B) a manual watch list searched and priced with CheapShark (many stores, USD).
/// Every check adds a sample to our own price history (sparklines). Notifies when the discount reaches the
/// threshold or the price reaches the item's target. Data: DataDirectory\games\prices.json.
/// </summary>
internal sealed class PriceWatchService : IDisposable
{
    private const int SteamBatch = 50;
    private const int CheapSharkBatch = 25;
    private const int MaxWishlist = 300;
    private static readonly TimeSpan SteamDelay = TimeSpan.FromMilliseconds(1600);
    private static readonly TimeSpan CheapSharkDelay = TimeSpan.FromMilliseconds(1200);
    private static readonly JsonSerializerOptions FileJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly ModuleContext _ctx;
    private readonly GamesHttp _http;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private readonly string _file;
    private readonly CancellationTokenSource _cts = new();
    private readonly Timer _timer;
    private readonly object _lock = new();
    private PriceData _data = new();
    private bool _checking;
    private string _progress = "";
    private int _disposed;
    private CancellationTokenSource? _searchCts;

    public PriceWatchService(ModuleContext ctx, GamesHttp http, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _http = http;
        _settings = settings;
        _save = save;
        string dir = Path.Combine(ctx.DataDirectory, "games");
        try { Directory.CreateDirectory(dir); } catch { }
        _file = Path.Combine(dir, "prices.json");
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private PriceSettings Settings => _settings().Prices;

    public static string DefaultCountry()
    {
        try { return RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant(); }
        catch { return "us"; }
    }

    private string Country => Settings.Country is { Length: 2 } c ? c.ToLowerInvariant() : DefaultCountry();

    public void Start()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (File.Exists(_file))
                {
                    var loaded = JsonSerializer.Deserialize<PriceData>(File.ReadAllText(_file), FileJson);
                    if (loaded != null) lock (_lock) _data = loaded;
                }
            }
            catch
            {
                // Rebuilt on the next check.
            }
            Post();
        });
        _timer.Change(TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(10));
    }

    private void Tick()
    {
        try
        {
            var s = Settings;
            if (!s.Enabled || _checking || (s.SteamId.Length == 0 && s.Watch.Count == 0)) return;
            int hours = Math.Clamp(_settings().Deals.IntervalHours, 1, 48);
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= s.LastCheck + hours * 3600L) _ = CheckAsync(manual: false);
        }
        catch
        {
            // Never throw from a timer.
        }
    }

    // ---------- Commands from the page (UI thread) ----------

    public void SetProfile(string input, string country)
    {
        var s = Settings;
        country = (country ?? "").Trim().ToLowerInvariant();
        s.Country = country.Length == 2 && country.All(char.IsAsciiLetterLower) ? country : "";
        input = (input ?? "").Trim();
        if (input.Length == 0)
        {
            s.SteamProfile = "";
            s.SteamId = "";
            lock (_lock)
            {
                _data.Wishlist.Clear();
                _data.WishlistError = "";
                _data.WishlistOwner = "";
            }
            _save();
            Post();
            return;
        }
        var (id64, vanity, error) = PriceFeeds.ParseProfileInput(input);
        if (error != null)
        {
            _ctx.Toast(error, "error");
            return;
        }
        _ = Task.Run(async () =>
        {
            string? id = id64;
            try
            {
                if (id == null)
                {
                    string xml = await _http.GetStringAsync($"https://steamcommunity.com/id/{Uri.EscapeDataString(vanity!)}/?xml=1", _cts.Token).ConfigureAwait(false);
                    id = PriceFeeds.ParseProfileXml(xml);
                }
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not look up the Steam profile: " + ex.Message, "error");
                return;
            }
            if (id == null)
            {
                _ctx.Toast($"No Steam profile named \"{vanity}\" was found.", "error");
                return;
            }
            _ctx.OnUi(() =>
            {
                s.SteamProfile = input;
                s.SteamId = id;
                _save();
                _ = CheckAsync(manual: true);
            });
        });
    }

    public void Search(string query)
    {
        query = (query ?? "").Trim();
        _searchCts?.Cancel();
        if (query.Length < 2)
        {
            _ctx.Post("games.priceSearch", new { query, results = Array.Empty<object>() });
            return;
        }
        var cts = _searchCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _ = Task.Run(async () =>
        {
            try
            {
                using var doc = await _http.GetJsonAsync("https://www.cheapshark.com/api/1.0/games?limit=24&title=" + Uri.EscapeDataString(query), cts.Token).ConfigureAwait(false);
                var results = PriceFeeds.ParseCheapSharkSearch(doc.RootElement);
                _ctx.Post("games.priceSearch", new { query, results });
            }
            catch (OperationCanceledException)
            {
                // A newer search replaced this one.
            }
            catch (Exception ex)
            {
                _ctx.Post("games.priceSearch", new { query, results = Array.Empty<object>(), error = "CheapShark search failed: " + ex.Message });
            }
        });
    }

    public void AddWatch(JsonElement p)
    {
        string id = ModuleContext.GetString(p, "id");
        if (id.Length == 0 || id.Length > 20 || !id.All(char.IsAsciiDigit)) return;
        var s = Settings;
        if (s.Watch.Any(w => w.Id == id))
        {
            _ctx.Toast("Already on your watch list.", "info");
            return;
        }
        if (s.Watch.Count >= 100)
        {
            _ctx.Toast("The watch list is full (100 games).", "error");
            return;
        }
        var item = new WatchItem
        {
            Id = id,
            Title = Limit(ModuleContext.GetString(p, "title"), 120),
            Thumb = ModuleContext.GetString(p, "thumb"),
            SteamAppId = ModuleContext.GetString(p, "steamAppId"),
            Target = Math.Max(0, Math.Round(ModuleContext.GetDouble(p, "target"), 2)),
            Added = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
        s.Watch.Add(item);
        _save();
        _ctx.Toast($"Watching {item.Title}.", "success");
        _ = Task.Run(() => RefreshWatchAsync(new List<WatchItem> { item }, _cts.Token).ContinueWith(_ => { SaveData(); Post(); }, TaskScheduler.Default));
        Post();
    }

    public void RemoveWatch(string id)
    {
        Settings.Watch.RemoveAll(w => w.Id == id);
        lock (_lock) _data.Records.Remove("cs:" + id);
        _save();
        SaveData();
        Post();
    }

    public void SetTarget(string id, double target)
    {
        var item = Settings.Watch.FirstOrDefault(w => w.Id == id);
        if (item == null) return;
        item.Target = Math.Clamp(Math.Round(target, 2), 0, 10000);
        lock (_lock)
        {
            if (_data.Records.TryGetValue("cs:" + id, out var r)) r.LastNotified = null;
        }
        _save();
        Post();
    }

    public void SaveOptions(JsonElement p)
    {
        var s = Settings;
        if (p.TryGetProperty("enabled", out _)) s.Enabled = ModuleContext.GetBool(p, "enabled");
        if (p.TryGetProperty("notify", out _)) s.Notify = ModuleContext.GetBool(p, "notify");
        if (p.TryGetProperty("minDiscount", out _)) s.MinDiscount = Math.Clamp(ModuleContext.GetInt(p, "minDiscount", 50), 0, 100);
        _save();
        Post();
    }

    public void Open(string key)
    {
        string? url = null;
        if (key.StartsWith("steam:", StringComparison.Ordinal) && int.TryParse(key[6..], out int appId))
        {
            url = $"https://store.steampowered.com/app/{appId}/";
        }
        else if (key.StartsWith("cs:", StringComparison.Ordinal))
        {
            PriceRecord? r;
            lock (_lock) _data.Records.TryGetValue(key, out r);
            // dealID comes URL-encoded from CheapShark; only its own characters are allowed through.
            if (r != null && r.DealId.Length > 0 && r.DealId.All(c => char.IsAsciiLetterOrDigit(c) || c is '%' or '-' or '_' or '.'))
                url = "https://www.cheapshark.com/redirect?dealID=" + r.DealId;
            else if (Settings.Watch.FirstOrDefault(w => "cs:" + w.Id == key) is { SteamAppId.Length: > 0 } w && w.SteamAppId.All(char.IsAsciiDigit))
                url = $"https://store.steampowered.com/app/{w.SteamAppId}/";
        }
        if (url == null) return;
        string? error = UserLauncher.Open(url);
        if (error != null) _ctx.Toast("Could not open the store: " + error, "error");
    }

    // ---------- Checking ----------

    public async Task CheckAsync(bool manual)
    {
        if (_checking || _disposed != 0) return;
        _checking = true;
        var ct = _cts.Token;
        var alerts = new List<(string Name, string Text)>();
        try
        {
            var s = Settings;
            if (s.SteamId.Length > 0)
            {
                SetProgress("Reading your Steam wishlist…");
                await RefreshWishlistAsync(s.SteamId, alerts, ct).ConfigureAwait(false);
            }
            if (s.Watch.Count > 0)
            {
                SetProgress("Checking CheapShark prices…");
                alerts.AddRange(await RefreshWatchAsync(s.Watch.ToList(), ct).ConfigureAwait(false));
            }
            SaveData();
            _ctx.OnUi(() =>
            {
                Settings.LastCheck = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _save();
                Post();
            });
            if (alerts.Count > 0 && s.Notify)
            {
                if (alerts.Count == 1) _ctx.Notify("Price drop: " + alerts[0].Name, alerts[0].Text);
                else _ctx.Notify($"{alerts.Count} games you watch are on sale", string.Join(" · ", alerts.Take(3).Select(a => $"{a.Name} {a.Text}")) + (alerts.Count > 3 ? " …" : ""));
            }
            if (manual) _ctx.Toast(alerts.Count > 0 ? $"{alerts.Count} price alert{(alerts.Count == 1 ? "" : "s")}." : "Prices updated.", "success");
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            if (manual) _ctx.Toast("Price check failed: " + ex.Message, "error");
        }
        finally
        {
            _checking = false;
            _progress = "";
            Post();
        }
    }

    private async Task RefreshWishlistAsync(string steamId, List<(string, string)> alerts, CancellationToken ct)
    {
        List<int> ids;
        try
        {
            using var doc = await _http.GetJsonAsync("https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid=" + steamId, ct).ConfigureAwait(false);
            ids = PriceFeeds.ParseWishlist(doc.RootElement, out bool hasItems);
            lock (_lock)
            {
                _data.WishlistOwner = steamId;
                _data.WishlistError = hasItems ? "" : "The wishlist is empty or private. In Steam: Edit Profile > Privacy Settings > Game details: Public.";
                _data.Wishlist = ids.Take(MaxWishlist).ToList();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (_lock) _data.WishlistError = "Could not read the wishlist: " + ex.Message;
            return;
        }
        ids = ids.Take(MaxWishlist).ToList();
        if (ids.Count == 0) return;
        string country = Country;

        // Names and art (cached in our records; only new apps are looked up).
        List<int> unnamed;
        lock (_lock) unnamed = ids.Where(id => !_data.Records.TryGetValue("steam:" + id, out var r) || r.Name.Length == 0).ToList();
        foreach (var batch in unnamed.Chunk(SteamBatch))
        {
            try
            {
                using var doc = await _http.GetJsonAsync(PriceFeeds.StoreItemsUrl(batch, country), ct).ConfigureAwait(false);
                var names = PriceFeeds.ParseStoreItems(doc.RootElement);
                lock (_lock)
                {
                    foreach (var (id, info) in names)
                    {
                        var r = Record("steam:" + id);
                        r.Name = info.Name;
                        if (info.Image.Length > 0) r.Image = info.Image;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Prices still work; names fall back to "App <id>".
            }
            await Task.Delay(SteamDelay, ct).ConfigureAwait(false);
        }

        // Prices, batched and rate-limited (appdetails allows many app ids with filters=price_overview).
        int done = 0;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var s = Settings;
        foreach (var batch in ids.Chunk(SteamBatch))
        {
            SetProgress($"Steam prices {done}/{ids.Count}…");
            Dictionary<int, SteamPrice> prices;
            try
            {
                using var doc = await _http.GetJsonAsync($"https://store.steampowered.com/api/appdetails?appids={string.Join(",", batch)}&cc={country}&filters=price_overview", ct).ConfigureAwait(false);
                prices = PriceFeeds.ParseAppDetails(doc.RootElement);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (_lock) _data.WishlistError = "Steam prices: " + ex.Message;
                break; // Rate limited or offline: keep what we have.
            }
            lock (_lock)
            {
                foreach (var (id, p) in prices)
                {
                    var r = Record("steam:" + id);
                    if (r.Name.Length == 0) r.Name = "App " + id;
                    r.NoPrice = p.NoPrice;
                    r.Updated = now;
                    if (p.NoPrice) continue;
                    r.Price = p.Final;
                    r.Regular = p.Initial;
                    r.Discount = p.Discount;
                    r.Currency = p.Currency;
                    r.Formatted = p.FinalFormatted;
                    r.RegularFormatted = p.InitialFormatted.Length > 0 ? p.InitialFormatted : p.FinalFormatted;
                    PriceFeeds.AddSample(r.History, now, p.Final);
                    if (PriceFeeds.ShouldNotify(r, 0, s.MinDiscount)) alerts.Add((r.Name, $"-{r.Discount}% {r.Formatted}"));
                }
            }
            done += batch.Length;
            Post();
            await Task.Delay(SteamDelay, ct).ConfigureAwait(false);
        }
        await CacheImagesAsync(ids.Select(id => "steam:" + id), ct).ConfigureAwait(false);
    }

    private async Task<List<(string, string)>> RefreshWatchAsync(List<WatchItem> items, CancellationToken ct)
    {
        var alerts = new List<(string, string)>();
        var s = Settings;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var batch in items.Chunk(CheapSharkBatch))
        {
            try
            {
                using var doc = await _http.GetJsonAsync("https://www.cheapshark.com/api/1.0/games?ids=" + string.Join(",", batch.Select(b => b.Id)), ct).ConfigureAwait(false);
                var prices = PriceFeeds.ParseCheapSharkGames(doc.RootElement);
                lock (_lock)
                {
                    foreach (var item in batch)
                    {
                        if (!prices.TryGetValue(item.Id, out var p)) continue;
                        var r = Record("cs:" + item.Id);
                        r.Name = p.Title.Length > 0 ? p.Title : item.Title;
                        r.Image = p.Thumb.Length > 0 ? p.Thumb : item.Thumb;
                        r.Updated = now;
                        r.NoPrice = p.DealId.Length == 0;
                        r.CheapestEver = p.CheapestEver;
                        if (r.NoPrice) continue;
                        r.Price = p.Price;
                        r.Regular = p.Retail;
                        r.Discount = p.Savings;
                        r.Currency = "USD";
                        r.Formatted = "$" + p.Price.ToString("0.00", CultureInfo.InvariantCulture);
                        r.RegularFormatted = "$" + p.Retail.ToString("0.00", CultureInfo.InvariantCulture);
                        r.StoreId = p.StoreId;
                        r.DealId = p.DealId;
                        PriceFeeds.AddSample(r.History, now, p.Price);
                        if (PriceFeeds.ShouldNotify(r, item.Target, s.MinDiscount))
                            alerts.Add((r.Name, $"{r.Formatted} at {StoreName(r.StoreId)}" + (r.Discount > 0 ? $" (-{r.Discount}%)" : "")));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the old prices; the next check tries again.
            }
            Post();
            await Task.Delay(CheapSharkDelay, ct).ConfigureAwait(false);
        }
        await CacheImagesAsync(items.Select(i => "cs:" + i.Id), ct).ConfigureAwait(false);
        return alerts;
    }

    private async Task CacheImagesAsync(IEnumerable<string> keys, CancellationToken ct)
    {
        List<PriceRecord> records;
        lock (_lock) records = keys.Select(k => _data.Records.GetValueOrDefault(k)).Where(r => r != null && r.ImageUrl == null && r.Image.Length > 0).ToList()!;
        await Task.WhenAll(records.Select(async r => r.ImageUrl = await _http.CacheImageAsync(r.Image, ct).ConfigureAwait(false))).ConfigureAwait(false);
    }

    /// <summary>CheapShark store ids (from /stores; the common ones are stable, others show as "store #id").</summary>
    public static string StoreName(string id) => id switch
    {
        "1" => "Steam", "2" => "GamersGate", "3" => "GreenManGaming", "7" => "GOG", "8" => "Origin", "11" => "Humble Store",
        "13" => "Uplay", "15" => "Fanatical", "21" => "WinGameStore", "23" => "GameBillet", "24" => "Voidu", "25" => "Epic Games Store",
        "27" => "Gamesplanet", "28" => "Gamesload", "29" => "2Game", "30" => "IndieGala", "31" => "Blizzard Shop", "33" => "DLGamer",
        "34" => "Noctre", "35" => "DreamGame", _ => id.Length > 0 ? "store #" + id : ""
    };

    private PriceRecord Record(string key)
    {
        if (!_data.Records.TryGetValue(key, out var r)) _data.Records[key] = r = new PriceRecord();
        return r;
    }

    private void SetProgress(string text)
    {
        _progress = text;
        Post();
    }

    private void SaveData()
    {
        try
        {
            string json;
            lock (_lock)
            {
                // Drop records of games no longer on either list.
                var keep = new HashSet<string>(_data.Wishlist.Select(id => "steam:" + id).Concat(Settings.Watch.Select(w => "cs:" + w.Id)));
                foreach (var key in _data.Records.Keys.Where(k => !keep.Contains(k)).ToList()) _data.Records.Remove(key);
                json = JsonSerializer.Serialize(_data, FileJson);
            }
            File.WriteAllText(_file + ".tmp", json);
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch
        {
            // Retried on the next check.
        }
    }

    public void Post()
    {
        if (_disposed != 0) return;
        var s = Settings;
        object payload;
        lock (_lock)
        {
            object Row(string key, double target) => _data.Records.TryGetValue(key, out var r)
                ? new
                {
                    key, name = r.Name, image = r.ImageUrl, remoteImage = r.Image, price = r.Price, regular = r.Regular, discount = r.Discount,
                    currency = r.Currency, formatted = r.Formatted, regularFormatted = r.RegularFormatted, noPrice = r.NoPrice,
                    store = StoreName(r.StoreId), cheapestEver = r.CheapestEver, updated = r.Updated, history = r.History,
                    alert = !r.NoPrice && PriceFeeds.AlertCondition(r.Price, r.Discount, target, s.MinDiscount)
                }
                : new { key, name = "", image = (string?)null, remoteImage = "", price = 0.0, regular = 0.0, discount = 0, currency = "", formatted = "",
                    regularFormatted = "", noPrice = true, store = "", cheapestEver = 0.0, updated = 0L, history = new List<double[]>(), alert = false };

            payload = new
            {
                checking = _checking,
                progress = _progress,
                lastCheck = s.LastCheck,
                options = new { s.Enabled, s.Notify, s.MinDiscount, s.SteamProfile, s.SteamId, country = Country, countrySetting = s.Country },
                wishlist = new
                {
                    error = _data.WishlistError,
                    count = _data.Wishlist.Count,
                    items = _data.WishlistOwner == s.SteamId ? _data.Wishlist.Select(id => Row("steam:" + id, 0)).ToList() : new List<object>()
                },
                watch = s.Watch.Select(w => new { item = w, row = Row("cs:" + w.Id, w.Target) }).ToList()
            };
        }
        _ctx.Post("games.prices", payload);
    }

    private static string Limit(string s, int max) => s.Length > max ? s[..max] : s;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer.Dispose();
        _cts.Cancel();
        _searchCts?.Cancel();
    }
}
