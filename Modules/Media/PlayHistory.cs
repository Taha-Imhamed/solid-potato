using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>One track in the recently played list.</summary>
public sealed class PlayHistoryEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string App { get; set; } = "";
    public bool IsSpotify { get; set; }
    /// <summary>File name under IconsDirectory\media\history, or null.</summary>
    public string? Cover { get; set; }
    public DateTime PlayedAtUtc { get; set; }
    public double DurationMs { get; set; }
}

/// <summary>
/// Records every track that plays for more than ~30 seconds (any app with Windows media controls).
/// Keeps the newest 200 in DataDirectory\media\history.json; covers are copied to IconsDirectory\media\history
/// so the session service's cover cleanup does not remove them.
/// </summary>
public sealed class PlayHistory : IDisposable
{
    public const int MaxEntries = 200;
    private static readonly TimeSpan MinPlay = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };

    private readonly MediaSessionService _media;
    private readonly string _file;
    private readonly string _coverDir;
    private readonly object _lock = new();
    private readonly List<PlayHistoryEntry> _entries = new();
    private readonly System.Threading.Timer _tick;
    private readonly System.Threading.Timer _save;
    private volatile bool _disposed;
    private bool _loaded;
    private bool _ticking;

    // The play being measured.
    private string _key = "";
    private TimeSpan _played;
    private DateTime _lastSample;
    private bool _wasPlaying;
    private double _lastPos;
    private PlayHistoryEntry? _recorded;

    /// <summary>Raised (background thread) when the list changes.</summary>
    public event Action? Changed;

    public PlayHistory(MediaSessionService media, string dataDirectory, string iconsDirectory)
    {
        _media = media;
        _file = Path.Combine(MediaHttp.DataFolder(dataDirectory), "history.json");
        _coverDir = Path.Combine(iconsDirectory, "media", "history");
        _tick = new System.Threading.Timer(_ => Sample(), null, Timeout.Infinite, Timeout.Infinite);
        _save = new System.Threading.Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        _media.Changed += Sample;
        _ = Task.Run(Load);
    }

    public string CoverDirectory => _coverDir;

    /// <summary>Newest first.</summary>
    public List<PlayHistoryEntry> Snapshot()
    {
        lock (_lock) return _entries.ToList();
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _recorded = null;
        }
        ScheduleSave(0);
        Raise();
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _entries.RemoveAll(e => e.Id == id);
            if (_recorded?.Id == id) _recorded = null;
        }
        ScheduleSave(0);
        Raise();
    }

    /// <summary>Adds an entry directly (test builds use this to fill the list without playing music).</summary>
    internal void AddForTest(PlayHistoryEntry entry)
    {
        lock (_lock)
        {
            _entries.Insert(0, entry);
            _entries.Sort((a, b) => b.PlayedAtUtc.CompareTo(a.PlayedAtUtc));
            if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        }
        ScheduleSave(500);
        Raise();
    }

    // ---------- Measuring ----------

    private void Sample()
    {
        if (_disposed) return;
        try
        {
            SampleCore();
        }
        catch
        {
            // Never break the media service's event.
        }
    }

    private void SampleCore()
    {
        var cur = _media.Current;
        DateTime now = DateTime.UtcNow;
        PlayHistoryEntry? added = null;
        bool coverUpdated = false;
        bool playing;

        lock (_lock)
        {
            if (cur == null || cur.Title.Length == 0)
            {
                // Nothing to measure: stop counting but remember the track, so a quick pause/resume continues it.
                _wasPlaying = false;
                _lastSample = now;
                playing = false;
            }
            else
            {
                string key = cur.Id + "\u0001" + cur.Title + "\u0001" + cur.Artist;
                double pos = cur.PositionMs;
                if (key != _key)
                {
                    _key = key;
                    _played = TimeSpan.Zero;
                    _recorded = null;
                }
                else
                {
                    if (_wasPlaying)
                    {
                        var delta = now - _lastSample;
                        if (delta > TimeSpan.Zero) _played += delta < TimeSpan.FromSeconds(15) ? delta : TimeSpan.FromSeconds(15);
                    }
                    // Same track started again from the top (repeat one, or played again): a new play.
                    if (_recorded != null && pos < 15000 && pos + 20000 < _lastPos)
                    {
                        _played = TimeSpan.Zero;
                        _recorded = null;
                    }
                }
                _lastPos = pos;
                _lastSample = now;
                _wasPlaying = cur.IsPlaying;
                playing = cur.IsPlaying;

                var needed = cur.DurationMs > 0 && cur.DurationMs < MinPlay.TotalMilliseconds * 2
                    ? TimeSpan.FromMilliseconds(cur.DurationMs / 2)
                    : MinPlay;
                if (_recorded == null && _played >= needed && _loaded)
                {
                    added = new PlayHistoryEntry
                    {
                        Id = Guid.NewGuid().ToString("N")[..12],
                        Title = cur.Title,
                        Artist = cur.Artist,
                        Album = cur.Album,
                        App = cur.AppName,
                        IsSpotify = cur.IsSpotify,
                        Cover = CopyCover(cur.CoverFile),
                        PlayedAtUtc = now - _played,
                        DurationMs = cur.DurationMs
                    };
                    _recorded = added;
                    _entries.Insert(0, added);
                    if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
                }
                else if (_recorded != null && _recorded.Cover == null && cur.CoverFile != null)
                {
                    _recorded.Cover = CopyCover(cur.CoverFile);
                    coverUpdated = _recorded.Cover != null;
                }
            }

            // Tick only while something plays, so the 30 s mark is noticed without new events.
            if (playing != _ticking)
            {
                _ticking = playing;
                try { _tick.Change(playing ? 5000 : Timeout.Infinite, playing ? 5000 : Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }

        if (added != null || coverUpdated)
        {
            ScheduleSave(1500);
            Raise();
        }
    }

    private string? CopyCover(string? coverFile)
    {
        if (string.IsNullOrEmpty(coverFile)) return null;
        try
        {
            string name = Path.GetFileName(coverFile);
            string source = Path.Combine(_media.CoverDirectory, name);
            string dest = Path.Combine(_coverDir, name);
            if (!File.Exists(dest))
            {
                if (!File.Exists(source)) return null;
                Directory.CreateDirectory(_coverDir);
                File.Copy(source, dest, overwrite: true);
            }
            return name;
        }
        catch
        {
            return null;
        }
    }

    // ---------- Storage ----------

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                var list = JsonSerializer.Deserialize<List<PlayHistoryEntry>>(File.ReadAllBytes(_file), Json);
                if (list != null)
                {
                    lock (_lock)
                    {
                        // Anything recorded before the file was read goes first.
                        _entries.AddRange(list.Where(e => e != null && e.Title.Length > 0).Take(MaxEntries - _entries.Count));
                    }
                }
            }
        }
        catch
        {
            // A broken file: start a new list (it is overwritten on the next save).
        }
        finally
        {
            _loaded = true;
        }
        Raise();
    }

    private void ScheduleSave(int delayMs)
    {
        try { _save.Change(delayMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private void Save()
    {
        List<PlayHistoryEntry> copy;
        lock (_lock) copy = _entries.ToList();
        try
        {
            MediaHttp.WriteAtomic(_file, JsonSerializer.SerializeToUtf8Bytes(copy, Json));
        }
        catch
        {
            // Try again with the next change.
        }
        CleanupCovers(copy);
    }

    private void CleanupCovers(List<PlayHistoryEntry> entries)
    {
        try
        {
            if (!Directory.Exists(_coverDir)) return;
            var used = new HashSet<string>(entries.Where(e => e.Cover != null).Select(e => e.Cover!), StringComparer.OrdinalIgnoreCase);
            foreach (var file in new DirectoryInfo(_coverDir).GetFiles())
            {
                if (!used.Contains(file.Name) && file.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-1))
                {
                    try { file.Delete(); } catch { }
                }
            }
        }
        catch
        {
            // Not important.
        }
    }

    private void Raise()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _media.Changed -= Sample;
        _tick.Dispose();
        // Write pending changes now.
        try { _save.Dispose(); } catch { }
        if (_loaded) Save();
    }
}
