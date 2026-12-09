using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>The outcome of one Spotify Web API call.</summary>
public sealed class SpotifyResult
{
    public bool Ok { get; init; }
    public int Status { get; init; }
    /// <summary>Response JSON (cloned, safe to keep), or null for empty bodies.</summary>
    public JsonElement? Data { get; init; }
    public string? Error { get; init; }
    /// <summary>Spotify's error reason, e.g. PREMIUM_REQUIRED, NO_ACTIVE_DEVICE, QUOTA_EXCEEDED.</summary>
    public string? Reason { get; init; }
    public bool PremiumRequired => Reason == "PREMIUM_REQUIRED";
    public bool NoDevice => Reason == "NO_ACTIVE_DEVICE" || (Status == 404 && (Error ?? "").Contains("device", StringComparison.OrdinalIgnoreCase));

    public static SpotifyResult Fail(string error, string? reason = null, int status = 0) => new() { Error = error, Reason = reason, Status = status };
}

/// <summary>
/// Spotify Web API client: sign-in (Authorization Code with PKCE through <see cref="SpotifyAuth"/>),
/// automatic token refresh, 401/429 handling, and the calls the Media view needs.
/// Endpoints follow the February 2026 API (playlist "items", /me/library).
/// </summary>
public sealed class SpotifyService : IDisposable
{
    private const string Api = "https://api.spotify.com/v1";
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

    private readonly string _dataDirectory;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private readonly object _lock = new();
    private SpotifyAuth.StoredToken? _stored;
    private string? _accessToken;
    private DateTime _accessExpiresUtc;
    private DateTime _cooldownUntilUtc;
    private SpotifyCallbackListener? _listener;
    private CancellationTokenSource? _signIn;
    private volatile bool _disposed;

    /// <summary>Raised (any thread) when the connection state changes.</summary>
    public event Action? StateChanged;

    public SpotifyService(string dataDirectory)
    {
        _dataDirectory = dataDirectory;
    }

    /// <summary>disconnected, connecting or connected.</summary>
    public string Status { get; private set; } = "disconnected";
    public bool Connected => Status == "connected";
    public string ClientId { get; private set; } = "";
    public string? Error { get; private set; }
    public string? AuthUrl { get; private set; }
    public string UserName { get; private set; } = "";
    public string? UserImage { get; private set; }
    public string? UserId { get; private set; }
    /// <summary>The last player command was refused because the account is not Premium.</summary>
    public bool PremiumRequired { get; private set; }

    /// <summary>Loads a saved sign-in (background thread).</summary>
    public async Task InitAsync(string clientIdFromSettings)
    {
        ClientId = clientIdFromSettings ?? "";
        var stored = SpotifyAuth.LoadToken(_dataDirectory);
        if (stored == null)
        {
            Raise();
            return;
        }
        lock (_lock)
        {
            _stored = stored;
            if (stored.ClientId.Length > 0) ClientId = stored.ClientId;
            Status = "connected";
        }
        Raise();
        await LoadProfileAsync().ConfigureAwait(false);
    }

    public object ToPayload() => new
    {
        status = Status,
        clientId = ClientId,
        redirectUri = SpotifyAuth.RedirectUri,
        scopes = SpotifyAuth.Scopes,
        error = Error,
        authUrl = Status == "connecting" ? AuthUrl : null,
        user = Connected ? new { name = UserName, image = UserImage, id = UserId } : null,
        premiumRequired = PremiumRequired
    };

    private void Raise()
    {
        if (_disposed) return;
        try { StateChanged?.Invoke(); } catch { }
    }

    // ---------- Sign-in ----------

