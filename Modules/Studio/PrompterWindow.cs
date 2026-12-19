using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using static MultiKeyDashboard.Modules.Studio.StudioNative;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfPoint = System.Windows.Point;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// The teleprompter: a topmost, borderless, resizable window whose text scrolls smoothly past a reading
/// line. It is never activated (the app you present in keeps the keyboard), can be click-through, and is
/// hidden from screen capture with WDA_EXCLUDEFROMCAPTURE unless the user turns that off. A small control
/// strip (its own window, so it stays clickable in click-through mode) sits at its top edge.
/// </summary>
internal sealed class PrompterWindow : Window
{
    public enum Phase { Idle, Countdown, Playing, Paused, Finished }

    private const double GuidePosition = 0.38; // the reading line, as a part of the window height
    private const byte DimAlpha = 0x59;

    private PrompterSettings _s;
    private readonly Border _back = new() { CornerRadius = new CornerRadius(12) };
    private readonly Grid _host = new() { ClipToBounds = true, RenderTransformOrigin = new WpfPoint(0.5, 0.5) };
    private readonly Canvas _canvas = new();
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TranslateTransform _scroll = new();
    private readonly ScaleTransform _mirror = new(1, 1);
    private readonly Canvas _guide = new() { IsHitTestVisible = false };
    private readonly TextBlock _countdown = new()
    {
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.Bold, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly Border _countdownBack = new()
    {
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(16), Padding = new Thickness(34, 6, 34, 12), IsHitTestVisible = false,
        Background = new SolidColorBrush(WpfColor.FromArgb(0xC8, 0, 0, 0)), Visibility = Visibility.Collapsed
    };
    private readonly LinearGradientBrush _highlightMask = new() { MappingMode = BrushMappingMode.Absolute };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Threading.DispatcherTimer _boundsTimer;
    private PrompterStrip? _strip;
    private IntPtr _hwnd;
    private bool _rendering;
    private double _lastTick;
    private double _lastReport;
    private double _offset;
    private double _textHeight;
    private double _countdownLeft;
    private int _words;
    private int _highlightLine = -1;
    private bool _closing;

    public PrompterWindow(PrompterSettings settings)
    {
        _s = settings;
        Title = "MultiKey Teleprompter";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = WpfBrushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 320;
        MinHeight = 160;
        UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = new Thickness(7), UseAeroCaptionButtons = false
        });

        _text.RenderTransform = _scroll;
        _text.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
        _text.FontWeight = FontWeights.SemiBold;
        TextOptions.SetTextFormattingMode(_text, TextFormattingMode.Ideal);
        _canvas.Children.Add(_text);
        _host.RenderTransform = _mirror;
        _host.Children.Add(_canvas);
        _countdownBack.Child = _countdown;
        _countdown.Foreground = WpfBrushes.White;

        var root = new Grid();
        root.Children.Add(_back);
        root.Children.Add(_host);
        root.Children.Add(_guide);
        _host.Children.Add(_countdownBack); // inside the mirrored part, so it reads right in a prompter glass
        Content = root;

        _boundsTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _boundsTimer.Tick += (_, _) =>
        {
            _boundsTimer.Stop();
            StoreBounds();
            SettingsChanged?.Invoke();
        };

