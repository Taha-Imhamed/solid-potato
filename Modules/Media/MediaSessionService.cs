using System.IO;
using System.Security.Cryptography;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using GsmtcStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>One media session as the page and the phone see it. Immutable; position is extrapolated on read.</summary>
public sealed record MediaSessionSnapshot
{
    public string Id { get; init; } = "";
    public string App { get; init; } = "";
    public string AppName { get; init; } = "";
    public bool IsSpotify { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    /// <summary>File name under IconsDirectory\media, or null.</summary>
    public string? CoverFile { get; init; }
    /// <summary>playing, paused, stopped, changing, opened or closed.</summary>
    public string Status { get; init; } = "closed";
    public double DurationMs { get; init; }
    public double BasePositionMs { get; init; }
    public DateTime BaseTimeUtc { get; init; }
    public double Rate { get; init; } = 1;
    public bool CanPlayPause { get; init; }
    public bool CanNext { get; init; }
    public bool CanPrev { get; init; }
    public bool CanShuffle { get; init; }
    public bool CanRepeat { get; init; }
    public bool CanSeek { get; init; }
    public bool Shuffle { get; init; }
    /// <summary>none, track or list.</summary>
    public string Repeat { get; init; } = "none";

    public bool IsPlaying => Status == "playing";

    public double PositionMs
    {
        get
        {
            double pos = BasePositionMs;
            if (IsPlaying) pos += (DateTime.UtcNow - BaseTimeUtc).TotalMilliseconds * (Rate > 0 ? Rate : 1);
            if (DurationMs > 0) pos = Math.Min(pos, DurationMs);
            return Math.Max(0, pos);
        }
    }
}

/// <summary>
/// Reads "now playing" from Windows (GlobalSystemMediaTransportControlsSessionManager): Spotify,
/// browsers, media players. Event driven, no polling. Shared by the Media and Remote modules.
/// </summary>
public sealed class MediaSessionService : IDisposable
{
    /// <summary>The running instance (set by the Media module), or null.</summary>
    public static MediaSessionService? Instance { get; private set; }

    private const int MaxCoverBytes = 8 * 1024 * 1024;
    private const int KeepCovers = 60;

    private readonly string _coverDir;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<Tracked> _tracked = new();
    private readonly System.Threading.Timer _debounce;
    private GsmtcManager? _manager;
    private IReadOnlyList<MediaSessionSnapshot> _sessions = Array.Empty<MediaSessionSnapshot>();
    private string? _currentId;
    private string _preferredId = "";
    private volatile bool _disposed;
    private int _coversSaved;

    /// <summary>Raised (debounced, background thread) when any session changes.</summary>
    public event Action? Changed;

    public bool Available { get; private set; }
    public bool Ready { get; private set; }
    public string? Error { get; private set; }

    private sealed class Tracked
    {
        public required GsmtcSession Session;
        public required string Id;
        public required string App;
        public string AppName = "";
        public TypedEventHandler<GsmtcSession, MediaPropertiesChangedEventArgs>? OnMedia;
        public TypedEventHandler<GsmtcSession, PlaybackInfoChangedEventArgs>? OnPlayback;
        public TypedEventHandler<GsmtcSession, TimelinePropertiesChangedEventArgs>? OnTimeline;
        public MediaSessionSnapshot State = new();
        public string MediaKey = "";
        public int MediaVersion;
    }

