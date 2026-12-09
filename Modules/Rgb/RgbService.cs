namespace MultiKeyDashboard.Modules.Rgb;

internal sealed record RgbConnection(bool Connected, bool Connecting, string? Error, uint Protocol, uint ServerProtocol, long Since);

/// <summary>
/// Keeps a connection to the OpenRGB SDK server (reconnecting in the background) and drives the
/// lights: static colours are sent once per change, effects and music sync are rendered by one
/// thread at about 30 fps only while they run.
/// </summary>
internal sealed class RgbService : IDisposable
{
    // ~30 fps: waits are rounded up to the system timer tick (15.6 ms by default), so 26 ms gives 31-38 fps.
    private const int FrameMs = 26;
    private const string ClientName = "MultiKey Dashboard";

    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _renderWake = new(false);
    private readonly AutoResetEvent _connectWake = new(false);
    private readonly MusicMeter _music = new();
    private readonly object _musicGate = new();
    private volatile bool _musicWanted;
    private readonly Thread _renderThread;
    private Task? _connectTask;

    private OpenRgbClient? _client;
    private volatile IReadOnlyList<RgbController> _controllers = Array.Empty<RgbController>();
    private readonly HashSet<int> _customModeSet = new();
    // Each device's own mode from the first time it was seen, so "hand back" restores it even after
    // re-reading the device list while the app had already switched it to its custom mode.
    private readonly Dictionary<string, (int Index, RgbMode Mode)> _originalModes = new();
    private RgbConnection _connection = new(false, false, null, 0, 0, 0);

    private string _host = "127.0.0.1";
    private int _port = 6742;
    private bool _autoConnect = true;
    private bool _manualConnect;
    private bool _fastRetry;

    private RgbLook _look = new();
    private RgbMusicSync _musicSync = new();
    private bool _dirty;
    private readonly Dictionary<int, uint[]> _lastSent = new();
    private double _musicLevel;
    private readonly long _epoch = Environment.TickCount64;

    /// <summary>Connection or device list changed (any thread).</summary>
    public event Action? Changed;