        PlaceInitially();
        SizeChanged += (_, _) => { Relayout(keepProgress: true); PositionStrip(); QueueBoundsSave(); };
        LocationChanged += (_, _) => { PositionStrip(); QueueBoundsSave(); };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch { /* the button was released already */ }
        };
        MouseWheel += (_, e) =>
        {
            if (!_s.Wheel) return;
            ScrollBy(-e.Delta / 120.0 * LineHeightPx);
            e.Handled = true;
        };
        Loaded += (_, _) =>
        {
            Apply(_s);
            _strip?.Show();
            PositionStrip();
        };
    }

    /// <summary>The phase, progress or speed changed (UI thread).</summary>
    public new event Action? StateChanged;

    /// <summary>The user changed something the module should save (bounds, speed, click-through).</summary>
    public event Action? SettingsChanged;

    public Phase State { get; private set; } = Phase.Idle;
    public string ScriptId { get; private set; } = "";
    public bool ExcludedFromCapture { get; private set; }
    public PrompterSettings Settings => _s;
    public IntPtr Handle => _hwnd;
    public IntPtr StripHandle => _strip == null ? IntPtr.Zero : new WindowInteropHelper(_strip).Handle;

    private double LineHeightPx => Math.Max(8, _s.FontSize * _s.LineSpacing);
    private double MaxOffset => Math.Max(0, _textHeight - LineHeightPx);

    /// <summary>Estimated seconds to read the whole script at the current speed.</summary>
    public double TotalSeconds => _words * 60.0 / Math.Max(1, _s.Wpm);

    public double Progress => MaxOffset <= 0 ? (State == Phase.Finished ? 1 : 0) : Math.Clamp(_offset / MaxOffset, 0, 1);
    public double RemainingSeconds => TotalSeconds * (1 - Progress);
    public int CountdownLeft => State == Phase.Countdown ? (int)Math.Ceiling(_countdownLeft) : 0;

    private double PixelsPerSecond => _words > 0 && _textHeight > 0 ? _textHeight / TotalSeconds : 0;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        SetExStyle(_hwnd, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, 0);
        _strip = new PrompterStrip(this) { Owner = this };
        _strip.SourceInitialized += (_, _) => ApplyWindowModes();
        ApplyWindowModes();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _boundsTimer.Stop();
        SetRendering(false);
        StoreBounds();
        base.OnClosed(e);
    }

    // ----- Content and look -----

    public void SetScript(string id, string text)
    {
        ScriptId = id;
        _text.Text = text.Length == 0 ? "This script is empty. Write something in Studio > Teleprompter." : text;
        _words = ScriptStore.CountWords(text);
        _offset = 0;
        State = Phase.Idle;
        SetRendering(false);
        ShowCountdown(0);
        Relayout(keepProgress: false);
        Report(force: true);
    }

    /// <summary>Applies new settings (look, speed, modes) without moving the text.</summary>
    public void Apply(PrompterSettings s)
    {
        _s = s;
        var (r, g, b) = StudioColor.Parse(s.TextColor);
        _text.Foreground = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        _back.Background = new SolidColorBrush(WpfColor.FromArgb((byte)Math.Round(s.BackOpacity * 255), 0, 0, 0));
        // A fully see-through background would let clicks fall through the gaps between the letters.
        if (s.BackOpacity < 0.01 && !s.ClickThrough) _back.Background = new SolidColorBrush(WpfColor.FromArgb(1, 0, 0, 0));
        _mirror.ScaleX = s.Mirror ? -1 : 1;
        _text.FontSize = s.FontSize;
        _text.LineHeight = LineHeightPx;
        _countdown.FontSize = Math.Clamp(s.FontSize * 2, 48, 160);
        Relayout(keepProgress: true);
        ApplyWindowModes();
        _strip?.Refresh();
        Report(force: true);
    }

    private void ApplyWindowModes()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_s.ClickThrough) SetExStyle(_hwnd, WS_EX_TRANSPARENT | WS_EX_LAYERED, 0);
        else SetExStyle(_hwnd, 0, WS_EX_TRANSPARENT);
        ExcludedFromCapture = SetCaptureExcluded(_hwnd, _s.HideFromCapture);
        IntPtr strip = StripHandle;
        if (strip != IntPtr.Zero)
        {
            SetExStyle(strip, WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, 0);
            SetCaptureExcluded(strip, _s.HideFromCapture);
        }
    }

    private void Relayout(bool keepProgress)
    {
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        if (double.IsNaN(width) || double.IsNaN(height)) return;
        double before = Progress;
        double margin = Math.Min(_s.Margin, Math.Max(0, (width - 120) / 2));
        _text.Width = Math.Max(60, width - margin * 2);
        Canvas.SetLeft(_text, margin);
        _text.Measure(new System.Windows.Size(_text.Width, double.PositiveInfinity));
        _textHeight = _text.DesiredSize.Height;
        _offset = keepProgress ? before * MaxOffset : Math.Min(_offset, MaxOffset);
        _highlightLine = -1;
        DrawGuide(width, height);
        UpdateScroll();
    }

    private void DrawGuide(double width, double height)
    {
        _guide.Children.Clear();
        if (!_s.Guide) return;
        double y = Math.Round(height * GuidePosition);
        var (r, g, b) = StudioColor.Parse(_s.TextColor);
        var brush = new SolidColorBrush(WpfColor.FromArgb(0xE0, r, g, b));
        var faint = new SolidColorBrush(WpfColor.FromArgb(0x38, r, g, b));
        _guide.Children.Add(new Line { X1 = 18, X2 = Math.Max(18, width - 18), Y1 = y + LineHeightPx / 2, Y2 = y + LineHeightPx / 2, Stroke = faint, StrokeThickness = 1 });
        _guide.Children.Add(new Polygon { Points = new PointCollection { new(4, y - 9), new(16, y), new(4, y + 9) }, Fill = brush });
        _guide.Children.Add(new Polygon { Points = new PointCollection { new(width - 4, y - 9), new(width - 16, y), new(width - 4, y + 9) }, Fill = brush });
    }

    private void UpdateScroll()
    {
        double height = ActualHeight > 0 ? ActualHeight : Height;
        double lh = LineHeightPx;
        // At offset 0 the first line sits on the reading line.
        _scroll.Y = Math.Round((height * GuidePosition - lh / 2 - _offset) * 4) / 4;

        if (!_s.Highlight)
        {
            if (_text.OpacityMask != null) _text.OpacityMask = null;
            _highlightLine = -1;
            return;
        }
        int line = (int)Math.Round(_offset / lh);
        if (line == _highlightLine && _text.OpacityMask != null) return;
        _highlightLine = line;
        double total = Math.Max(lh, _textHeight);
        double a = Math.Clamp(line * lh / total, 0, 1), z = Math.Clamp((line + 1) * lh / total, 0, 1);
        var dim = WpfColor.FromArgb(DimAlpha, 0, 0, 0);
        var full = WpfColor.FromArgb(0xFF, 0, 0, 0);
        _highlightMask.StartPoint = new WpfPoint(0, 0);
        _highlightMask.EndPoint = new WpfPoint(0, total);
        var stops = new GradientStopCollection
        {
            new(dim, 0), new(dim, a), new(full, a), new(full, z), new(dim, z), new(dim, 1)
        };
        _highlightMask.GradientStops = stops;
        if (_text.OpacityMask == null) _text.OpacityMask = _highlightMask;
    }

    // ----- Transport -----

    public void Toggle()
    {
        if (State is Phase.Playing or Phase.Countdown) Pause();
        else Start();
    }

    public void Start()
    {
        if (State is Phase.Playing or Phase.Countdown) return;
        if (State == Phase.Finished || _offset >= MaxOffset) _offset = 0;
        bool fromTop = _offset <= 0.5;
        if (fromTop && _s.Countdown > 0)
        {
            _countdownLeft = _s.Countdown;
            State = Phase.Countdown;
            ShowCountdown(_s.Countdown);
        }
        else
        {
            State = Phase.Playing;
        }
        UpdateScroll();
        SetRendering(true);
        Report(force: true);
    }

    public void Pause()
    {
        if (State is not (Phase.Playing or Phase.Countdown)) return;
        State = _offset <= 0.5 ? Phase.Idle : Phase.Paused;
        ShowCountdown(0);
        SetRendering(false);
        Report(force: true);
    }

    /// <summary>Back to the top. If it was running, it counts down and runs again.</summary>
    public void Restart()
    {
        bool wasRunning = State is Phase.Playing or Phase.Countdown;
        _offset = 0;
        State = Phase.Idle;
        ShowCountdown(0);
        SetRendering(false);
        UpdateScroll();
        if (wasRunning) Start();
        else Report(force: true);
    }

    /// <summary>Moves a number of lines (negative = back), snapping to whole lines.</summary>
    public void StepLines(int lines)
    {
        double lh = LineHeightPx;
        double target = (Math.Round(_offset / lh) + lines) * lh;
        _offset = Math.Clamp(target, 0, MaxOffset);
        if (State == Phase.Finished && _offset < MaxOffset) State = Phase.Paused;
        UpdateScroll();
        Report(force: true);
    }

    public void ScrollBy(double pixels)
    {
        _offset = Math.Clamp(_offset + pixels, 0, MaxOffset);
        if (State == Phase.Finished && _offset < MaxOffset) State = Phase.Paused;
        UpdateScroll();
        Report(force: false);
    }

    public void ChangeSpeed(int deltaWpm)
    {
        int next = Math.Clamp(_s.Wpm + deltaWpm, 40, 400);
        if (next == _s.Wpm) return;
        _s.Wpm = next;
        _strip?.Refresh();
        SettingsChanged?.Invoke();
        Report(force: true);
    }

    public void SetClickThrough(bool on)
    {
        if (_s.ClickThrough == on) return;
        _s.ClickThrough = on;
        Apply(_s);
        SettingsChanged?.Invoke();
    }

    private void SetRendering(bool on)
    {
        if (on == _rendering) return;
        _rendering = on;
        if (on)
        {
            _lastTick = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
        }
        _strip?.Refresh();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTick, 0, 0.25);
        _lastTick = now;
        if (State == Phase.Countdown)
        {
            _countdownLeft -= dt;
            if (_countdownLeft <= 0)
            {
                State = Phase.Playing;
                ShowCountdown(0);
                Report(force: true);
            }
            else
            {
                ShowCountdown((int)Math.Ceiling(_countdownLeft));
            }
            return;
        }
        if (State != Phase.Playing) return;
        _offset += PixelsPerSecond * dt;
        if (_offset >= MaxOffset)
        {
            _offset = MaxOffset;
            State = Phase.Finished;
            UpdateScroll();
            SetRendering(false);
            Report(force: true);
            return;
        }
        UpdateScroll();
        Report(force: false);
    }

    private int _shownCountdown = -1;

    private void ShowCountdown(int seconds)
    {
        if (seconds == _shownCountdown) return;
        _shownCountdown = seconds;
        var visible = seconds > 0 ? Visibility.Visible : Visibility.Collapsed;
        _countdownBack.Visibility = visible;
        _countdown.Visibility = visible;
        if (seconds > 0)
        {
            _countdown.Text = seconds.ToString();
            StateChanged?.Invoke();
        }
    }

    private void Report(bool force)
    {
        if (_closing) return;
        double now = _clock.Elapsed.TotalSeconds;
        if (!force && now - _lastReport < 0.5) return;
        _lastReport = now;
        if (force) _strip?.Refresh();
        StateChanged?.Invoke();
    }

    // ----- Placement -----

    private void PlaceInitially()
    {
        Width = _s.Width;
        Height = _s.Height;
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        Width = Math.Min(Width, vw);
        Height = Math.Min(Height, vh);
        var work = SystemParameters.WorkArea;
        double x = _s.X ?? work.Left + (work.Width - Width) / 2;
        double y = _s.Y ?? work.Top + 24;
        Left = Math.Clamp(x, vx, Math.Max(vx, vx + vw - Width));
        Top = Math.Clamp(y, vy, Math.Max(vy, vy + vh - Height));
    }

    private void QueueBoundsSave()
    {
        if (_closing || !IsLoaded) return;
        _boundsTimer.Stop();
        _boundsTimer.Start();
    }

    private void StoreBounds()
    {
        if (WindowState != WindowState.Normal || double.IsNaN(Left) || double.IsNaN(Top)) return;
        _s.X = Left;
        _s.Y = Top;
        if (ActualWidth >= MinWidth) _s.Width = ActualWidth;
        if (ActualHeight >= MinHeight) _s.Height = ActualHeight;
    }

    private void PositionStrip()
    {
        if (_strip == null || !_strip.IsLoaded || _strip.Dragging) return;
        _strip.Left = Left + (ActualWidth - _strip.ActualWidth) / 2;
        _strip.Top = Top + 8;
    }

    /// <summary>Moves the window by a screen-pixel delta from a start position (used by the strip's drag handle).</summary>
    internal void MoveTo(double left, double top)
    {
        Left = left;
        Top = top;
    }
}