    private MediaSessionService(string iconsDirectory)
    {
        _coverDir = Path.Combine(iconsDirectory, "media");
        _debounce = new System.Threading.Timer(_ => RaiseChanged(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public static MediaSessionService Start(string iconsDirectory, string preferredId)
    {
        var service = new MediaSessionService(iconsDirectory) { _preferredId = preferredId ?? "" };
        Instance = service;
        _ = Task.Run(service.InitAsync);
        _ = Task.Run(service.CleanupCovers);
        return service;
    }

    /// <summary>The session the user pinned ("" = automatic, prefer Spotify).</summary>
    public string PreferredId
    {
        get => _preferredId;
        set
        {
            _preferredId = value ?? "";
            Publish();
        }
    }

    public IReadOnlyList<MediaSessionSnapshot> Sessions => _sessions;

    /// <summary>The session to show: pinned, else Spotify, else whatever Windows considers current.</summary>
    public MediaSessionSnapshot? Current
    {
        get
        {
            var sessions = _sessions;
            string? id = _currentId;
            return sessions.FirstOrDefault(s => s.Id == id);
        }
    }

    /// <summary>Path of a cover file, or null. Only names this service created are accepted.</summary>
    public string CoverDirectory => _coverDir;

    // ---------- Setup ----------

    private async Task InitAsync()
    {
        try
        {
            var manager = await GsmtcManager.RequestAsync();
            if (_disposed) return;
            _manager = manager;
            manager.SessionsChanged += OnSessionsChanged;
            manager.CurrentSessionChanged += OnCurrentSessionChanged;
            Available = true;
            await SyncSessionsAsync();
        }
        catch (Exception ex)
        {
            Available = false;
            Error = ex.Message;
        }
        finally
        {
            Ready = true;
            Publish();
        }
    }

    private void OnSessionsChanged(GsmtcManager sender, SessionsChangedEventArgs args) => _ = Task.Run(SyncSessionsAsync);

    private void OnCurrentSessionChanged(GsmtcManager sender, CurrentSessionChangedEventArgs args) => Publish();

    private async Task SyncSessionsAsync()
    {
        if (_disposed || _manager == null) return;
        await _gate.WaitAsync();
        var added = new List<Tracked>();
        try
        {
            IReadOnlyList<GsmtcSession> sessions;
            try { sessions = _manager.GetSessions(); }
            catch { return; }

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var next = new List<Tracked>();
            lock (_lock)
            {
                foreach (var session in sessions)
                {
                    string app = SafeAumid(session);
                    counts.TryGetValue(app, out int n);
                    counts[app] = n + 1;
                    string id = n == 0 ? app : app + "#" + n;

                    var existing = _tracked.FirstOrDefault(t => ReferenceEquals(t.Session, session) && !next.Contains(t));
                    if (existing != null)
                    {
                        next.Add(existing);
                        continue;
                    }
                    var tracked = new Tracked { Session = session, Id = id, App = app };
                    next.Add(tracked);
                    added.Add(tracked);
                }

                foreach (var old in _tracked.Where(t => !next.Contains(t))) Unsubscribe(old);
                _tracked.Clear();
                _tracked.AddRange(next);
            }

            foreach (var t in added)
            {
                t.AppName = AppNames.Friendly(t.App);
                t.State = t.State with { Id = t.Id, App = t.App, AppName = t.AppName, IsSpotify = AppNames.IsSpotify(t.App) };
                Subscribe(t);
                ReadPlayback(t);
                ReadTimeline(t);
            }
        }
        finally
        {
            _gate.Release();
        }

        Publish();
        foreach (var t in added) _ = Task.Run(() => RefreshMediaAsync(t, coverRetry: true));
    }

    private static string SafeAumid(GsmtcSession session)
    {
        try { return session.SourceAppUserModelId ?? ""; }
        catch { return ""; }
    }

    private void Subscribe(Tracked t)
    {
        t.OnMedia = (s, e) => _ = Task.Run(() => RefreshMediaAsync(t, coverRetry: true));
        t.OnPlayback = (s, e) => _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try { ReadPlayback(t); } finally { _gate.Release(); }
            Publish();
        });
        t.OnTimeline = (s, e) => _ = Task.Run(async () =>
        {
            await _gate.WaitAsync();
            try { ReadTimeline(t); } finally { _gate.Release(); }
            Publish();
        });
        try
        {
            t.Session.MediaPropertiesChanged += t.OnMedia;
            t.Session.PlaybackInfoChanged += t.OnPlayback;
            t.Session.TimelinePropertiesChanged += t.OnTimeline;
        }
        catch
        {
            // Session closed while subscribing; the next SessionsChanged cleans it up.
        }
    }

    private static void Unsubscribe(Tracked t)
    {
        try
        {
            if (t.OnMedia != null) t.Session.MediaPropertiesChanged -= t.OnMedia;
            if (t.OnPlayback != null) t.Session.PlaybackInfoChanged -= t.OnPlayback;
            if (t.OnTimeline != null) t.Session.TimelinePropertiesChanged -= t.OnTimeline;
        }
        catch
        {
            // Already gone.
        }
    }

    // ---------- Reading session state (callers hold _gate) ----------

    private void ReadPlayback(Tracked t)
    {
        try
        {
            var info = t.Session.GetPlaybackInfo();
            var controls = info.Controls;
            string status = info.PlaybackStatus switch
            {
                GsmtcStatus.Playing => "playing",
                GsmtcStatus.Paused => "paused",
                GsmtcStatus.Stopped => "stopped",
                GsmtcStatus.Changing => "changing",
                GsmtcStatus.Opened => "opened",
                _ => "closed"
            };
            string repeat = info.AutoRepeatMode switch
            {
                MediaPlaybackAutoRepeatMode.Track => "track",
                MediaPlaybackAutoRepeatMode.List => "list",
                _ => "none"
            };
            lock (_lock)
            {
                var old = t.State;
                // Re-base the clock so a pause freezes the position where it was.
                t.State = old with
                {
                    BasePositionMs = old.PositionMs,
                    BaseTimeUtc = DateTime.UtcNow,
                    Status = status,
                    Rate = info.PlaybackRate is double r && r > 0 ? r : 1,
                    CanPlayPause = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
                    CanNext = controls.IsNextEnabled,
                    CanPrev = controls.IsPreviousEnabled,
                    CanShuffle = controls.IsShuffleEnabled,
                    CanRepeat = controls.IsRepeatEnabled,
                    CanSeek = controls.IsPlaybackPositionEnabled,
                    Shuffle = info.IsShuffleActive ?? false,
                    Repeat = repeat
                };
            }
        }
        catch
        {
            // Session closed in the meantime.
        }
    }

    private void ReadTimeline(Tracked t)
    {
        try
        {
            var timeline = t.Session.GetTimelineProperties();
            double duration = Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalMilliseconds);
            double position = Math.Max(0, (timeline.Position - timeline.StartTime).TotalMilliseconds);
            lock (_lock)
            {
                var old = t.State;
                DateTime updated = timeline.LastUpdatedTime.UtcDateTime;
                if (old.IsPlaying && updated.Year > 2000 && updated <= DateTime.UtcNow)
                {
                    position += (DateTime.UtcNow - updated).TotalMilliseconds * (old.Rate > 0 ? old.Rate : 1);
                }
                if (duration > 0) position = Math.Min(position, duration);
                t.State = old with { DurationMs = duration, BasePositionMs = position, BaseTimeUtc = DateTime.UtcNow };
            }
        }
        catch
        {
            // Session closed in the meantime.
        }
    }

