using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;
using static MultiKeyDashboard.Modules.Capture.CaptureNative;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPath = System.Windows.Shapes.Path;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>Colours for the native windows, matching the app's light (blue) and dark (green) themes.</summary>
internal sealed class CapturePalette
{
    public bool Dark { get; private init; }
    public WpfBrush Surface { get; private init; } = null!;
    public WpfBrush Surface2 { get; private init; } = null!;
    public WpfBrush Border { get; private init; } = null!;
    public WpfBrush Text { get; private init; } = null!;
    public WpfBrush Muted { get; private init; } = null!;
    public WpfBrush Primary { get; private init; } = null!;
    public WpfBrush PrimaryContrast { get; private init; } = null!;
    public WpfBrush Danger { get; private init; } = null!;
    public WpfBrush Warning { get; private init; } = null!;
    public WpfFontFamily Font { get; } = new("Segoe UI Variable Display, Segoe UI");

    private static WpfBrush B(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new WpfBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public static CapturePalette Create(bool dark) => dark
        ? new CapturePalette
        {
            Dark = true, Surface = B(0x11, 0x11, 0x11, 0xF2), Surface2 = B(0x26, 0x26, 0x26), Border = B(0x3A, 0x3A, 0x3A),
            Text = B(0xED, 0xED, 0xED), Muted = B(0xA1, 0xA1, 0xA1), Primary = B(0x22, 0xC5, 0x5E), PrimaryContrast = B(0x04, 0x13, 0x0A),
            Danger = B(0xEF, 0x44, 0x44), Warning = B(0xF5, 0x9E, 0x0B)
        }
        : new CapturePalette
        {
            Dark = false, Surface = B(0xFF, 0xFF, 0xFF, 0xF5), Surface2 = B(0xF3, 0xF4, 0xF6), Border = B(0xD1, 0xD5, 0xDB),
            Text = B(0x11, 0x18, 0x27), Muted = B(0x4B, 0x55, 0x63), Primary = B(0x25, 0x63, 0xEB), PrimaryContrast = B(0xFF, 0xFF, 0xFF),
            Danger = B(0xDC, 0x26, 0x26), Warning = B(0xD9, 0x77, 0x06)
        };

    /// <summary>The app's theme setting ("light", "dark" or "system"), resolved.</summary>
    public static bool AppIsDark(ModuleContext ctx)
    {
        string theme = "light";
        try
        {
            if (ctx.Config.Modules.TryGetValue("app", out var app) && app.ValueKind == System.Text.Json.JsonValueKind.Object &&
                app.TryGetProperty("theme", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                theme = t.GetString() ?? "light";
            }
        }
        catch { }
        if (theme == "dark") return true;
        if (theme != "system") return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }
}

internal static class WindowPlacement
{
    /// <summary>Moves a shown window to a spot on a display, in physical pixels.</summary>
    public static void Place(Window window, CaptureDisplay display, string where, int margin = 24)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        GetWindowRect(hwnd, out var r);
        int w = r.Width, h = r.Height;
        int x = display.X + (display.Width - w) / 2;
        int y = display.Y + margin;
        int bottom = display.Y + display.Height - h - margin - 48; // keep clear of the taskbar
        switch (where)
        {
            case "top-left": x = display.X + margin; break;
            case "top-right": x = display.X + display.Width - w - margin; break;
            case "bottom-left": x = display.X + margin; y = bottom; break;
            case "bottom-right": x = display.X + display.Width - w - margin; y = bottom; break;
            case "bottom-center": y = bottom; break;
        }
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static Geometry Icon(string name) => Geometry.Parse(name switch
    {
        "stop" => "M2,2 L14,2 L14,14 L2,14 Z",
        "pause" => "M3,2 L6.5,2 L6.5,14 L3,14 Z M9.5,2 L13,2 L13,14 L9.5,14 Z",
        "play" => "M4,2 L14,8 L4,14 Z",
        "close" => "M3,4.4 L4.4,3 L8,6.6 L11.6,3 L13,4.4 L9.4,8 L13,11.6 L11.6,13 L8,9.4 L4.4,13 L3,11.6 L6.6,8 Z",
        _ => "M0,0"
    });
}

/// <summary>
/// The small topmost "recording" pill: red dot, timer, pause/resume and stop. Excluded from every capture
/// (SetWindowDisplayAffinity WDA_EXCLUDEFROMCAPTURE), never activated, draggable. Also shows the countdown.
/// </summary>
internal sealed class RecordingIndicator : Window
{
    private readonly CapturePalette _p;
    private readonly TextBlock _label = new();
    private readonly TextBlock _time = new();
    private readonly Ellipse _dot = new() { Width = 10, Height = 10 };
    private readonly Border _pauseButton;
    private readonly WpfPath _pauseGlyph = new() { Width = 12, Height = 12, Stretch = Stretch.Uniform };
    private readonly TextBlock _countdown = new();
    private readonly StackPanel _row = new() { Orientation = System.Windows.Controls.Orientation.Horizontal };
    private readonly CaptureDisplay _display;

    public RecordingIndicator(CapturePalette palette, CaptureDisplay display, string label, bool canPause)
    {
        _p = palette;
        _display = display;
        Title = "MultiKey Capture indicator";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Left = display.X;
        Top = display.Y;

        _dot.Fill = palette.Danger;
        _dot.VerticalAlignment = VerticalAlignment.Center;
        _dot.Margin = new Thickness(2, 0, 10, 0);
        var pulse = new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
        _dot.BeginAnimation(OpacityProperty, pulse);

        _label.Text = label;
        _label.Foreground = palette.Muted;
        _label.FontFamily = palette.Font;
        _label.FontSize = 12;
        _label.FontWeight = FontWeights.SemiBold;
        _label.VerticalAlignment = VerticalAlignment.Center;
        _label.Margin = new Thickness(0, 0, 8, 0);

        _time.Text = "00:00";
        _time.Foreground = palette.Text;
        _time.FontFamily = palette.Font;
        _time.FontSize = 15;
        _time.FontWeight = FontWeights.SemiBold;
        _time.VerticalAlignment = VerticalAlignment.Center;
        _time.MinWidth = 50;
        _time.Margin = new Thickness(0, 0, 10, 0);
        TextOptions.SetTextFormattingMode(_time, TextFormattingMode.Display);
        _time.FontFeatures(); // tabular figures where the font supports them

        _pauseGlyph.Data = WindowPlacement.Icon("pause");
        _pauseGlyph.Fill = palette.Text;
        _pauseButton = MakeButton(_pauseGlyph, palette.Surface2, () => PauseClicked?.Invoke());
        _pauseButton.ToolTip = "Pause";
        _pauseButton.Visibility = canPause ? Visibility.Visible : Visibility.Collapsed;
        var stopGlyph = new WpfPath { Data = WindowPlacement.Icon("stop"), Fill = palette.PrimaryContrast, Width = 11, Height = 11, Stretch = Stretch.Uniform };
        var stopButton = MakeButton(stopGlyph, palette.Danger, () => StopClicked?.Invoke());
        stopButton.ToolTip = "Stop and save";
        stopGlyph.Fill = System.Windows.Media.Brushes.White;

        _row.Children.Add(_dot);
        _row.Children.Add(_label);
        _row.Children.Add(_time);
        _row.Children.Add(_pauseButton);
        _row.Children.Add(stopButton);

        _countdown.Foreground = palette.Text;
        _countdown.FontFamily = palette.Font;
        _countdown.FontSize = 40;
        _countdown.FontWeight = FontWeights.Bold;
        _countdown.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _countdown.Visibility = Visibility.Collapsed;
        _countdown.Margin = new Thickness(18, 4, 18, 4);

        var stack = new Grid();
        stack.Children.Add(_row);
        stack.Children.Add(_countdown);
        Content = new Border
        {
            Background = palette.Surface,
            BorderBrush = palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 7, 7, 7),
            Child = stack,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = palette.Dark ? 0.6 : 0.18 },
            Margin = new Thickness(14)
        };
        MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not WpfPath && e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
        Loaded += (_, _) => WindowPlacement.Place(this, _display, "top-center", 8);
    }

