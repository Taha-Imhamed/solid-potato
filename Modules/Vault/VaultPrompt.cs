using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfBorder = System.Windows.Controls.Border;
using WpfButton = System.Windows.Controls.Button;

namespace MultiKeyDashboard.Modules.Vault;

/// <summary>Colours for the vault's native windows, matching the page themes (light: white/blue, dark: black/green).</summary>
internal sealed class VaultPalette
{
    public WpfBrush Bg = null!, Border = null!, Text = null!, Muted = null!, Dim = null!, Input = null!, InputBorder = null!,
        Primary = null!, PrimaryText = null!, PrimarySoft = null!, OnPrimary = null!, Danger = null!, Secondary = null!;

    public static VaultPalette For(bool light) => light
        ? new VaultPalette
        {
            Bg = B("#FFFFFF"), Border = B("#E5E7EB"), Text = B("#111827"), Muted = B("#4B5563"), Dim = B("#6B7280"),
            Input = B("#FFFFFF"), InputBorder = B("#D1D5DB"), Primary = B("#2563EB"), PrimaryText = B("#1D4ED8"),
            PrimarySoft = B("#EBF1FD"), OnPrimary = B("#FFFFFF"), Danger = B("#B91C1C"), Secondary = B("#F3F4F6")
        }
        : new VaultPalette
        {
            Bg = B("#111111"), Border = B("#262626"), Text = B("#EDEDED"), Muted = B("#A1A1A1"), Dim = B("#8B8B8B"),
            Input = B("#0A0A0A"), InputBorder = B("#3A3A3A"), Primary = B("#22C55E"), PrimaryText = B("#4ADE80"),
            PrimarySoft = B("#13261A"), OnPrimary = B("#04130A"), Danger = B("#F87171"), Secondary = B("#181818")
        };