    private async Task RefreshMediaAsync(Tracked t, bool coverRetry)
    {
        if (_disposed) return;
        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
        try
        {
            props = await t.Session.TryGetMediaPropertiesAsync();
        }
        catch
        {
            return;
        }
        if (props == null) return;

        string title = props.Title ?? "";
        string artist = string.IsNullOrEmpty(props.Artist) ? props.AlbumArtist ?? "" : props.Artist;
        string album = props.AlbumTitle ?? "";
        string key = title + "\u0001" + artist + "\u0001" + album;
        string? cover = await SaveThumbnailAsync(props.Thumbnail);

        int version;
        lock (_lock)
        {
            bool trackChanged = key != t.MediaKey;
            t.MediaKey = key;
            version = ++t.MediaVersion;
            t.State = t.State with
            {
                Title = title,
                Artist = artist,
                Album = album,
                // Keep the old cover only while the track is the same (apps send the art a moment later).
                CoverFile = cover ?? (trackChanged ? null : t.State.CoverFile)
            };
        }
        Publish();

        // Spotify and browsers often update the title before the artwork: look again shortly.
        if (coverRetry)
        {
            await Task.Delay(1500);
            if (_disposed) return;
            lock (_lock)
            {
                if (version != t.MediaVersion) return;
            }
            await RefreshMediaAsync(t, coverRetry: false);
        }
    }