    public event Action? StopClicked;
    public event Action? PauseClicked;

    /// <summary>True once Windows accepted WDA_EXCLUDEFROMCAPTURE for this window.</summary>
    public bool ExcludedFromCapture { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        MakeClickThrough(hwnd, clickThrough: false);
        ExcludedFromCapture = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    private Border MakeButton(UIElement glyph, WpfBrush background, Action click)
    {
        var b = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = background, Margin = new Thickness(4, 0, 0, 0),
            Child = glyph, Cursor = WpfCursors.Hand
        };
        if (glyph is FrameworkElement fe) { fe.HorizontalAlignment = System.Windows.HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    public void ShowCountdown(int seconds)
    {
        _row.Visibility = Visibility.Collapsed;
        _countdown.Visibility = Visibility.Visible;
        _countdown.Text = seconds.ToString();
        var pop = new DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(220));
        _countdown.BeginAnimation(OpacityProperty, pop);
    }

    public void ShowRecording(TimeSpan elapsed, bool paused, string? label = null)
    {
        _countdown.Visibility = Visibility.Collapsed;
        _row.Visibility = Visibility.Visible;
        if (label != null) _label.Text = label;
        _time.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
        _pauseGlyph.Data = WindowPlacement.Icon(paused ? "play" : "pause");
        _pauseButton.ToolTip = paused ? "Resume" : "Pause";
        _dot.Fill = paused ? _p.Warning : _p.Danger;
    }
}

internal static class TextBlockExtensions
{
    public static void FontFeatures(this TextBlock block) => System.Windows.Documents.Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
}

/// <summary>
/// Drag-to-select overlay: one window per display (so each has one DPI). Returns the area in physical
/// pixels relative to the display, or null when cancelled (Esc or right-click).
/// </summary>
internal sealed class RegionSelector
{
    private readonly List<SelectorWindow> _windows = new();
    private readonly Action<CaptureArea?> _done;
    private bool _finished;