/// <summary>
/// The teleprompter's control strip: a small never-activated window owned by the prompter, so it stays
/// clickable while the prompter itself is click-through. Drag its handle to move both.
/// </summary>
internal sealed class PrompterStrip : Window
{
    private static readonly System.Windows.Media.FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly PrompterWindow _p;
    private readonly TextBlock _playGlyph;
    private readonly TextBlock _speed = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, FontWeight = FontWeights.SemiBold, MinWidth = 62, TextAlignment = TextAlignment.Center };
    private readonly Border _through;
    private readonly Border _panel;
    private POINT _dragStart;
    private double _dragLeft, _dragTop;

    public PrompterStrip(PrompterWindow prompter)
    {
        _p = prompter;
        Title = "MultiKey Teleprompter controls";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = WpfBrushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        Opacity = 0.6;

        var fore = new SolidColorBrush(WpfColor.FromRgb(0xF2, 0xF2, 0xF2));
        _speed.Foreground = fore;
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        var handle = Button("\uE7C2", "Drag to move the teleprompter", null, fore);
        handle.Cursor = WpfCursors.SizeAll;
        handle.MouseLeftButtonDown += (_, e) =>
        {
            GetCursorPos(out _dragStart);
            _dragLeft = _p.Left;
            _dragTop = _p.Top;
            Dragging = true;
            handle.CaptureMouse();
            e.Handled = true;
        };
        handle.MouseMove += (_, _) =>
        {
            if (!Dragging) return;
            GetCursorPos(out var now);
            var dpi = VisualTreeHelper.GetDpi(this);
            double dx = (now.X - _dragStart.X) / dpi.DpiScaleX, dy = (now.Y - _dragStart.Y) / dpi.DpiScaleY;
            _p.MoveTo(_dragLeft + dx, _dragTop + dy);
            Left = _p.Left + (_p.ActualWidth - ActualWidth) / 2;
            Top = _p.Top + 8;
        };
        handle.MouseLeftButtonUp += (_, _) =>
        {
            Dragging = false;
            handle.ReleaseMouseCapture();
        };
        handle.LostMouseCapture += (_, _) => Dragging = false;
        row.Children.Add(handle);

        row.Children.Add(Button("\uE72C", "Restart from the top", () => _p.Restart(), fore));
        row.Children.Add(Button("\uE70E", "Back one line", () => _p.StepLines(-1), fore));
        var play = Button("\uE768", "Start or pause", () => _p.Toggle(), fore);
        _playGlyph = (TextBlock)play.Child;
        row.Children.Add(play);
        row.Children.Add(Button("\uE70D", "Forward one line", () => _p.StepLines(1), fore));
        row.Children.Add(Button("\uE949", "Slower", () => _p.ChangeSpeed(-10), fore));
        row.Children.Add(_speed);
        row.Children.Add(Button("\uE948", "Faster", () => _p.ChangeSpeed(10), fore));
        _through = Button("\uE962", "Click-through: clicks go to the app underneath", () => _p.SetClickThrough(!_p.Settings.ClickThrough), fore);
        row.Children.Add(_through);
        row.Children.Add(Button("\uE711", "Close the teleprompter", () => _p.Close(), fore));

        _panel = new Border
        {
            Background = new SolidColorBrush(WpfColor.FromArgb(0xE6, 0x16, 0x16, 0x16)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Child = row
        };
        Content = _panel;
        MouseEnter += (_, _) => Opacity = 1;
        MouseLeave += (_, _) => { if (!Dragging) Opacity = 0.6; };
        Refresh();
    }

    public bool Dragging { get; private set; }

    public void Refresh()
    {
        bool running = _p.State is PrompterWindow.Phase.Playing or PrompterWindow.Phase.Countdown;
        _playGlyph.Text = running ? "\uE769" : "\uE768";
        _speed.Text = _p.Settings.Wpm + " wpm";
        _through.Background = _p.Settings.ClickThrough
            ? new SolidColorBrush(WpfColor.FromArgb(0x66, 0xFF, 0xFF, 0xFF))
            : WpfBrushes.Transparent;
    }

    private static Border Button(string glyph, string tip, Action? click, System.Windows.Media.Brush fore)
    {
        var b = new Border
        {
            Width = 30, Height = 28, CornerRadius = new CornerRadius(6), Background = WpfBrushes.Transparent, Cursor = WpfCursors.Hand, ToolTip = tip,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = IconFont, FontSize = 14, Foreground = fore,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        var hover = new SolidColorBrush(WpfColor.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        System.Windows.Media.Brush? rest = null;
        b.MouseEnter += (_, _) => { rest = b.Background; b.Background = hover; };
        b.MouseLeave += (_, _) => { if (ReferenceEquals(b.Background, hover)) b.Background = rest ?? WpfBrushes.Transparent; };
        if (click != null)
        {
            b.MouseLeftButtonDown += (_, e) => e.Handled = true;
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                click();
            };
        }
        return b;
    }
}
