using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfPen = System.Windows.Media.Pen;
using Screen = System.Windows.Forms.Screen;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Crosshair overlay: a tiny topmost, click-through, never-activated window (the SystemTools overlay pattern:
/// WS_EX_TRANSPARENT | LAYERED | TOOLWINDOW | NOACTIVATE) centred on a monitor or on the foreground window.
/// It is not excluded from capture, so it shows in recordings and streams. Drawn in physical pixels so lines
/// stay crisp at any DPI. Does not appear over exclusive-fullscreen games (borderless works).
/// </summary>
internal sealed class CrosshairWindow : Window
{
    private readonly CrosshairElement _element = new();
    private CrosshairStyle _style = new();
    private string _anchor = "monitor";
    private string _monitor = "";
    private readonly DispatcherTimer _timer;
    private (int X, int Y, int Size) _placed = (int.MinValue, 0, 0);

    public CrosshairWindow()
    {
        Title = "MultiKey Dashboard crosshair";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        Content = _element;
        Width = Height = 1;
        Left = Top = -32000; // Off-screen until placed.

        // Follows the game window and re-asserts topmost (games and players can push us down).
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Place(force: false);
        DpiChanged += (_, _) => Place(force: true);
        Closed += (_, _) => _timer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        long style = GamesNative.GetWindowLongPtr(hwnd, GamesNative.GWL_EXSTYLE).ToInt64();
        style |= GamesNative.WS_EX_TRANSPARENT | GamesNative.WS_EX_LAYERED | GamesNative.WS_EX_TOOLWINDOW | GamesNative.WS_EX_NOACTIVATE;
        GamesNative.SetWindowLongPtr(hwnd, GamesNative.GWL_EXSTYLE, new IntPtr(style));
        _timer.Start();
        Place(force: true);
    }

    public void Apply(CrosshairSettings settings)
    {
        _style = settings.Style.Clone();
        _style.Clamp();
        _anchor = settings.Anchor == "game" ? "game" : "monitor";
        _monitor = settings.Monitor ?? "";
        _element.Set(_style);
        Opacity = _style.Opacity / 100.0;
        Place(force: true);
    }

    /// <summary>The centre pixel in screen coordinates (physical pixels).</summary>
    private (int X, int Y) Centre()
    {
        if (_anchor == "game" && GameCentre() is { } game) return game;
        var screens = Screen.AllScreens;
        var screen = screens.FirstOrDefault(s => s.DeviceName.Equals(_monitor, StringComparison.OrdinalIgnoreCase))
                     ?? Screen.PrimaryScreen ?? screens[0];
        var b = screen.Bounds;
        return (b.Left + b.Width / 2, b.Top + b.Height / 2);
    }

    /// <summary>Centre of the foreground window's client area, unless it is one of ours or the desktop.</summary>
    private static (int, int)? GameCentre()
    {
        var hwnd = GamesNative.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GamesNative.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch
        {
            return null;
        }
        if (!GamesNative.GetClientRect(hwnd, out var r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 150) return null;
        var pt = new GamesNative.POINT { X = (r.Right - r.Left) / 2, Y = (r.Bottom - r.Top) / 2 };
        return GamesNative.ClientToScreen(hwnd, ref pt) ? (pt.X, pt.Y) : null;
    }

    private void Place(bool force)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var (cx, cy) = Centre();
        int extent = CrosshairGeometry.Extent(_style);
        int size = extent * 2 + 1;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _element.PixelScale = scale;
        _element.Extent = extent;
        if (force || _placed != (cx - extent, cy - extent, size))
        {
            _placed = (cx - extent, cy - extent, size);
            Width = Height = size / scale;
            _element.InvalidateVisual();
        }
        // SetWindowPos also re-asserts topmost every tick.
        GamesNative.SetWindowPos(hwnd, GamesNative.HWND_TOPMOST, cx - extent, cy - extent, size, size,
            GamesNative.SWP_NOACTIVATE | GamesNative.SWP_SHOWWINDOW);
    }

    /// <summary>Draws the crosshair in device pixels (scaled by 1/DPI so one unit is one pixel).</summary>
    private sealed class CrosshairElement : FrameworkElement
    {
        private CrosshairStyle _style = new();
        public double PixelScale { get; set; } = 1;
        public int Extent { get; set; } = 20;

        public CrosshairElement()
        {
            IsHitTestVisible = false;
            SnapsToDevicePixels = true;
        }

        public void Set(CrosshairStyle style)
        {
            _style = style;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var fill = Brush(_style.Color);
            var outline = Brush(_style.OutlineColor);
            var shapes = CrosshairGeometry.Shapes(_style);
            dc.PushTransform(new ScaleTransform(1 / PixelScale, 1 / PixelScale));
            dc.PushTransform(new TranslateTransform(Extent, Extent));
            if (_style.Outline > 0)
            {
                foreach (var s in shapes) Draw(dc, CrosshairGeometry.Grow(s, _style.Outline), outline);
            }
            foreach (var s in shapes) Draw(dc, s, fill);
            dc.Pop();
            dc.Pop();
        }

        private static void Draw(DrawingContext dc, CrosshairShape s, WpfBrush brush)
        {
            if (s.Ring)
            {
                double half = s.Stroke / 2.0;
                var pen = new WpfPen(brush, s.Stroke);
                dc.DrawEllipse(null, pen, new System.Windows.Point(s.X + s.W / 2.0, s.Y + s.H / 2.0), s.W / 2.0 - half, s.H / 2.0 - half);
            }
            else if (s.Round)
            {
                dc.DrawEllipse(brush, null, new System.Windows.Point(s.X + s.W / 2.0, s.Y + s.H / 2.0), s.W / 2.0, s.H / 2.0);
            }
            else
            {
                dc.DrawRectangle(brush, null, new Rect(s.X, s.Y, s.W, s.H));
            }
        }

        private static WpfBrush Brush(string hex)
        {
            var c = (WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var b = new WpfBrush(c);
            b.Freeze();
            return b;
        }
    }
}

/// <summary>Owns the crosshair window, presets and the games.crosshair action.</summary>
internal sealed class CrosshairService : IDisposable
{
    private readonly ModuleContext _ctx;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private CrosshairWindow? _window;
    private DispatcherTimer? _autoHide;

    public CrosshairService(ModuleContext ctx, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _settings = settings;
        _save = save;
    }

    private CrosshairSettings Settings => _settings().Crosshair;

    public bool Visible => _window != null;

    /// <summary>UI thread. <paramref name="seconds"/> &gt; 0 hides it again after that long (preview / tests).</summary>
    public void Show(bool show, int seconds = 0, bool remember = true)
    {
        _autoHide?.Stop();
        if (show)
        {
            Settings.Style.Clamp();
            if (_window == null)
            {
                _window = new CrosshairWindow();
                _window.Apply(Settings);
                _window.Show();
            }
            else
            {
                _window.Apply(Settings);
            }
            if (seconds > 0)
            {
                _autoHide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Min(seconds, 30)) };
                _autoHide.Tick += (_, _) => Show(false, remember: false);
                _autoHide.Start();
            }
        }
        else if (_window != null)
        {
            try { _window.Close(); } catch { }
            _window = null;
        }
        if (remember && seconds == 0 && Settings.Visible != show)
        {
            Settings.Visible = show;
            _save();
        }
        Post();
    }

    public void Toggle() => Show(_window == null);

    public void Update(CrosshairUpdate p)
    {
        var s = Settings;
        if (p.Style != null)
        {
            p.Style.Clamp();
            s.Style = p.Style;
        }
        if (p.Anchor != null) s.Anchor = p.Anchor == "game" ? "game" : "monitor";
        if (p.Monitor != null) s.Monitor = Screen.AllScreens.Any(x => x.DeviceName == p.Monitor) ? p.Monitor : "";
        _save();
        _window?.Apply(s);
        Post();
    }

    public void SavePreset(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) name = "Preset " + (Settings.Presets.Count + 1);
        if (name.Length > 40) name = name[..40];
        var existing = Settings.Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) existing.Style = Settings.Style.Clone();
        else if (Settings.Presets.Count < 30) Settings.Presets.Add(new CrosshairPreset { Id = Guid.NewGuid().ToString("N")[..8], Name = name, Style = Settings.Style.Clone() });
        else
        {
            _ctx.Toast("You can keep up to 30 presets.", "error");
            return;
        }
        _save();
        _ctx.Toast($"Saved preset \"{name}\".", "success");
        Post();
    }

    public void ApplyPreset(string id)
    {
        var preset = Settings.Presets.FirstOrDefault(p => p.Id == id);
        if (preset == null) return;
        Settings.Style = preset.Style.Clone();
        Settings.Style.Clamp();
        _save();
        _window?.Apply(Settings);
        Post();
    }

    public void DeletePreset(string id)
    {
        Settings.Presets.RemoveAll(p => p.Id == id);
        _save();
        Post();
    }

    public void Post()
    {
        var s = Settings;
        _ctx.Post("games.crosshair", new
        {
            visible = _window != null,
            style = s.Style,
            anchor = s.Anchor,
            monitor = s.Monitor,
            presets = s.Presets,
            monitors = Screen.AllScreens.Select((x, i) => new
            {
                id = x.DeviceName,
                name = $"Display {i + 1}{(x.Primary ? " (primary)" : "")}",
                width = x.Bounds.Width,
                height = x.Bounds.Height,
                primary = x.Primary
            })
        });
    }

    public void Dispose()
    {
        _autoHide?.Stop();
        try { _window?.Close(); } catch { }
        _window = null;
    }
}

/// <summary>A crosshair update from the page (fields left null are unchanged).</summary>
internal sealed class CrosshairUpdate
{
    public CrosshairStyle? Style { get; set; }
    public string? Anchor { get; set; }
    public string? Monitor { get; set; }
}
