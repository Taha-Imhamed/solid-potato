using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>Where controller reports go: the ViGEm virtual pad, or a recorder in the self-test.</summary>
internal interface IPadSink : IDisposable
{
    void Submit(PadState state);
}

/// <summary>
/// Low-level keyboard (WH_KEYBOARD_LL) and optional mouse (WH_MOUSE_LL) hooks on their own thread with a
/// message loop. Callbacks run on that thread and must return within milliseconds; returning true swallows
/// the input (the hook returns 1).
/// </summary>
internal sealed class InputHooks : IDisposable
{
    private readonly Func<int, bool, bool, bool> _onKey;          // vk, down, injected -> swallow
    private readonly Func<string, bool, bool>? _onButton;           // mouse:left..., down -> swallow
    private readonly Func<int, int, bool>? _onMove;                 // x, y -> swallow
    private readonly GamesNative.HookProc _kbProc;
    private readonly GamesNative.HookProc _msProc;
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _kb, _ms;
    public string? Error { get; private set; }

    public InputHooks(Func<int, bool, bool, bool> onKey, Func<string, bool, bool>? onButton, Func<int, int, bool>? onMove)
    {
        _onKey = onKey;
        _onButton = onButton;
        _onMove = onMove;
        _kbProc = KeyboardProc;
        _msProc = MouseProc;
    }

    public bool Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Games controller hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(3));
        return Error == null && _kb != IntPtr.Zero;
    }

    private void Run()
    {
        _threadId = GamesNative.GetCurrentThreadId();
        IntPtr module = GamesNative.GetModuleHandle(null);
        _kb = GamesNative.SetWindowsHookEx(GamesNative.WH_KEYBOARD_LL, _kbProc, module, 0);
        if (_kb == IntPtr.Zero) Error = "Could not install the keyboard hook (error " + Marshal.GetLastWin32Error() + ").";
        if (_kb != IntPtr.Zero && (_onButton != null || _onMove != null))
        {
            _ms = GamesNative.SetWindowsHookEx(GamesNative.WH_MOUSE_LL, _msProc, module, 0);
            if (_ms == IntPtr.Zero) Error = "Could not install the mouse hook (error " + Marshal.GetLastWin32Error() + ").";
        }
        _ready.Set();
        if (Error == null)
        {
            while (GamesNative.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        }
        if (_ms != IntPtr.Zero) GamesNative.UnhookWindowsHookEx(_ms);
        if (_kb != IntPtr.Zero) GamesNative.UnhookWindowsHookEx(_kb);
        _ms = _kb = IntPtr.Zero;
    }

    private IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var k = Marshal.PtrToStructure<GamesNative.KBDLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                bool down = msg is GamesNative.WM_KEYDOWN or GamesNative.WM_SYSKEYDOWN;
                bool up = msg is GamesNative.WM_KEYUP or GamesNative.WM_SYSKEYUP;
                if ((down || up) && _onKey((int)k.vkCode, down, (k.flags & GamesNative.LLKHF_INJECTED) != 0)) return new IntPtr(1);
            }
            catch
            {
                // Never let an exception cross the hook boundary.
            }
        }
        return GamesNative.CallNextHookEx(_kb, code, wParam, lParam);
    }

    private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            try
            {
                var m = Marshal.PtrToStructure<GamesNative.MSLLHOOKSTRUCT>(lParam);
                int msg = (int)wParam;
                if (msg == GamesNative.WM_MOUSEMOVE)
                {
                    if (_onMove != null && _onMove(m.pt.X, m.pt.Y)) return new IntPtr(1);
                }
                else if (_onButton != null)
                {
                    string? button = msg switch
                    {
                        GamesNative.WM_LBUTTONDOWN or GamesNative.WM_LBUTTONUP => "mouse:left",
                        GamesNative.WM_RBUTTONDOWN or GamesNative.WM_RBUTTONUP => "mouse:right",
                        GamesNative.WM_MBUTTONDOWN or GamesNative.WM_MBUTTONUP => "mouse:middle",
                        GamesNative.WM_XBUTTONDOWN or GamesNative.WM_XBUTTONUP => (m.mouseData >> 16) == 1 ? "mouse:x1" : "mouse:x2",
                        _ => null
                    };
                    bool down = msg is GamesNative.WM_LBUTTONDOWN or GamesNative.WM_RBUTTONDOWN or GamesNative.WM_MBUTTONDOWN or GamesNative.WM_XBUTTONDOWN;
                    if (button != null && _onButton(button, down)) return new IntPtr(1);
                }
            }
            catch
            {
                // Never let an exception cross the hook boundary.
            }
        }
        return GamesNative.CallNextHookEx(_ms, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_thread == null) return;
        if (_threadId != 0) GamesNative.PostThreadMessage(_threadId, GamesNative.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        _ready.Dispose();
    }
}