    private async Task<string?> SaveThumbnailAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail == null) return null;
        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > MaxCoverBytes) return null;
            using var input = stream.AsStreamForRead();
            using var memory = new MemoryStream();
            await input.CopyToAsync(memory);
            byte[] data = memory.ToArray();
            if (data.Length < 32) return null;

            string ext = data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 ? ".png" : ".jpg";
            string file = "cover-" + Convert.ToHexString(SHA256.HashData(data))[..20].ToLowerInvariant() + ext;
            string path = Path.Combine(_coverDir, file);
            Directory.CreateDirectory(_coverDir);
            if (!File.Exists(path))
            {
                string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                await File.WriteAllBytesAsync(temp, data);
                try { File.Move(temp, path, overwrite: true); }
                catch { try { File.Delete(temp); } catch { } }
                if (Interlocked.Increment(ref _coversSaved) % 20 == 0) _ = Task.Run(CleanupCovers);
            }
            else
            {
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
            }
            return file;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Keeps the newest covers only.</summary>
    private void CleanupCovers()
    {
        try
        {
            if (!Directory.Exists(_coverDir)) return;
            var files = new DirectoryInfo(_coverDir).GetFiles("cover-*")
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            string? current = Current?.CoverFile;
            foreach (var file in files.Skip(KeepCovers))
            {
                if (file.Name == current) continue;
                try { file.Delete(); } catch { }
            }
            foreach (var temp in new DirectoryInfo(_coverDir).GetFiles("*.tmp"))
            {
                if (temp.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-5)) { try { temp.Delete(); } catch { } }
            }
        }
        catch
        {
            // Not important.
        }
    }

    // ---------- Publishing ----------

    private void Publish()
    {
        if (_disposed) return;
        string? systemCurrent = null;
        try
        {
            var session = _manager?.GetCurrentSession();
            if (session != null)
            {
                lock (_lock) systemCurrent = _tracked.FirstOrDefault(t => ReferenceEquals(t.Session, session))?.Id;
                systemCurrent ??= SafeAumid(session);
            }
        }
        catch
        {
            // Ignore.
        }

        List<MediaSessionSnapshot> list;
        lock (_lock) list = _tracked.Select(t => t.State).ToList();

        string? currentId = PickCurrent(list, systemCurrent, _preferredId);
        _sessions = list;
        _currentId = currentId;
        try { _debounce.Change(120, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private static string? PickCurrent(List<MediaSessionSnapshot> list, string? systemCurrent, string preferred)
    {
        if (list.Count == 0) return null;
        if (preferred.Length > 0)
        {
            var pinned = list.FirstOrDefault(s => s.Id == preferred) ?? list.FirstOrDefault(s => s.App == preferred);
            if (pinned != null) return pinned.Id;
        }
        var spotifyPlaying = list.FirstOrDefault(s => s.IsSpotify && s.IsPlaying);
        if (spotifyPlaying != null) return spotifyPlaying.Id;
        var sys = list.FirstOrDefault(s => s.Id == systemCurrent || s.App == systemCurrent);
        if (sys != null && sys.IsPlaying) return sys.Id;
        var playing = list.FirstOrDefault(s => s.IsPlaying);
        if (playing != null) return playing.Id;
        var spotify = list.FirstOrDefault(s => s.IsSpotify && s.Title.Length > 0);
        if (spotify != null) return spotify.Id;
        return (sys ?? list.FirstOrDefault(s => s.Title.Length > 0) ?? list[0]).Id;
    }

    private void RaiseChanged()
    {
        if (_disposed) return;
        try { Changed?.Invoke(); }
        catch { /* Listeners must not break the service. */ }
    }

    // ---------- Commands ----------

    /// <summary>
    /// playpause, play, pause, next, prev, shuffle (toggle), repeat (cycle none, list, track).
    /// Returns null or an error message.
    /// </summary>
    public async Task<string?> ControlAsync(string command, string? sessionId = null)
    {
        Tracked? t = Find(sessionId);
        if (t == null) return Available ? "Nothing is playing." : "Media controls are not available.";
        var state = t.State;
        try
        {
            bool ok = command switch
            {
                "playpause" => await t.Session.TryTogglePlayPauseAsync(),
                "play" => await t.Session.TryPlayAsync(),
                "pause" => await t.Session.TryPauseAsync(),
                "next" => await t.Session.TrySkipNextAsync(),
                "prev" => await t.Session.TrySkipPreviousAsync(),
                "stop" => await t.Session.TryStopAsync(),
                "shuffle" => state.CanShuffle && await t.Session.TryChangeShuffleActiveAsync(!state.Shuffle),
                "repeat" => state.CanRepeat && await t.Session.TryChangeAutoRepeatModeAsync(state.Repeat switch
                {
                    "none" => MediaPlaybackAutoRepeatMode.List,
                    "list" => MediaPlaybackAutoRepeatMode.Track,
                    _ => MediaPlaybackAutoRepeatMode.None
                }),
                _ => throw new ArgumentException($"Unknown media command '{command}'.")
            };
            return ok ? null : $"{t.AppName} did not accept that command.";
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<string?> SeekAsync(double positionMs, string? sessionId = null)
    {
        Tracked? t = Find(sessionId);
        if (t == null) return "Nothing is playing.";
        if (!t.State.CanSeek) return $"{t.AppName} does not support seeking.";
        try
        {
            var timeline = t.Session.GetTimelineProperties();
            long ticks = (timeline.StartTime + TimeSpan.FromMilliseconds(Math.Max(0, positionMs))).Ticks;
            bool ok = await t.Session.TryChangePlaybackPositionAsync(ticks);
            if (ok)
            {
                lock (_lock) t.State = t.State with { BasePositionMs = positionMs, BaseTimeUtc = DateTime.UtcNow };
                Publish();
            }
            return ok ? null : $"{t.AppName} did not accept the new position.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private Tracked? Find(string? sessionId)
    {
        string? id = string.IsNullOrEmpty(sessionId) ? _currentId : sessionId;
        lock (_lock) return _tracked.FirstOrDefault(t => t.Id == id);
    }

    // ---------- Payloads ----------

    /// <summary>A session as a JSON-ready object. <paramref name="coverUrl"/> turns a cover file name into a URL.</summary>
    public static object ToPayload(MediaSessionSnapshot s, Func<string, string> coverUrl) => new
    {
        id = s.Id,
        app = s.App,
        appName = s.AppName,
        isSpotify = s.IsSpotify,
        title = s.Title,
        artist = s.Artist,
        album = s.Album,
        cover = s.CoverFile == null ? null : coverUrl(s.CoverFile),
        status = s.Status,
        playing = s.IsPlaying,
        positionMs = Math.Round(s.PositionMs),
        durationMs = Math.Round(s.DurationMs),
        rate = s.Rate,
        canPlayPause = s.CanPlayPause,
        canNext = s.CanNext,
        canPrev = s.CanPrev,
        canShuffle = s.CanShuffle,
        canRepeat = s.CanRepeat,
        canSeek = s.CanSeek,
        shuffle = s.Shuffle,
        repeat = s.Repeat
    };

    public void Dispose()
    {
        _disposed = true;
        if (Instance == this) Instance = null;
        try { _debounce.Dispose(); } catch { }
        try
        {
            if (_manager != null)
            {
                _manager.SessionsChanged -= OnSessionsChanged;
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            }
        }
        catch
        {
            // Ignore.
        }
        lock (_lock)
        {
            foreach (var t in _tracked) Unsubscribe(t);
            _tracked.Clear();
        }
    }
}

/// <summary>Friendly names for media apps (AUMIDs such as "Spotify.exe" or "308046B0AF4A39CB").</summary>
internal static class AppNames
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Match, string Name)[] Known =
    {
        ("spotify", "Spotify"),
        ("msedge", "Microsoft Edge"),
        ("chrome", "Google Chrome"),
        ("firefox", "Firefox"),
        ("308046B0AF4A39CB", "Firefox"),
        ("brave", "Brave"),
        ("opera", "Opera"),
        ("vivaldi", "Vivaldi"),
        ("vlc", "VLC"),
        ("zunemusic", "Media Player"),
        ("zunevideo", "Movies & TV"),
        ("applemusic", "Apple Music"),
        ("itunes", "iTunes"),
        ("discord", "Discord"),
        ("tidal", "TIDAL"),
        ("deezer", "Deezer"),
        ("amazonmusic", "Amazon Music"),
        ("foobar", "foobar2000"),
        ("musicbee", "MusicBee"),
        ("aimp", "AIMP"),
        ("youtube", "YouTube Music")
    };

    public static bool IsSpotify(string aumid) => aumid.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    public static string Friendly(string aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return "Media";
        return Cache.GetOrAdd(aumid, Resolve);
    }

    private static string Resolve(string aumid)
    {
        foreach (var (match, known) in Known)
        {
            if (aumid.Contains(match, StringComparison.OrdinalIgnoreCase)) return known;
        }
        try
        {
            string? display = Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(aumid)?.DisplayInfo?.DisplayName;
            if (!string.IsNullOrWhiteSpace(display)) return display;
        }
        catch
        {
            // Not a packaged app.
        }

        string name = aumid;
        int bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        int underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = name.Split('\\', '/').Last();
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length == 0 ? "Media" : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
