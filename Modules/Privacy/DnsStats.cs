using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Privacy;

internal sealed class QueryLogEntry
{
    public DateTime Time { get; init; }
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    /// <summary>blocked, allowed, cached, local, failed.</summary>
    public string Result { get; init; } = "";
    /// <summary>gravity, deny, allow, canary (why it was blocked or let through), or empty.</summary>
    public string Rule { get; init; } = "";
    public string Client { get; init; } = "";
    public double Ms { get; init; }
}

internal sealed class HourBucket
{
    public DateTime Hour { get; set; }
    public int Total { get; set; }
    public int Blocked { get; set; }
}

/// <summary>Persisted daily counters (the query log itself is never written to disk).</summary>
internal sealed class StatsFile
{
    public string Day { get; set; } = "";
    public int Queries { get; set; }
    public int Blocked { get; set; }
    public int Cached { get; set; }
    public int Failed { get; set; }
    public List<HourBucket> Hours { get; set; } = new();
    public Dictionary<string, int> TopBlocked { get; set; } = new();
    public Dictionary<string, int> TopPermitted { get; set; } = new();
    public Dictionary<string, int> TopClients { get; set; } = new();
}

/// <summary>
/// Query statistics: today's counters, 24 hourly buckets for the chart, the most blocked domains today and
/// the last 200 queries (memory only). All methods are thread-safe and cheap enough for every query.
/// </summary>
internal sealed class DnsStats
{
    private const int RecentMax = 200;
    private const int TopMax = 4000;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly LinkedList<QueryLogEntry> _recent = new();
    private readonly Dictionary<string, int> _topBlocked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _topPermitted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _topClients = new(StringComparer.Ordinal);
    private readonly List<HourBucket> _hours = new();
    private string _day = "";
    private int _queries, _blocked, _cached, _failed;
    private double _upstreamMsTotal;
    private int _upstreamCount;
    private bool _dirty;

    public DnsStats(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>Increments on every change, so the page is only sent fresh data when something happened.</summary>
    public int Version { get; private set; }

    public void Record(string name, ushort type, string result, string rule, double ms, string client = "")
    {
        var now = DateTime.Now;
        lock (_lock)
        {
            RollDay(now);
            _queries++;
            switch (result)
            {
                case "blocked":
                    _blocked++;
                    Bump(_topBlocked, name);
                    break;
                case "cached":
                    _cached++;
                    break;
                case "failed":
                    _failed++;
                    break;
                case "allowed":
                case "local":
                    _upstreamMsTotal += ms;
                    _upstreamCount++;
                    break;
            }
            if (result is "allowed" or "cached" or "local") Bump(_topPermitted, name);
            if (client.Length > 0) Bump(_topClients, client);
            var bucket = Bucket(now);
            bucket.Total++;
            if (result == "blocked") bucket.Blocked++;

            _recent.AddFirst(new QueryLogEntry
            {
                Time = DateTime.UtcNow,
                Name = name,
                Type = DnsMessage.TypeName(type),
                Result = result,
                Rule = rule,
                Client = client,
                Ms = Math.Round(ms, 1)
            });
            if (_recent.Count > RecentMax) _recent.RemoveLast();
            _dirty = true;
            Version++;
        }
    }

    private void RollDay(DateTime now)
    {
        string day = now.ToString("yyyy-MM-dd");
        if (day == _day) return;
        _day = day;
        _queries = _blocked = _cached = _failed = 0;
        _topBlocked.Clear();
        _topPermitted.Clear();
        _topClients.Clear();
        _upstreamMsTotal = 0;
        _upstreamCount = 0;
    }

    private HourBucket Bucket(DateTime now)
    {
        var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Local);
        var last = _hours.Count > 0 ? _hours[^1] : null;
        if (last != null && last.Hour == hour) return last;
        var bucket = new HourBucket { Hour = hour };
        _hours.Add(bucket);
        _hours.RemoveAll(h => (hour - h.Hour).TotalHours >= 24);
        return bucket;
    }

