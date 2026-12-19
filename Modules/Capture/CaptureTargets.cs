using System.Diagnostics;
using System.Runtime.InteropServices;
using static MultiKeyDashboard.Modules.Capture.CaptureNative;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>A display ffmpeg's ddagrab can capture. Bounds are physical desktop pixels.</summary>
internal sealed record CaptureDisplay(int OutputIndex, string Device, int X, int Y, int Width, int Height, bool Primary)
{
    public string Label
    {
        get
        {
            string number = new string(Device.Where(char.IsDigit).ToArray());
            return $"Display {(number.Length > 0 ? number : (OutputIndex + 1).ToString())} · {Width} × {Height}{(Primary ? " · primary" : "")}";
        }
    }

    public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

/// <summary>A capture area on one display: offsets are relative to the display, sizes even (H.264 needs it).</summary>
internal sealed record CaptureArea(CaptureDisplay Display, int OffsetX, int OffsetY, int Width, int Height)
{
    public bool IsFullDisplay => OffsetX == 0 && OffsetY == 0 && Width == Display.Width && Height == Display.Height;

    /// <summary>Clips a physical desktop rectangle to the display and rounds it to even sizes. Null if too small.</summary>
    public static CaptureArea? FromDesktopRect(CaptureDisplay display, int left, int top, int right, int bottom)
    {
        int l = Math.Clamp(left, display.X, display.X + display.Width);
        int t = Math.Clamp(top, display.Y, display.Y + display.Height);
        int r = Math.Clamp(right, display.X, display.X + display.Width);
        int b = Math.Clamp(bottom, display.Y, display.Y + display.Height);
        int w = (r - l) & ~1;
        int h = (b - t) & ~1;
        if (w < 64 || h < 64) return null;
        return new CaptureArea(display, l - display.X, t - display.Y, w, h);
    }

    public static CaptureArea Full(CaptureDisplay d) => new(d, 0, 0, d.Width & ~1, d.Height & ~1);
}

internal sealed record CaptureWindowInfo(long Handle, string Title, string Process);

internal static class CaptureTargets
{
    public static List<CaptureDisplay> Displays()
    {
        var result = new List<CaptureDisplay>();
        string primaryDevice = "";
        try
        {
            var primary = MonitorFromWindow(IntPtr.Zero, 1 /* MONITOR_DEFAULTTOPRIMARY */);
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(primary, ref info)) primaryDevice = info.szDevice;
        }
        catch
        {
            // Primary flag is cosmetic.
        }
        foreach (var (index, device, b) in DxgiOutputs())
        {
            if (b.Width <= 0 || b.Height <= 0) continue;
            result.Add(new CaptureDisplay(index, device, b.Left, b.Top, b.Width, b.Height,
                string.Equals(device, primaryDevice, StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    /// <summary>The display by device name ("\\.\DISPLAY2"), else the primary one, else the first.</summary>
    public static CaptureDisplay? Find(List<CaptureDisplay> displays, string device) =>
        displays.FirstOrDefault(d => device.Length > 0 && string.Equals(d.Device, device, StringComparison.OrdinalIgnoreCase))
        ?? displays.FirstOrDefault(d => d.Primary) ?? displays.FirstOrDefault();

    /// <summary>The display that holds most of a desktop rectangle.</summary>
    public static CaptureDisplay? DisplayFor(List<CaptureDisplay> displays, RECT r)
    {
        CaptureDisplay? best = null;
        long bestArea = 0;
        foreach (var d in displays)
        {
            long w = Math.Min(r.Right, d.X + d.Width) - Math.Max(r.Left, d.X);
            long h = Math.Min(r.Bottom, d.Y + d.Height) - Math.Max(r.Top, d.Y);
            long area = Math.Max(0, w) * Math.Max(0, h);
            if (area > bestArea) { bestArea = area; best = d; }
        }
        return best;
    }

    /// <summary>The capture area of a window (its visible frame on the display that shows most of it). Null with an error.</summary>
    public static CaptureArea? AreaForWindow(IntPtr hwnd, out string? error)
    {
        error = null;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) { error = "That window is gone."; return null; }
        if (IsIconic(hwnd)) { error = "The window is minimized. Restore it first."; return null; }
        var frame = WindowFrame(hwnd);
        var displays = Displays();
        var display = DisplayFor(displays, frame);
        if (display == null) { error = "The window is not on a display that can be captured."; return null; }
        var area = CaptureArea.FromDesktopRect(display, frame.Left, frame.Top, frame.Right, frame.Bottom);
        if (area == null) error = "The window is too small to record.";
        return area;
    }

    /// <summary>Visible top-level windows with a title (no tool windows, no cloaked UWP shells, not our own).</summary>
    public static List<CaptureWindowInfo> Windows()
    {
        var list = new List<CaptureWindowInfo>();
        uint self = (uint)Environment.ProcessId;
        var names = new Dictionary<uint, string>();
        EnumWindows((hwnd, _) =>
        {
            try
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
                long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
                string title = WindowTitle(hwnd);
                if (title.Length == 0) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == self) return true;
                var frame = WindowFrame(hwnd);
                if (frame.Width < 64 || frame.Height < 64) return true;
                if (!names.TryGetValue(pid, out string? name))
                {
                    try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { name = ""; }
                    names[pid] = name;
                }
                if (title is "Program Manager" or "Windows Input Experience" or "Microsoft Text Input Application") return true;
                list.Add(new CaptureWindowInfo(hwnd.ToInt64(), title.Length > 120 ? title[..120] : title, name));
            }
            catch
            {
                // Skip windows that vanish while listing.
            }
            return list.Count < 80;
        }, IntPtr.Zero);
        return list;
    }
}
