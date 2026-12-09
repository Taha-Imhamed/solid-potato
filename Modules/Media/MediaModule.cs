using System.Net.Http;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>
/// Now playing (Spotify, browsers, players) through the Windows media session manager, with
/// controls, a sidebar widget and the default output volume. Also lyrics (LRCLIB), a recently played
/// history and Spotify Web API features (playlists, search, queue, likes, devices).
/// Page side: wwwroot/modules/media.js.
/// </summary>
public sealed class MediaModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private Settings _settings = new();
    private MediaSessionService? _media;
    private MasterVolume? _volume;
    private System.Threading.Timer? _volumeThrottle;
    private int _volumePending;
    private LyricsService? _lyrics;
    private PlayHistory? _history;
    private SpotifyService? _spotify;
    private System.Threading.Timer? _historyThrottle;

    public string Id => "media";

    private sealed class Settings
    {
        /// <summary>Pinned session id ("" = automatic, prefer Spotify).</summary>
        public string PreferredSession { get; set; } = "";
        /// <summary>Show the current lyric line in the sidebar widget.</summary>
        public bool LyricsInSidebar { get; set; } = true;
        /// <summary>Client ID of the user's own Spotify app (not a secret; the refresh token is stored separately with DPAPI).</summary>
        public string SpotifyClientId { get; set; } = "";
        /// <summary>Spotify Connect device to play on ("" = the active one).</summary>
        public string SpotifyDeviceId { get; set; } = "";
    }

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<Settings>();

        _media = MediaSessionService.Start(context.IconsDirectory, _settings.PreferredSession);
        _media.Changed += PostState;

        _volume = MasterVolume.Start();
        _volumeThrottle = new System.Threading.Timer(_ => FlushVolume(), null, Timeout.Infinite, Timeout.Infinite);
        _volume.Changed += OnVolumeChanged;

        _lyrics = new LyricsService(context.DataDirectory);

        _history = new PlayHistory(_media, context.DataDirectory, context.IconsDirectory);
        _historyThrottle = new System.Threading.Timer(_ => PostHistory(), null, Timeout.Infinite, Timeout.Infinite);
        _history.Changed += OnHistoryChanged;

        _spotify = new SpotifyService(context.DataDirectory);
        _spotify.StateChanged += PostSpotify;
        string clientId = _settings.SpotifyClientId;
        _ = Task.Run(() => _spotify.InitAsync(clientId));

        context.RegisterAction("media.spotify", RunSpotifyAction);

        context.RegisterAction("media.session", target =>
        {
            if (target is not ("shuffle" or "repeat")) return $"Unknown media command '{target}'.";
            var media = _media;
            if (media == null) return "Media controls are not available.";
            _ = Task.Run(async () =>
            {
                string? error = await media.ControlAsync(target);
                if (error != null) _ctx.Toast(error, "error");
            });
            return null;
        });
    }

    /// <summary>
    /// media.spotify targets: open, like (toggle Liked Songs for the current track), playlist:&lt;id|uri|link&gt;,
    /// play:&lt;spotify uri&gt; (album, artist, playlist or track).
    /// </summary>
    private string? RunSpotifyAction(string target)
    {
        target = (target ?? "").Trim();
        if (string.Equals(target, "open", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(() =>
            {
                string? error = UserLauncher.Open("spotify:");
                if (error != null) Report("Could not open Spotify: " + error, true);
            });
            return null;
        }

        var spotify = _spotify;
        if (spotify == null) return "Spotify is not available.";
        if (!spotify.Connected) return "Connect Spotify first (Media > Spotify).";

        if (string.Equals(target, "like", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var (error, liked, name) = await spotify.LikeCurrentAsync(null);
                if (error != null) Report(error, true);
                else Report(liked ? $"Added \"{name}\" to Liked Songs." : $"Removed \"{name}\" from Liked Songs.", false);
                PostSpotifyNowSoon(0);
            });
            return null;
        }

        string? contextUri = null;
        string? trackUri = null;
        if (target.StartsWith("playlist:", StringComparison.OrdinalIgnoreCase))
        {
            string id = SpotifyService.IdOf(target["playlist:".Length..], "playlist");
            if (id.Length == 0) return "No playlist given.";
            contextUri = "spotify:playlist:" + id;
        }
        else if (target.StartsWith("play:", StringComparison.OrdinalIgnoreCase))
        {
            string uri = target["play:".Length..].Trim();
            if (!uri.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase)) return "Expected a spotify: URI.";
            if (uri.StartsWith("spotify:track:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("spotify:episode:", StringComparison.OrdinalIgnoreCase)) trackUri = uri;
            else contextUri = uri;
        }
        else
        {
            return $"Unknown Spotify command '{target}'.";
        }

        string device = _settings.SpotifyDeviceId;
        _ = Task.Run(async () =>
        {
            string? error = await spotify.PlayAsync(contextUri, trackUri != null ? new[] { trackUri } : null, null, device);
            if (error != null) Report(error, true);
        });
        return null;
    }

    /// <summary>Toast in the dashboard; a tray balloon when the dashboard is hidden (macro keys).</summary>
    private void Report(string message, bool error)
    {
        _ctx.Toast(message, error ? "error" : "success");
        _ctx.OnUi(() =>
        {
            if (!_ctx.MainWindow.IsVisible) _ctx.Notify("Spotify", message);
        });
    }

    public void Handle(string type, JsonElement payload)
    {
        var media = _media;
        switch (type)
        {
            case "get":
                PostState();
                PostVolume();
                PostSettings();
                break;
            case "control":
            {
                string command = ModuleContext.GetString(payload, "cmd");
                string id = ModuleContext.GetString(payload, "id");
                if (media == null) return;
                _ = Task.Run(async () =>
                {
                    string? error = await media.ControlAsync(command, id.Length > 0 ? id : null);
                    if (error != null) _ctx.Toast(error, "error");
                });
                break;
            }
            case "seek":
            {
                double ms = ModuleContext.GetDouble(payload, "ms");
                string id = ModuleContext.GetString(payload, "id");
                if (media == null) return;
                _ = Task.Run(async () =>
                {
                    string? error = await media.SeekAsync(ms, id.Length > 0 ? id : null);
                    if (error != null) _ctx.Toast(error, "error");
                });
                break;
            }
            case "select":
                _settings.PreferredSession = ModuleContext.GetString(payload, "id");
                _ctx.SaveSettings(_settings);
                if (media != null) media.PreferredId = _settings.PreferredSession;
                break;
            case "volume":
            {
                int volume = ModuleContext.GetInt(payload, "volume", -1);
                if (volume >= 0) _ = _volume?.SetVolumeAsync(volume);
                break;
            }
            case "mute":
                _ = _volume?.SetMuteAsync(ModuleContext.GetBool(payload, "mute"));
                break;
            case "settings":
                if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("lyricsInSidebar", out var lis))
                    _settings.LyricsInSidebar = lis.ValueKind == JsonValueKind.True;
                _ctx.SaveSettings(_settings);
                PostSettings();
                break;

            // ----- Lyrics -----
            case "lyrics":
                RequestLyrics(payload);
                break;

            // ----- Recently played -----
            case "history":
                PostHistory();
                break;
            case "historyClear":
                _history?.Clear();
                break;
            case "historyRemove":
                _history?.Remove(ModuleContext.GetString(payload, "id"));
                break;
            case "historyOpen":
            {
                string query = (ModuleContext.GetString(payload, "title") + " " + ModuleContext.GetString(payload, "artist")).Trim();
                if (query.Length == 0) return;
                _ = Task.Run(() =>
                {
                    string? error = UserLauncher.Open("spotify:search:" + Uri.EscapeDataString(query));
                    if (error != null) _ctx.Toast("Could not open Spotify: " + error, "error");
                });
                break;
            }
            case "historyPlay":
                PlayFromSearch(ModuleContext.GetString(payload, "title"), ModuleContext.GetString(payload, "artist"));
                break;

            // ----- Spotify -----
            default:
                if (type.StartsWith("spotify", StringComparison.Ordinal)) HandleSpotify(type, payload);
                else if (type.StartsWith("debug", StringComparison.Ordinal) && ModuleHost.IsTestInstance) HandleDebug(type, payload);
                break;
        }
    }

    // ---------- Lyrics ----------

    private void RequestLyrics(JsonElement payload)
    {
        var lyrics = _lyrics;
        if (lyrics == null) return;
        string title = ModuleContext.GetString(payload, "title").Trim();
        string artist = ModuleContext.GetString(payload, "artist").Trim();
        string album = ModuleContext.GetString(payload, "album").Trim();
        double durationMs = ModuleContext.GetDouble(payload, "durationMs");
        bool refresh = ModuleContext.GetBool(payload, "refresh");
        string key = ModuleContext.GetString(payload, "key");
        if (title.Length == 0) return;

        _ = Task.Run(async () =>
        {
            var result = await lyrics.GetAsync(title, artist, album, durationMs, refresh);
            _ctx.Post("media.lyrics", new
            {
                key,
                status = result.Status,
                lines = result.Lines.Select(l => new { t = l.T, text = l.Text }),
                plain = result.Plain,
                trackName = result.TrackName,
                artistName = result.ArtistName,
                albumName = result.AlbumName,
                error = result.Error,
                fromCache = result.FromCache
            });
        });
    }

    // ---------- History ----------

    private void OnHistoryChanged()
    {
        try { _historyThrottle?.Change(300, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private void PostHistory()
    {
        var history = _history;
        if (history == null) return;
        string baseUrl = "https://" + IconService.HostName + "/media/history/";
        _ctx.Post("media.history", new
        {
            max = PlayHistory.MaxEntries,
            items = history.Snapshot().Select(e => new
            {
                id = e.Id,
                title = e.Title,
                artist = e.Artist,
                album = e.Album,
                app = e.App,
                isSpotify = e.IsSpotify,
                cover = e.Cover == null ? null : baseUrl + Uri.EscapeDataString(e.Cover),
                playedAt = DateTime.SpecifyKind(e.PlayedAtUtc, DateTimeKind.Utc).ToString("o"),
                durationMs = Math.Round(e.DurationMs)
            })
        });
    }

    /// <summary>Searches Spotify for a title and artist and plays the best track.</summary>
    private void PlayFromSearch(string title, string artist)
    {
        var spotify = _spotify;
        if (spotify == null || !spotify.Connected)
        {
            _ctx.Toast("Connect Spotify first.", "error");
            return;
        }
        string device = _settings.SpotifyDeviceId;
        _ = Task.Run(async () =>
        {
            string q = artist.Length > 0 ? $"track:{title} artist:{artist}" : title;
            var r = await spotify.CallAsync(HttpMethod.Get, "/search?type=track&limit=1&q=" + Uri.EscapeDataString(q));
            if (!r.Ok) { _ctx.Toast(r.Error ?? "Search failed.", "error"); return; }
            string? uri = null;
            if (r.Data is { } d && d.TryGetProperty("tracks", out var tracks) && tracks.TryGetProperty("items", out var items)
                && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0 && items[0].TryGetProperty("uri", out var u))
                uri = u.GetString();
            if (uri == null) { _ctx.Toast($"\"{title}\" was not found on Spotify.", "error"); return; }
            string? error = await spotify.PlayAsync(null, new[] { uri }, null, device);
            _ctx.Toast(error ?? $"Playing \"{title}\" on Spotify.", error == null ? "success" : "error");
        });
    }

    // ---------- Spotify ----------

    private void HandleSpotify(string type, JsonElement payload)
    {
        var spotify = _spotify;
        if (spotify == null) return;
        string device = _settings.SpotifyDeviceId;

        switch (type)
        {
            case "spotifyGet":
                PostSpotify();
                break;
            case "spotifyConnect":
            {
                string clientId = ModuleContext.GetString(payload, "clientId").Trim();
                if (SpotifyAuth.LooksLikeClientId(clientId) && clientId != _settings.SpotifyClientId)
                {
                    _settings.SpotifyClientId = clientId;
                    _ctx.SaveSettings(_settings);
                }
                _ = Task.Run(async () =>
                {
                    string? error = await spotify.ConnectAsync(clientId);
                    if (error != null) _ctx.Toast(error, "error");
                    else if (spotify.Connected) _ctx.Toast("Spotify connected.", "success");
                    PostSpotify();
                });
                break;
            }
            case "spotifyCancel":
                spotify.CancelSignIn();
                break;
            case "spotifyOpenAuth":
                if (spotify.AuthUrl is { } url && spotify.Status == "connecting") OpenUrl(url);
                break;
            case "spotifyOpenDashboard":
                OpenUrl("https://developer.spotify.com/dashboard");
                break;
            case "spotifyOpenApp":
                OpenUrl("spotify:");
                break;
            case "spotifyDisconnect":
                spotify.Disconnect();
                _ctx.Toast("Spotify disconnected. The saved sign-in was deleted.", "info");
                break;
            case "spotifyCopy":
            {
                string text = ModuleContext.GetString(payload, "text");
                if (text.Length == 0 || text.Length > 500) return;
                try
                {
                    System.Windows.Clipboard.SetText(text);
                    _ctx.Toast("Copied to the clipboard.", "success");
                }
                catch (Exception ex)
                {
                    _ctx.Toast("Could not copy: " + ex.Message, "error");
                }
                break;
            }
            case "spotifyDevice":
                _settings.SpotifyDeviceId = ModuleContext.GetString(payload, "deviceId");
                _ctx.SaveSettings(_settings);
                PostSettings();
                break;

            case "spotifyPlaylists":
                Fetch(spotify.PlaylistsAsync);
                break;
            case "spotifyPlaylist":
            {
                string id = ModuleContext.GetString(payload, "id");
                int offset = ModuleContext.GetInt(payload, "offset");
                if (id.Length > 0) Fetch(() => spotify.PlaylistItemsAsync(id, offset));
                break;
            }
            case "spotifySearch":
            {
                string q = ModuleContext.GetString(payload, "q");
                Fetch(() => spotify.SearchAsync(q));
                break;
            }
            case "spotifyQueue":
                Fetch(spotify.QueueAsync);
                break;
            case "spotifyDevices":
                Fetch(spotify.DevicesAsync);
                break;
            case "spotifyRecent":
                Fetch(spotify.RecentAsync);
                break;
            case "spotifyNow":
                Fetch(spotify.NowAsync);
                break;

            case "spotifyPlay":
            {
                string contextUri = ModuleContext.GetString(payload, "contextUri");
                string uri = ModuleContext.GetString(payload, "uri");
                string offsetUri = ModuleContext.GetString(payload, "offsetUri");
                string label = ModuleContext.GetString(payload, "label");
                if (contextUri.Length == 0 && uri.Length == 0) return;
                _ = Task.Run(async () =>
                {
                    string? error = await spotify.PlayAsync(
                        contextUri.Length > 0 ? contextUri : null,
                        contextUri.Length == 0 ? new[] { uri } : null,
                        offsetUri.Length > 0 ? offsetUri : null,
                        device.Length > 0 ? device : null);
                    _ctx.Toast(error ?? (label.Length > 0 ? $"Playing {label}." : "Playing."), error == null ? "success" : "error");
                    if (error == null) PostSpotifyNowSoon(1200);
                    else PostSpotify();
                });
                break;
            }
            case "spotifyEnqueue":
            {
                string uri = ModuleContext.GetString(payload, "uri");
                string label = ModuleContext.GetString(payload, "label");
                if (uri.Length == 0) return;
                _ = Task.Run(async () =>
                {
                    string? error = await spotify.EnqueueAsync(uri, device.Length > 0 ? device : null);
                    _ctx.Toast(error ?? (label.Length > 0 ? $"Added {label} to the queue." : "Added to the queue."), error == null ? "success" : "error");
                    if (error == null) { await Task.Delay(600); Fetch(spotify.QueueAsync); }
                    else PostSpotify();
                });
                break;
            }
            case "spotifyTransfer":
            {
                string deviceId = ModuleContext.GetString(payload, "deviceId");
                string name = ModuleContext.GetString(payload, "name");
                if (deviceId.Length == 0) return;
                _settings.SpotifyDeviceId = deviceId;
                _ctx.SaveSettings(_settings);
                PostSettings();
                _ = Task.Run(async () =>
                {
                    string? error = await spotify.TransferAsync(deviceId);
                    _ctx.Toast(error ?? $"Playback moved to {name}.", error == null ? "success" : "error");
                    await Task.Delay(800);
                    Fetch(spotify.DevicesAsync);
                });
                break;
            }
            case "spotifyLike":
            {
                string uri = ModuleContext.GetString(payload, "uri");
                bool like = ModuleContext.GetBool(payload, "like");
                _ = Task.Run(async () =>
                {
                    string? error;
                    if (uri.Length > 0) error = await spotify.SetSavedAsync(uri, like);
                    else (error, like, _) = await spotify.LikeCurrentAsync(like);
                    _ctx.Toast(error ?? (like ? "Added to Liked Songs." : "Removed from Liked Songs."), error == null ? "success" : "error");
                    _ctx.Post("media.spotifyLiked", new { uri, liked = error == null ? like : !like, error });
                });
                break;
            }
        }
    }

    private void Fetch(Func<Task<object>> call)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                _ctx.Post("media.spotifyData", await call());
            }
            catch (Exception ex)
            {
                _ctx.Toast("Spotify: " + ex.Message, "error");
            }
        });
    }

    private void PostSpotifyNowSoon(int delayMs)
    {
        var spotify = _spotify;
        if (spotify == null) return;
        _ = Task.Run(async () =>
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            try { _ctx.Post("media.spotifyData", await spotify.NowAsync()); } catch { }
        });
    }

    private void OpenUrl(string url)
    {
        _ = Task.Run(() =>
        {
            string? error = UserLauncher.Open(url);
            if (error != null) _ctx.Toast("Could not open the browser: " + error, "error");
        });
    }

    private void PostSpotify()
    {
        if (_spotify != null) _ctx.Post("media.spotify", _spotify.ToPayload());
    }

    private void PostSettings() => _ctx.Post("media.settings", new
    {
        lyricsInSidebar = _settings.LyricsInSidebar,
        spotifyDeviceId = _settings.SpotifyDeviceId,
        spotifyClientId = _settings.SpotifyClientId,
        testInstance = ModuleHost.IsTestInstance
    });

    // ---------- Test hooks (only in isolated test builds, MKD_DATA_DIR set) ----------

    private void HandleDebug(string type, JsonElement payload)
    {
        switch (type)
        {
            case "debugHistory":
            {
                var history = _history;
                if (history == null) return;
                var samples = new (string Title, string Artist, string Album, string App, int MinutesAgo)[]
                {
                    ("Bohemian Rhapsody", "Queen", "A Night at the Opera", "Spotify", 4),
                    ("Blinding Lights", "The Weeknd", "After Hours", "Spotify", 12),
                    ("Lofi beats to study to", "Lofi Girl", "", "Google Chrome", 95),
                    ("Get Lucky", "Daft Punk, Pharrell Williams", "Random Access Memories", "Spotify", 60 * 26),
                    ("Clair de Lune", "Claude Debussy", "Suite bergamasque", "Media Player", 60 * 24 * 9)
                };
                foreach (var s in samples)
                {
                    history.AddForTest(new PlayHistoryEntry
                    {
                        Id = Guid.NewGuid().ToString("N")[..12],
                        Title = s.Title,
                        Artist = s.Artist,
                        Album = s.Album,
                        App = s.App,
                        IsSpotify = s.App == "Spotify",
                        PlayedAtUtc = DateTime.UtcNow.AddMinutes(-s.MinutesAgo),
                        DurationMs = 210000
                    });
                }
                break;
            }
            case "debugSpotify":
            {
                // PKCE self-check plus the state of a sign-in in progress (to send a fake callback).
                var (verifier, challenge) = SpotifyAuth.CreatePkce();
                // DPAPI round trip with a dummy token in a throw-away folder.
                bool dpapiRoundTrip = false, dpapiOpaque = false;
                string testDir = System.IO.Path.Combine(_ctx.DataDirectory, "dpapi-selftest");
                try
                {
                    const string dummy = "dummy-refresh-token-0123456789";
                    SpotifyAuth.SaveToken(testDir, new SpotifyAuth.StoredToken { ClientId = "0123456789abcdef0123456789abcdef", RefreshToken = dummy, SavedUtc = DateTime.UtcNow });
                    dpapiOpaque = !System.Text.Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(SpotifyAuth.TokenFile(testDir))).Contains(dummy);
                    dpapiRoundTrip = SpotifyAuth.LoadToken(testDir)?.RefreshToken == dummy;
                }
                catch { }
                try { System.IO.Directory.Delete(testDir, true); } catch { }
                _ctx.Post("media.debug", new
                {
                    verifier,
                    challenge,
                    rfcVectorOk = SpotifyAuth.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk") == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
                    pendingState = _spotify?.PendingState,
                    hasVerifier = _spotify?.PendingVerifier != null,
                    dpapiRoundTrip,
                    dpapiOpaque,
                    tokenFile = SpotifyAuth.TokenFile(_ctx.DataDirectory)
                });
                break;
            }
        }
    }

    // ---------- Now playing ----------

    public void OnPageReady()
    {
        PostState();
        PostVolume();
        PostSettings();
        PostSpotify();
    }

    private static string CoverUrl(string file) =>
        "https://" + IconService.HostName + "/media/" + Uri.EscapeDataString(file);

    private void PostState()
    {
        var media = _media;
        if (media == null) return;
        var current = media.Current;
        _ctx.Post("media.state", new
        {
            available = media.Available,
            ready = media.Ready,
            error = media.Error,
            preferred = media.PreferredId,
            currentId = current?.Id,
            current = current == null ? null : MediaSessionService.ToPayload(current, CoverUrl),
            sessions = media.Sessions.Select(s => MediaSessionService.ToPayload(s, CoverUrl)).ToList()
        });
    }

    private void OnVolumeChanged()
    {
        // Dragging a volume slider fires dozens of notifications: send at most ~10 per second.
        if (Interlocked.Exchange(ref _volumePending, 1) == 0)
        {
            try { _volumeThrottle?.Change(100, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    private void FlushVolume()
    {
        Interlocked.Exchange(ref _volumePending, 0);
        PostVolume();
    }

    private void PostVolume()
    {
        if (_volume != null) _ctx.Post("media.volume", _volume.ToPayload());
    }

    public void Dispose()
    {
        if (_media != null) _media.Changed -= PostState;
        if (_volume != null) _volume.Changed -= OnVolumeChanged;
        if (_history != null) _history.Changed -= OnHistoryChanged;
        if (_spotify != null) _spotify.StateChanged -= PostSpotify;
        _volumeThrottle?.Dispose();
        _historyThrottle?.Dispose();
        _history?.Dispose();
        _spotify?.Dispose();
        _media?.Dispose();
        _volume?.Dispose();
        _history = null;
        _spotify = null;
        _media = null;
        _volume = null;
    }
}
