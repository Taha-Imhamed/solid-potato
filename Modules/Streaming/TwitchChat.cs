using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Streaming;

/// <summary>One chat line as the page and the chat overlay see it.</summary>
internal sealed record ChatMessage
{
    public string Id { get; init; } = "";
    public string UserId { get; init; } = "";
    public string Login { get; init; } = "";
    public string Name { get; init; } = "";
    public string Color { get; init; } = "";
    /// <summary>Badges as "set/version" with an optional image URL (only with Helix credentials).</summary>
    public List<ChatBadge> Badges { get; init; } = new();
    /// <summary>Text split into parts: plain text or an emote (image URL from Twitch's public CDN).</summary>
    public List<ChatPart> Parts { get; init; } = new();
    public bool Action { get; init; }
    public bool Highlight { get; init; }
    public long Time { get; init; }
}

internal sealed record ChatBadge(string Set, string Version, string? Image, string Title);

internal sealed record ChatPart(string Text, string? Emote);

/// <summary>
/// Read-only Twitch chat over the anonymous IRC WebSocket (wss://irc-ws.chat.twitch.tv, NICK justinfan*),
/// with IRCv3 tags for colours, badges and emotes. Optional Helix credentials (client id + secret, app
/// access token) add the live viewer count and badge images.
/// </summary>
internal sealed class TwitchChat : IDisposable
{
    private const string IrcUrl = "wss://irc-ws.chat.twitch.tv:443";
    private const int Keep = 150;
    private static readonly Regex ChannelRegex = new("^[a-z0-9_]{2,25}$", RegexOptions.Compiled);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    private readonly object _lock = new();
    private readonly LinkedList<ChatMessage> _messages = new();
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private System.Threading.Timer? _viewerTimer;
    private string _channel = "";
    private string _clientId = "";
    private string _clientSecret = "";
    private string? _appToken;
    private DateTime _appTokenExpiresUtc;
    private Dictionary<string, (string Image, string Title)> _badgeImages = new();
    private bool _disposed;

    public string Channel => _channel;
    /// <summary>disconnected, connecting, connected or error.</summary>
    public string State { get; private set; } = "disconnected";
    public string? Error { get; private set; }
    /// <summary>Viewer count, -1 when unknown (no credentials), 0 when offline.</summary>
    public int Viewers { get; private set; } = -1;
    public bool Live { get; private set; }
    public string StreamTitle { get; private set; } = "";
    public string? HelixError { get; private set; }
    public bool HasCredentials => _clientId.Length > 0 && _clientSecret.Length > 0;

    public event Action? StateChanged;
    public event Action<ChatMessage>? MessageReceived;
    /// <summary>Messages were removed (moderation): ids, or a user id ("user:&lt;id&gt;"), or "*" for clear chat.</summary>
    public event Action<string>? MessagesRemoved;

    public static string NormalizeChannel(string channel)
    {
        channel = (channel ?? "").Trim().TrimStart('#').ToLowerInvariant();
        int slash = channel.LastIndexOf('/');
        if (slash >= 0) channel = channel[(slash + 1)..]; // A pasted twitch.tv/<name> link.
        return ChannelRegex.IsMatch(channel) ? channel : "";
    }

    public IReadOnlyList<ChatMessage> Recent()
    {
        lock (_lock) return _messages.ToList();
    }

    public void SetCredentials(string clientId, string clientSecret)
    {
        lock (_lock)
        {
            if (_clientId == clientId && _clientSecret == clientSecret) return;
            _clientId = clientId ?? "";
            _clientSecret = clientSecret ?? "";
            _appToken = null;
            _badgeImages = new();
        }
        Viewers = -1;
        HelixError = null;
        if (_channel.Length > 0 && HasCredentials) _ = Task.Run(RefreshHelixAsync);
    }

