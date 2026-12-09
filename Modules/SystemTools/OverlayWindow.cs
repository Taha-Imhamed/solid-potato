using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfFontFamily = System.Windows.Media.FontFamily;

namespace MultiKeyDashboard.Modules.SystemTools;

internal sealed class OverlayData
{
    public double Cpu { get; init; }
    public double? CpuTemp { get; init; }
    public double Gpu { get; init; }
    public double? GpuTemp { get; init; }
    public ulong RamUsed { get; init; }
    public ulong RamTotal { get; init; }
    public double? Fps { get; init; }
    /// <summary>Shown instead of the FPS value (e.g. "admin").</summary>
    public string? FpsNote { get; init; }
}

/// <summary>
/// Small always-on-top stats panel in a screen corner. Click-through and never activated
/// (WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE), so it never steals
/// focus from a game and the mouse goes straight through it. Built in code (no XAML).
/// </summary>
internal sealed class OverlayWindow : Window
{
    private static readonly WpfBrush LabelBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0x9A, 0xA2, 0xB4)));
    private static readonly WpfBrush ValueBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0xE9, 0xEC, 0xF3)));
    private static readonly WpfBrush AccentBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0xB3, 0xBB, 0xFF)));
    private static readonly WpfBrush WarnBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0xF4, 0xB7, 0x40)));
    private static readonly WpfBrush BadBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0xF2, 0x6B, 0x6B)));
    private static readonly WpfBrush GoodBrush = Freeze(new WpfBrush(WpfColor.FromRgb(0x3D, 0xDC, 0x97)));

    private readonly StackPanel _rows = new();
    private readonly Dictionary<string, (TextBlock Main, TextBlock Extra, FrameworkElement Row)> _cells = new();
    private string _position = "top-right";
    private DateTime _lastTopmost = DateTime.MinValue;

    public OverlayWindow()
    {
        Title = "MultiKey Dashboard overlay";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Focusable = false;
        IsHitTestVisible = false;
        UseLayoutRounding = true;

        _rows.Orientation = System.Windows.Controls.Orientation.Vertical;
        AddRow("cpu", "CPU");
        AddRow("gpu", "GPU");
        AddRow("ram", "RAM");
        AddRow("fps", "FPS");

        Content = new Border
        {
            Background = new WpfBrush(WpfColor.FromArgb(0xD9, 0x0B, 0x0D, 0x12)),
            BorderBrush = new WpfBrush(WpfColor.FromArgb(0x40, 0x6C, 0x7B, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 12, 8),
            Child = _rows
        };

        SizeChanged += (_, _) => Reposition();
    }

    private static WpfBrush Freeze(WpfBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void AddRow(string key, string label)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 52 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var font = new WpfFontFamily("Segoe UI Variable Display, Segoe UI");
        var name = new TextBlock
        {
            Text = label, Foreground = AccentBrush, FontFamily = font, FontSize = 11, FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var main = new TextBlock
        {
            Foreground = ValueBrush, FontFamily = font, FontSize = 14, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right
        };
        var extra = new TextBlock
        {
            Foreground = LabelBrush, FontFamily = font, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(main, 1);
        Grid.SetColumn(extra, 2);
        grid.Children.Add(name);
        grid.Children.Add(main);
        grid.Children.Add(extra);
        _rows.Children.Add(grid);
        _cells[key] = (main, extra, grid);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        long style = SysNative.GetWindowLongPtr(hwnd, SysNative.GWL_EXSTYLE).ToInt64();
        style |= SysNative.WS_EX_TRANSPARENT | SysNative.WS_EX_LAYERED | SysNative.WS_EX_TOOLWINDOW | SysNative.WS_EX_NOACTIVATE;
        SysNative.SetWindowLongPtr(hwnd, SysNative.GWL_EXSTYLE, new IntPtr(style));
    }

    public void ApplySettings(OverlaySettings settings)
    {
        _position = settings.Position;
        Opacity = Math.Clamp(settings.Opacity, 20, 100) / 100.0;
        _cells["cpu"].Row.Visibility = settings.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        _cells["gpu"].Row.Visibility = settings.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        _cells["ram"].Row.Visibility = settings.ShowRam ? Visibility.Visible : Visibility.Collapsed;
        _cells["fps"].Row.Visibility = settings.ShowFps ? Visibility.Visible : Visibility.Collapsed;
        double scale = Math.Clamp(settings.Scale, 80, 160) / 100.0;
        _rows.LayoutTransform = new ScaleTransform(scale, scale);
        Reposition();
    }

    public void Update(OverlayData d)
    {
        Set("cpu", $"{d.Cpu:0}%", d.CpuTemp.HasValue ? $"{d.CpuTemp:0}°C" : "", TempBrush(d.CpuTemp));
        Set("gpu", $"{d.Gpu:0}%", d.GpuTemp.HasValue ? $"{d.GpuTemp:0}°C" : "", TempBrush(d.GpuTemp));
        double usedGb = d.RamUsed / 1073741824.0;
        double totalGb = d.RamTotal / 1073741824.0;
        Set("ram", $"{usedGb:0.0}", $"/ {totalGb:0} GB", LabelBrush);
        if (d.Fps.HasValue)
        {
            _cells["fps"].Main.Text = $"{d.Fps:0}";
            _cells["fps"].Main.Foreground = d.Fps >= 55 ? GoodBrush : d.Fps >= 30 ? WarnBrush : ValueBrush;
            _cells["fps"].Extra.Text = "";
        }
        else
        {
            _cells["fps"].Main.Text = "--";
            _cells["fps"].Main.Foreground = LabelBrush;
            _cells["fps"].Extra.Text = d.FpsNote ?? "";
        }

        // Other topmost windows (games, video players) can push us down: re-assert now and then.
        if ((DateTime.UtcNow - _lastTopmost).TotalSeconds >= 5)
        {
            _lastTopmost = DateTime.UtcNow;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SysNative.SetWindowPos(hwnd, SysNative.HWND_TOPMOST, 0, 0, 0, 0,
                    SysNative.SWP_NOMOVE | SysNative.SWP_NOSIZE | SysNative.SWP_NOACTIVATE);
        }
    }

    private void Set(string key, string main, string extra, WpfBrush extraBrush)
    {
        var cell = _cells[key];
        cell.Main.Text = main;
        cell.Main.Foreground = ValueBrush;
        cell.Extra.Text = extra;
        cell.Extra.Foreground = extraBrush;
    }

    private static WpfBrush TempBrush(double? t) => t switch
    {
        null => LabelBrush,
        >= 90 => BadBrush,
        >= 75 => WarnBrush,
        _ => LabelBrush
    };

    /// <summary>Places the panel in the chosen corner of the primary screen's work area.</summary>
    public void Reposition()
    {
        var area = SystemParameters.WorkArea;
        const double margin = 14;
        double w = ActualWidth > 0 ? ActualWidth : 160;
        double h = ActualHeight > 0 ? ActualHeight : 100;
        bool right = _position.EndsWith("right", StringComparison.Ordinal);
        bool bottom = _position.StartsWith("bottom", StringComparison.Ordinal);
        Left = right ? area.Right - w - margin : area.Left + margin;
        Top = bottom ? area.Bottom - h - margin : area.Top + margin;
    }
}
