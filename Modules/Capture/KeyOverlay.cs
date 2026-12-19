using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static MultiKeyDashboard.Modules.Capture.CaptureNative;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>
/// Shared feed of what the key overlay shows (e.g. "Ctrl + Shift + S", "Left click"), for other modules such as
/// Streaming (OBS browser source). Raised on the UI thread only while the overlay is on. Display only: nothing
/// is logged or stored.
/// </summary>
public static class KeyOverlayHub
{
    public static event Action<string>? KeyShown;

    internal static void Raise(string combo)
    {
        var handlers = KeyShown;
        if (handlers == null) return;
        foreach (Action<string> h in handlers.GetInvocationList())
        {
            try { h(combo); } catch { /* a listener must never break the overlay */ }
        }
    }
}

/// <summary>
/// Low-level keyboard and mouse hooks on their own thread with a message loop, installed only while the
/// overlay is on. Callbacks do a few comparisons and post to the UI thread, so input never lags.
/// </summary>
internal sealed class InputHook : IDisposable
{
    private readonly Action<string[]> _onCombo;
    private readonly Func<bool> _hideTyping;
    private readonly Func<bool> _showMouse;
    private readonly HookProc _keyProc;
    private readonly HookProc _mouseProc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _keyHook, _mouseHook;
    private bool _ctrl, _shift, _alt, _win;
    private int _soloModifier; // the only modifier pressed, while no other key followed
    private readonly HashSet<uint> _down = new();

    public InputHook(Action<string[]> onCombo, Func<bool> hideTyping, Func<bool> showMouse)
    {
        _onCombo = onCombo;
        _hideTyping = hideTyping;
        _showMouse = showMouse;
        _keyProc = KeyProc;
        _mouseProc = MouseProc;
    }

    public string? Start()
    {
        var ready = new ManualResetEventSlim();
        string? error = null;
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            var module = GetModuleHandle(null);
            _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, module, 0);
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
            if (_keyHook == IntPtr.Zero) error = $"Could not watch the keyboard (error {Marshal.GetLastWin32Error()}).";
            ready.Set();
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
            if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
            if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            _keyHook = _mouseHook = IntPtr.Zero;
        }) { IsBackground = true, Name = "Key overlay hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(3000);
        return error;
    }

    private IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                int msg = wParam.ToInt32();
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
                bool up = msg is WM_KEYUP or WM_SYSKEYUP;
                uint vk = k.vkCode;
                int mod = ModifierOf(vk);
                if (down)
                {
                    bool repeat = !_down.Add(vk);
                    if (mod != 0)
                    {
                        if (!repeat) _soloModifier = (_ctrl || _shift || _alt || _win) ? -1 : mod;
                        SetMod(mod, true);
                    }
                    else if (!repeat)
                    {
                        _soloModifier = -1;
                        Emit(KeyName(vk), IsShortcutKey(vk));
                    }
                }
                else if (up)
                {
                    _down.Remove(vk);
                    if (mod != 0)
                    {
                        SetMod(mod, false);
                        // A modifier pressed and released on its own (Win, Ctrl, Alt; not Shift).
                        if (_soloModifier == mod && mod != 2) _onCombo(new[] { ModName(mod) });
                        _soloModifier = -1;
                    }
                }
            }
            catch
            {
                // Never let the hook throw.
            }
        }
        return CallNextHookEx(_keyHook, code, wParam, lParam);
    }

    private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int msg = wParam.ToInt32();
            // Mouse moves are the common case: leave at once.
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN && _showMouse())
            {
                _soloModifier = -1;
                string button = msg switch
                {
                    WM_LBUTTONDOWN => "Left click",
                    WM_RBUTTONDOWN => "Right click",
                    WM_MBUTTONDOWN => "Middle click",
                    _ => "Side button"
                };
                Emit(button, shortcutKey: true);
            }
        }
        return CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    private void Emit(string key, bool shortcutKey)
    {
        bool chord = _ctrl || _alt || _win;
        if (_hideTyping() && !chord && !shortcutKey) return; // privacy: no plain typing
        var parts = new List<string>(5);
        if (_ctrl) parts.Add("Ctrl");
        if (_shift) parts.Add("Shift");
        if (_alt) parts.Add("Alt");
        if (_win) parts.Add("Win");
        parts.Add(key);
        _onCombo(parts.ToArray());
    }

    private void SetMod(int mod, bool on)
    {
        switch (mod)
        {
            case 1: _ctrl = on; break;
            case 2: _shift = on; break;
            case 3: _alt = on; break;
            case 4: _win = on; break;
        }
    }

    private static int ModifierOf(uint vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => 1,
        0x10 or 0xA0 or 0xA1 => 2,
        0x12 or 0xA4 or 0xA5 => 3,
        0x5B or 0x5C => 4,
        _ => 0
    };

    private static string ModName(int mod) => mod switch { 1 => "Ctrl", 2 => "Shift", 3 => "Alt", _ => "Win" };

    /// <summary>Keys shown even in "hide typing" mode: F-keys, Esc, Print Screen and media keys.</summary>
    private static bool IsShortcutKey(uint vk) => vk is >= 0x70 and <= 0x87 or 0x1B or 0x2C or >= 0xAD and <= 0xB3;

    internal static string KeyName(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A || vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        if (vk is >= 0x60 and <= 0x69) return "Num " + (vk - 0x60);
        string? name = vk switch
        {
            0x08 => "Backspace", 0x09 => "Tab", 0x0D => "Enter", 0x13 => "Pause", 0x14 => "Caps Lock", 0x1B => "Esc",
            0x20 => "Space", 0x21 => "Page Up", 0x22 => "Page Down", 0x23 => "End", 0x24 => "Home",
            0x25 => "\u2190", 0x26 => "\u2191", 0x27 => "\u2192", 0x28 => "\u2193",
            0x2C => "Print Screen", 0x2D => "Insert", 0x2E => "Delete", 0x5D => "Menu",
            0x6A => "Num *", 0x6B => "Num +", 0x6D => "Num -", 0x6E => "Num .", 0x6F => "Num /",
            0x90 => "Num Lock", 0x91 => "Scroll Lock",
            0xAD => "Mute", 0xAE => "Volume down", 0xAF => "Volume up", 0xB0 => "Next track", 0xB1 => "Previous track",
            0xB2 => "Stop", 0xB3 => "Play/Pause",
            _ => null
        };
        if (name != null) return name;
        uint ch = MapVirtualKey(vk, 2 /* MAPVK_VK_TO_CHAR */) & 0x7FFF;
        return ch is > 32 and < 0xFFFF ? char.ToUpperInvariant((char)ch).ToString() : $"Key {vk:X2}";
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1000);
        _thread = null;
        _threadId = 0;
    }
}

