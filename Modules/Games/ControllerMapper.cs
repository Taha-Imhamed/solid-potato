namespace MultiKeyDashboard.Modules.Games;

/// <summary>An Xbox 360 report: XUSB button bits, triggers 0-255, sticks -32768..32767 (Y up is positive).</summary>
internal readonly record struct PadState(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LX, short LY, short RX, short RY)
{
    public static readonly PadState Neutral = default;
}

/// <summary>
/// Keyboard and mouse to virtual Xbox 360 controller mapping. Pure and thread-safe (the hook thread feeds it,
/// the pump thread reads it); no Win32 or ViGEm here, so it is unit-tested directly.
/// </summary>
internal sealed class ControllerMapper
{
    // XUSB button bits (same values as Nefarius.ViGEm.Client Xbox360Button).
    public static readonly IReadOnlyDictionary<string, ushort> ButtonBits = new Dictionary<string, ushort>
    {
        ["DUP"] = 0x0001, ["DDOWN"] = 0x0002, ["DLEFT"] = 0x0004, ["DRIGHT"] = 0x0008,
        ["START"] = 0x0010, ["BACK"] = 0x0020, ["LS"] = 0x0040, ["RS"] = 0x0080,
        ["LB"] = 0x0100, ["RB"] = 0x0200, ["GUIDE"] = 0x0400,
        ["A"] = 0x1000, ["B"] = 0x2000, ["X"] = 0x4000, ["Y"] = 0x8000
    };

    public static readonly string[] StickOutputs = { "LS_UP", "LS_DOWN", "LS_LEFT", "LS_RIGHT", "RS_UP", "RS_DOWN", "RS_LEFT", "RS_RIGHT" };
    public static readonly string[] MouseInputs = { "mouse:left", "mouse:right", "mouse:middle", "mouse:x1", "mouse:x2" };

    public static bool IsOutput(string o) => ButtonBits.ContainsKey(o) || o is "LT" or "RT" || StickOutputs.Contains(o);

    public static bool IsInput(string i) =>
        MouseInputs.Contains(i) || (i.StartsWith("key:", StringComparison.Ordinal) && int.TryParse(i[4..], out int vk) && vk is > 0 and < 256);

    private readonly object _lock = new();
    private readonly Dictionary<string, List<string>> _map = new(StringComparer.Ordinal);
    private readonly HashSet<string> _down = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _outputs = new(StringComparer.Ordinal);
    private PadProfile _profile = new();
    private double _mouseDx, _mouseDy;
    private double _rx, _ry;

    public ControllerMapper(PadProfile profile) => SetProfile(profile);

    public PadProfile Profile => _profile;

    public void SetProfile(PadProfile profile)
    {
        lock (_lock)
        {
            _profile = profile;
            _map.Clear();
            foreach (var b in profile.Bindings)
            {
                if (!IsInput(b.Input) || !IsOutput(b.Output)) continue;
                if (!_map.TryGetValue(b.Input, out var list)) _map[b.Input] = list = new List<string>();
                if (!list.Contains(b.Output)) list.Add(b.Output);
            }
            ResetLocked();
        }
    }

    public bool UsesMouseButtons
    {
        get { lock (_lock) return _map.Keys.Any(k => k.StartsWith("mouse:", StringComparison.Ordinal)); }
    }

    public bool IsMapped(string input)
    {
        lock (_lock) return _map.ContainsKey(input);
    }

    /// <summary>A key or mouse button changed. Returns true when the input is mapped (the hook then swallows it).</summary>
    public bool OnInput(string input, bool down)
    {
        lock (_lock)
        {
            if (!_map.TryGetValue(input, out var outputs)) return false;
            if (down)
            {
                if (!_down.Add(input)) return true; // Key repeat.
                foreach (var o in outputs) _outputs[o] = _outputs.GetValueOrDefault(o) + 1;
            }
            else if (_down.Remove(input))
            {
                foreach (var o in outputs)
                {
                    int n = _outputs.GetValueOrDefault(o) - 1;
                    if (n <= 0) _outputs.Remove(o); else _outputs[o] = n;
                }
            }
            return true;
        }
    }

    /// <summary>Mouse movement in pixels/counts since the last call (summed until the next <see cref="Compute"/>).</summary>
    public void OnMouseMove(double dx, double dy)
    {
        lock (_lock)
        {
            _mouseDx += dx;
            _mouseDy += dy;
        }
    }

    /// <summary>Releases everything (focus lost, disabled).</summary>
    public void Reset()
    {
        lock (_lock) ResetLocked();
    }

    private void ResetLocked()
    {
        _down.Clear();
        _outputs.Clear();
        _mouseDx = _mouseDy = 0;
        _rx = _ry = 0;
    }

