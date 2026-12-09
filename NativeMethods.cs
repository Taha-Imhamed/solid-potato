using System.Runtime.InteropServices;

namespace MultiKeyDashboard;

/// <summary>
/// Raw P/Invoke surface for the Interception kernel driver library
/// (interception.dll) and the Windows SendInput API used for macros.
/// </summary>
internal static class NativeMethods
{
    private const string InterceptionDll = "interception.dll";

    /// <summary>Callback the driver uses to select which device classes to filter.</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int InterceptionPredicate(int device);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr interception_create_context();

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void interception_destroy_context(IntPtr context);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_wait_with_timeout(IntPtr context, uint milliseconds);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_receive(IntPtr context, int device, ref InterceptionStroke stroke, uint nstroke);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_send(IntPtr context, int device, ref InterceptionStroke stroke, uint nstroke);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_is_keyboard(int device);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int interception_is_invalid(int device);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void interception_set_filter(IntPtr context, InterceptionPredicate predicate, ushort filter);

    [DllImport(InterceptionDll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint interception_get_hardware_id(IntPtr context, int device, IntPtr buffer, uint bufferSize);

    /// <summary>
    /// Matches the official InterceptionStroke buffer
    /// (char[sizeof(InterceptionMouseStroke)] == 20 bytes). Only the keyboard
    /// fields are used by this application.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    public struct InterceptionStroke
    {
        [FieldOffset(0)] public ushort code;   // scan code
        [FieldOffset(2)] public ushort state;  // bit 0 = key up, bit 1 = E0, bit 2 = E1
        [FieldOffset(4)] public uint information;
    }

    public const ushort FilterKeyAll = 0xFFFF;
    public const ushort KeyStateUp = 0x01;
    public const ushort KeyStateE0 = 0x02;

    // ---------- SendInput ----------

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    public const uint InputKeyboard = 1;
    public const uint KeyEventExtended = 0x0001;
    public const uint KeyEventKeyUp = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool LockWorkStation();
}