/// <summary>
/// The on-screen key overlay: topmost, click-through, never activated and visible to screen capture, with
/// fading key "chips" (keycaps joined by "+") at bottom-centre or a corner of the chosen display.
/// </summary>
internal sealed class KeyOverlayWindow : Window
{
    private const int MaxChips = 4;
    private readonly StackPanel _chips = new();
    private CapturePalette _p;
    private CaptureDisplay _display;
    private string _position;

    public KeyOverlayWindow(CapturePalette palette, CaptureDisplay display, string position, int scalePercent)
    {
        _p = palette;
        _display = display;
        _position = position;
        Title = "MultiKey key overlay";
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
        Left = display.X;
        Top = display.Y;
        Content = _chips;
        ApplyLayout(position, scalePercent);
        SizeChanged += (_, _) => Reposition();
        Loaded += (_, _) => Reposition();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        MakeClickThrough(new WindowInteropHelper(this).Handle);
    }

    public void Apply(CapturePalette palette, CaptureDisplay display, string position, int scalePercent)
    {
        bool themeChanged = palette.Dark != _p.Dark;
        _p = palette;
        _display = display;
        _position = position;
        if (themeChanged) _chips.Children.Clear();
        ApplyLayout(position, scalePercent);
        Reposition();
    }

    private void ApplyLayout(string position, int scalePercent)
    {
        bool vertical = position.StartsWith("top", StringComparison.Ordinal) || position is "bottom-left" or "bottom-right";
        _chips.Orientation = vertical ? WpfOrientation.Vertical : WpfOrientation.Horizontal;
        _chips.HorizontalAlignment = position.EndsWith("right", StringComparison.Ordinal) ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left;
        double s = Math.Clamp(scalePercent, 70, 200) / 100.0;
        _chips.LayoutTransform = new ScaleTransform(s, s);
    }

    private void Reposition() => WindowPlacement.Place(this, _display, _position, 28);

    /// <summary>Shows a combo (UI thread). Same combo again within a moment counts up instead of adding a chip.</summary>
    public void Show(string[] parts)
    {
        string text = string.Join(" + ", parts);
        if (_chips.Children.Count > 0 && _chips.Children[^1] is Border { Tag: ChipState last } lastChip && last.Text == text &&
            DateTime.UtcNow - last.At < TimeSpan.FromSeconds(1.5))
        {
            last.Count++;
            last.At = DateTime.UtcNow;
            last.CountText.Text = "\u00D7" + last.Count;
            last.CountText.Visibility = Visibility.Visible;
            StartFade(lastChip);
            return;
        }
        var chip = MakeChip(parts, text);
        _chips.Children.Add(chip);
        while (_chips.Children.Count > MaxChips) _chips.Children.RemoveAt(0);
        chip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        StartFade(chip);
    }

