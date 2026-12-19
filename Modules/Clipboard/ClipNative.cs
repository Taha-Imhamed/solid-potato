using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace MultiKeyDashboard.Modules.Clipboard;

/// <summary>Win32 clipboard, window and keyboard calls used by the clipboard history.</summary>
internal static class ClipNative
{
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_V = 0x56;

    [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] public static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int Dx, Dy; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public IntPtr ExtraInfo; }

    // Formats that password managers and Windows use to say "don't record this".
    public static readonly uint FormatExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    public static readonly uint FormatCanIncludeHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    public static readonly uint FormatViewerIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");

    /// <summary>
    /// True when the current clipboard content is marked sensitive: ExcludeClipboardContentFromMonitorProcessing or
    /// "Clipboard Viewer Ignore" is present, or CanIncludeInClipboardHistory is a DWORD 0.
    /// </summary>
    public static bool IsMarkedSensitive(IntPtr hwnd)
    {
        if (FormatExcludeMonitor != 0 && IsClipboardFormatAvailable(FormatExcludeMonitor)) return true;
        if (FormatViewerIgnore != 0 && IsClipboardFormatAvailable(FormatViewerIgnore)) return true;
        if (FormatCanIncludeHistory == 0 || !IsClipboardFormatAvailable(FormatCanIncludeHistory)) return false;

        // The format is present: read its DWORD. If we can't read it, treat as sensitive (fail closed).
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(hwnd))
            {
                try
                {
                    IntPtr handle = GetClipboardData(FormatCanIncludeHistory);
                    if (handle == IntPtr.Zero) return true;
                    IntPtr ptr = GlobalLock(handle);
                    if (ptr == IntPtr.Zero) return true;
                    try
                    {
                        if ((ulong)GlobalSize(handle) < 4) return true;
                        return Marshal.ReadInt32(ptr) == 0;
                    }
                    finally { GlobalUnlock(handle); }
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(15);
        }
        return true;
    }

    /// <summary>Empties the clipboard (used to clear copied secrets). Returns false if it was busy.</summary>
    public static bool Clear(IntPtr hwnd)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(hwnd))
            {
                try { return EmptyClipboard(); }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    /// <summary>Process id of the app that owns the clipboard, falling back to the foreground window's process.</summary>
    public static uint ClipboardOwnerProcessId()
    {
        uint pid = 0;
        IntPtr owner = GetClipboardOwner();
        if (owner != IntPtr.Zero) GetWindowThreadProcessId(owner, out pid);
        if (pid == 0)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out pid);
        }
        return pid;
    }

    /// <summary>Full path of a process's exe (works for elevated processes with limited access), or null.</summary>
    public static string? ProcessPath(uint pid)
    {
        if (pid == 0) return null;
        IntPtr handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    /// <summary>"chrome" for C:\...\chrome.exe.</summary>
    public static string? ExeName(string? path) =>
        string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path);

    public static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Waits (up to the timeout) until Shift, Alt and Win are released, so Ctrl+V isn't read as another shortcut.</summary>
    public static async Task WaitForModifiersReleased(int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs &&
               (IsKeyDown(VK_SHIFT) || IsKeyDown(VK_MENU) || IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN)))
        {
            await Task.Delay(20);
        }
    }

    /// <summary>Sends Ctrl+V to the focused window.</summary>
    public static void SendCtrlV()
    {
        bool ctrlHeld = IsKeyDown(VK_CONTROL);
        var inputs = new List<INPUT>();
        if (!ctrlHeld) inputs.Add(Key(VK_CONTROL, false));
        inputs.Add(Key(VK_V, false));
        inputs.Add(Key(VK_V, true));
        if (!ctrlHeld) inputs.Add(Key(VK_CONTROL, true));
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(int vk, bool up) => new()
    {
        Type = INPUT_KEYBOARD,
        U = new InputUnion { Keyboard = new KEYBDINPUT { Vk = (ushort)vk, Flags = up ? KEYEVENTF_KEYUP : 0 } }
    };

    /// <summary>Brings a window to the front, working around the foreground lock when needed.</summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        if (SetForegroundWindow(hwnd) && GetForegroundWindow() == hwnd) return;
        IntPtr fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint self = GetCurrentThreadId();
        if (fgThread != 0 && fgThread != self && AttachThreadInput(self, fgThread, true))
        {
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally { AttachThreadInput(self, fgThread, false); }
        }
        else
        {
            SetForegroundWindow(hwnd);
        }
    }
}

/// <summary>A message-only window that receives WM_CLIPBOARDUPDATE (AddClipboardFormatListener). UI thread only.</summary>
internal sealed class ClipboardListener : IDisposable
{
    private readonly HwndSource _source;
    private bool _listening;

    public event Action? Changed;

    public ClipboardListener()
    {
        _source = new HwndSource(new HwndSourceParameters("MultiKeyDashboard.ClipboardListener")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0,
            Width = 0,
            Height = 0
        });
        _source.AddHook(WndProc);
    }

    public IntPtr Handle => _source.Handle;

    public bool Start()
    {
        if (!_listening) _listening = ClipNative.AddClipboardFormatListener(_source.Handle);
        return _listening;
    }

    public void Stop()
    {
        if (_listening) ClipNative.RemoveClipboardFormatListener(_source.Handle);
        _listening = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == ClipNative.WM_CLIPBOARDUPDATE)
        {
            handled = true;
            try { Changed?.Invoke(); } catch { }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Stop();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