    /// <summary>
    /// Starts the PKCE sign-in: opens the browser on Spotify's consent page and waits (up to 5 minutes)
    /// for the redirect to 127.0.0.1. Returns null on success or an error for the page.
    /// </summary>
    public async Task<string?> ConnectAsync(string clientId)
    {
        clientId = (clientId ?? "").Trim();
        if (!SpotifyAuth.LooksLikeClientId(clientId))
            return "That does not look like a Spotify Client ID (32 letters and digits from your app's settings).";

        CancelSignIn();
        var (verifier, challenge) = SpotifyAuth.CreatePkce();
        string state = SpotifyAuth.CreateState();
        SpotifyCallbackListener listener;
        try
        {
            listener = SpotifyCallbackListener.Start(state);
        }
        catch (SocketException)
        {
            return $"Port {SpotifyAuth.CallbackPort} on 127.0.0.1 is in use by another program, so the sign-in cannot finish. Close that program and try again.";
        }

        var cts = new CancellationTokenSource(SignInTimeout);
        string url = SpotifyAuth.BuildAuthorizeUrl(clientId, challenge, state);
        int generation;
        lock (_lock)
        {
            generation = ++_generation;
            _listener = listener;
            _signIn = cts;
            ClientId = clientId;
            AuthUrl = url;
            Status = "connecting";
            Error = null;
            PendingState = state;
            PendingVerifier = verifier;
        }
        Raise();

        // Test copies (MKD_DATA_DIR) can set MKD_NO_BROWSER=1 to exercise the flow without opening a browser.
        bool noBrowser = ModuleHost.IsTestInstance && Environment.GetEnvironmentVariable("MKD_NO_BROWSER") == "1";
        string? openError = noBrowser ? null : UserLauncher.Open(url);
        if (openError != null)
        {
            // The page shows the link so the user can open it by hand.
            Error = "Could not open the browser: " + openError;
            Raise();
        }

        SpotifyCallback? callback = null;
        bool timedOut = false;
        try
        {
            using (cts.Token.Register(() => listener.Dispose()))
            {
                callback = await listener.Result.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user, by a newer Connect, or by the 5 minute timeout.
            timedOut = cts.IsCancellationRequested;
        }
        finally
        {
            EndSignIn(listener, cts);
        }

        if (callback == null)
        {
            SetDisconnected(generation, timedOut ? "The sign-in timed out. Press Connect to try again." : null);
            return null;
        }

        if (callback.Error != null || callback.Code == null)
        {
            string msg = callback.Error == "access_denied" ? "You declined access in the browser." : "Spotify sign-in failed: " + callback.Error;
            SetDisconnected(generation, msg);
            return msg;
        }

        string? exchangeError = await ExchangeCodeAsync(clientId, callback.Code, verifier).ConfigureAwait(false);
        if (exchangeError != null)
        {
            SetDisconnected(generation, exchangeError);
            return exchangeError;
        }
        await LoadProfileAsync().ConfigureAwait(false);
        return null;
    }

    private int _generation;

    /// <summary>The state and verifier of the sign-in in progress (test builds show them for the callback self-test).</summary>
    internal string? PendingState { get; private set; }
    internal string? PendingVerifier { get; private set; }

    private void EndSignIn(SpotifyCallbackListener listener, CancellationTokenSource cts)
    {
        listener.Dispose();
        lock (_lock)
        {
            if (ReferenceEquals(_listener, listener)) _listener = null;
            if (ReferenceEquals(_signIn, cts)) _signIn = null;
            PendingState = null;
            PendingVerifier = null;
        }
        try { cts.Dispose(); } catch { }
    }

    /// <summary>Stops a sign-in in progress.</summary>
    public void CancelSignIn()
    {
        SpotifyCallbackListener? listener;
        lock (_lock) listener = _listener;
        // Disposing the listener cancels its Result, which ends ConnectAsync.
        listener?.Dispose();
    }

    /// <summary>Ends a sign-in attempt; ignored when a newer attempt has started meanwhile.</summary>
    private void SetDisconnected(int generation, string? error)
    {
        lock (_lock)
        {
            if (generation != _generation) return;
            // A previous sign-in that is still valid stays connected.
            Status = _stored != null ? "connected" : "disconnected";
            Error = error;
            AuthUrl = null;
        }
        Raise();
    }

    /// <summary>Forgets the sign-in: deletes the encrypted token file and the tokens in memory.</summary>
    public void Disconnect()
    {
        CancelSignIn();
        lock (_lock)
        {
            _stored = null;
            _accessToken = null;
            _accessExpiresUtc = DateTime.MinValue;
            Status = "disconnected";
            Error = null;
            AuthUrl = null;
            UserName = "";
            UserImage = null;
            UserId = null;
            PremiumRequired = false;
        }
        SpotifyAuth.DeleteToken(_dataDirectory);
        Raise();
    }

    private async Task<string?> ExchangeCodeAsync(string clientId, string code, string verifier)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = SpotifyAuth.RedirectUri,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier
        };
        var (token, error) = await PostTokenAsync(form).ConfigureAwait(false);
        if (token == null) return error;

