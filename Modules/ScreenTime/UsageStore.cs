using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.ScreenTime;

internal sealed class AppUsage
{
    public string Name { get; set; } = "";
    public int Seconds { get; set; }
    public int[] Hours { get; set; } = new int[24];
}

internal sealed class SiteUsage
{
    public int Seconds { get; set; }
    public int[] Hours { get; set; } = new int[24];
    /// <summary>Taken from the window title because the address bar could not be read.</summary>
    public bool FromTitle { get; set; }
}

/// <summary>One day of usage: app and site seconds per hour, plus unlocks.</summary>
internal sealed class DayUsage
{
    public string Date { get; set; } = "";
    public Dictionary<string, AppUsage> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SiteUsage> Sites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int[] Hours { get; set; } = new int[24];
    public int Pickups { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int Total => Hours.Sum();
}

/// <summary>Known apps: exe name to display name and path (for icons).</summary>
internal sealed class AppMeta
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>
/// Usage per day in small JSON files (screentime\days\yyyy-MM-dd.json), kept 90 days. Today stays in
/// memory and is written once a minute and at exit; other days are read on demand. Thread-safe.
/// </summary>
internal sealed class UsageStore
{
    public const int KeepDays = 90;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _lock = new();
    private readonly string _dir;
    private readonly string _appsFile;
    private DayUsage _today;
    private bool _dirty;
    private bool _appsDirty;
    public Dictionary<string, AppMeta> AppsMeta { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public UsageStore(string root)
    {
        _dir = Path.Combine(root, "days");
        _appsFile = Path.Combine(root, "apps.json");
        Directory.CreateDirectory(_dir);
        try
        {
            if (File.Exists(_appsFile))
                AppsMeta = new Dictionary<string, AppMeta>(JsonSerializer.Deserialize<Dictionary<string, AppMeta>>(File.ReadAllText(_appsFile), Json) ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        _today = LoadDay(DateTime.Now.Date) ?? new DayUsage { Date = Key(DateTime.Now.Date) };
    }

    public static string Key(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string FileOf(string key) => Path.Combine(_dir, key + ".json");

    private DayUsage? LoadDay(DateTime date)
    {
        string file = FileOf(Key(date));
        try
        {
            if (!File.Exists(file)) return null;
            var day = JsonSerializer.Deserialize<DayUsage>(File.ReadAllText(file), Json);
            if (day == null) return null;
            // Restore case-insensitive keys after deserialising.
            day.Apps = new Dictionary<string, AppUsage>(day.Apps ?? new(), StringComparer.OrdinalIgnoreCase);
            day.Sites = new Dictionary<string, SiteUsage>(day.Sites ?? new(), StringComparer.OrdinalIgnoreCase);
            if (day.Hours is not { Length: 24 }) day.Hours = new int[24];
            return day;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Today's record, rolling over (and saving yesterday) at midnight. Call inside the lock.</summary>
    private DayUsage TodayLocked(DateTime now)
    {
        string key = Key(now.Date);
        if (_today.Date != key)
        {
            SaveLocked();
            _today = LoadDay(now.Date) ?? new DayUsage { Date = key };
        }
        return _today;
    }

    public void AddSecond(DateTime now, string exe, string name, string path, string? site, bool siteFromTitle)
    {
        lock (_lock)
        {
            var day = TodayLocked(now);
            int h = now.Hour;
            if (!day.Apps.TryGetValue(exe, out var app)) day.Apps[exe] = app = new AppUsage { Name = name };
            app.Seconds++;
            app.Hours[h]++;
            day.Hours[h]++;
            if (!string.IsNullOrEmpty(site))
            {
                if (!day.Sites.TryGetValue(site, out var s)) day.Sites[site] = s = new SiteUsage { FromTitle = siteFromTitle };
                s.Seconds++;
                s.Hours[h]++;
                if (!siteFromTitle) s.FromTitle = false;
            }
            if (!AppsMeta.TryGetValue(exe, out var meta) || meta.Path != path)
            {
                AppsMeta[exe] = new AppMeta { Name = name, Path = path };
                _appsDirty = true;
            }
            _dirty = true;
        }
    }

    public void AddPickup(DateTime now)
    {
        lock (_lock)
        {
            TodayLocked(now).Pickups++;
            _dirty = true;
        }
    }

    public int TodaySeconds(string exe)
    {
        lock (_lock) return TodayLocked(DateTime.Now).Apps.TryGetValue(exe, out var a) ? a.Seconds : 0;
    }

    /// <summary>A copy of a day's record (today from memory), or an empty one.</summary>
    public DayUsage Get(DateTime date)
    {
        lock (_lock)
        {
            if (Key(date.Date) == _today.Date)
                return JsonSerializer.Deserialize<DayUsage>(JsonSerializer.Serialize(_today, Json), Json) is { } copy
                    ? Normalize(copy) : new DayUsage { Date = _today.Date };
        }
        return LoadDay(date.Date) ?? new DayUsage { Date = Key(date.Date) };
    }

    private static DayUsage Normalize(DayUsage d)
    {
        d.Apps = new Dictionary<string, AppUsage>(d.Apps, StringComparer.OrdinalIgnoreCase);
        d.Sites = new Dictionary<string, SiteUsage>(d.Sites, StringComparer.OrdinalIgnoreCase);
        return d;
    }

    public void Save()
    {
        lock (_lock) SaveLocked();
    }

    private void SaveLocked()
    {
        try
        {
            if (_dirty)
            {
                string file = FileOf(_today.Date);
                File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(_today, Json));
                File.Move(file + ".tmp", file, overwrite: true);
                _dirty = false;
            }
            if (_appsDirty)
            {
                File.WriteAllText(_appsFile + ".tmp", JsonSerializer.Serialize(AppsMeta, Json));
                File.Move(_appsFile + ".tmp", _appsFile, overwrite: true);
                _appsDirty = false;
            }
        }
        catch { }
    }

    /// <summary>Deletes day files older than <see cref="KeepDays"/>.</summary>
    public void Prune()
    {
        try
        {
            string oldest = Key(DateTime.Now.Date.AddDays(-KeepDays));
            foreach (string file in Directory.EnumerateFiles(_dir, "*.json"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length == 10 && string.CompareOrdinal(name, oldest) < 0) File.Delete(file);
            }
        }
        catch { }
    }

    /// <summary>Clears all history: every day file, today in memory and the app list.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            try { foreach (string file in Directory.EnumerateFiles(_dir, "*.json")) File.Delete(file); } catch { }
            try { if (File.Exists(_appsFile)) File.Delete(_appsFile); } catch { }
            _today = new DayUsage { Date = Key(DateTime.Now.Date) };
            AppsMeta = new Dictionary<string, AppMeta>(StringComparer.OrdinalIgnoreCase);
            _dirty = _appsDirty = false;
        }
    }

    /// <summary>Removes only website data (when website tracking is turned off and the user wants it gone).</summary>
    public void ClearSites()
    {
        lock (_lock)
        {
            _today.Sites.Clear();
            _dirty = true;
            SaveLocked();
            try
            {
                foreach (string file in Directory.EnumerateFiles(_dir, "*.json"))
                {
                    var day = LoadDay(DateTime.ParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (day == null || day.Sites.Count == 0) continue;
                    day.Sites.Clear();
                    File.WriteAllText(file, JsonSerializer.Serialize(day, Json));
                }
            }
            catch { }
        }
    }
}
