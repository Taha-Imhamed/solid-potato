using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfImage = System.Windows.Controls.Image;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfHAlign = System.Windows.HorizontalAlignment;
using WpfPoint = System.Windows.Point;

namespace MultiKeyDashboard.Modules.Launcher;

/// <summary>
/// The quick-search popup: a borderless, topmost, dark WPF window (no WebView, so it opens instantly)
/// centered near the top of the active monitor. Up/Down move, Enter opens, Esc or clicking away closes.
/// </summary>
internal sealed class SearchPopup : Window
{
    private static readonly WpfBrush Panel = Brush("#15181F");
    private static readonly WpfBrush Border = Brush("#2A3040");
    private static readonly WpfBrush Text = Brush("#E9ECF3");
    private static readonly WpfBrush Muted = Brush("#9AA2B4");
    private static readonly WpfBrush Dim = Brush("#646D80");
    private static readonly WpfBrush Selected = Brush("#222A44");
    private static readonly WpfBrush SelectedBorder = Brush("#5563D6");
    private static readonly WpfBrush Accent = Brush("#6C7BFF");
    private static readonly WpfBrush ChipBg = Brush("#1F2431");
    private static readonly System.Windows.Media.FontFamily Font = new("Segoe UI Variable Text, Segoe UI");
    private static readonly System.Windows.Media.FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");

    private readonly Func<string, List<SearchItem>> _search;
    private readonly Func<List<SearchItem>> _defaults;
    private readonly Action<SearchItem> _open;
    private readonly ShellIconCache _icons;
    private readonly WpfTextBox _input;
    private readonly TextBlock _placeholder;
    private readonly StackPanel _list;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _footer;
    private readonly List<(SearchItem Item, System.Windows.Controls.Border Row)> _rows = new();
    private int _selected;
    private bool _closingForLaunch;

    public SearchPopup(Func<string, List<SearchItem>> search, Func<List<SearchItem>> defaults, Action<SearchItem> open, ShellIconCache icons)
    {
        _search = search;
        _defaults = defaults;
        _open = open;
        _icons = icons;

        Title = "MultiKey Search";
        Width = 700;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = Font;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        // Search row.
        var searchIcon = new Viewbox
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(4, 0, 14, 0),
            Child = new Canvas
            {
                Width = 24,
                Height = 24,
                Children =
                {
                    new Ellipse { Width = 16, Height = 16, Stroke = Muted, StrokeThickness = 2, Margin = new Thickness(3, 3, 0, 0) },
                    new Line { X1 = 21, Y1 = 21, X2 = 16.65, Y2 = 16.65, Stroke = Muted, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }
                }
            }
        };

