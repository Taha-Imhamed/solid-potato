using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBorder = System.Windows.Controls.Border;

namespace MultiKeyDashboard.Modules.Clipboard;

/// <summary>
/// The quick clipboard popup: a small borderless topmost WPF list near the mouse pointer (no WebView, opens instantly).
/// Type to filter, Up/Down to move, Enter to paste into the window that was active before, Esc or clicking away closes.
/// </summary>
internal sealed class ClipPopup : Window
{
    // Colours follow the dashboard theme: light = white with blue, dark = black with green.
    private static WpfBrush PanelBg = null!, PanelBorder = null!, TextBrush = null!, Muted = null!, Dim = null!, SelectedBg = null!,
        SelectedBorder = null!, Accent = null!, AccentText = null!, IconBg = null!, ChipBg = null!;
    private static bool _shadowLight;

    private static void ApplyTheme(bool light)
    {
        _shadowLight = light;
        if (light)
        {
            PanelBg = Brush("#FFFFFF"); PanelBorder = Brush("#E5E7EB"); TextBrush = Brush("#111827"); Muted = Brush("#4B5563");
            Dim = Brush("#6B7280"); SelectedBg = Brush("#EBF1FD"); SelectedBorder = Brush("#93B4F5"); Accent = Brush("#2563EB");
            AccentText = Brush("#1D4ED8"); IconBg = Brush("#EEF3FE"); ChipBg = Brush("#F3F4F6");
        }
        else
        {
            PanelBg = Brush("#111111"); PanelBorder = Brush("#262626"); TextBrush = Brush("#EDEDED"); Muted = Brush("#A1A1A1");
            Dim = Brush("#8B8B8B"); SelectedBg = Brush("#13261A"); SelectedBorder = Brush("#1F7A40"); Accent = Brush("#22C55E");
            AccentText = Brush("#4ADE80"); IconBg = Brush("#16241B"); ChipBg = Brush("#1C1C1C");
        }
    }
    private static readonly System.Windows.Media.FontFamily Font = new("Segoe UI Variable Text, Segoe UI");

    // Lucide icons (ISC licence) as WPF path data, 24x24.
    private const string IconText = "M4 7 V4 H20 V7 M9 20 H15 M12 4 V20";
    private const string IconLink = "M10 13 A5 5 0 0 0 17.54 13.54 L20.54 10.54 A5 5 0 0 0 13.47 3.47 L11.75 5.18 M14 11 A5 5 0 0 0 6.46 10.46 L3.46 13.46 A5 5 0 0 0 10.53 20.53 L12.24 18.82";
    private const string IconImage = "M5 3 H19 A2 2 0 0 1 21 5 V19 A2 2 0 0 1 19 21 H5 A2 2 0 0 1 3 19 V5 A2 2 0 0 1 5 3 Z M7 9 A2 2 0 1 0 11 9 A2 2 0 1 0 7 9 M21 15 L17.914 11.914 A2 2 0 0 0 15.086 11.914 L6 21";
    private const string IconFolder = "M20 20 A2 2 0 0 0 22 18 V8 A2 2 0 0 0 20 6 H12.1 A2 2 0 0 1 10.41 5.1 L9.6 3.9 A2 2 0 0 0 7.93 3 H4 A2 2 0 0 0 2 5 V18 A2 2 0 0 0 4 20 Z";
    private const string IconSearch = "M3 11 A8 8 0 1 0 19 11 A8 8 0 1 0 3 11 M21 21 L16.7 16.7";
    private const string IconPin = "M12 17 V22 M9 10.76 A2 2 0 0 1 7.89 12.55 L6.11 13.45 A2 2 0 0 0 5 15.24 V16 A1 1 0 0 0 6 17 H18 A1 1 0 0 0 19 16 V15.24 A2 2 0 0 0 17.89 13.45 L16.11 12.55 A2 2 0 0 1 15 10.76 V7 A1 1 0 0 1 16 6 A2 2 0 0 0 16 2 H8 A2 2 0 0 0 8 6 A1 1 0 0 1 9 7 Z";

    private readonly List<ClipEntry> _all;
    private readonly Action<ClipEntry> _pick;
    private readonly WpfTextBox _input;
    private readonly TextBlock _placeholder;
    private readonly StackPanel _list;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _empty;
    private readonly List<(ClipEntry Entry, WpfBorder Row)> _rows = new();
    private int _selected;
    private bool _done;