/// <summary>
/// Runs a mapping: hooks feed <see cref="ControllerMapper"/>, a pump thread sends reports at about 250 Hz.
/// Input is mapped (and mapped keys swallowed) only while the gate is open: the profile's game is in the
/// foreground, or always when "only in game" is off. The panic key always stops it, gate or not.
/// </summary>
internal sealed class ControllerEngine : IDisposable
{
    private readonly ControllerMapper _mapper;
    private readonly IPadSink _sink;
    private readonly int _panicVk;
    private readonly string _gameExe;
    private readonly bool _onlyInGame;
    private InputHooks? _hooks;
    private Thread? _pump;
    private volatile bool _running;
    private volatile bool _gate;
    private bool _anchorSet;
    private int _anchorX, _anchorY, _lastX, _lastY;
    private PadState _last = PadState.Neutral;

    /// <summary>Raised on a worker thread when the panic key was pressed.</summary>
    public event Action? Panic;

    public ControllerEngine(PadProfile profile, IPadSink sink, int panicVk, bool onlyInGame)
    {
        _mapper = new ControllerMapper(profile);
        _sink = sink;
        _panicVk = panicVk;
        _gameExe = (profile.GameExe ?? "").Trim();
        if (_gameExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) _gameExe = _gameExe[..^4];
        _onlyInGame = onlyInGame && _gameExe.Length > 0;
    }

    public PadState Last => _last;
    public bool GateOpen => _gate;
    public string? Error { get; private set; }

    public bool Start()
    {
        var p = _mapper.Profile;
        bool mouse = p.MouseStick || _mapper.UsesMouseButtons;
        _hooks = new InputHooks(OnKey, mouse ? OnButton : null, mouse && p.MouseStick ? OnMove : null);
        if (!_hooks.Start())
        {
            Error = _hooks.Error ?? "Could not install the input hooks.";
            _hooks.Dispose();
            _hooks = null;
            return false;
        }
        _running = true;
        _gate = !_onlyInGame;
        _pump = new Thread(Pump) { IsBackground = true, Name = "Games controller pump", Priority = ThreadPriority.AboveNormal };
        _pump.Start();
        return true;
    }

    private bool OnKey(int vk, bool down, bool injected)
    {
        if (vk == _panicVk)
        {
            if (down)
            {
                _running = false;
                ThreadPool.QueueUserWorkItem(_ => Panic?.Invoke());
            }
            return false; // The panic key always reaches the game.
        }
        if (!_running) return false;
        if (!_gate)
        {
            if (!down) _mapper.OnInput("key:" + vk, false); // Release a key pressed before the game lost focus.
            return false;
        }
        return _mapper.OnInput("key:" + vk, down);
    }

    private bool OnButton(string button, bool down)
    {
        if (!_running) return false;
        if (!_gate)
        {
            if (!down) _mapper.OnInput(button, false);
            return false;
        }
        // Without a game gate the mapping is live everywhere: buttons still drive the pad but are never
        // swallowed, so the desktop stays clickable.
        return _mapper.OnInput(button, down) && _onlyInGame;
    }

    private bool OnMove(int x, int y)
    {
        if (!_running || !_gate)
        {
            _anchorSet = false;
            return false;
        }
        if (!_anchorSet)
        {
            GamesNative.GetCursorPos(out var c);
            _anchorX = _lastX = c.X;
            _anchorY = _lastY = c.Y;
            _anchorSet = true;
        }
        if (_mapper.Profile.LockCursor && _onlyInGame)
        {
            // The move is swallowed, so the cursor stays at the anchor and every event is a fresh delta.
            _mapper.OnMouseMove(x - _anchorX, y - _anchorY);
            return true;
        }
        _mapper.OnMouseMove(x - _lastX, y - _lastY);
        _lastX = x;
        _lastY = y;
        return false;
    }

    private void Pump()
    {
        IntPtr timer = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        var clock = Stopwatch.StartNew();
        double lastTick = 0;
        long nextGateCheck = 0;
        try
        {
            while (_running)
            {
                if (timer != IntPtr.Zero)
                {
                    long due = -40_000; // 4 ms, relative, in 100 ns units.
                    SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    WaitForSingleObject(timer, 50);
                }
                else
                {
                    Thread.Sleep(4);
                }
                double now = clock.Elapsed.TotalSeconds;
                double dt = Math.Clamp(now - lastTick, 0.001, 0.1);
                lastTick = now;

                if (_onlyInGame && clock.ElapsedMilliseconds >= nextGateCheck)
                {
                    nextGateCheck = clock.ElapsedMilliseconds + 250;
                    bool open = GamesNative.ForegroundProcess(out _).Equals(_gameExe, StringComparison.OrdinalIgnoreCase);
                    if (open != _gate)
                    {
                        _gate = open;
                        if (!open) _mapper.Reset();
                    }
                }

                var state = _gate ? _mapper.Compute(dt) : PadState.Neutral;
                if (state != _last)
                {
                    _last = state;
                    try { _sink.Submit(state); } catch (Exception ex) { Error = ex.Message; }
                }
            }
        }
        finally
        {
            if (timer != IntPtr.Zero) CloseHandle(timer);
        }
    }

    public void Dispose()
    {
        _running = false;
        _hooks?.Dispose();
        _hooks = null;
        _pump?.Join(TimeSpan.FromSeconds(1));
        _pump = null;
        try { _sink.Submit(PadState.Neutral); } catch { }
    }

    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2;
    private const uint TIMER_ALL_ACCESS = 0x1F0003;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr completion, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
}