        _input = new WpfTextBox
        {
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Text,
            CaretBrush = Accent,
            SelectionBrush = Accent,
            FontSize = 21,
            FontFamily = DisplayFont,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0)
        };
        _input.TextChanged += (_, _) => Refresh();

        _placeholder = new TextBlock
        {
            Text = "Search apps, games, favourites, or type a URL",
            Foreground = Dim,
            FontSize = 21,
            FontFamily = DisplayFont,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        };

        var inputHost = new Grid();
        inputHost.Children.Add(_placeholder);
        inputHost.Children.Add(_input);

        var escHint = Chip("Esc");
        var searchRow = new DockPanel { Margin = new Thickness(20, 16, 18, 16), LastChildFill = true };
        DockPanel.SetDock(searchIcon, Dock.Left);
        DockPanel.SetDock(escHint, Dock.Right);
        searchRow.Children.Add(searchIcon);
        searchRow.Children.Add(escHint);
        searchRow.Children.Add(inputHost);

        _list = new StackPanel { Margin = new Thickness(10, 6, 10, 6) };
        _scroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 470,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };

        _footer = new TextBlock { Foreground = Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var footer = new DockPanel { Margin = new Thickness(20, 9, 18, 10) };
        var keys = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        keys.Children.Add(Chip("↑↓"));
        keys.Children.Add(new TextBlock { Text = " move   ", Foreground = Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        keys.Children.Add(Chip("Enter"));
        keys.Children.Add(new TextBlock { Text = " open", Foreground = Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(keys, Dock.Right);
        footer.Children.Add(keys);
        footer.Children.Add(_footer);

        var stack = new StackPanel();
        stack.Children.Add(searchRow);
        stack.Children.Add(new System.Windows.Shapes.Rectangle { Height = 1, Fill = Border });
        stack.Children.Add(_scroll);
        stack.Children.Add(new System.Windows.Shapes.Rectangle { Height = 1, Fill = Brush("#1C212C") });
        stack.Children.Add(footer);

        Content = new System.Windows.Controls.Border
        {
            Margin = new Thickness(26),
            Background = Panel,
            BorderBrush = Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Direction = 270, Opacity = 0.6, Color = Colors.Black }
        };

        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += (_, _) =>
        {
            if (!IsVisible) return;
            // Opened without user input to this process (a macro key, the dashboard button), Windows' foreground
            // lock can hand focus straight back to the previous window. Nobody clicks away within half a second,
            // so take focus back a couple of times; later deactivations (a click elsewhere) close the popup.
            if (DateTime.UtcNow - _shownAt < TimeSpan.FromMilliseconds(600) && _refocusAttempts < 3)
            {
                _refocusAttempts++;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!IsVisible) return;
                    var hwnd = new WindowInteropHelper(this).Handle;
                    ForceForeground(hwnd);
                    Activate();
                    _input.Focus();
                    Keyboard.Focus(_input);
                }, System.Windows.Threading.DispatcherPriority.Input);
                return;
            }
            HidePopup();
        };
    }

    private DateTime _shownAt;
    private int _refocusAttempts;

    public bool IsOpen => IsVisible;

    /// <summary>Shows the popup on the monitor of the foreground window (or the mouse), focused and empty.</summary>
    public void ShowPopup(string query = "")
    {
        IntPtr foreground = GetForegroundWindow();
        var hwnd = new WindowInteropHelper(this).EnsureHandle();

        _input.Text = query;
        _input.CaretIndex = query.Length;
        Refresh();
        PlaceOnActiveMonitor(hwnd, foreground);

        _shownAt = DateTime.UtcNow;
        _refocusAttempts = 0;
        Show();
        Activate();
        if (GetForegroundWindow() != hwnd) ForceForeground(hwnd);
        _input.Focus();
        Keyboard.Focus(_input);
        _input.SelectAll();
    }

    public void HidePopup()
    {
        Hide();
        _input.Text = "";
    }

    private void PlaceOnActiveMonitor(IntPtr hwnd, IntPtr foreground)
    {
        try
        {
            var screen = foreground != IntPtr.Zero && foreground != hwnd
                ? System.Windows.Forms.Screen.FromHandle(foreground)
                : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            var area = screen.WorkingArea;

            uint dpi = 96;
            try
            {
                IntPtr monitor = MonitorFromPoint(new NativePoint { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }, 2);
                if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0) dpi = dpiX;
            }
            catch
            {
                // Older Windows: assume 96 DPI.
            }

            double scale = dpi / 96.0;
            int widthPx = (int)Math.Round(Width * scale);
            int x = area.Left + (area.Width - widthPx) / 2;
            int y = area.Top + (int)(area.Height * 0.18);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
        }
        catch
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void OnPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                HidePopup();
                e.Handled = true;
                break;
            case Key.Down:
                Select(_selected + 1);
                e.Handled = true;
                break;
            case Key.Up:
                Select(_selected - 1);
                e.Handled = true;
                break;
            case Key.PageDown:
                Select(_selected + 6);
                e.Handled = true;
                break;
            case Key.PageUp:
                Select(_selected - 6);
                e.Handled = true;
                break;
            case Key.Enter:
                OpenSelected();
                e.Handled = true;
                break;
        }
    }

    private void OpenSelected()
    {
        if (_selected < 0 || _selected >= _rows.Count) return;
        var item = _rows[_selected].Item;
        _closingForLaunch = true;
        HidePopup();
        _closingForLaunch = false;
        _open(item);
    }

    public bool IsLaunching => _closingForLaunch;

    private void Refresh()
    {
        string query = _input.Text.Trim();
        _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _list.Children.Clear();
        _rows.Clear();

        List<SearchItem> items;
        if (query.Length == 0)
        {
            items = _defaults();
            if (items.Count > 0) _list.Children.Add(Header(items.Any(i => i.IsRecent) ? "Recent and favourites" : "Favourites"));
            _footer.Text = items.Count == 0 ? "Start typing to search" : "";
        }
        else
        {
            items = _search(query);
            int count = items.Count(i => i.Kind != "web");
            _footer.Text = count == 0 ? "No matches" : count == 1 ? "1 result" : $"{count} results";
        }

        foreach (var item in items) AddRow(item);
        _selected = 0;
        UpdateSelection();
        _scroll.ScrollToTop();
    }

    private void AddRow(SearchItem item)
    {
        var iconHost = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 14, 0) };
        var fallback = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(HueColor(item.Title)),
            Child = new TextBlock
            {
                Text = Initial(item),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.SemiBold,
                FontSize = 15,
                HorizontalAlignment = WpfHAlign.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var image = new WpfImage { Width = 32, Height = 32, Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        image.Clip = new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7);
        iconHost.Children.Add(fallback);
        iconHost.Children.Add(image);

        if (!string.IsNullOrEmpty(item.IconSource))
        {
            var cached = _icons.Peek(item.IconSource);
            if (cached != null) SetImage(image, fallback, cached);
            else if (!_icons.Has(item.IconSource))
            {
                _ = _icons.GetImageAsync(item.IconSource).ContinueWith(t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
                        Dispatcher.BeginInvoke(() => SetImage(image, fallback, t.Result));
                }, TaskScheduler.Default);
            }
        }

        var title = new TextBlock { Text = item.Title, Foreground = Text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var subtitle = new TextBlock { Text = item.Subtitle, Foreground = Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        if (!string.IsNullOrEmpty(item.Subtitle)) texts.Children.Add(subtitle);

        var badge = Chip(KindLabel(item.Kind));
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Margin = new Thickness(12, 0, 0, 0);

        var grid = new DockPanel();
        DockPanel.SetDock(iconHost, Dock.Left);
        DockPanel.SetDock(badge, Dock.Right);
        grid.Children.Add(iconHost);
        grid.Children.Add(badge);
        grid.Children.Add(texts);

        var row = new System.Windows.Controls.Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 12, 8),
            Margin = new Thickness(0, 1, 0, 1),
            BorderThickness = new Thickness(1),
            BorderBrush = System.Windows.Media.Brushes.Transparent,
            Background = System.Windows.Media.Brushes.Transparent,
            Child = grid,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        int index = _rows.Count;
        row.MouseEnter += (_, _) =>
        {
            if (_selected != index) { _selected = index; UpdateSelection(scroll: false); }
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            _selected = index;
            OpenSelected();
        };
        _rows.Add((item, row));
        _list.Children.Add(row);
    }

    private static void SetImage(WpfImage image, UIElement fallback, ImageSource source)
    {
        image.Source = source;
        image.Visibility = Visibility.Visible;
        fallback.Visibility = Visibility.Collapsed;
    }

    private void Select(int index)
    {
        if (_rows.Count == 0) return;
        _selected = Math.Clamp(index, 0, _rows.Count - 1);
        UpdateSelection();
    }

    private void UpdateSelection(bool scroll = true)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i].Row;
            bool on = i == _selected;
            row.Background = on ? Selected : System.Windows.Media.Brushes.Transparent;
            row.BorderBrush = on ? SelectedBorder : System.Windows.Media.Brushes.Transparent;
        }
        if (scroll && _selected >= 0 && _selected < _rows.Count) _rows[_selected].Row.BringIntoView();
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        Foreground = Dim,
        FontSize = 10.5,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(12, 6, 0, 6)
    };

    private static System.Windows.Controls.Border Chip(string text) => new()
    {
        Background = ChipBg,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(7, 2, 7, 3),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = Muted, FontSize = 11, FontWeight = FontWeights.SemiBold }
    };

    private static string KindLabel(string kind) => kind switch
    {
        "favourite" => "Favourite",
        "app" => "App",
        "store" => "Store app",
        "game" => "Game",
        "group" => "Group",
        "url" => "Website",
        "path" => "Path",
        "web" => "Web search",
        "recent" => "Recent",
        _ => kind
    };

    private static string Initial(SearchItem item)
    {
        if (item.Kind is "url" or "web") return "↗";
        var c = item.Title.FirstOrDefault(char.IsLetterOrDigit);
        return c == default ? "?" : char.ToUpperInvariant(c).ToString();
    }

    private static WpfColor HueColor(string text)
    {
        int hash = 0;
        foreach (char c in text) hash = hash * 31 + c;
        double hue = Math.Abs(hash % 360);
        return FromHsl(hue, 0.45, 0.42);
    }

    private static WpfColor FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return WpfColor.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    // ---------- Win32 ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);


    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>Opened from a macro key, Windows may refuse focus: briefly join the foreground thread's input.</summary>
    private static void ForceForeground(IntPtr hwnd)
    {
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, IntPtr.Zero);
        uint thisThread = GetCurrentThreadId();
        if (foregroundThread != 0 && foregroundThread != thisThread)
        {
            AttachThreadInput(thisThread, foregroundThread, true);
            SetForegroundWindow(hwnd);
            AttachThreadInput(thisThread, foregroundThread, false);
        }
        else
        {
            SetForegroundWindow(hwnd);
        }
    }
}