    public string? Connect(string channel)
    {
        channel = NormalizeChannel(channel);
        if (channel.Length == 0) return "Enter a Twitch channel name (letters, numbers and underscores).";
        Disconnect();
        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            _channel = channel;
            _cts = cts;
            _messages.Clear();
        }
        Viewers = -1;
        Live = false;
        StreamTitle = "";
        _ = Task.Run(() => RunAsync(channel, cts.Token));
        _viewerTimer = new System.Threading.Timer(_ => _ = RefreshHelixAsync(), null, 500, 60_000);
        return null;
    }

    public void Disconnect()
    {
        CancellationTokenSource? cts;
        ClientWebSocket? socket;
        lock (_lock)
        {
            cts = _cts;
            socket = _socket;
            _cts = null;
            _socket = null;
        }
        try { _viewerTimer?.Dispose(); } catch { }
        _viewerTimer = null;
        try { cts?.Cancel(); } catch { }
        try { socket?.Abort(); socket?.Dispose(); } catch { }
        if (State != "disconnected")
        {
            State = "disconnected";
            Error = null;
            Raise();
        }
    }

    private void Raise()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    private void SetState(string state, string? error)
    {
        State = state;
        Error = error;
        Raise();
    }

    private async Task RunAsync(string channel, CancellationToken ct)
    {
        int attempt = 0;
        while (!ct.IsCancellationRequested && !_disposed)
        {
            SetState("connecting", Error);
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            lock (_lock)
            {
                if (ct.IsCancellationRequested) { socket.Dispose(); return; }
                _socket = socket;
            }
            try
            {
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.ConnectAsync(new Uri(IrcUrl), connectTimeout.Token);
                }
                await SendAsync(socket, "CAP REQ :twitch.tv/tags twitch.tv/commands", ct);
                await SendAsync(socket, "PASS SCHMOOPIIE", ct);
                await SendAsync(socket, "NICK justinfan" + Random.Shared.Next(10000, 99999), ct);
                await SendAsync(socket, "JOIN #" + channel, ct);
                await ReceiveLoopAsync(socket, channel, ct, () => attempt = 0);
                if (!ct.IsCancellationRequested) SetState("error", "Twitch closed the chat connection; reconnecting.");
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                SetState("error", "Chat connection failed: " + (ex.InnerException?.Message ?? ex.Message));
            }
            finally
            {
                lock (_lock)
                {
                    if (_socket == socket) _socket = null;
                }
                try { socket.Dispose(); } catch { }
            }

            int delay = Math.Min(30_000, 2000 * (1 << Math.Min(attempt, 4)));
            attempt++;
            try { await Task.Delay(delay, ct); }
            catch { return; }
        }
    }

    private static Task SendAsync(ClientWebSocket socket, string line, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(line + "\r\n"), WebSocketMessageType.Text, true, ct);

    private async Task ReceiveLoopAsync(ClientWebSocket socket, string channel, CancellationToken ct, Action joined)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, result.Count);
                if (message.Length > 1024 * 1024) throw new InvalidDataException("Oversized chat message.");
            }
            while (!result.EndOfMessage);

            string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            foreach (string raw in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var line = IrcLine.Parse(raw);
                if (line == null) continue;
                switch (line.Command)
                {
                    case "PING":
                        await SendAsync(socket, "PONG :" + line.Trailing, ct);
                        break;
                    case "RECONNECT":
                        return;
                    case "366": // End of NAMES: the JOIN worked.
                    case "ROOMSTATE":
                        if (State != "connected")
                        {
                            joined();
                            SetState("connected", null);
                        }
                        break;
                    case "NOTICE":
                        if (line.Trailing.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                            || line.Trailing.Contains("suspended", StringComparison.OrdinalIgnoreCase))
                        {
                            SetState("error", line.Trailing);
                        }
                        break;
                    case "PRIVMSG":
                        AddMessage(line);
                        break;
                    case "CLEARMSG":
                        if (line.Tags.TryGetValue("target-msg-id", out var msgId)) Remove(m => m.Id == msgId, msgId);
                        break;
                    case "CLEARCHAT":
                        if (line.Tags.TryGetValue("target-user-id", out var userId) && userId.Length > 0)
                            Remove(m => m.UserId == userId, "user:" + userId);
                        else
                            Remove(_ => true, "*");
                        break;
                }
            }
        }
    }

    private void Remove(Func<ChatMessage, bool> which, string key)
    {
        lock (_lock)
        {
            var node = _messages.First;
            while (node != null)
            {
                var next = node.Next;
                if (which(node.Value)) _messages.Remove(node);
                node = next;
            }
        }
        try { MessagesRemoved?.Invoke(key); } catch { }
    }

    private void AddMessage(IrcLine line)
    {
        string body = line.Trailing;
        bool action = false;
        if (body.StartsWith("\u0001ACTION ", StringComparison.Ordinal) && body.EndsWith('\u0001'))
        {
            body = body[8..^1];
            action = true;
        }
        line.Tags.TryGetValue("display-name", out var display);
        string login = line.Prefix.Split('!')[0];
        line.Tags.TryGetValue("color", out var color);
        if (color == null || !Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$")) color = "";

        Dictionary<string, (string Image, string Title)> images;
        lock (_lock) images = _badgeImages;
        var badges = new List<ChatBadge>();
        if (line.Tags.TryGetValue("badges", out var badgeTag) && badgeTag.Length > 0)
        {
            foreach (string b in badgeTag.Split(',', StringSplitOptions.RemoveEmptyEntries).Take(6))
            {
                string[] kv = b.Split('/', 2);
                string set = kv[0];
                string version = kv.Length > 1 ? kv[1] : "1";
                images.TryGetValue(set + "/" + version, out var img);
                if (img.Image == null) images.TryGetValue(set + "/1", out img);
                badges.Add(new ChatBadge(set, version, img.Image, img.Title ?? set));
            }
        }

        line.Tags.TryGetValue("emotes", out var emoteTag);
        var msg = new ChatMessage
        {
            Id = line.Tags.TryGetValue("id", out var id) ? id : Guid.NewGuid().ToString("N"),
            UserId = line.Tags.TryGetValue("user-id", out var uid) ? uid : "",
            Login = login,
            Name = string.IsNullOrWhiteSpace(display) ? login : display,
            Color = color,
            Badges = badges,
            Parts = SplitEmotes(body, emoteTag ?? ""),
            Action = action,
            Highlight = line.Tags.TryGetValue("msg-id", out var msgType) && msgType == "highlighted-message",
            Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        lock (_lock)
        {
            _messages.AddLast(msg);
            while (_messages.Count > Keep) _messages.RemoveFirst();
        }
        try { MessageReceived?.Invoke(msg); } catch { }
    }

    /// <summary>Splits a message at emote ranges ("id:start-end,start-end/id2:..."), indexes in UTF-16 code points.</summary>
    internal static List<ChatPart> SplitEmotes(string text, string emotes)
    {
        var ranges = new List<(int Start, int End, string Id)>();
        foreach (string group in emotes.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = group.IndexOf(':');
            if (colon <= 0) continue;
            string emoteId = group[..colon];
            if (!Regex.IsMatch(emoteId, "^[A-Za-z0-9_]+$")) continue;
            foreach (string range in group[(colon + 1)..].Split(','))
            {
                string[] se = range.Split('-');
                if (se.Length == 2 && int.TryParse(se[0], out int s) && int.TryParse(se[1], out int e) && e >= s)
                    ranges.Add((s, e, emoteId));
            }
        }
        var parts = new List<ChatPart>();
        if (ranges.Count == 0)
        {
            parts.Add(new ChatPart(text, null));
            return parts;
        }

        // Twitch counts Unicode code points; map them to UTF-16 indexes.
        var cpToIndex = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            cpToIndex.Add(i);
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length) i++;
        }
        cpToIndex.Add(text.Length);

        int pos = 0;
        foreach (var (start, end, emoteId) in ranges.OrderBy(r => r.Start))
        {
            if (start >= cpToIndex.Count - 1 || end >= cpToIndex.Count - 1) continue;
            int from = cpToIndex[start];
            int to = cpToIndex[end + 1];
            if (from < pos) continue;
            if (from > pos) parts.Add(new ChatPart(text[pos..from], null));
            parts.Add(new ChatPart(text[from..to], $"https://static-cdn.jtvnw.net/emoticons/v2/{emoteId}/default/dark/2.0"));
            pos = to;
        }
        if (pos < text.Length) parts.Add(new ChatPart(text[pos..], null));
        return parts;
    }

    // ---------- Helix (optional) ----------

    private async Task<string?> GetAppTokenAsync()
    {
        string id, secret;
        lock (_lock)
        {
            if (_appToken != null && DateTime.UtcNow < _appTokenExpiresUtc) return _appToken;
            id = _clientId;
            secret = _clientSecret;
        }
        if (id.Length == 0 || secret.Length == 0) return null;
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = id,
            ["client_secret"] = secret,
            ["grant_type"] = "client_credentials"
        });
        using var response = await Http.PostAsync("https://id.twitch.tv/oauth2/token", content);
        string json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            HelixError = response.StatusCode == System.Net.HttpStatusCode.BadRequest || response.StatusCode == System.Net.HttpStatusCode.Forbidden
                ? "Twitch rejected the client ID or secret."
                : $"Twitch token request failed ({(int)response.StatusCode}).";
            return null;
        }
        using var doc = JsonDocument.Parse(json);
        string token = doc.RootElement.GetProperty("access_token").GetString() ?? "";
        int expires = doc.RootElement.TryGetProperty("expires_in", out var ex) && ex.TryGetInt32(out int s) ? s : 3600;
        lock (_lock)
        {
            _appToken = token;
            _appTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, expires - 300));
        }
        return token;
    }

    private async Task<JsonDocument?> HelixGetAsync(string url)
    {
        string? token = await GetAppTokenAsync();
        if (token == null) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Client-Id", _clientId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            lock (_lock) _appToken = null; // Expired or revoked: fetch a new one next time.
            HelixError = "Twitch API: unauthorized (token refreshed on the next try).";
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            HelixError = $"Twitch API error {(int)response.StatusCode}.";
            return null;
        }
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task RefreshHelixAsync()
    {
        string channel = _channel;
        if (channel.Length == 0 || !HasCredentials || _disposed) return;
        try
        {
            using (var streams = await HelixGetAsync("https://api.twitch.tv/helix/streams?user_login=" + Uri.EscapeDataString(channel)))
            {
                if (streams == null) { Raise(); return; }
                var data = streams.RootElement.GetProperty("data");
                if (data.GetArrayLength() > 0)
                {
                    var s = data[0];
                    Live = true;
                    Viewers = s.TryGetProperty("viewer_count", out var vc) && vc.TryGetInt32(out int v) ? v : 0;
                    StreamTitle = s.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                }
                else
                {
                    Live = false;
                    Viewers = 0;
                    StreamTitle = "";
                }
                HelixError = null;
            }

            bool needBadges;
            lock (_lock) needBadges = _badgeImages.Count == 0;
            if (needBadges) await LoadBadgesAsync(channel);
        }
        catch (Exception ex)
        {
            HelixError = "Twitch API: " + ex.Message;
        }
        Raise();
    }

    private async Task LoadBadgesAsync(string channel)
    {
        var map = new Dictionary<string, (string, string)>();
        void Read(JsonDocument? doc)
        {
            if (doc == null) return;
            foreach (var set in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                string setId = set.GetProperty("set_id").GetString() ?? "";
                foreach (var version in set.GetProperty("versions").EnumerateArray())
                {
                    string v = version.GetProperty("id").GetString() ?? "";
                    string url = version.TryGetProperty("image_url_2x", out var u) ? u.GetString() ?? "" : "";
                    string title = version.TryGetProperty("title", out var t) ? t.GetString() ?? setId : setId;
                    if (url.StartsWith("https://static-cdn.jtvnw.net/", StringComparison.Ordinal)) map[setId + "/" + v] = (url, title);
                }
            }
        }
        using (var global = await HelixGetAsync("https://api.twitch.tv/helix/chat/badges/global")) Read(global);
        using (var users = await HelixGetAsync("https://api.twitch.tv/helix/users?login=" + Uri.EscapeDataString(channel)))
        {
            string? broadcasterId = null;
            if (users != null && users.RootElement.GetProperty("data").GetArrayLength() > 0)
                broadcasterId = users.RootElement.GetProperty("data")[0].GetProperty("id").GetString();
            if (broadcasterId != null)
            {
                using var channelBadges = await HelixGetAsync("https://api.twitch.tv/helix/chat/badges?broadcaster_id=" + Uri.EscapeDataString(broadcasterId));
                Read(channelBadges);
            }
        }
        lock (_lock) _badgeImages = map;
    }

    public void Dispose()
    {
        _disposed = true;
        Disconnect();
    }

    /// <summary>One IRC line: @tags :prefix COMMAND params :trailing</summary>
    private sealed class IrcLine
    {
        public Dictionary<string, string> Tags { get; } = new(StringComparer.Ordinal);
        public string Prefix { get; private set; } = "";
        public string Command { get; private set; } = "";
        public string Trailing { get; private set; } = "";

        public static IrcLine? Parse(string raw)
        {
            var line = new IrcLine();
            int i = 0;
            if (raw.StartsWith('@'))
            {
                int sp = raw.IndexOf(' ');
                if (sp < 0) return null;
                foreach (string tag in raw[1..sp].Split(';'))
                {
                    int eq = tag.IndexOf('=');
                    if (eq < 0) line.Tags[tag] = "";
                    else line.Tags[tag[..eq]] = Unescape(tag[(eq + 1)..]);
                }
                i = sp + 1;
            }
            if (i < raw.Length && raw[i] == ':')
            {
                int sp = raw.IndexOf(' ', i);
                if (sp < 0) return null;
                line.Prefix = raw[(i + 1)..sp];
                i = sp + 1;
            }
            int trailing = raw.IndexOf(" :", i, StringComparison.Ordinal);
            string middle = trailing >= 0 ? raw[i..trailing] : raw[i..];
            line.Trailing = trailing >= 0 ? raw[(trailing + 2)..] : "";
            string[] words = middle.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;
            line.Command = words[0];
            if (trailing < 0 && words.Length > 1 && line.Command == "PING") line.Trailing = words[^1];
            return line;
        }

        private static string Unescape(string v)
        {
            if (v.IndexOf('\\') < 0) return v;
            var sb = new StringBuilder(v.Length);
            for (int k = 0; k < v.Length; k++)
            {
                if (v[k] != '\\' || k + 1 >= v.Length) { if (v[k] != '\\') sb.Append(v[k]); continue; }
                char n = v[++k];
                sb.Append(n switch { ':' => ';', 's' => ' ', 'r' => '\r', 'n' => '\n', _ => n });
            }
            return sb.ToString();
        }
    }
}
