namespace MultiKeyDashboard;

/// <summary>
/// Translates PS/2 Set-1 scan codes (what the Interception driver reports)
/// into readable key names for the dashboard.
/// </summary>
public static class KeyCatalog
{
    private static readonly Dictionary<int, string> BaseNames = new()
    {
        [0x01] = "Esc",
        [0x02] = "1", [0x03] = "2", [0x04] = "3", [0x05] = "4", [0x06] = "5",
        [0x07] = "6", [0x08] = "7", [0x09] = "8", [0x0A] = "9", [0x0B] = "0",
        [0x0C] = "-", [0x0D] = "=", [0x0E] = "Backspace", [0x0F] = "Tab",
        [0x10] = "Q", [0x11] = "W", [0x12] = "E", [0x13] = "R", [0x14] = "T",
        [0x15] = "Y", [0x16] = "U", [0x17] = "I", [0x18] = "O", [0x19] = "P",
        [0x1A] = "[", [0x1B] = "]", [0x1C] = "Enter", [0x1D] = "Left Ctrl",
        [0x1E] = "A", [0x1F] = "S", [0x20] = "D", [0x21] = "F", [0x22] = "G",
        [0x23] = "H", [0x24] = "J", [0x25] = "K", [0x26] = "L", [0x27] = ";",
        [0x28] = "'", [0x29] = "`", [0x2A] = "Left Shift", [0x2B] = "\\",
        [0x2C] = "Z", [0x2D] = "X", [0x2E] = "C", [0x2F] = "V", [0x30] = "B",
        [0x31] = "N", [0x32] = "M", [0x33] = ",", [0x34] = ".", [0x35] = "/",
        [0x36] = "Right Shift", [0x37] = "Numpad *", [0x38] = "Left Alt",
        [0x39] = "Space", [0x3A] = "Caps Lock",
        [0x3B] = "F1", [0x3C] = "F2", [0x3D] = "F3", [0x3E] = "F4", [0x3F] = "F5",
        [0x40] = "F6", [0x41] = "F7", [0x42] = "F8", [0x43] = "F9", [0x44] = "F10",
        [0x45] = "Num Lock", [0x46] = "Scroll Lock",
        [0x47] = "Numpad 7", [0x48] = "Numpad 8", [0x49] = "Numpad 9",
        [0x4A] = "Numpad -", [0x4B] = "Numpad 4", [0x4C] = "Numpad 5",
        [0x4D] = "Numpad 6", [0x4E] = "Numpad +", [0x4F] = "Numpad 1",
        [0x50] = "Numpad 2", [0x51] = "Numpad 3", [0x52] = "Numpad 0",
        [0x53] = "Numpad .",
        [0x56] = "OEM 102",
        [0x57] = "F11", [0x58] = "F12"
    };

    private static readonly Dictionary<int, string> ExtendedNames = new()
    {
        [0x1C] = "Numpad Enter",
        [0x1D] = "Right Ctrl",
        [0x35] = "Numpad /",
        [0x37] = "Print Screen",
        [0x38] = "Right Alt",
        [0x46] = "Pause",
        [0x47] = "Home",
        [0x48] = "Up",
        [0x49] = "Page Up",
        [0x4B] = "Left",
        [0x4D] = "Right",
        [0x4F] = "End",
        [0x50] = "Down",
        [0x51] = "Page Down",
        [0x52] = "Insert",
        [0x53] = "Delete",
        [0x5B] = "Left Win",
        [0x5C] = "Right Win",
        [0x5D] = "Menu"
    };

    /// <summary>Returns a friendly name such as "D" or "Numpad 1".</summary>
    public static string Describe(int scanCode, bool e0)
    {
        var table = e0 ? ExtendedNames : BaseNames;
        return table.TryGetValue(scanCode, out var name) ? name : $"Scan {scanCode:X2}";
    }

    /// <summary>Returns a name for a keycap without knowing the E0 flag.</summary>
    public static string DescribeScan(int scanCode)
    {
        return BaseNames.TryGetValue(scanCode, out var name) ? name : $"Scan {scanCode:X2}";
    }
}