        string refresh = Str(token.Value, "refresh_token") ?? "";
        if (refresh.Length == 0) return "Spotify did not return a refresh token.";
        var stored = new SpotifyAuth.StoredToken
        {
            ClientId = clientId,
            RefreshToken = refresh,
            Scope = Str(token.Value, "scope") ?? "",
            SavedUtc = DateTime.UtcNow
        };
        try
        {
            SpotifyAuth.SaveToken(_dataDirectory, stored);
        }
        catch (Exception ex)
        {
            return "Could not save the sign-in: " + ex.Message;
        }
        lock (_lock)
        {
            _stored = stored;
            _accessToken = Str(token.Value, "access_token");
            _accessExpiresUtc = DateTime.UtcNow.AddSeconds(Num(token.Value, "expires_in", 3600) - 60);
            Status = "connected";
            Error = null;
            AuthUrl = null;
            PremiumRequired = false;
        }
        Raise();
        return null;
    }

    /// <summary>POSTs to the token endpoint. Returns the JSON or a readable error.</summary>
    private static async Task<(JsonElement? Token, string? Error)> PostTokenAsync(Dictionary<string, string> form)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await MediaHttp.Client.PostAsync(SpotifyAuth.TokenUrl, content).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            JsonElement? json = null;
            try { json = JsonDocument.Parse(text).RootElement.Clone(); } catch { }
            if (response.IsSuccessStatusCode && json is { ValueKind: JsonValueKind.Object }) return (json, null);

            string code = json is { ValueKind: JsonValueKind.Object } j ? Str(j, "error") ?? "" : "";
            string desc = json is { ValueKind: JsonValueKind.Object } k ? Str(k, "error_description") ?? "" : "";
            string error = code switch
            {
                "invalid_client" => "Spotify does not know this Client ID. Check it in your app's settings on developer.spotify.com.",
                "invalid_grant" when form["grant_type"] == "refresh_token" => "REVOKED",
                "invalid_grant" => "Spotify rejected the sign-in code (" + (desc.Length > 0 ? desc : "invalid_grant") + "). Press Connect to try again.",
                "invalid_request" when desc.Contains("redirect", StringComparison.OrdinalIgnoreCase) =>
                    "The redirect URI does not match. Add exactly " + SpotifyAuth.RedirectUri + " to your Spotify app.",
                _ => $"Spotify sign-in failed ({(int)response.StatusCode}{(code.Length > 0 ? ", " + code : "")}{(desc.Length > 0 ? ": " + desc : "")})."
            };
            return (null, error);
        }
        catch (TaskCanceledException)
        {
            return (null, "Spotify did not answer in time.");
        }
        catch (HttpRequestException)
        {
            return (null, "Could not reach Spotify. Check the internet connection.");
        }
    }

    /// <summary>A valid access token, refreshing it when needed. Null when signed out or the refresh failed.</summary>
    private async Task<string?> GetAccessTokenAsync(bool forceRefresh)
    {
        lock (_lock)
        {
            if (_stored == null) return null;
            if (!forceRefresh && _accessToken != null && DateTime.UtcNow < _accessExpiresUtc) return _accessToken;
        }

        await _tokenGate.WaitAsync().ConfigureAwait(false);
        try
        {
            SpotifyAuth.StoredToken? stored;
            lock (_lock)
            {
                stored = _stored;
                if (stored == null) return null;
                if (!forceRefresh && _accessToken != null && DateTime.UtcNow < _accessExpiresUtc) return _accessToken;
            }

            var (token, error) = await PostTokenAsync(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = stored.RefreshToken,
                ["client_id"] = stored.ClientId
            }).ConfigureAwait(false);

            if (token == null)
            {
                if (error == "REVOKED" || (error ?? "").Contains("Client ID", StringComparison.Ordinal))
                {
                    // The user removed access or the app: sign out cleanly.
                    Disconnect();
                    lock (_lock) Error = "Spotify access was revoked or has expired. Connect again.";
                    Raise();
                }
                else
                {
                    lock (_lock) Error = error;
                }
                return null;
            }

            string? newRefresh = Str(token.Value, "refresh_token");
            lock (_lock)
            {
                _accessToken = Str(token.Value, "access_token");
                _accessExpiresUtc = DateTime.UtcNow.AddSeconds(Num(token.Value, "expires_in", 3600) - 60);
                Error = null;
            }
            // PKCE refresh tokens rotate: keep the new one.
            if (!string.IsNullOrEmpty(newRefresh) && newRefresh != stored.RefreshToken)
            {
                stored.RefreshToken = newRefresh;
                stored.SavedUtc = DateTime.UtcNow;
                try { SpotifyAuth.SaveToken(_dataDirectory, stored); } catch { }
            }
            return _accessToken;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private async Task LoadProfileAsync()
    {
        var me = await CallAsync(HttpMethod.Get, "/me").ConfigureAwait(false);
        if (me.Ok && me.Data is { } d)
        {
            lock (_lock)
            {
                UserName = Str(d, "display_name") ?? Str(d, "id") ?? "Spotify user";
                UserId = Str(d, "id");
                UserImage = Image(d, 64);
            }
        }
        Raise();
    }

    // ---------- Calls ----------

    private static readonly JsonSerializerOptions BodyJson = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// Calls the Web API. Refreshes the token on 401, waits briefly on short 429s (Retry-After) and
    /// otherwise pauses all calls until Retry-After has passed.
    /// </summary>
    public async Task<SpotifyResult> CallAsync(HttpMethod method, string path, object? body = null)
    {
        if (!Connected) return SpotifyResult.Fail("Spotify is not connected.", "NOT_CONNECTED");
        bool refreshed = false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var wait = _cooldownUntilUtc - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                return SpotifyResult.Fail($"Spotify asked to slow down. Try again in {Math.Ceiling(wait.TotalSeconds)} s.", "RATE_LIMITED", 429);

            string? token = await GetAccessTokenAsync(forceRefresh: refreshed && attempt > 0).ConfigureAwait(false);
            if (token == null) return SpotifyResult.Fail(Error ?? "Spotify is not connected.", "NOT_CONNECTED", 401);

            using var request = new HttpRequestMessage(method, Api + path);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            if (body != null)
                request.Content = new StringContent(JsonSerializer.Serialize(body, BodyJson), Encoding.UTF8, "application/json");
            else if (method == HttpMethod.Put || method == HttpMethod.Post)
                request.Content = new StringContent("", Encoding.UTF8, "application/json"); // Content-Length: 0

            HttpResponseMessage response;
            try
            {
                response = await MediaHttp.Client.SendAsync(request).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return SpotifyResult.Fail("Spotify did not answer in time.");
            }
            catch (HttpRequestException)
            {
                return SpotifyResult.Fail("Could not reach Spotify. Check the internet connection.");
            }

            using (response)
            {
                int status = (int)response.StatusCode;
                if (status == 401 && !refreshed)
                {
                    refreshed = true;
                    continue;
                }
                if (status == 429)
                {
                    double seconds = response.Headers.RetryAfter?.Delta?.TotalSeconds
                        ?? (response.Headers.RetryAfter?.Date is { } date ? (date - DateTimeOffset.UtcNow).TotalSeconds : 5);
                    seconds = Math.Clamp(seconds, 1, 3600);
                    if (seconds <= 4 && attempt < 2)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
                        continue;
                    }
                    _cooldownUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
                    var (_, reason429) = await ReadErrorAsync(response).ConfigureAwait(false);
                    return SpotifyResult.Fail(reason429 == "QUOTA_EXCEEDED"
                        ? $"The Spotify app's request quota is used up. Try again in {FormatWait(seconds)}."
                        : $"Spotify asked to slow down. Try again in {FormatWait(seconds)}.", reason429 ?? "RATE_LIMITED", 429);
                }
                if (status is 502 or 503 && attempt == 0)
                {
                    await Task.Delay(800).ConfigureAwait(false);
                    continue;
                }

                if (response.IsSuccessStatusCode)
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    JsonElement? data = null;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        try { data = JsonDocument.Parse(text).RootElement.Clone(); } catch { /* Some endpoints answer with plain text. */ }
                    }
                    return new SpotifyResult { Ok = true, Status = status, Data = data };
                }

                var (message, reason) = await ReadErrorAsync(response).ConfigureAwait(false);
                if (reason == null && status == 403 && message.Contains("premium", StringComparison.OrdinalIgnoreCase)) reason = "PREMIUM_REQUIRED";
                if (reason == "PREMIUM_REQUIRED")
                {
                    if (!PremiumRequired) { PremiumRequired = true; Raise(); }
                    return SpotifyResult.Fail("Controlling playback needs Spotify Premium. Browsing your library still works.", reason, status);
                }
                if (status == 403 && message.Contains("not registered", StringComparison.OrdinalIgnoreCase))
                    return SpotifyResult.Fail("This Spotify account is not added to your app. Add it under User Management in the Spotify developer dashboard.", "USER_NOT_REGISTERED", status);
                if (status == 404 && reason == "NO_ACTIVE_DEVICE")
                    return SpotifyResult.Fail("No active Spotify device. Open Spotify on this PC or another device.", reason, status);
                if (status == 401)
                    return SpotifyResult.Fail("Spotify refused the sign-in. Disconnect and connect again.", reason, status);
                return SpotifyResult.Fail(message.Length > 0 ? "Spotify: " + message : $"Spotify returned an error ({status}).", reason, status);
            }
        }
        return SpotifyResult.Fail("Spotify did not accept the request.");
    }

    private static string FormatWait(double seconds) =>
        seconds < 90 ? $"{Math.Ceiling(seconds)} s" : seconds < 5400 ? $"{Math.Ceiling(seconds / 60)} min" : $"{Math.Ceiling(seconds / 3600)} h";

    private static async Task<(string Message, string? Reason)> ReadErrorAsync(HttpResponseMessage response)
    {
        try
        {
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.Object) return (Str(e, "message") ?? "", Str(e, "reason"));
                if (e.ValueKind == JsonValueKind.String) return (Str(root, "error_description") ?? e.GetString() ?? "", null);
            }
            if (root.ValueKind == JsonValueKind.Object) return (Str(root, "message") ?? "", Str(root, "reason"));
        }
        catch
        {
            // Not JSON.
        }
        return ("", null);
    }

    // ---------- Features ----------

    public async Task<object> PlaylistsAsync()
    {
        var list = new List<object>();
        string? next = "/me/playlists?limit=50";
        string? error = null;
        for (int page = 0; next != null && page < 6; page++)
        {
            var r = await CallAsync(HttpMethod.Get, next).ConfigureAwait(false);
            if (!r.Ok || r.Data is not { } d) { error = r.Error; break; }
            foreach (var p in Items(d)) if (MapPlaylist(p) is { } mapped) list.Add(mapped);
            next = RelativeNext(d);
        }
        return new { kind = "playlists", items = list, error = list.Count == 0 ? error : null };
    }

    public async Task<object> PlaylistItemsAsync(string playlistId, int offset)
    {
        string id = Uri.EscapeDataString(IdOf(playlistId, "playlist"));
        var r = await CallAsync(HttpMethod.Get, $"/playlists/{id}/items?limit=100&offset={Math.Max(0, offset)}&additional_types=track,episode").ConfigureAwait(false);
        if (!r.Ok || r.Data is not { } d)
        {
            string? error = r.Error;
            if (r.Status is 403 or 404 && !r.PremiumRequired)
                error = "Spotify only lists the tracks of playlists you own or collaborate on. You can still play this playlist.";
            return new { kind = "playlist", id = playlistId, offset, items = Array.Empty<object>(), total = 0, error };
        }
        var items = new List<object>();
        foreach (var entry in Items(d))
        {
            // "item" since February 2026; "track" is the deprecated name.
            JsonElement t = entry.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object ? item
                : entry.TryGetProperty("track", out var track) && track.ValueKind == JsonValueKind.Object ? track : default;
            if (t.ValueKind != JsonValueKind.Object) continue;
            if (MapTrack(t) is { } mapped) items.Add(mapped);
        }
        return new { kind = "playlist", id = playlistId, offset, items, total = Num(d, "total", items.Count), next = RelativeNext(d) != null, error = (string?)null };
    }

    public async Task<object> SearchAsync(string query)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new { kind = "search", q = query, tracks = Array.Empty<object>(), albums = Array.Empty<object>(), artists = Array.Empty<object>(), playlists = Array.Empty<object>() };
        // Since February 2026 the search limit is at most 10 per type.
        var r = await CallAsync(HttpMethod.Get, "/search?q=" + Uri.EscapeDataString(query) + "&type=track,album,artist,playlist&limit=10").ConfigureAwait(false);
        if (!r.Ok || r.Data is not { } d)
            return new { kind = "search", q = query, error = r.Error, tracks = Array.Empty<object>(), albums = Array.Empty<object>(), artists = Array.Empty<object>(), playlists = Array.Empty<object>() };

        List<object> Section(string name, Func<JsonElement, object?> map)
        {
            var list = new List<object>();
            if (d.TryGetProperty(name, out var sec) && sec.ValueKind == JsonValueKind.Object)
                foreach (var x in Items(sec)) if (map(x) is { } m) list.Add(m);
            return list;
        }
        return new
        {
            kind = "search",
            q = query,
            tracks = Section("tracks", MapTrack),
            albums = Section("albums", MapAlbum),
            artists = Section("artists", MapArtist),
            playlists = Section("playlists", MapPlaylist)
        };
    }

    public async Task<object> QueueAsync()
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/queue").ConfigureAwait(false);
        if (!r.Ok || r.Data is not { } d) return new { kind = "queue", error = r.Error, current = (object?)null, items = Array.Empty<object>() };
        object? current = d.TryGetProperty("currently_playing", out var c) && c.ValueKind == JsonValueKind.Object ? MapTrack(c) : null;
        var items = new List<object>();
        if (d.TryGetProperty("queue", out var q) && q.ValueKind == JsonValueKind.Array)
            foreach (var t in q.EnumerateArray()) if (MapTrack(t) is { } m) items.Add(m);
        return new { kind = "queue", current, items, error = (string?)null };
    }

    public async Task<object> DevicesAsync()
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/devices").ConfigureAwait(false);
        var items = new List<object>();
        if (r.Ok && r.Data is { } d && d.TryGetProperty("devices", out var devices) && devices.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in devices.EnumerateArray())
            {
                items.Add(new
                {
                    id = Str(x, "id"),
                    name = Str(x, "name") ?? "Device",
                    type = (Str(x, "type") ?? "").ToLowerInvariant(),
                    active = Bool(x, "is_active"),
                    restricted = Bool(x, "is_restricted"),
                    volume = x.TryGetProperty("volume_percent", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : (int?)null
                });
            }
        }
        return new { kind = "devices", items, error = r.Ok ? null : r.Error };
    }

    public async Task<object> RecentAsync()
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/recently-played?limit=50").ConfigureAwait(false);
        var items = new List<object>();
        if (r.Ok && r.Data is { } d)
        {
            foreach (var x in Items(d))
            {
                if (!x.TryGetProperty("track", out var t) || MapTrack(t) is not { } track) continue;
                items.Add(new { track, playedAt = Str(x, "played_at") });
            }
        }
        return new { kind = "recent", items, error = r.Ok ? null : r.Error };
    }

    /// <summary>The track Spotify is playing (for any device) and whether it is in Liked Songs.</summary>
    public async Task<object> NowAsync()
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/currently-playing?additional_types=track,episode").ConfigureAwait(false);
        if (!r.Ok) return new { kind = "now", error = r.Error, track = (object?)null, liked = false };
        if (r.Data is not { } d || !d.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
            return new { kind = "now", error = (string?)null, track = (object?)null, liked = false };
        var track = MapTrack(item);
        string? uri = Str(item, "uri");
        bool liked = uri != null && await IsSavedAsync(uri).ConfigureAwait(false) == true;
        return new { kind = "now", error = (string?)null, track, liked, playing = Bool(d, "is_playing") };
    }

    public async Task<bool?> IsSavedAsync(string uri)
    {
        var r = await CallAsync(HttpMethod.Get, "/me/library/contains?uris=" + Uri.EscapeDataString(uri)).ConfigureAwait(false);
        if (r.Ok && r.Data is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0) return a[0].ValueKind == JsonValueKind.True;
        return null;
    }

    /// <summary>Saves or removes a track (or album, playlist ...) in the library. Returns null or an error.</summary>
    public async Task<string?> SetSavedAsync(string uri, bool save)
    {
        var r = await CallAsync(save ? HttpMethod.Put : HttpMethod.Delete, "/me/library?uris=" + Uri.EscapeDataString(uri)).ConfigureAwait(false);
        return r.Ok ? null : r.Error;
    }

    /// <summary>
    /// Likes or unlikes the track playing now. <paramref name="like"/> null toggles.
    /// Returns (error, liked, track name).
    /// </summary>
    public async Task<(string? Error, bool Liked, string Name)> LikeCurrentAsync(bool? like)
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/currently-playing").ConfigureAwait(false);
        if (!r.Ok) return (r.Error, false, "");
        if (r.Data is not { } d || !d.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
            return ("Spotify is not playing anything.", false, "");
        string? uri = Str(item, "uri");
        string name = Str(item, "name") ?? "";
        if (uri == null || !uri.StartsWith("spotify:track:", StringComparison.Ordinal)) return ("Only songs can be liked.", false, name);
        bool target = like ?? !(await IsSavedAsync(uri).ConfigureAwait(false) ?? false);
        string? error = await SetSavedAsync(uri, target).ConfigureAwait(false);
        return (error, target, name);
    }

    /// <summary>
    /// Starts playback: a context (playlist, album, artist), optionally from one of its tracks, or a list of track URIs.
    /// Falls back to an available device when none is active. Returns null or an error.
    /// </summary>
    public async Task<string?> PlayAsync(string? contextUri, IReadOnlyList<string>? uris, string? offsetUri, string? deviceId)
    {
        object body = contextUri != null
            ? offsetUri != null ? new { context_uri = contextUri, offset = new { uri = offsetUri } } : new { context_uri = contextUri }
            : new { uris = uris ?? Array.Empty<string>() };

        var r = await CallAsync(HttpMethod.Put, "/me/player/play" + DeviceQuery(deviceId), body).ConfigureAwait(false);
        if (r.Ok) return null;
        if (!r.NoDevice) return r.Error;

        // No active device (or the chosen one is gone): pick one that is online.
        string? fallback = await PickDeviceAsync(deviceId).ConfigureAwait(false);
        if (fallback == null) return "No Spotify device is online. Open Spotify on this PC or your phone, then try again.";
        r = await CallAsync(HttpMethod.Put, "/me/player/play" + DeviceQuery(fallback), body).ConfigureAwait(false);
        return r.Ok ? null : r.Error;
    }

    public async Task<string?> EnqueueAsync(string uri, string? deviceId)
    {
        string path = "/me/player/queue?uri=" + Uri.EscapeDataString(uri);
        var r = await CallAsync(HttpMethod.Post, path + (string.IsNullOrEmpty(deviceId) ? "" : "&device_id=" + Uri.EscapeDataString(deviceId))).ConfigureAwait(false);
        if (r.Ok) return null;
        if (!r.NoDevice) return r.Error;
        string? fallback = await PickDeviceAsync(deviceId).ConfigureAwait(false);
        if (fallback == null) return "No Spotify device is online. Open Spotify first.";
        r = await CallAsync(HttpMethod.Post, path + "&device_id=" + Uri.EscapeDataString(fallback)).ConfigureAwait(false);
        return r.Ok ? null : r.Error;
    }

    /// <summary>Moves playback to a device (keeps the play/pause state).</summary>
    public async Task<string?> TransferAsync(string deviceId)
    {
        var r = await CallAsync(HttpMethod.Put, "/me/player", new { device_ids = new[] { deviceId }, play = false }).ConfigureAwait(false);
        return r.Ok ? null : r.Error;
    }

    private async Task<string?> PickDeviceAsync(string? preferred)
    {
        var r = await CallAsync(HttpMethod.Get, "/me/player/devices").ConfigureAwait(false);
        if (!r.Ok || r.Data is not { } d || !d.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array) return null;
        var list = devices.EnumerateArray().Where(x => !Bool(x, "is_restricted") && Str(x, "id") != null).ToList();
        var pick = list.FirstOrDefault(x => Str(x, "id") == preferred);
        if (pick.ValueKind == JsonValueKind.Undefined) pick = list.FirstOrDefault(x => Bool(x, "is_active"));
        if (pick.ValueKind == JsonValueKind.Undefined) pick = list.FirstOrDefault(x => string.Equals(Str(x, "type"), "Computer", StringComparison.OrdinalIgnoreCase));
        if (pick.ValueKind == JsonValueKind.Undefined) pick = list.FirstOrDefault();
        return pick.ValueKind == JsonValueKind.Object ? Str(pick, "id") : null;
    }

    private static string DeviceQuery(string? deviceId) =>
        string.IsNullOrEmpty(deviceId) ? "" : "?device_id=" + Uri.EscapeDataString(deviceId);

    /// <summary>"spotify:playlist:ID", an open.spotify.com link or a bare ID, to the bare ID.</summary>
    public static string IdOf(string value, string type)
    {
        value = (value ?? "").Trim();
        string prefix = "spotify:" + type + ":";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return value[prefix.Length..];
        int i = value.IndexOf("open.spotify.com/" + type + "/", StringComparison.OrdinalIgnoreCase);
        if (i >= 0)
        {
            string rest = value[(i + 18 + type.Length)..];
            int end = rest.IndexOfAny(new[] { '?', '/', '#' });
            return end >= 0 ? rest[..end] : rest;
        }
        return value;
    }

    // ---------- Mapping ----------

    private static object? MapTrack(JsonElement t)
    {
        if (t.ValueKind != JsonValueKind.Object) return null;
        string type = Str(t, "type") ?? "track";
        string artists = "";
        string? artistUri = null;
        if (t.TryGetProperty("artists", out var a) && a.ValueKind == JsonValueKind.Array)
        {
            artists = string.Join(", ", a.EnumerateArray().Select(x => Str(x, "name")).Where(n => !string.IsNullOrEmpty(n)));
            artistUri = a.EnumerateArray().Select(x => Str(x, "uri")).FirstOrDefault(u => u != null);
        }
        string album = "";
        string? albumUri = null;
        string? image = null;
        if (t.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object)
        {
            album = Str(al, "name") ?? "";
            albumUri = Str(al, "uri");
            image = Image(al, 64);
        }
        else if (type == "episode")
        {
            image = Image(t, 64);
            if (t.TryGetProperty("show", out var show) && show.ValueKind == JsonValueKind.Object)
            {
                artists = Str(show, "name") ?? "";
                image ??= Image(show, 64);
            }
        }
        return new
        {
            type,
            id = Str(t, "id"),
            uri = Str(t, "uri"),
            name = Str(t, "name") ?? "",
            artists,
            artistUri,
            album,
            albumUri,
            image,
            durationMs = Num(t, "duration_ms", 0),
            @explicit = Bool(t, "explicit"),
            isLocal = Bool(t, "is_local")
        };
    }

    private static object? MapAlbum(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object) return null;
        string artists = a.TryGetProperty("artists", out var ar) && ar.ValueKind == JsonValueKind.Array
            ? string.Join(", ", ar.EnumerateArray().Select(x => Str(x, "name")).Where(n => !string.IsNullOrEmpty(n))) : "";
        return new
        {
            type = "album",
            id = Str(a, "id"),
            uri = Str(a, "uri"),
            name = Str(a, "name") ?? "",
            artists,
            image = Image(a, 200),
            year = (Str(a, "release_date") ?? "").Split('-')[0],
            total = Num(a, "total_tracks", 0)
        };
    }

    private static object? MapArtist(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object) return null;
        string genres = a.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array
            ? string.Join(", ", g.EnumerateArray().Take(2).Select(x => x.GetString())) : "";
        return new { type = "artist", id = Str(a, "id"), uri = Str(a, "uri"), name = Str(a, "name") ?? "", image = Image(a, 200), genres };
    }

    private static object? MapPlaylist(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) return null;
        // Track count: "items.total" since February 2026, "tracks.total" before.
        int total = p.TryGetProperty("items", out var it) && it.ValueKind == JsonValueKind.Object ? Num(it, "total", 0)
            : p.TryGetProperty("tracks", out var tr) && tr.ValueKind == JsonValueKind.Object ? Num(tr, "total", 0) : 0;
        string owner = p.TryGetProperty("owner", out var o) && o.ValueKind == JsonValueKind.Object ? Str(o, "display_name") ?? Str(o, "id") ?? "" : "";
        string ownerId = p.TryGetProperty("owner", out var o2) && o2.ValueKind == JsonValueKind.Object ? Str(o2, "id") ?? "" : "";
        return new
        {
            type = "playlist",
            id = Str(p, "id"),
            uri = Str(p, "uri"),
            name = Str(p, "name") ?? "",
            description = System.Text.RegularExpressions.Regex.Replace(WebUtility.HtmlDecode(Str(p, "description") ?? ""), "<[^>]+>", ""),
            owner,
            ownerId,
            image = Image(p, 300),
            total,
            collaborative = Bool(p, "collaborative")
        };
    }

    // ---------- JSON helpers ----------

    private static IEnumerable<JsonElement> Items(JsonElement paging) =>
        paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList()
            : Enumerable.Empty<JsonElement>();

    private static string? RelativeNext(JsonElement paging)
    {
        string? next = Str(paging, "next");
        if (string.IsNullOrEmpty(next) || !next.StartsWith(Api, StringComparison.OrdinalIgnoreCase)) return null;
        return next[Api.Length..];
    }

    /// <summary>The smallest image at least <paramref name="minWidth"/> wide (Spotify lists them largest first).</summary>
    private static string? Image(JsonElement e, int minWidth)
    {
        if (!e.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) return null;
        string? best = null;
        int bestWidth = int.MaxValue;
        string? first = null;
        foreach (var img in images.EnumerateArray())
        {
            string? url = Str(img, "url");
            if (url == null) continue;
            first ??= url;
            int w = img.TryGetProperty("width", out var wv) && wv.ValueKind == JsonValueKind.Number ? wv.GetInt32() : 0;
            if (w >= minWidth && w < bestWidth)
            {
                best = url;
                bestWidth = w;
            }
        }
        return best ?? first;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Num(JsonElement e, string name, int fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public void Dispose()
    {
        _disposed = true;
        CancelSignIn();
    }
}
