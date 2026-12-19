using System.Text.Json;
using NAudio.CoreAudioApi;
using Windows.Media.Control;

namespace MultiKeyDashboard.Modules.PhoneBox;

/// <summary>
/// Publishes MultiKey data to the phone panel through PhoneBox's documented webhook push API
/// (POST /api/push/&lt;key&gt;, GUIDE.md › Webhooks; from this PC no key is needed). Each key is shown by a
/// "Pushed value" widget in PhoneBox. Values carry a TTL and are refreshed, so they disappear from the phone
/// when MultiKey stops. Only values that changed are sent, plus a refresh every minute.
/// </summary>
internal sealed class PhoneBoxBridge : IDisposable
{
    public const string KeyNowPlaying = "multikey.nowplaying";
    public const string KeyMacros = "multikey.macros";
    public const string KeyMic = "multikey.mic";
    public const string KeyDuo = "multikey.duo";

    private const int TtlSeconds = 180;
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(60);

    private readonly ModuleContext _ctx;
    private readonly PhoneBoxAgent _agent;
    private readonly Func<PhoneBoxSettings> _settings;
    private readonly Dictionary<string, (string Json, DateTime At)> _sent = new();
    private readonly SemaphoreSlim _tickLock = new(1, 1);
    private System.Threading.Timer? _timer;
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private volatile bool _duoRunning;
    private volatile bool _duoKnown;

    public PhoneBoxBridge(ModuleContext ctx, PhoneBoxAgent agent, Func<PhoneBoxSettings> settings)
    {
        _ctx = ctx;
        _agent = agent;
        _settings = settings;
    }

    public string LastError { get; private set; } = "";
    public DateTime? LastPush { get; private set; }

    /// <summary>Duo status from AudioPlus (forwarded by the page from its "audioplus.duo" message).</summary>
    public void SetDuo(bool running)
    {
        _duoKnown = true;
        _duoRunning = running;
    }

    /// <summary>Runs while the bridge is on and the agent answers; stops otherwise.</summary>
    public void Update(bool agentUp)
    {
        bool want = _settings().Bridge && agentUp;
        if (want && _timer == null)
        {
            _sent.Clear();
            _timer = new System.Threading.Timer(_ => _ = TickAsync(), null, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(3));
        }
        else if (!want && _timer != null)
        {
            _timer.Dispose();
            _timer = null;
        }
    }

    /// <summary>Sends everything now (the "Send now" button).</summary>
    public Task PushNowAsync()
    {
        _sent.Clear();
        return TickAsync();
    }

    private async Task TickAsync()
    {
        if (!await _tickLock.WaitAsync(0)) return;
        try
        {
            var s = _settings();
            if (!s.Bridge) return;
            if (s.BridgeNowPlaying) await SendAsync(KeyNowPlaying, await NowPlayingAsync());
            if (s.BridgeMacros) await SendAsync(KeyMacros, Macros());
            if (s.BridgeAudio)
            {
                await SendAsync(KeyMic, Mic());
                if (_duoKnown) await SendAsync(KeyDuo, Duo());
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            _tickLock.Release();
        }
    }

    private async Task SendAsync(string key, object value)
    {
        string json = JsonSerializer.Serialize(value);
        lock (_sent)
        {
            if (_sent.TryGetValue(key, out var last) && last.Json == json && DateTime.UtcNow - last.At < Refresh) return;
        }
        string? error = await _agent.PushAsync(key, value, TtlSeconds);
        if (error != null)
        {
            LastError = $"{key}: {error}";
            return;
        }
        lock (_sent) _sent[key] = (json, DateTime.UtcNow);
        LastError = "";
        LastPush = DateTime.Now;
    }

    // ---------- Values (Pushed value widget fields: value, title, sub, unit, icon, color, level, progress, items) ----------

    private async Task<object> NowPlayingAsync()
    {
        try
        {
            _media ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _media.GetCurrentSession();
            if (session == null) return new { title = "Now playing", value = "Nothing playing", icon = "🎵" };
            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string app = AppName(session.SourceAppUserModelId);
            string artist = props?.Artist ?? "";
            string sub = string.Join(" · ", new[] { artist, app }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var timeline = session.GetTimelineProperties();
            double? progress = null;
            if (timeline != null && timeline.EndTime > TimeSpan.Zero)
            {
                progress = Math.Round(Math.Clamp(timeline.Position.TotalSeconds / timeline.EndTime.TotalSeconds, 0, 1), 2);
            }
            return new
            {
                title = playing ? "Now playing" : "Paused",
                value = string.IsNullOrWhiteSpace(props?.Title) ? app : props!.Title,
                sub,
                icon = playing ? "🎵" : "⏸",
                progress
            };
        }
        catch
        {
            return new { title = "Now playing", value = "Unavailable", icon = "🎵" };
        }
    }

    private static string AppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        string name = aumid.Split('!')[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : "";
    }

    private object Macros()
    {
        var bindings = _ctx.Config.Bindings.ToList();
        var items = bindings.Take(24).Select(b => new
        {
            label = string.IsNullOrWhiteSpace(b.Name) ? b.Action.Label : b.Name,
            value = KeyCatalog.Describe(b.ScanCode, b.E0)
        }).ToList();
        return new
        {
            title = "MultiKey macros",
            value = bindings.Count == 1 ? "1 key" : $"{bindings.Count} keys",
            icon = "⌨",
            items
        };
    }

    private static object Mic()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            bool muted = device.AudioEndpointVolume.Mute;
            int volume = (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
            return new
            {
                title = "Microphone",
                value = muted ? "Muted" : "Live",
                sub = device.FriendlyName,
                icon = muted ? "🔇" : "🎙",
                level = muted ? "warn" : "ok",
                progress = volume
            };
        }
        catch
        {
            return new { title = "Microphone", value = "No microphone", icon = "🎙", level = "warn" };
        }
    }

    private object Duo() => new
    {
        title = "Duo cam",
        value = _duoRunning ? "On" : "Off",
        icon = "🎥",
        level = _duoRunning ? "ok" : "warn"
    };

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