    private static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((WpfColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>
/// The topmost PIN prompt shown when a locked app starts. The app stays suspended until this closes:
/// a correct PIN resumes it, Cancel, three wrong PINs or 60 seconds without an answer close it.
/// </summary>
internal sealed class VaultPrompt : Window
{
    private const int MaxTries = 3;
    private readonly Func<string, Task<string?>> _verify;
    private readonly Action<bool> _done;
    private readonly PasswordBox _pin;
    private readonly TextBlock _error;
    private readonly TextBlock _timer;
    private readonly WpfButton _ok;
    private readonly DispatcherTimer _tick;
    private int _secondsLeft = 60;
    private int _tries;
    private bool _finished;

    public VaultPrompt(string appName, string? exePath, bool light, Func<string, Task<string?>> verify, Action<bool> done)
    {
        _verify = verify;
        _done = done;
        var c = VaultPalette.For(light);

        Title = $"{appName} is locked";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        FrameworkElement icon = new WpfBorder
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = c.PrimarySoft,
            Child = LockGlyph(c.PrimaryText)
        };
        if (exePath != null && AppIcon(exePath) is { } img)
        {
            icon = new System.Windows.Controls.Image { Source = img, Width = 40, Height = 40 };
        }
        icon.Margin = new Thickness(0, 0, 14, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;

        var heading = new StackPanel();
        heading.Children.Add(new TextBlock { Text = $"{appName} is locked", Foreground = c.Text, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        heading.Children.Add(new TextBlock { Text = "Enter your vault PIN to open it.", Foreground = c.Muted, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0) });
        var top = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(heading);

        _pin = new PasswordBox
        {
            Height = 36, FontSize = 14, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center,
            Background = c.Input, Foreground = c.Text, BorderBrush = c.InputBorder, BorderThickness = new Thickness(1),
            CaretBrush = c.Primary, SelectionBrush = c.Primary, Margin = new Thickness(0, 18, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(_pin, "Vault PIN");
        _pin.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; _ = Submit(); }
            else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
        };

        _error = new TextBlock { Foreground = c.Danger, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

        var cancel = Button("Cancel", c.Secondary, c.Text, c.Border);
        cancel.Click += (_, _) => Finish(false);
        _ok = Button("Unlock", c.Primary, c.OnPrimary, c.Primary);
        _ok.Margin = new Thickness(8, 0, 0, 0);
        _ok.Click += (_, _) => _ = Submit();
        _timer = new TextBlock { Foreground = c.Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_ok, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_timer);

        var note = new TextBlock
        {
            Text = "App lock by MultiKey Dashboard Vault. Cancel closes the app.",
            Foreground = c.Dim, FontSize = 11, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap
        };

        var body = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
        body.Children.Add(top);
        body.Children.Add(_pin);
        body.Children.Add(_error);
        body.Children.Add(buttons);
        body.Children.Add(note);

        Content = new WpfBorder
        {
            Margin = new Thickness(18),
            Background = c.Bg, BorderBrush = c.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Child = body,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 6, Opacity = light ? 0.22 : 0.6, Color = Colors.Black }
        };

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) =>
        {
            _secondsLeft--;
            UpdateTimer();
            if (_secondsLeft <= 0) Finish(false);
        };
        UpdateTimer();
        Loaded += (_, _) => _tick.Start();
        ContentRendered += (_, _) =>
        {
            ForceForeground();
            _pin.Focus();
            Keyboard.Focus(_pin);
        };
        Closed += (_, _) => Finish(false);
    }

    private void UpdateTimer() => _timer.Text = $"Closes in {_secondsLeft} s";

    private async Task Submit()
    {
        if (_finished || !_ok.IsEnabled) return;
        string pin = _pin.Password;
        if (pin.Length == 0) return;
        _ok.IsEnabled = false;
        _pin.IsEnabled = false;
        _error.Visibility = Visibility.Collapsed;
        string? error;
        try { error = await _verify(pin); }
        catch (Exception ex) { error = ex.Message; }
        if (_finished) return;
        if (error == null)
        {
            Finish(true);
            return;
        }
        _tries++;
        _pin.Clear();
        if (_tries >= MaxTries || error.StartsWith("Too many", StringComparison.Ordinal) || error.Contains("Locked for", StringComparison.Ordinal))
        {
            Finish(false);
            return;
        }
        _error.Text = error;
        _error.Visibility = Visibility.Visible;
        _ok.IsEnabled = true;
        _pin.IsEnabled = true;
        _pin.Focus();
    }

    private void Finish(bool allow)
    {
        if (_finished) return;
        _finished = true;
        _tick.Stop();
        try { _done(allow); } catch { }
        try { if (IsLoaded) Close(); } catch (InvalidOperationException) { }
    }

    /// <summary>
    /// Brings the prompt to the front. The foreground window often belongs to the
    /// locked app, which is suspended, so this must never AttachThreadInput to it:
    /// attaching to a suspended thread hangs this (UI) thread. A synthetic Alt tap
    /// grants this process the foreground right instead.
    /// </summary>
    private void ForceForeground()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (GetForegroundWindow() == hwnd) return;
        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        SetForegroundWindow(hwnd);
        Activate();
    }

    private static BitmapSource? AppIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
    }

    private static FrameworkElement LockGlyph(WpfBrush stroke)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M5 11 H19 A2 2 0 0 1 21 13 V20 A2 2 0 0 1 19 22 H5 A2 2 0 0 1 3 20 V13 A2 2 0 0 1 5 11 Z M7 11 V7 A5 5 0 0 1 17 7 V11"),
            Stroke = stroke, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        return new Viewbox { Width = 22, Height = 22, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
    }

    private static WpfButton Button(string text, WpfBrush bg, WpfBrush fg, WpfBrush border)
    {
        var template = new ControlTemplate(typeof(WpfButton));
        var bd = new FrameworkElementFactory(typeof(WpfBorder));
        bd.SetValue(WpfBorder.BackgroundProperty, bg);
        bd.SetValue(WpfBorder.BorderBrushProperty, border);
        bd.SetValue(WpfBorder.BorderThicknessProperty, new Thickness(1));
        bd.SetValue(WpfBorder.CornerRadiusProperty, new CornerRadius(8));
        bd.SetValue(WpfBorder.PaddingProperty, new Thickness(16, 0, 16, 0));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        template.VisualTree = bd;
        var button = new WpfButton
        {
            Content = new TextBlock { Text = text, Foreground = fg, FontSize = 13, FontWeight = FontWeights.SemiBold },
            Template = template, Height = 34, MinWidth = 88, Cursor = System.Windows.Input.Cursors.Hand
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        return button;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2;
}
