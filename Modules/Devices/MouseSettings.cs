using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>The Windows mouse settings the Devices view shows and changes.</summary>
internal sealed class MouseState
{
    /// <summary>Pointer speed 1-20 (Windows default 10).</summary>
    public int Speed { get; init; }
    /// <summary>"Enhance pointer precision" (mouse acceleration).</summary>
    public bool Precision { get; init; }
    /// <summary>Lines per wheel notch; -1 means "one screen at a time".</summary>
    public int ScrollLines { get; init; }
    /// <summary>Characters per horizontal wheel notch.</summary>
    public int ScrollChars { get; init; }
    /// <summary>Double-click time in milliseconds.</summary>
    public int DoubleClickMs { get; init; }
    /// <summary>Primary and secondary buttons are swapped (left-handed).</summary>
    public bool Swapped { get; init; }
    public bool MousePresent { get; init; }
    public int Buttons { get; init; }
    public bool HasWheel { get; init; }
    public bool HasHWheel { get; init; }
}

/// <summary>
/// Reads and writes the per-user mouse settings with SystemParametersInfo. Every write persists to the
/// user profile (SPIF_UPDATEINIFILE) and tells other apps with WM_SETTINGCHANGE. SPIF_SENDCHANGE sends that
/// broadcast synchronously and can take seconds while some window is busy, which would make a speed-preset
/// key feel laggy, so the frequent settings post the same broadcast asynchronously instead. The button
/// swap uses SPIF_SENDCHANGE directly. Windows only controls pointer speed; hardware DPI is set by the
/// mouse's own software.
/// </summary>
internal static class MouseSettings
{
    public const int MinSpeed = 1;
    public const int MaxSpeed = 20;
    public const int MinDoubleClick = 200;
    public const int MaxDoubleClick = 900;

    private const uint SPI_GETMOUSE = 0x0003;
    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPI_SETDOUBLECLICKTIME = 0x0020;
    private const uint SPI_SETMOUSEBUTTONSWAP = 0x0021;
    private const uint SPI_GETWHEELSCROLLLINES = 0x0068;
    private const uint SPI_SETWHEELSCROLLLINES = 0x0069;
    private const uint SPI_GETMOUSESPEED = 0x0070;
    private const uint SPI_SETMOUSESPEED = 0x0071;
    private const uint SPI_GETWHEELSCROLLCHARS = 0x006C;
    private const uint SPI_SETWHEELSCROLLCHARS = 0x006D;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const uint WHEEL_PAGESCROLL = uint.MaxValue;

    private const int SM_CMOUSEBUTTONS = 43;
    private const int SM_MOUSEPRESENT = 19;
    private const int SM_MOUSEWHEELPRESENT = 75;
    private const int SM_MOUSEHORIZONTALWHEELPRESENT = 91;
    private const int SM_SWAPBUTTON = 23;

    private static readonly object WriteLock = new();

    public static MouseState Read()
    {
        int speed = 10;
        SystemParametersInfo(SPI_GETMOUSESPEED, 0, ref speed, 0);

        var accel = new int[3];
        SystemParametersInfo(SPI_GETMOUSE, 0, accel, 0);

        uint lines = 3;
        SystemParametersInfo(SPI_GETWHEELSCROLLLINES, 0, ref lines, 0);

        uint chars = 3;
        SystemParametersInfo(SPI_GETWHEELSCROLLCHARS, 0, ref chars, 0);

        return new MouseState
        {
            Speed = Math.Clamp(speed, MinSpeed, MaxSpeed),
            Precision = accel[2] != 0,
            ScrollLines = lines == WHEEL_PAGESCROLL ? -1 : (int)Math.Min(lines, 100),
            ScrollChars = (int)Math.Min(chars, 100),
            DoubleClickMs = (int)GetDoubleClickTime(),
            Swapped = GetSystemMetrics(SM_SWAPBUTTON) != 0,
            MousePresent = GetSystemMetrics(SM_MOUSEPRESENT) != 0,
            Buttons = GetSystemMetrics(SM_CMOUSEBUTTONS),
            HasWheel = GetSystemMetrics(SM_MOUSEWHEELPRESENT) != 0,
            HasHWheel = GetSystemMetrics(SM_MOUSEHORIZONTALWHEELPRESENT) != 0
        };
    }