    private RegionSelector(Action<CaptureArea?> done) => _done = done;

    /// <summary>UI thread.</summary>
    public static void Show(CapturePalette palette, string hint, Action<CaptureArea?> done)
    {
        var displays = CaptureTargets.Displays();
        if (displays.Count == 0) { done(null); return; }
        var selector = new RegionSelector(done);
        foreach (var d in displays)
        {
            var w = new SelectorWindow(selector, d, palette, hint);
            selector._windows.Add(w);
            w.Show();
        }
        // Start on the display under the mouse.
        GetCursorPos(out var pt);
        var target = selector._windows.FirstOrDefault(w => w.Display.Contains(pt.X, pt.Y)) ?? selector._windows[0];
        target.Activate();
        target.Focus();
    }

    private void Finish(CaptureArea? area)
    {
        if (_finished) return;
        _finished = true;
        foreach (var w in _windows) { try { w.Close(); } catch { } }
        _done(area);
    }

    private sealed class SelectorWindow : Window
    {
        private readonly RegionSelector _owner;
        private readonly CapturePalette _p;
        private readonly Canvas _canvas = new();
        private readonly WpfPath _dim = new();
        private readonly WpfRectangle _frame = new();
        private readonly Border _sizeTag;
        private readonly TextBlock _sizeText = new();
        private System.Windows.Point? _start;

        public CaptureDisplay Display { get; }

