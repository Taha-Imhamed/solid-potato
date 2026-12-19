using System.IO;
using System.Net.Http;
using System.Text.Json;

using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Free games alerts: Epic's weekly free games (current and upcoming) and GamerPower giveaways (Steam, GOG,
/// Epic, itch.io, ...). Checked in the background every few hours (setting); new ones raise a tray notification.
/// The last result is kept in DataDirectory\games\deals.json so the page has cards right after a restart.
/// </summary>
internal sealed class FreeGamesService : IDisposable
{
    private static readonly JsonSerializerOptions FileJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };

    private readonly ModuleContext _ctx;
    private readonly GamesHttp _http;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private readonly string _cacheFile;
    private readonly CancellationTokenSource _cts = new();
    private readonly Timer _timer;
    private List<FreeGame> _items = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _errors = new();
    private bool _checking;
    private int _disposed;

    public FreeGamesService(ModuleContext ctx, GamesHttp http, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _http = http;
        _settings = settings;
        _save = save;
        string dir = Path.Combine(ctx.DataDirectory, "games");
        try { Directory.CreateDirectory(dir); } catch { }
        _cacheFile = Path.Combine(dir, "deals.json");
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private DealsSettings Settings => _settings().Deals;

    public void Start()
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (File.Exists(_cacheFile))
                {
                    var cached = JsonSerializer.Deserialize<List<FreeGame>>(File.ReadAllText(_cacheFile), FileJson);
                    if (cached != null) _items = cached;
                }
            }
            catch
            {
                // A broken cache is replaced on the next check.
            }
            Post();
        });
        // First look 30 s after start (not during app start-up), then every 10 minutes to see if a check is due.
        _timer.Change(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(10));
    }

    private void Tick()
    {
        try
        {
            var s = Settings;
            if (!s.Enabled || _checking) return;
            long due = s.LastCheck + Math.Clamp(s.IntervalHours, 1, 48) * 3600L;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= due) _ = CheckAsync(manual: false);
        }
        catch
        {
            // Never throw from a timer.
        }
    }

    public async Task CheckAsync(bool manual)
    {
        if (_checking || _disposed != 0) return;
        _checking = true;
        Post();
        var ct = _cts.Token;
        try
        {
            var s = Settings;
            var now = DateTimeOffset.UtcNow;
            var epicTask = s.Epic ? FetchEpicAsync(now, ct) : Task.FromResult(new List<FreeGame>());
            var gpTask = s.GamerPower ? FetchGamerPowerAsync(ct) : Task.FromResult(new List<FreeGame>());
            var epic = await epicTask.ConfigureAwait(false);
            var gp = await gpTask.ConfigureAwait(false);
            bool anyOk = (s.Epic && !_errors.ContainsKey("epic")) || (s.GamerPower && !_errors.ContainsKey("gamerpower"));
            if (!anyOk && _items.Count > 0)
            {
                if (manual) _ctx.Toast("Could not reach the free games services. Showing the last result.", "error");
                return;
            }

            // A source that failed this time keeps its previous entries.
            if (s.Epic && _errors.ContainsKey("epic")) epic = _items.Where(g => g.Source == "epic").ToList();
            if (s.GamerPower && _errors.ContainsKey("gamerpower")) gp = _items.Where(g => g.Source == "gamerpower").ToList();
            var merged = FreeGamesFeed.Merge(epic, gp, now);
            // Keep old cached art references while downloading new ones.
            var previous = _items.ToDictionary(i => i.Id, i => i.ImageUrl);
            foreach (var g in merged)
            {
                if (previous.TryGetValue(g.Id, out var img)) g.ImageUrl = img;
            }
            _items = merged;
            Save();
            Post();

            // Images in the background (at most 4 at a time), re-posting as they arrive.
            var imageTasks = merged.Where(g => g.ImageUrl == null && g.Image.Length > 0).Select(async g =>
            {
                g.ImageUrl = await _http.CacheImageAsync(g.Image, ct).ConfigureAwait(false);
            }).ToList();
            if (imageTasks.Count > 0)
            {
                await Task.WhenAll(imageTasks).ConfigureAwait(false);
                Save();
            }
            _http.PruneImages();

            _ctx.OnUi(() =>
            {
                Announce(merged);
                Settings.LastCheck = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _save();
                Post();
                if (manual) _ctx.Toast($"{merged.Count(g => g.Status == "current")} free right now, {merged.Count(g => g.Status == "upcoming")} coming up.", "success");
            });
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            if (manual) _ctx.Toast("Free games check failed: " + ex.Message, "error");
        }
        finally
        {
            _checking = false;
            Post();
        }
    }

    private async Task<List<FreeGame>> FetchEpicAsync(DateTimeOffset now, CancellationToken ct)
    {
        Exception? last = null;
        foreach (string url in FreeGamesFeed.EpicUrls)
        {
            try
            {
                using var doc = await _http.GetJsonAsync(url, ct).ConfigureAwait(false);
                _errors.TryRemove("epic", out _);
                return FreeGamesFeed.ParseEpic(doc.RootElement, now);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = ex;
            }
        }
        _errors["epic"] = "Epic Games Store: " + Short(last);
        return new List<FreeGame>();
    }

    private async Task<List<FreeGame>> FetchGamerPowerAsync(CancellationToken ct)
    {
        try
        {
            using var doc = await _http.GetJsonAsync(FreeGamesFeed.GamerPowerUrl, ct).ConfigureAwait(false);
            _errors.TryRemove("gamerpower", out _);
            return FreeGamesFeed.ParseGamerPower(doc.RootElement);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _errors["gamerpower"] = "GamerPower: " + Short(ex);
            return new List<FreeGame>();
        }
    }

    private static string Short(Exception? ex) => ex switch
    {
        null => "unknown error",
        TaskCanceledException => "timed out",
        HttpRequestException h when h.InnerException != null => h.InnerException.Message,
        _ => ex.InnerException?.Message ?? ex.Message
    };

    /// <summary>Tray notification for games not announced before (UI thread).</summary>
    private void Announce(List<FreeGame> items)
    {
        var s = Settings;
        var visible = items.Where(Visible).ToList();
        bool firstRun = s.Seen.Count == 0 && s.LastCheck == 0;
        var fresh = visible.Where(g => !s.Seen.Contains(g.Id)).ToList();
        s.Seen = items.Select(g => g.Id).Union(s.Seen).Take(400).ToList();
        if (!s.Notify || fresh.Count == 0) return;

        var now = fresh.Where(g => g.Status == "current").ToList();
        var soon = fresh.Where(g => g.Status == "upcoming").ToList();
        if (firstRun)
        {
            if (now.Count > 0) _ctx.Notify("Free games right now", $"{now.Count} free to keep: " + Names(now) + ". Open Games > Free games to claim.");
            return;
        }
        if (now.Count == 1)
        {
            var g = now[0];
            _ctx.Notify("Free to keep: " + g.Title, $"{StoreLabel(g.Store)}{(g.End > 0 ? " until " + DateTimeOffset.FromUnixTimeSeconds(g.End).ToLocalTime().ToString("MMM d") : "")}. Open Games > Free games to claim.");
        }
        else if (now.Count > 1)
        {
            _ctx.Notify($"{now.Count} new free games", Names(now) + ".");
        }
        else if (soon.Count > 0)
        {
            _ctx.Notify("Coming free on Epic", Names(soon) + $" from {DateTimeOffset.FromUnixTimeSeconds(soon[0].Start).ToLocalTime():MMM d}.");
        }
    }

    private static string Names(List<FreeGame> list) =>
        string.Join(", ", list.Take(3).Select(g => g.Title)) + (list.Count > 3 ? $" and {list.Count - 3} more" : "");

    public static string StoreLabel(string store) => store switch
    {
        "steam" => "Steam",
        "epic" => "Epic Games Store",
        "gog" => "GOG",
        "itch" => "itch.io",
        _ => "Other store"
    };

    /// <summary>The user's store filter (GamerPower entries only; Epic's own feed is controlled by its switch).</summary>
    private bool Visible(FreeGame g) =>
        g.Source == "epic" || Settings.Stores.Contains(g.Store, StringComparer.OrdinalIgnoreCase);

    public void Claim(string id)
    {
        var game = _items.FirstOrDefault(g => g.Id == id);
        if (game == null) return;
        // Only https store/giveaway links from the parsed feeds are opened.
        if (!Uri.TryCreate(game.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            _ctx.Toast("This offer has no store link.", "error");
            return;
        }
        string? error = UserLauncher.Open(uri.AbsoluteUri);
        if (error != null) _ctx.Toast("Could not open the store: " + error, "error");
    }

    public void SaveOptions(JsonElement payload)
    {
        var s = Settings;
        if (payload.TryGetProperty("enabled", out _)) s.Enabled = ModuleContext.GetBool(payload, "enabled");
        if (payload.TryGetProperty("notify", out _)) s.Notify = ModuleContext.GetBool(payload, "notify");
        if (payload.TryGetProperty("epic", out _)) s.Epic = ModuleContext.GetBool(payload, "epic");
        if (payload.TryGetProperty("gamerPower", out _)) s.GamerPower = ModuleContext.GetBool(payload, "gamerPower");
        if (payload.TryGetProperty("intervalHours", out _)) s.IntervalHours = Math.Clamp(ModuleContext.GetInt(payload, "intervalHours", 6), 1, 48);
        if (payload.TryGetProperty("stores", out var stores) && stores.ValueKind == JsonValueKind.Array)
        {
            s.Stores = stores.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)
                .Where(v => v is "steam" or "epic" or "gog" or "itch" or "other").Distinct().ToList();
        }
        _save();
        Post();
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(_cacheFile + ".tmp", JsonSerializer.Serialize(_items, FileJson));
            File.Move(_cacheFile + ".tmp", _cacheFile, overwrite: true);
        }
        catch
        {
            // Cache only.
        }
    }

    public void Post()
    {
        if (_disposed != 0) return;
        var s = Settings;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _ctx.Post("games.deals", new
        {
            checking = _checking,
            lastCheck = s.LastCheck,
            nextCheck = s.Enabled ? s.LastCheck + Math.Clamp(s.IntervalHours, 1, 48) * 3600L : 0,
            errors = _errors.Values.ToList(),
            options = new { s.Enabled, s.Notify, s.Epic, s.GamerPower, s.IntervalHours, s.Stores },
            items = _items.Where(g => (g.End == 0 || g.End > now) && Visible(g)).Select(g => new
            {
                g.Id, g.Source, g.Store, g.Title, image = g.ImageUrl, remoteImage = g.Image, g.Worth, g.Start, g.End,
                g.Status, g.Description, g.Kind, g.Platforms
            })
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer.Dispose();
        _cts.Cancel();
    }
}