    /// <summary>The report for this tick; <paramref name="dt"/> is the time since the previous tick in seconds.</summary>
    public PadState Compute(double dt)
    {
        lock (_lock)
        {
            ushort buttons = 0;
            foreach (var (o, _) in _outputs)
            {
                if (ButtonBits.TryGetValue(o, out ushort bit)) buttons |= bit;
            }
            byte lt = _outputs.ContainsKey("LT") ? (byte)255 : (byte)0;
            byte rt = _outputs.ContainsKey("RT") ? (byte)255 : (byte)0;

            var (lx, ly) = KeyStick("LS");
            var (kx, ky) = KeyStick("RS");

            double mx = 0, my = 0;
            if (_profile.MouseStick)
            {
                (mx, my) = MouseToStick(_mouseDx, _mouseDy, dt, _profile, ref _rx, ref _ry);
            }
            _mouseDx = _mouseDy = 0;

            // Keys on the right stick win over the mouse while held.
            double rx = kx != 0 || ky != 0 ? kx : mx;
            double ry = kx != 0 || ky != 0 ? ky : my;
            return new PadState(buttons, lt, rt, ToAxis(lx), ToAxis(ly), ToAxis(rx), ToAxis(ry));
        }
    }

    /// <summary>Direction keys to a stick vector on the unit circle (diagonals are 0.707, not 1).</summary>
    private (double X, double Y) KeyStick(string stick)
    {
        double x = (_outputs.ContainsKey(stick + "_RIGHT") ? 1 : 0) - (_outputs.ContainsKey(stick + "_LEFT") ? 1 : 0);
        double y = (_outputs.ContainsKey(stick + "_UP") ? 1 : 0) - (_outputs.ContainsKey(stick + "_DOWN") ? 1 : 0);
        double len = Math.Sqrt(x * x + y * y);
        return len > 1 ? (x / len, y / len) : (x, y);
    }

    /// <summary>
    /// Mouse velocity to right-stick deflection. Speed (counts/s x sensitivity) reaches full deflection at
    /// 2000 counts/s; the curve exponent shapes the response; anti-dead-zone lifts small values past the game's
    /// dead zone. Direction is kept (the curve applies to the vector length). Light smoothing (about 25 ms)
    /// avoids jitter from uneven mouse reports; the stick returns to centre when the mouse stops.
    /// Screen Y grows downwards, stick Y upwards.
    /// </summary>
    public static (double X, double Y) MouseToStick(double dx, double dy, double dt, PadProfile p, ref double sx, ref double sy)
    {
        if (dt <= 0) dt = 0.004;
        double sens = Math.Clamp(p.Sensitivity, 0.1, 5);
        double vx = dx / dt * sens / 2000.0;
        double vy = -dy / dt * sens / 2000.0;
        if (p.InvertY) vy = -vy;

        double alpha = Math.Clamp(dt / 0.025, 0.05, 1);
        sx += (vx - sx) * alpha;
        sy += (vy - sy) * alpha;
        if (Math.Abs(sx) < 1e-4) sx = 0;
        if (Math.Abs(sy) < 1e-4) sy = 0;

        double len = Math.Sqrt(sx * sx + sy * sy);
        if (len < 0.002) return (0, 0);
        double shaped = Math.Pow(Math.Min(1, len), Math.Clamp(p.Curve, 0.3, 3));
        double anti = Math.Clamp(p.AntiDeadzone, 0, 0.5);
        double outLen = Math.Min(1, anti + (1 - anti) * shaped);
        return (sx / len * outLen, sy / len * outLen);
    }

    public static short ToAxis(double v) => (short)Math.Round(Math.Clamp(v, -1, 1) * (v < 0 ? 32768 : 32767));

    // ---------- Defaults ----------

    public const int VK_SPACE = 0x20, VK_LSHIFT = 0xA0, VK_LCONTROL = 0xA2, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_F12 = 0x7B;

    public static PadProfile DefaultProfile() => new()
    {
        Id = "default",
        Name = "Default layout",
        Bindings = new List<PadBinding>
        {
            B('W', "LS_UP"), B('A', "LS_LEFT"), B('S', "LS_DOWN"), B('D', "LS_RIGHT"),
            B(VK_SPACE, "A"), B(VK_LSHIFT, "B"), B('E', "X"), B('Q', "Y"),
            B('R', "RB"), B('F', "LB"), B(VK_LCONTROL, "LS"), B('V', "RS"),
            B(VK_TAB, "BACK"), B(VK_RETURN, "START"),
            B(VK_UP, "DUP"), B(VK_DOWN, "DDOWN"), B(VK_LEFT, "DLEFT"), B(VK_RIGHT, "DRIGHT"),
            new PadBinding { Input = "mouse:left", Output = "RT" },
            new PadBinding { Input = "mouse:right", Output = "LT" },
            new PadBinding { Input = "mouse:middle", Output = "RS" },
            new PadBinding { Input = "mouse:x1", Output = "LB" },
            new PadBinding { Input = "mouse:x2", Output = "RB" }
        }
    };

    private static PadBinding B(int vk, string output) => new() { Input = "key:" + vk, Output = output };
}
