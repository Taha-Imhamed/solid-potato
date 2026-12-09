using System.Globalization;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Discord;

/// <summary>
/// Parses key combinations ("Ctrl+Shift+F9") and sends them with SendInput, the same way the
/// built-in "shortcut" action does. Adds hardware scan codes and the extended-key flag so apps
/// that read scan codes (Discord's keybind hook) see a normal key press, and supports holding
/// a combination down (push-to-talk).
/// </summary>
internal static class KeySender
{
    private const uint MapVkToVsc = 0;

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private static readonly Dictionary<string, ushort> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ctrl"] = 0x11, ["Control"] = 0x11, ["Shift"] = 0x10, ["Alt"] = 0x12, ["Win"] = 0x5B, ["Windows"] = 0x5B,
        ["Enter"] = 0x0D, ["Return"] = 0x0D, ["Esc"] = 0x1B, ["Escape"] = 0x1B, ["Tab"] = 0x09, ["Space"] = 0x20,
        ["Backspace"] = 0x08, ["Delete"] = 0x2E, ["Del"] = 0x2E, ["Insert"] = 0x2D, ["Ins"] = 0x2D,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PgUp"] = 0x21, ["PageDown"] = 0x22, ["PgDn"] = 0x22,
        ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
        ["CapsLock"] = 0x14, ["NumLock"] = 0x90, ["ScrollLock"] = 0x91, ["PrintScreen"] = 0x2C, ["PrtSc"] = 0x2C,
        ["Pause"] = 0x13, ["Menu"] = 0x5D,
        ["Plus"] = 0xBB, ["Minus"] = 0xBD, ["Comma"] = 0xBC, ["Period"] = 0xBE, ["Slash"] = 0xBF,
        ["Backslash"] = 0xDC, ["Semicolon"] = 0xBA, ["Quote"] = 0xDE, ["Backtick"] = 0xC0,
        ["BracketLeft"] = 0xDB, ["BracketRight"] = 0xDD,
        ["NumpadAdd"] = 0x6B, ["NumpadSubtract"] = 0x6D, ["NumpadMultiply"] = 0x6A, ["NumpadDivide"] = 0x6F,
        ["NumpadDecimal"] = 0x6E
    };

    /// <summary>Keys that need KEYEVENTF_EXTENDEDKEY so they aren't read as their numpad twins.</summary>
    private static readonly HashSet<ushort> Extended = new()
    {
        0x2D, 0x2E, 0x24, 0x23, 0x21, 0x22, 0x26, 0x28, 0x25, 0x27, 0x6F, 0x90, 0x5B, 0x5D, 0x2C
    };

    private static readonly HashSet<ushort> Modifiers = new() { 0x11, 0x10, 0x12, 0x5B };

    /// <summary>Parses "Ctrl+Shift+F9" into virtual keys (modifiers first). Returns an error or null.</summary>
    public static string? TryParse(string combo, out List<ushort> keys)
    {
        keys = new List<ushort>();
        var tokens = (combo ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return "No key combination set.";
        foreach (string token in tokens)
        {
            if (!TryParseKey(token, out ushort vk)) return $"Unknown key '{token}'.";
            if (!keys.Contains(vk)) keys.Add(vk);
        }
        if (keys.All(Modifiers.Contains)) return "Add a key besides Ctrl, Shift, Alt or Win.";
        keys = keys.OrderBy(k => Modifiers.Contains(k) ? 0 : 1).ToList();
        return null;
    }

    /// <summary>Normalises a combo's spelling ("ctrl+shift+f9" -> "Ctrl+Shift+F9"), or returns null if invalid.</summary>
    public static string? Normalize(string combo)
    {
        if (TryParse(combo, out var keys) != null) return null;
        return string.Join("+", keys.Select(Name));
    }

    /// <summary>Presses and releases the whole combination.</summary>
    public static void Tap(IReadOnlyList<ushort> keys)
    {
        var inputs = new List<NativeMethods.INPUT>();
        foreach (ushort vk in keys) inputs.Add(Key(vk, false));
        for (int i = keys.Count - 1; i >= 0; i--) inputs.Add(Key(keys[i], true));
        Send(inputs);
    }

    public static void Down(IReadOnlyList<ushort> keys) => Send(keys.Select(k => Key(k, false)).ToList());

    public static void Up(IReadOnlyList<ushort> keys) => Send(keys.Reverse().Select(k => Key(k, true)).ToList());

    private static void Send(List<NativeMethods.INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        NativeMethods.SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT Key(ushort vk, bool up)
    {
        uint flags = up ? NativeMethods.KeyEventKeyUp : 0;
        if (Extended.Contains(vk)) flags |= NativeMethods.KeyEventExtended;
        return new NativeMethods.INPUT
        {
            type = NativeMethods.InputKeyboard,
            u = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, MapVkToVsc),
                    dwFlags = flags
                }
            }
        };
    }

    private static bool TryParseKey(string token, out ushort vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') { vk = c; return true; }
            switch (token[0])
            {
                case '-': vk = 0xBD; return true;
                case '=': vk = 0xBB; return true;
                case ',': vk = 0xBC; return true;
                case '.': vk = 0xBE; return true;
                case '/': vk = 0xBF; return true;
                case ';': vk = 0xBA; return true;
                case '\'': vk = 0xDE; return true;
                case '`': vk = 0xC0; return true;
                case '[': vk = 0xDB; return true;
                case ']': vk = 0xDD; return true;
                case '\\': vk = 0xDC; return true;
            }
        }
        if (Named.TryGetValue(token, out vk)) return true;
        if (token.Length > 1 && (token[0] == 'F' || token[0] == 'f') && int.TryParse(token[1..], out int f) && f is >= 1 and <= 24)
        {
            vk = (ushort)(0x70 + f - 1);
            return true;
        }
        if (token.StartsWith("Numpad", StringComparison.OrdinalIgnoreCase) && int.TryParse(token[6..], out int n) && n is >= 0 and <= 9)
        {
            vk = (ushort)(0x60 + n);
            return true;
        }
        return token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
               && ushort.TryParse(token[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk) && vk is > 0 and < 0xFF;
    }

    private static string Name(ushort vk)
    {
        switch (vk)
        {
            case 0x11: return "Ctrl";
            case 0x10: return "Shift";
            case 0x12: return "Alt";
            case 0x5B: return "Win";
        }
        if (vk is >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x70 + 1);
        if (vk is >= 0x60 and <= 0x69) return "Numpad" + (vk - 0x60);
        var named = Named.FirstOrDefault(p => p.Value == vk && p.Key.Length > 3);
        if (named.Key == null) named = Named.FirstOrDefault(p => p.Value == vk);
        return named.Key ?? "0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
    }
}