    private sealed class ChipState
    {
        public string Text = "";
        public int Count = 1;
        public DateTime At = DateTime.UtcNow;
        public TextBlock CountText = null!;
    }

    private Border MakeChip(string[] parts, string text)
    {
        var row = new StackPanel { Orientation = WpfOrientation.Horizontal };
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                row.Children.Add(new TextBlock
                {
                    Text = "+", Foreground = _p.Muted, FontFamily = _p.Font, FontSize = 18, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(7, 0, 7, 2), VerticalAlignment = VerticalAlignment.Center
                });
            }
            row.Children.Add(new Border
            {
                Background = _p.Surface2, BorderBrush = _p.Border, BorderThickness = new Thickness(1, 1, 1, 3),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), MinWidth = 34,
                Child = new TextBlock
                {
                    Text = parts[i], Foreground = _p.Text, FontFamily = _p.Font, FontSize = 20, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                }
            });
        }
        var count = new TextBlock
        {
            Foreground = _p.Primary, FontFamily = _p.Font, FontSize = 16, FontWeight = FontWeights.Bold,
            Margin = new Thickness(10, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
        };
        row.Children.Add(count);
        return new Border
        {
            Tag = new ChipState { Text = text, CountText = count },
            Background = _p.Surface,
            BorderBrush = _p.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(6),
            Child = row,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = _p.Dark ? 0.55 : 0.2 }
        };
    }

    private void StartFade(Border chip)
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400)) { BeginTime = TimeSpan.FromSeconds(1.8) };
        fade.Completed += (_, _) =>
        {
            if (chip.Tag is ChipState s && DateTime.UtcNow - s.At >= TimeSpan.FromSeconds(2.1)) _chips.Children.Remove(chip);
        };
        chip.BeginAnimation(OpacityProperty, fade);
    }
}

/// <summary>Turns the overlay (window + hooks) on and off. UI thread.</summary>
internal sealed class KeyOverlayController : IDisposable
{
    private readonly ModuleContext _ctx;
    private KeyOverlayWindow? _window;
    private InputHook? _hook;
    private volatile bool _hideTyping;
    private volatile bool _showMouse = true;

    public KeyOverlayController(ModuleContext ctx) => _ctx = ctx;

    public bool On => _window != null;

    /// <summary>The page mirror (and Streaming via the hub) gets each combo too.</summary>
    public event Action<string>? Shown;

    public string? Enable(CaptureSettings s)
    {
        var displays = CaptureTargets.Displays();
        var display = CaptureTargets.Find(displays, s.OverlayDisplay);
        if (display == null) return "No display found.";
        _hideTyping = s.OverlayHideTyping;
        _showMouse = s.OverlayMouse;
        var palette = CapturePalette.Create(CapturePalette.AppIsDark(_ctx));
        if (_window == null)
        {
            _window = new KeyOverlayWindow(palette, display, s.OverlayPosition, s.OverlayScale);
            _window.Show();
        }
        else
        {
            _window.Apply(palette, display, s.OverlayPosition, s.OverlayScale);
        }
        if (_hook == null)
        {
            _hook = new InputHook(parts => _ctx.Dispatcher.BeginInvoke(() => Display(parts)), () => _hideTyping, () => _showMouse);
            string? error = _hook.Start();
            if (error != null)
            {
                Disable();
                return error;
            }
        }
        return null;
    }

    /// <summary>Shows a combo without a key press (preview / demo).</summary>
    public void Display(string[] parts)
    {
        if (_window == null) return;
        _window.Show(parts);
        string text = string.Join(" + ", parts);
        KeyOverlayHub.Raise(text);
        try { Shown?.Invoke(text); } catch { }
    }

    /// <summary>Renders the overlay window to a PNG (test instance self-check only; it contains only the overlay).</summary>
    public bool Snapshot(string path)
    {
        if (_window?.Content is not FrameworkElement root || root.ActualWidth < 1) return false;
        var dpi = VisualTreeHelper.GetDpi(root);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX) + 1, (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY) + 1,
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x55, 0x66, 0x77)), null, new Rect(0, 0, root.ActualWidth + 1, root.ActualHeight + 1));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
        return true;
    }

    public void Disable()
    {
        _hook?.Dispose();
        _hook = null;
        try { _window?.Close(); } catch { }
        _window = null;
    }

    public void Dispose() => Disable();
}