    public RgbService()
    {
        _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "RGB effects", Priority = ThreadPriority.AboveNormal };
    }

    public RgbConnection Connection => _connection;
    public IReadOnlyList<RgbController> Controllers => _controllers;
    public MusicMeter Music => _music;
    public double MusicLevel => _musicLevel;

    public void Start(string host, int port, bool autoConnect)
    {
        _host = host;
        _port = port;
        _autoConnect = autoConnect;
        _renderThread.Start();
        _connectTask = Task.Run(() => ConnectLoop(_cts.Token));
    }

    /// <summary>Visible view: retry the connection every 3 s instead of every 30 s.</summary>
    public void SetFastRetry(bool fast)
    {
        _fastRetry = fast;
        if (fast && !_connection.Connected) _connectWake.Set();
    }

    public void SetEndpoint(string host, int port, bool autoConnect)
    {
        bool changed = host != _host || port != _port;
        _host = host;
        _port = port;
        _autoConnect = autoConnect;
        if (changed) Disconnect();
        _connectWake.Set();
    }

    public void ConnectNow()
    {
        _manualConnect = true;
        if (_connection.Connected) Disconnect();
        _connectWake.Set();
    }

    public void Disconnect()
    {
        OpenRgbClient? client;
        lock (_lock)
        {
            client = _client;
            _client = null;
        }
        client?.Dispose();
    }

    /// <summary>Sets what the lights show. The look is copied.</summary>
    public void SetLook(RgbLook look, RgbMusicSync music)
    {
        lock (_lock)
        {
            _look = look.Clone();
            _musicSync = new RgbMusicSync { Enabled = music.Enabled, Sensitivity = music.Sensitivity, HueOnBeat = music.HueOnBeat };
            _dirty = true;
        }
        _music.Sensitivity = music.Sensitivity;
        // Opening the loopback capture takes a moment and may come from the keyboard thread: do it
        // in the background, always applying the latest wish so quick toggles can't arrive out of order.
        _musicWanted = music.Enabled && look.Mode != "off";
        _ = Task.Run(() =>
        {
            lock (_musicGate)
            {
                if (_cts.IsCancellationRequested) return;
                if (_musicWanted) _music.Start(); else _music.Stop();
            }
        });
        _renderWake.Set();
    }

    /// <summary>Puts every device back into the mode it had before the app took over.</summary>
    public string? Release()
    {
        OpenRgbClient? client;
        lock (_lock) client = _client;
        if (client == null) return "Not connected to OpenRGB.";
        foreach (var c in _controllers)
        {
            (int Index, RgbMode Mode) original;
            lock (_lock)
            {
                if (!_originalModes.TryGetValue(c.Key, out original)) continue;
            }
            try { client.UpdateMode(c.Index, original.Index, original.Mode); }
            catch (Exception ex) { return ex.Message; }
        }
        lock (_lock)
        {
            _customModeSet.Clear();
            _lastSent.Clear();
        }
        return null;
    }

    public string? OriginalModeName(string key)
    {
        lock (_lock) return _originalModes.TryGetValue(key, out var m) ? m.Mode.Name : null;
    }

    private void RememberOriginalModes(IEnumerable<RgbController> controllers)
    {
        foreach (var c in controllers)
        {
            if (c.OriginalMode is { } mode && !_originalModes.ContainsKey(c.Key)) _originalModes[c.Key] = (c.ActiveMode, mode);
        }
    }

    /// <summary>Up to <paramref name="samples"/> current colours per device, for the page preview.</summary>
    public Dictionary<string, string[]> Preview(int samples)
    {
        var result = new Dictionary<string, string[]>();
        lock (_lock)
        {
            foreach (var c in _controllers)
            {
                if (!_lastSent.TryGetValue(c.Index, out var colors)) colors = c.Colors;
                if (colors.Length == 0) { result[c.Key] = Array.Empty<string>(); continue; }
                int n = Math.Min(samples, colors.Length);
                var list = new string[n];
                for (int i = 0; i < n; i++)
                {
                    var (r, g, b) = OpenRgbPacket.Split(colors[(int)((long)i * colors.Length / n)]);
                    list[i] = RgbColor.ToHex(r, g, b);
                }
                result[c.Key] = list;
            }
        }
        return result;
    }

    // ---------- Connection ----------

    private void SetConnection(RgbConnection connection)
    {
        if (connection == _connection) return;
        _connection = connection;
        try { Changed?.Invoke(); } catch { }
    }

    private async Task ConnectLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!_autoConnect && !_manualConnect)
            {
                WaitHandle.WaitAny(new[] { _connectWake, ct.WaitHandle });
                continue;
            }
            bool manual = _manualConnect;
            _manualConnect = false;

            OpenRgbClient? client = null;
            try
            {
                // Show "connecting" for the first and manual attempts; quiet background retries keep the last error.
                if (manual || _connection.Error == null) SetConnection(_connection with { Connecting = true, Error = null });
                client = await OpenRgbClient.ConnectAsync(_host, _port, ClientName, ct).ConfigureAwait(false);
                using var closed = new ManualResetEventSlim(false);
                using var listChanged = new AutoResetEvent(false);
                client.Closed += _ => closed.Set();
                client.DeviceListChanged += () => listChanged.Set();

                var controllers = await client.GetControllersAsync(ct).ConfigureAwait(false);
                lock (_lock)
                {
                    _client = client;
                    _controllers = controllers;
                    RememberOriginalModes(controllers);
                    _customModeSet.Clear();
                    _lastSent.Clear();
                    _dirty = true;
                }
                SetConnection(new RgbConnection(true, false, null, client.Protocol, client.ServerProtocol, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                _renderWake.Set();

                // Stay here while connected; re-read the devices when OpenRGB says they changed.
                while (!ct.IsCancellationRequested && client.IsOpen)
                {
                    int signalled = WaitHandle.WaitAny(new[] { closed.WaitHandle, listChanged, ct.WaitHandle });
                    if (signalled != 1) break;
                    await Task.Delay(300, ct).ConfigureAwait(false); // OpenRGB sends several updates while rescanning
                    var updated = await client.GetControllersAsync(ct).ConfigureAwait(false);
                    lock (_lock)
                    {
                        _controllers = updated;
                        RememberOriginalModes(updated);
                        _customModeSet.Clear();
                        _lastSent.Clear();
                        _dirty = true;
                    }
                    try { Changed?.Invoke(); } catch { }
                    _renderWake.Set();
                }

                lock (_lock)
                {
                    if (ReferenceEquals(_client, client)) _client = null;
                    _controllers = Array.Empty<RgbController>();
                }
                client.Dispose();
                SetConnection(new RgbConnection(false, false, ct.IsCancellationRequested ? null : "Connection to OpenRGB closed.", 0, 0, 0));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                client?.Dispose();
                return;
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_client, client)) _client = null;
                    _controllers = Array.Empty<RgbController>();
                }
                client?.Dispose();
                string message = ex is System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException
                    ? $"OpenRGB's SDK server isn't reachable at {_host}:{_port}."
                    : "OpenRGB: " + ex.Message;
                SetConnection(new RgbConnection(false, false, message, 0, 0, 0));
            }

            // Back off: quick while the page shows the view, slow otherwise.
            if (ct.IsCancellationRequested) return;
            WaitHandle.WaitAny(new[] { _connectWake, ct.WaitHandle }, _fastRetry ? 3000 : 30000);
        }
    }

    // ---------- Rendering ----------

    private void RenderLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            bool animated;
            try
            {
                animated = RenderFrame();
            }
            catch
            {
                animated = false; // Connection dropped mid-frame: the connect loop handles it.
            }
            WaitHandle.WaitAny(new[] { _renderWake, ct.WaitHandle }, animated ? FrameMs : Timeout.Infinite);
        }
    }

    /// <summary>Renders one frame if needed. Returns true while an animation is running.</summary>
    private bool RenderFrame()
    {
        OpenRgbClient? client;
        RgbLook look;
        RgbMusicSync music;
        bool dirty;
        IReadOnlyList<RgbController> controllers;
        lock (_lock)
        {
            client = _client;
            look = _look;
            music = _musicSync;
            dirty = _dirty;
            _dirty = false;
            controllers = _controllers;
        }
        if (client == null || !client.IsOpen || controllers.Count == 0) return false;

        string mode = look.Mode;
        bool musicOn = music.Enabled && mode != "off";
        bool animated = musicOn || mode is "breathing" or "rainbow" or "cycle";
        if (!animated && !dirty) return false;
        if (mode == "none" && !musicOn) return false;

        double t = (Environment.TickCount64 - _epoch) / 1000.0;
        double speed = 0.15 + Math.Clamp(look.Speed, 1, 100) / 100.0 * 1.6; // cycles per ~second scale
        var baseColor = RgbColor.Parse(look.Color) ?? ((byte)108, (byte)123, (byte)255);
        double global = Math.Clamp(look.Brightness, 0, 100) / 100.0;

        double pulse = 1;
        double hueShift = 0;
        if (musicOn)
        {
            long now = Environment.TickCount64;
            double level = now - _music.LastData < 150 ? _music.Level : 0;
            _musicLevel = Math.Max(level, _musicLevel * 0.86);
            double beat = Math.Exp(-(now - _music.LastBeat) / 180.0);
            pulse = Math.Clamp(0.1 + 0.55 * _musicLevel + 0.6 * beat, 0, 1);
            hueShift = music.HueOnBeat ? _music.Beats * 47 % 360 : 0;
        }
        else
        {
            _musicLevel = 0;
        }

        int deviceNo = 0;
        foreach (var c in controllers)
        {
            deviceNo++;
            int leds = c.LedCount;
            if (leds == 0) continue;
            look.Devices.TryGetValue(c.Key, out var dev);
            if (dev is { Enabled: false }) continue;

            double scale = global * Math.Clamp(dev?.Brightness ?? 100, 0, 100) / 100.0;
            var color = RgbColor.Parse(dev?.Color) ?? baseColor;
            var colors = new uint[leds];

            if (mode == "off")
            {
                // All zero.
            }
            else if (musicOn)
            {
                var (h, s, v) = RgbColor.ToHsv(color.R, color.G, color.B);
                var (r, g, b) = RgbColor.FromHsv(h + hueShift, s, v);
                Fill(colors, r, g, b, scale * pulse);
            }
            else if (mode == "breathing")
            {
                double phase = (Math.Sin(t * speed * Math.PI) + 1) / 2;
                Fill(colors, color.R, color.G, color.B, scale * (0.06 + 0.94 * phase * phase));
            }
            else if (mode == "rainbow")
            {
                for (int i = 0; i < leds; i++)
                {
                    double hue = t * speed * 90 + (double)i / leds * 360 + deviceNo * 40;
                    var (r, g, b) = RgbColor.FromHsv(hue, 1, 1);
                    colors[i] = Scale(r, g, b, scale);
                }
            }
            else if (mode == "cycle")
            {
                var (r, g, b) = RgbColor.FromHsv(t * speed * 60, 1, 1);
                Fill(colors, r, g, b, scale);
            }
            else
            {
                Fill(colors, color.R, color.G, color.B, scale);
            }

            bool needCustom;
            lock (_lock)
            {
                needCustom = _customModeSet.Add(c.Index);
                if (!animated && !needCustom && _lastSent.TryGetValue(c.Index, out var last) && last.AsSpan().SequenceEqual(colors)) continue;
                _lastSent[c.Index] = colors;
            }
            if (needCustom) client.SetCustomMode(c.Index);
            client.UpdateLeds(c.Index, colors);
        }
        return animated;
    }

    private static void Fill(uint[] colors, byte r, byte g, byte b, double scale)
    {
        uint c = Scale(r, g, b, scale);
        Array.Fill(colors, c);
    }

    private static uint Scale(byte r, byte g, byte b, double scale) =>
        OpenRgbPacket.Rgb((byte)Math.Round(r * scale), (byte)Math.Round(g * scale), (byte)Math.Round(b * scale));

    public void Dispose()
    {
        _cts.Cancel();
        lock (_musicGate) _music.Dispose();
        Disconnect();
        _renderWake.Set();
        _connectWake.Set();
        try { _renderThread.Join(500); } catch { }
        try { _connectTask?.Wait(500); } catch { }
    }
}
