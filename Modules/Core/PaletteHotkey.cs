using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace MultiKeyDashboard.Modules.Core;

/// <summary>
/// The optional system-wide shortcut that opens the command palette (Settings > Command palette).
/// A copy of the launcher's hotkey helper, so the core does not depend on a feature module.
/// </summary>
internal sealed class PaletteHotkey : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const int HotkeyId = 0x4D50; // "MP"

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly HwndSource _source;
    private bool _registered;

    public event Action? Pressed;

    /// <summary>The combo currently registered (e.g. "Ctrl+Alt+Space"), or null.</summary>
    public string? Current { get; private set; }

    /// <summary>Must be created on the UI thread.</summary>
    public PaletteHotkey()
    {
        var parameters = new HwndSourceParameters("MultiKeyDashboard.PaletteHotkey")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: a message-only window.
            WindowStyle = 0,
            Width = 0,
            Height = 0
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a combo. Returns null on success, or an error message (e.g. a conflict).</summary>
    public string? Register(string combo)
    {
        Unregister();
        if (!TryParse(combo, out uint modifiers, out uint vk, out string normalized, out string? parseError))
        {
            return parseError;
        }

        if (!RegisterHotKey(_source.Handle, HotkeyId, modifiers | MOD_NOREPEAT, vk))
        {
            int code = Marshal.GetLastWin32Error();
            return code == 1409 // ERROR_HOTKEY_ALREADY_REGISTERED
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

    /// <summary>Parses "Ctrl+Alt+Space", "Win+Shift+K", "Alt+F1", ...</summary>
    public static bool TryParse(string combo, out uint modifiers, out uint vk, out string normalized, out string? error)
    {
        modifiers = 0;
        vk = 0;
        normalized = "";
        error = null;
        var parts = (combo ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var names = new List<string>();
        string? keyName = null;

        foreach (string raw in parts)
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl":
                case "control": modifiers |= MOD_CONTROL; break;
                case "alt": modifiers |= MOD_ALT; break;
                case "shift": modifiers |= MOD_SHIFT; break;
                case "win":
                case "windows":
                case "meta": modifiers |= MOD_WIN; break;
                default:
                    if (keyName != null)
                    {
                        error = "Use one key plus modifiers.";
                        return false;
                    }
                    keyName = raw;
                    break;
            }
        }

        if (keyName == null)
        {
            error = "Add a key, e.g. Ctrl+Alt+Space.";
            return false;
        }

        Key key = ParseKey(keyName);
        if (key == Key.None)
        {
            error = $"Unknown key '{keyName}'.";
            return false;
        }

        bool functionKey = key >= Key.F1 && key <= Key.F24;
        if (modifiers == 0 && !functionKey)
        {
            error = "Use at least one of Ctrl, Alt, Shift or Win.";
            return false;
        }

        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if ((modifiers & MOD_CONTROL) != 0) names.Add("Ctrl");
        if ((modifiers & MOD_ALT) != 0) names.Add("Alt");
        if ((modifiers & MOD_SHIFT) != 0) names.Add("Shift");
        if ((modifiers & MOD_WIN) != 0) names.Add("Win");
        names.Add(KeyLabel(key, keyName));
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
                '`' => Key.Oem3,
                '-' => Key.OemMinus,
                '=' => Key.OemPlus,
                ',' => Key.OemComma,
                '.' => Key.OemPeriod,
                '/' => Key.Oem2,
                ';' => Key.Oem1,
                '\'' => Key.Oem7,
                '[' => Key.Oem4,
                ']' => Key.Oem6,
                '\\' => Key.Oem5,
                _ => Key.None
            };
        }

        return n.ToLowerInvariant() switch
        {
            "space" => Key.Space,
            "enter" or "return" => Key.Enter,
            "tab" => Key.Tab,
            "esc" or "escape" => Key.None, // Reserved for closing the palette.
            "backquote" => Key.Oem3,
            "pgup" or "pageup" => Key.PageUp,
            "pgdn" or "pagedown" => Key.PageDown,
            "ins" or "insert" => Key.Insert,
            "del" or "delete" => Key.Delete,
            _ => Enum.TryParse(n, true, out Key k) ? k : Key.None
        };
    }

    private static string KeyLabel(Key key, string typed) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.Oem3 => "`",
        _ => typed.Length == 1 ? typed : key.ToString()
    };

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