    public ClipPopup(List<ClipEntry> entries, Action<ClipEntry> pick, bool light)
    {
        ApplyTheme(light);
        _all = entries;
        _pick = pick;

        Title = "MultiKey Clipboard";
        Width = 440;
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

        _input = new WpfTextBox
        {
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = TextBrush,
            CaretBrush = Accent,
            SelectionBrush = Accent,
            FontSize = 14.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0)
        };
        _input.TextChanged += (_, _) => Refresh();
        _placeholder = new TextBlock
        {
            Text = "Search clipboard history",
            Foreground = Dim,
            FontSize = 14.5,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        };
        var inputHost = new Grid();
        inputHost.Children.Add(_placeholder);
        inputHost.Children.Add(_input);

        var searchRow = new DockPanel { Margin = new Thickness(14, 12, 12, 12), LastChildFill = true };
        var searchIcon = MkIcon(IconSearch, Muted, 17);
        searchIcon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(searchIcon, Dock.Left);
        var count = Chip($"{entries.Count}");
        DockPanel.SetDock(count, Dock.Right);
        searchRow.Children.Add(searchIcon);
        searchRow.Children.Add(count);
        searchRow.Children.Add(inputHost);

        _list = new StackPanel { Margin = new Thickness(6, 6, 6, 6) };
        _scroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
        _empty = new TextBlock
        {
            Text = "Nothing matches.",
            Foreground = Muted,
            FontSize = 12.5,
            Margin = new Thickness(16, 18, 16, 20),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var footer = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(14, 9, 14, 10) };
        footer.Children.Add(Chip("Enter"));
        footer.Children.Add(Hint("paste"));
        footer.Children.Add(Chip("Up/Down"));
        footer.Children.Add(Hint("move"));
        footer.Children.Add(Chip("Esc"));
        footer.Children.Add(Hint("close"));