    private static void Bump(Dictionary<string, int> map, string key)
    {
        map[key] = map.TryGetValue(key, out int c) ? c + 1 : 1;
        if (map.Count <= TopMax) return;
        foreach (var k in map.Where(kv => kv.Value <= 1).Select(kv => kv.Key).ToList()) map.Remove(k);
    }

    private static List<object> Top(Dictionary<string, int> map, int n) => map
        .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(n)
        .Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToList();

    public void Clear()
    {
        lock (_lock)
        {
            _queries = _blocked = _cached = _failed = 0;
            _topBlocked.Clear();
            _topPermitted.Clear();
            _topClients.Clear();
            _hours.Clear();
            _recent.Clear();
            _upstreamMsTotal = 0;
            _upstreamCount = 0;
            _dirty = true;
            Version++;
        }
        Save();
    }

    public object Snapshot(int recentCount = RecentMax)
    {
        var now = DateTime.Now;
        lock (_lock)
        {
            RollDay(now);
            var currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Local);
            var hours = new List<object>(24);
            for (int i = 23; i >= 0; i--)
            {
                var h = currentHour.AddHours(-i);
                var b = _hours.FirstOrDefault(x => x.Hour == h);
                hours.Add(new { hour = h.Hour, start = h.ToUniversalTime(), total = b?.Total ?? 0, blocked = b?.Blocked ?? 0 });
            }
            return new
            {
                version = Version,
                day = _day,
                queries = _queries,
                blocked = _blocked,
                cached = _cached,
                failed = _failed,
                blockedPercent = _queries == 0 ? 0 : Math.Round(_blocked * 100.0 / _queries, 1),
                avgUpstreamMs = _upstreamCount == 0 ? (double?)null : Math.Round(_upstreamMsTotal / _upstreamCount, 1),
                hours,
                topBlocked = Top(_topBlocked, 10),
                topPermitted = Top(_topPermitted, 10),
                topClients = Top(_topClients, 10),
                recent = _recent.Take(recentCount).ToList()
            };
        }
    }

    public void Save()
    {
        StatsFile file;
        lock (_lock)
        {
            if (!_dirty) return;
            _dirty = false;
            file = new StatsFile
            {
                Day = _day,
                Queries = _queries,
                Blocked = _blocked,
                Cached = _cached,
                Failed = _failed,
                Hours = _hours.Select(h => new HourBucket { Hour = h.Hour, Total = h.Total, Blocked = h.Blocked }).ToList(),
                TopBlocked = _topBlocked.OrderByDescending(kv => kv.Value).Take(200).ToDictionary(kv => kv.Key, kv => kv.Value),
                TopPermitted = _topPermitted.OrderByDescending(kv => kv.Value).Take(200).ToDictionary(kv => kv.Key, kv => kv.Value),
                TopClients = _topClients.OrderByDescending(kv => kv.Value).Take(50).ToDictionary(kv => kv.Key, kv => kv.Value)
            };
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file, Json));
            File.Move(tmp, _path, true);
        }
        catch
        {
            // Stats are a nicety; never fail because of them.
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var file = JsonSerializer.Deserialize<StatsFile>(File.ReadAllText(_path), Json);
            if (file == null) return;
            var now = DateTime.Now;
            _hours.AddRange(file.Hours.Where(h => (now - h.Hour).TotalHours < 24 && h.Hour <= now).OrderBy(h => h.Hour));
            if (file.Day != now.ToString("yyyy-MM-dd")) return;
            _day = file.Day;
            _queries = file.Queries;
            _blocked = file.Blocked;
            _cached = file.Cached;
            _failed = file.Failed;
            foreach (var kv in file.TopBlocked) _topBlocked[kv.Key] = kv.Value;
            foreach (var kv in file.TopPermitted) _topPermitted[kv.Key] = kv.Value;
            foreach (var kv in file.TopClients) _topClients[kv.Key] = kv.Value;
        }
        catch
        {
            // Corrupt stats file: start fresh.
        }
    }
}