    /// <summary>Pointer speed 1-20. SPI_SETMOUSESPEED takes the value in pvParam (not a pointer).</summary>
    public static string? SetSpeed(int speed)
    {
        speed = Math.Clamp(speed, MinSpeed, MaxSpeed);
        lock (WriteLock)
        {
            return SystemParametersInfo(SPI_SETMOUSESPEED, 0, (IntPtr)speed, SPIF_UPDATEINIFILE)
                ? Broadcast(SPI_SETMOUSESPEED) : Error("pointer speed");
        }
    }

    /// <summary>
    /// Enhance pointer precision. Windows stores it as the acceleration value of the SPI_GETMOUSE triple
    /// (thresholds 6 and 10, acceleration 1 when on; 0, 0, 0 when off), as the mouse control panel does.
    /// </summary>
    public static string? SetPrecision(bool on)
    {
        var values = on ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 };
        lock (WriteLock)
        {
            return SystemParametersInfo(SPI_SETMOUSE, 0, values, SPIF_UPDATEINIFILE)
                ? Broadcast(SPI_SETMOUSE) : Error("pointer precision");
        }
    }

    /// <summary>Lines per notch 1-100, or -1 for one screen at a time.</summary>
    public static string? SetScrollLines(int lines)
    {
        uint value = lines < 0 ? WHEEL_PAGESCROLL : (uint)Math.Clamp(lines, 1, 100);
        lock (WriteLock)
        {
            return SystemParametersInfo(SPI_SETWHEELSCROLLLINES, value, IntPtr.Zero, SPIF_UPDATEINIFILE)
                ? Broadcast(SPI_SETWHEELSCROLLLINES) : Error("scroll lines");
        }
    }

    public static string? SetScrollChars(int chars)
    {
        uint value = (uint)Math.Clamp(chars, 1, 100);
        lock (WriteLock)
        {
            return SystemParametersInfo(SPI_SETWHEELSCROLLCHARS, value, IntPtr.Zero, SPIF_UPDATEINIFILE)
                ? Broadcast(SPI_SETWHEELSCROLLCHARS) : Error("horizontal scrolling");
        }
    }

    public static string? SetDoubleClick(int ms)
    {
        uint value = (uint)Math.Clamp(ms, MinDoubleClick, MaxDoubleClick);
        lock (WriteLock)
        {
            return SystemParametersInfo(SPI_SETDOUBLECLICKTIME, value, IntPtr.Zero, SPIF_UPDATEINIFILE)
                ? Broadcast(SPI_SETDOUBLECLICKTIME) : Error("double-click speed");
        }
    }

    /// <summary>
    /// Swaps the primary button. SwapMouseButton changes it for this session; SPI_SETMOUSEBUTTONSWAP with
    /// SPIF_UPDATEINIFILE also stores it in the profile so it survives sign-out.
    /// </summary>
    public static string? SetSwapped(bool swapped)
    {
        lock (WriteLock)
        {
            SwapMouseButton(swapped);
            return SystemParametersInfo(SPI_SETMOUSEBUTTONSWAP, swapped ? 1u : 0u, IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE)
                ? null : Error("primary button");
        }
    }

    /// <summary>WM_SETTINGCHANGE to every top-level window without waiting (pointer-free, as async sends require).</summary>
    private static string? Broadcast(uint action)
    {
        SendNotifyMessage(HWND_BROADCAST, WM_SETTINGCHANGE, (IntPtr)action, IntPtr.Zero);
        return null;
    }

    private static string Error(string what) =>
        $"Windows did not accept the {what} change (error {Marshal.GetLastWin32Error()}).";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref uint value, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint winIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint WM_SETTINGCHANGE = 0x001A;

    [DllImport("user32.dll")]
    private static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern bool SwapMouseButton(bool swap);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