        var layout = new DockPanel();
        var top = new WpfBorder { Child = searchRow, BorderBrush = PanelBorder, BorderThickness = new Thickness(0, 0, 0, 1) };
        var bottom = new WpfBorder { Child = footer, BorderBrush = PanelBorder, BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(top);
        layout.Children.Add(bottom);
        var middle = new Grid();
        middle.Children.Add(_scroll);
        middle.Children.Add(_empty);
        layout.Children.Add(middle);

        Content = new WpfBorder
        {
            Margin = new Thickness(16),
            Background = PanelBg,
            BorderBrush = PanelBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = layout,
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = _shadowLight ? 0.2 : 0.55, Color = Colors.Black }
        };

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => CloseOnce();
        Loaded += (_, _) =>
        {
            PlaceNearCursor();
            _input.Focus();
        };
        Refresh();
    }

    private void PlaceNearCursor()
    {
        if (!ClipNative.GetCursorPos(out var p)) return;
        var source = PresentationSource.FromVisual(this);
        Matrix fromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y)).WorkingArea;
        var cursor = fromDevice.Transform(new System.Windows.Point(p.X, p.Y));
        var topLeft = fromDevice.Transform(new System.Windows.Point(screen.Left, screen.Top));
        var bottomRight = fromDevice.Transform(new System.Windows.Point(screen.Right, screen.Bottom));
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 520;
        double left = cursor.X - 30;
        double topPos = cursor.Y + 6;
        if (left + w > bottomRight.X) left = bottomRight.X - w;
        if (topPos + h > bottomRight.Y) topPos = Math.Max(topLeft.Y, cursor.Y - h - 6);
        Left = Math.Max(topLeft.X, left);
        Top = Math.Max(topLeft.Y, topPos);
    }

    private void OnKey(object sender, WpfKeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                CloseOnce();
                break;
            case Key.Down:
                e.Handled = true;
                Select(_selected + 1);
                break;
            case Key.Up:
                e.Handled = true;
                Select(_selected - 1);
                break;
            case Key.PageDown:
                e.Handled = true;
                Select(_selected + 6);
                break;
            case Key.PageUp:
                e.Handled = true;
                Select(_selected - 6);
                break;
            case Key.Enter:
                e.Handled = true;
                PickSelected();
                break;
        }
    }

    private void PickSelected()
    {
        if (_selected < 0 || _selected >= _rows.Count) return;
        var entry = _rows[_selected].Entry;
        _done = true;
        Close();
        _pick(entry);
    }

    private void CloseOnce()
    {
        if (_done) return;
        _done = true;
        try { Close(); } catch (InvalidOperationException) { }
    }

    private void Refresh()
    {
        string q = _input.Text.Trim();
        _placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        IEnumerable<ClipEntry> items = _all;
        if (q.Length > 0)
        {
            items = items.Where(e => Matches(e, q));
        }

        _list.Children.Clear();
        _rows.Clear();
        foreach (var entry in items.Take(60))
        {
            var row = Row(entry);
            int index = _rows.Count;
            row.MouseLeftButtonUp += (_, _) => { _selected = index; PickSelected(); };
            row.MouseEnter += (_, _) => Select(index, scroll: false);
            _rows.Add((entry, row));
            _list.Children.Add(row);
        }
        _empty.Text = _all.Count == 0 ? "Your clipboard history is empty." : "Nothing matches.";
        _empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Select(0);
    }

    private static bool Matches(ClipEntry e, string q)
    {
        var cmp = StringComparison.OrdinalIgnoreCase;
        if (e.Text != null && e.Text.Contains(q, cmp)) return true;
        if (e.Files != null && e.Files.Any(f => f.Contains(q, cmp))) return true;
        if (e.SourceApp != null && e.SourceApp.Contains(q, cmp)) return true;
        return e.Kind.Contains(q, cmp);
    }

    private void Select(int index, bool scroll = true)
    {
        if (_rows.Count == 0) { _selected = -1; return; }
        index = Math.Clamp(index, 0, _rows.Count - 1);
        for (int i = 0; i < _rows.Count; i++)
        {
            bool on = i == index;
            _rows[i].Row.Background = on ? SelectedBg : System.Windows.Media.Brushes.Transparent;
            _rows[i].Row.BorderBrush = on ? SelectedBorder : System.Windows.Media.Brushes.Transparent;
        }
        _selected = index;
        if (scroll) _rows[index].Row.BringIntoView();
    }

    private WpfBorder Row(ClipEntry e)
    {
        FrameworkElement lead;
        if (e.Kind == "image" && e.Thumb != null && Decode(e.Thumb) is { } thumb)
        {
            lead = new WpfBorder
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = new ImageBrush(thumb) { Stretch = Stretch.UniformToFill }
            };
        }
        else
        {
            string data = e.Kind switch { "link" => IconLink, "image" => IconImage, "files" => IconFolder, _ => IconText };
            lead = new WpfBorder
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = IconBg,
                Child = MkIcon(data, AccentText, 16)
            };
        }
        lead.Margin = new Thickness(0, 0, 11, 0);
        lead.VerticalAlignment = VerticalAlignment.Center;

        var title = new TextBlock
        {
            Text = Preview(e),
            Foreground = TextBrush,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        var meta = new TextBlock
        {
            Text = Meta(e),
            Foreground = Dim,
            FontSize = 11.5,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(meta);

        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(lead, Dock.Left);
        dock.Children.Add(lead);
        if (e.Pinned)
        {
            var pin = MkIcon(IconPin, Accent, 14);
            pin.Margin = new Thickness(8, 0, 2, 0);
            DockPanel.SetDock(pin, Dock.Right);
            dock.Children.Add(pin);
        }
        dock.Children.Add(text);

        return new WpfBorder
        {
            Child = dock,
            Padding = new Thickness(9, 7, 10, 7),
            Margin = new Thickness(0, 1, 0, 1),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            BorderBrush = System.Windows.Media.Brushes.Transparent,
            Background = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand
        };
    }

    internal static string Preview(ClipEntry e) => e.Kind switch
    {
        "image" => $"Image  {e.Width} x {e.Height}",
        "files" => e.Files is { Count: > 0 } f
            ? (f.Count == 1 ? System.IO.Path.GetFileName(f[0].TrimEnd('\\')) : $"{System.IO.Path.GetFileName(f[0].TrimEnd('\\'))} and {f.Count - 1} more")
            : "Files",
        _ => OneLine(e.Text ?? "")
    };

    private static string OneLine(string s)
    {
        s = s.Trim();
        if (s.Length > 300) s = s[..300];
        return string.Join(" ", s.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
    }

    private static string Meta(ClipEntry e)
    {
        string kind = e.Kind switch { "link" => "Link", "image" => "Image", "files" => "Files", _ => "Text" };
        var parts = new List<string> { kind };
        if (!string.IsNullOrEmpty(e.SourceApp)) parts.Add(e.SourceApp);
        parts.Add(Ago(e.Time));
        return string.Join("  ·  ", parts);
    }

    internal static string Ago(DateTime utc)
    {
        var s = (DateTime.UtcNow - utc).TotalSeconds;
        if (s < 45) return "just now";
        if (s < 3600) return $"{Math.Max(1, (int)(s / 60))} min ago";
        if (s < 86400) return $"{(int)(s / 3600)} h ago";
        int d = (int)(s / 86400);
        return d == 1 ? "yesterday" : $"{d} days ago";
    }

    private static BitmapSource? Decode(string base64)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static FrameworkElement MkIcon(string data, WpfBrush stroke, double size)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = stroke,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        return new Viewbox
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 24, Height = 24, Children = { path } }
        };
    }

    private static WpfBorder Chip(string text) => new()
    {
        Background = ChipBg,
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 2),
        Margin = new Thickness(0, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Foreground = Muted, FontSize = 11, FontWeight = FontWeights.SemiBold }
    };

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Dim,
        FontSize = 11.5,
        Margin = new Thickness(0, 0, 14, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
