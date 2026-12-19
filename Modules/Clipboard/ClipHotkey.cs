using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace MultiKeyDashboard.Modules.Clipboard;

/// <summary>The quick-popup hotkey (RegisterHotKey) on a message-only window. Create and use on the UI thread.</summary>
internal sealed class ClipHotkey : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const int HotkeyId = 0x4D43; // "MC"

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly HwndSource _source;
    private bool _registered;

    public event Action? Pressed;

    /// <summary>The registered combo, e.g. "Ctrl+Shift+V", or null.</summary>
    public string? Current { get; private set; }

    public ClipHotkey()
    {
        _source = new HwndSource(new HwndSourceParameters("MultiKeyDashboard.ClipboardHotkey")
        {
            ParentWindow = new IntPtr(-3),
            WindowStyle = 0,
            Width = 0,
            Height = 0
        });
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a combo. Returns null on success or a user-facing error (conflicts included).</summary>
    public string? Register(string combo)
    {
        Unregister();
        if (!TryParse(combo, out uint modifiers, out uint vk, out string normalized, out string? error)) return error;
        if (!RegisterHotKey(_source.Handle, HotkeyId, modifiers | MOD_NOREPEAT, vk))
        {
            int code = Marshal.GetLastWin32Error();
            return code == 1409
                ? $"{normalized} is already used by another app. Choose a different shortcut."
                : $"Could not register {normalized} (error {code}).";
        }
        _registered = true;
        Current = normalized;
        return null;
    }

    public void Unregister()
    {
        if (_registered) UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = false;
        Current = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            try { Pressed?.Invoke(); } catch { }
        }
        return IntPtr.Zero;
    }

    /// <summary>Parses "Ctrl+Shift+V", "Win+Alt+C", "Ctrl+F9" ...</summary>
    public static bool TryParse(string combo, out uint modifiers, out uint vk, out string normalized, out string? error)
    {
        modifiers = 0;
        vk = 0;
        normalized = "";
        error = null;
        string? keyName = null;
        foreach (string raw in (combo ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": modifiers |= MOD_CONTROL; break;
                case "alt": modifiers |= MOD_ALT; break;
                case "shift": modifiers |= MOD_SHIFT; break;
                case "win": case "windows": case "meta": modifiers |= MOD_WIN; break;
                default:
                    if (keyName != null) { error = "Use one key plus modifiers."; return false; }
                    keyName = raw;
                    break;
            }
        }
        if (keyName == null) { error = "Add a key, e.g. Ctrl+Shift+V."; return false; }

        Key key = ParseKey(keyName);
        if (key == Key.None) { error = $"Unknown key '{keyName}'."; return false; }
        bool functionKey = key >= Key.F1 && key <= Key.F24;
        if (modifiers == 0 && !functionKey) { error = "Use at least one of Ctrl, Alt, Shift or Win."; return false; }

        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var names = new List<string>();
        if ((modifiers & MOD_CONTROL) != 0) names.Add("Ctrl");
        if ((modifiers & MOD_ALT) != 0) names.Add("Alt");
        if ((modifiers & MOD_SHIFT) != 0) names.Add("Shift");
        if ((modifiers & MOD_WIN) != 0) names.Add("Win");
        names.Add(key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            _ => keyName.Length == 1 ? keyName.ToUpperInvariant() : key.ToString()
        });
        normalized = string.Join("+", names);
        return true;
    }

    private static Key ParseKey(string name)
    {
        string n = name.Trim();
        if (n.Length == 1)
        {
            char c = char.ToUpperInvariant(n[0]);
            if (c is >= 'A' and <= 'Z') return Key.A + (c - 'A');
            if (c is >= '0' and <= '9') return Key.D0 + (c - '0');
            return c switch
            {
                '`' => Key.Oem3, '-' => Key.OemMinus, '=' => Key.OemPlus, ',' => Key.OemComma, '.' => Key.OemPeriod,
                '/' => Key.Oem2, ';' => Key.Oem1, '\'' => Key.Oem7, '[' => Key.Oem4, ']' => Key.Oem6, '\\' => Key.Oem5,
                _ => Key.None
            };
        }
        return n.ToLowerInvariant() switch
        {
            "space" => Key.Space,
            "enter" or "return" => Key.Enter,
            "tab" => Key.Tab,
            "esc" or "escape" => Key.None,
            "ins" or "insert" => Key.Insert,
            "del" or "delete" => Key.Delete,
            "pgup" or "pageup" => Key.PageUp,
            "pgdn" or "pagedown" => Key.PageDown,
            _ => Enum.TryParse(n, true, out Key k) ? k : Key.None
        };
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