        public SelectorWindow(RegionSelector owner, CaptureDisplay display, CapturePalette palette, string hint)
        {
            _owner = owner;
            _p = palette;
            Display = display;
            Title = "Select an area";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = System.Windows.Media.Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Cursor = WpfCursors.Cross;
            Left = display.X;
            Top = display.Y;
            Width = 200;
            Height = 200;

            _dim.Fill = new WpfBrush(WpfColor.FromArgb(0x70, 0, 0, 0));
            _dim.Data = new RectangleGeometry(new Rect(0, 0, 10000, 10000));
            _frame.Stroke = palette.Primary;
            _frame.StrokeThickness = 2;
            _frame.Visibility = Visibility.Collapsed;
            _sizeText.Foreground = palette.Text;
            _sizeText.FontFamily = palette.Font;
            _sizeText.FontSize = 12;
            _sizeText.FontWeight = FontWeights.SemiBold;
            _sizeTag = new Border
            {
                Background = palette.Surface, BorderBrush = palette.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Child = _sizeText, Visibility = Visibility.Collapsed
            };
            var hintBox = new Border
            {
                Background = palette.Surface, BorderBrush = palette.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 14, 8),
                Child = new TextBlock { Text = hint, Foreground = palette.Text, FontFamily = palette.Font, FontSize = 13, FontWeight = FontWeights.SemiBold }
            };
            _canvas.Children.Add(_dim);
            _canvas.Children.Add(_frame);
            _canvas.Children.Add(_sizeTag);
            _canvas.Children.Add(hintBox);
            _canvas.Background = System.Windows.Media.Brushes.Transparent;
            Content = _canvas;
            _canvas.SizeChanged += (_, _) =>
            {
                hintBox.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(hintBox, (_canvas.ActualWidth - hintBox.DesiredSize.Width) / 2);
                Canvas.SetTop(hintBox, 28);
            };

            MouseLeftButtonDown += (_, e) => { _start = e.GetPosition(_canvas); CaptureMouse(); Update(_start.Value); };
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
            MouseRightButtonUp += (_, _) => _owner.Finish(null);
            KeyDown += OnKey;
            SourceInitialized += (_, _) => Cover();
            DpiChanged += (_, _) => Dispatcher.BeginInvoke(Cover);
            Loaded += (_, _) => Cover();
        }

        private void Cover()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_TOPMOST, Display.X, Display.Y, Display.Width, Display.Height, SWP_NOACTIVATE);
        }

        private void OnKey(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape) _owner.Finish(null);
        }

        private void OnMove(object sender, WpfMouseEventArgs e)
        {
            if (_start != null) Update(e.GetPosition(_canvas));
        }

        private Rect Selection(System.Windows.Point end) => new(_start!.Value, end);

        private void Update(System.Windows.Point end)
        {
            var r = Selection(end);
            var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
            group.Children.Add(new RectangleGeometry(new Rect(0, 0, _canvas.ActualWidth, _canvas.ActualHeight)));
            group.Children.Add(new RectangleGeometry(r));
            _dim.Data = group;
            _frame.Visibility = Visibility.Visible;
            Canvas.SetLeft(_frame, r.X - 1);
            Canvas.SetTop(_frame, r.Y - 1);
            _frame.Width = r.Width + 2;
            _frame.Height = r.Height + 2;
            var (pw, ph) = Physical(r);
            _sizeText.Text = $"{pw} × {ph}";
            _sizeTag.Visibility = Visibility.Visible;
            Canvas.SetLeft(_sizeTag, r.X);
            Canvas.SetTop(_sizeTag, r.Bottom + 8 > _canvas.ActualHeight - 30 ? r.Y - 30 : r.Bottom + 8);
        }

        private (int W, int H) Physical(Rect r)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            return ((int)Math.Round(r.Width * dpi.DpiScaleX) & ~1, (int)Math.Round(r.Height * dpi.DpiScaleY) & ~1);
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (_start == null) return;
            ReleaseMouseCapture();
            var r = Selection(e.GetPosition(_canvas));
            _start = null;
            var dpi = VisualTreeHelper.GetDpi(this);
            int left = Display.X + (int)Math.Round(r.X * dpi.DpiScaleX);
            int top = Display.Y + (int)Math.Round(r.Y * dpi.DpiScaleY);
            int right = Display.X + (int)Math.Round(r.Right * dpi.DpiScaleX);
            int bottom = Display.Y + (int)Math.Round(r.Bottom * dpi.DpiScaleY);
            var area = CaptureArea.FromDesktopRect(Display, left, top, right, bottom);
            if (area == null)
            {
                // Too small (a click): start over.
                _frame.Visibility = Visibility.Collapsed;
                _sizeTag.Visibility = Visibility.Collapsed;
                _dim.Data = new RectangleGeometry(new Rect(0, 0, 10000, 10000));
                return;
            }
            _owner.Finish(area);
        }
    }
}
