using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static MultiKeyDashboard.Modules.WindowTools.WinNative;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace MultiKeyDashboard.Modules.WindowTools;

internal sealed class PrivacySettings
{
    /// <summary>black or blur.</summary>
    public string Style { get; set; } = "blur";
    /// <summary>Blur strength 1-10.</summary>
    public int Blur { get; set; } = 6;
    public bool Hint { get; set; } = true;
}

/// <summary>
/// Covers every monitor with a topmost window: solid black, or a blurred snapshot of that monitor
/// (Graphics.CopyFromScreen, downscaled, then a GPU blur). Not click-through. Esc, or the same
/// macro key again, closes it.
/// </summary>
internal sealed class PrivacyScreen
{
    private readonly List<Window> _windows = new();
    public bool IsShown => _windows.Count > 0;
    public event Action? Closed;

    public void Toggle(PrivacySettings s)
    {
        if (IsShown) Hide();
        else Show(s);
    }

    public void Show(PrivacySettings s)
    {
        if (IsShown) return;
        var monitors = Monitors();
        // Capture all monitors before any cover window appears.
        var shots = monitors.Select(m => s.Style == "blur" ? Capture(m.Bounds, s.Blur) : null).ToList();
        Window? primary = null;
        for (int i = 0; i < monitors.Count; i++)
        {
            var w = CreateWindow(monitors[i], shots[i], s.Hint && (monitors[i].Primary || monitors.Count == 1));
            _windows.Add(w);
            w.Show();
            if (monitors[i].Primary) primary = w;
        }
        (primary ?? _windows.FirstOrDefault())?.Activate();
    }

    public void Hide()
    {
        if (!IsShown) return;
        var list = _windows.ToList();
        _windows.Clear();
        foreach (var w in list)
        {
            try { w.Close(); } catch { }
        }
        Closed?.Invoke();
    }

    private Window CreateWindow(MonitorArea mon, BitmapSource? shot, bool hint)
    {
        var grid = new Grid { Background = System.Windows.Media.Brushes.Black, ClipToBounds = true };
        if (shot != null)
        {
            grid.Children.Add(new WpfImage
            {
                Source = shot,
                Stretch = Stretch.Fill,
                Margin = new Thickness(-40), // keeps the blur's faded edges off screen
                Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 28, KernelType = System.Windows.Media.Effects.KernelType.Gaussian }
            });
            grid.Children.Add(new System.Windows.Shapes.Rectangle { Fill = new WpfBrush(WpfColor.FromArgb(0x55, 0, 0, 0)) });
        }
        if (hint)
        {
            grid.Children.Add(new Border
            {
                Background = new WpfBrush(WpfColor.FromArgb(0xCC, 0x11, 0x11, 0x11)),
                BorderBrush = new WpfBrush(WpfColor.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(18, 9, 18, 9),
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 48),
                Child = new TextBlock
                {
                    Text = "Press the key again or Esc to return",
                    Foreground = new WpfBrush(WpfColor.FromRgb(0xED, 0xED, 0xED)),
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                    FontSize = 13
                }
            });
        }

        var window = new Window
        {
            Title = "Privacy screen",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Topmost = true,
            ShowInTaskbar = false,
            Background = System.Windows.Media.Brushes.Black,
            Content = grid,
            Left = mon.Bounds.Left, Top = mon.Bounds.Top, Width = 100, Height = 100,
            Cursor = System.Windows.Input.Cursors.Arrow
        };
        var bounds = mon.Bounds;
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            long ex = ExStyle(hwnd);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW));
            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                // Keep exactly the monitor's pixel bounds even when the window lands on a monitor with another DPI.
                if (msg == WM_DPICHANGED)
                {
                    SetWindowPos(h, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_NOACTIVATE);
                    handled = true;
                }
                return IntPtr.Zero;
            });
            SetWindowPos(hwnd, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_NOACTIVATE);
        };
        window.Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_NOACTIVATE);
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Hide();
        };
        return window;
    }

    /// <summary>Screenshot of one monitor, downscaled (the small image is the first blur pass), as a frozen WPF bitmap.</summary>
    private static BitmapSource? Capture(RECT r, int strength)
    {
        try
        {
            using var full = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(full))
            {
                g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(r.Width, r.Height), CopyPixelOperation.SourceCopy);
            }
            int factor = 4 + Math.Clamp(strength, 1, 10) * 2;
            int w = Math.Max(8, r.Width / factor), h = Math.Max(8, r.Height / factor);
            using var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(full, new Rectangle(0, 0, w, h));
            }
            using var ms = new MemoryStream();
            small.Save(ms, ImageFormat.Bmp);
            ms.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null; // black instead
        }
    }
}
