using System.IO;
using static MultiKeyDashboard.Modules.WindowTools.WinNative;

namespace MultiKeyDashboard.Modules.WindowTools;

internal sealed class WindowInfo
{
    public long Hwnd { get; init; }
    public string Title { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string ProcessPath { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public int Pid { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string State { get; init; } = "normal";
    public string Monitor { get; init; } = "";
    public bool Topmost { get; init; }
    public int Opacity { get; init; } = 100;
    /// <summary>True when the window's process runs as administrator (or can't be inspected, which usually means the same).</summary>
    public bool Elevated { get; init; }
    public string? Icon { get; set; }
}

internal sealed class LayoutWindow
{
    public string ProcessPath { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public string Title { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Monitor { get; set; } = "";
    public int MonitorIndex { get; set; }
    /// <summary>The monitor's bounds when saved (left, top, right, bottom), to scale if the monitor changed.</summary>
    public int[] MonitorBounds { get; set; } = new int[4];
    /// <summary>Restored (normal) window rect in screen pixels (left, top, right, bottom).</summary>
    public int[] Rect { get; set; } = new int[4];
    public string State { get; set; } = "normal";
    public int Dpi { get; set; } = 96;
}

internal sealed class WindowLayout
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Saved { get; set; }
    public List<LayoutWindow> Windows { get; set; } = new();
}

internal sealed class ZoneRect
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

internal sealed class ZoneLayout
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Builtin { get; set; }
    /// <summary>Column widths in percent (e.g. "70,30") and rows per column (e.g. "1,2"), for the editor.</summary>
    public string Columns { get; set; } = "";
    public string Rows { get; set; } = "";
    public List<ZoneRect> Zones { get; set; } = new();
}

/// <summary>Finds, moves, pins and fades top-level windows. Coordinates are physical pixels (per-monitor v2).</summary>
internal sealed class WindowService
{
    private sealed record OpacityOriginal(bool HadLayered, uint Key, byte Alpha, uint Flags, int Percent);

    private readonly object _gate = new();
    private readonly Dictionary<IntPtr, OpacityOriginal> _opacity = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    // ---------- Enumeration ----------

    /// <summary>Alt+Tab-style list: visible, unowned, titled, not cloaked, not tool windows.</summary>
    public List<WindowInfo> List(bool includeOwn = false)
    {
        var handles = new List<IntPtr>();
        EnumWindows((h, _) => { handles.Add(h); return true; }, IntPtr.Zero);
        IntPtr shell = GetShellWindow();
        var list = new List<WindowInfo>();
        foreach (var h in handles)
        {
            var info = Describe(h, shell, includeOwn);
            if (info != null) list.Add(info);
        }
        return list;
    }

    private WindowInfo? Describe(IntPtr h, IntPtr shell, bool includeOwn)
    {
        if (h == shell || !IsWindowVisible(h) || IsCloaked(h)) return null;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return null;
        long ex = ExStyle(h);
        if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_APPWINDOW) == 0) return null;
        string title = GetTitle(h);
        if (title.Length == 0) return null;
        string cls = GetClass(h);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null;
        GetWindowThreadProcessId(h, out uint pid);
        if (!includeOwn && pid == _ownPid) return null;
        if (!GetWindowRect(h, out var r)) return null;

        var (path, elevated) = ProcessInfo(pid);
        bool iconic = IsIconic(h);
        var placement = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (iconic && GetWindowPlacement(h, ref placement)) r = WorkspaceToScreen(placement.rcNormalPosition, h);

        return new WindowInfo
        {
            Hwnd = h.ToInt64(),
            Title = title,
            ClassName = cls,
            ProcessPath = path,
            ProcessName = path.Length > 0 ? Path.GetFileNameWithoutExtension(path) : "",
            Pid = (int)pid,
            X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height,
            State = iconic ? "minimized" : IsZoomed(h) ? "maximized" : "normal",
            Monitor = MonitorOf(h)?.Device ?? "",
            Topmost = (ex & WS_EX_TOPMOST) != 0,
            Opacity = GetOpacity(h),
            Elevated = elevated ?? path.Length == 0
        };
    }

    /// <summary>rcNormalPosition is in workspace coordinates (relative to the primary work area) for most windows.</summary>
    private static RECT WorkspaceToScreen(RECT r, IntPtr hwnd)
    {
        if ((ExStyle(hwnd) & WS_EX_TOOLWINDOW) != 0) return r;
        var primary = Monitors().FirstOrDefault(m => m.Primary);
        if (primary == null) return r;
        int dx = primary.Work.Left - primary.Bounds.Left, dy = primary.Work.Top - primary.Bounds.Top;
        return new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy);
    }

    private static RECT ScreenToWorkspace(RECT r, IntPtr hwnd)
    {
        if ((ExStyle(hwnd) & WS_EX_TOOLWINDOW) != 0) return r;
        var primary = Monitors().FirstOrDefault(m => m.Primary);
        if (primary == null) return r;
        int dx = primary.Work.Left - primary.Bounds.Left, dy = primary.Work.Top - primary.Bounds.Top;
        return new RECT(r.Left - dx, r.Top - dy, r.Right - dx, r.Bottom - dy);
    }

    /// <summary>"active" = the foreground window; "hwnd:&lt;n&gt;" = a specific window (used by the page and tests).</summary>
    public IntPtr Resolve(string spec, out string? error)
    {
        error = null;
        spec = (spec ?? "").Trim();
        IntPtr h;
        if (spec.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase) && long.TryParse(spec[5..], out long v))
        {
            h = new IntPtr(v);
        }
        else
        {
            h = GetForegroundWindow();
            if (h != IntPtr.Zero) h = GetAncestor(h, GA_ROOT);
        }
        if (h == IntPtr.Zero || !IsWindow(h))
        {
            error = "No window is active.";
            return IntPtr.Zero;
        }
        string cls = GetClass(h);
        if (h == GetShellWindow() || cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            error = "The desktop and taskbar can't be changed.";
            return IntPtr.Zero;
        }
        return h;
    }

    // ---------- Moving (DPI safe) ----------

    /// <summary>
    /// Moves a restored window to a screen rect. Done twice: crossing to a monitor with another DPI makes the
    /// window resize itself (WM_DPICHANGED); the second call sets the exact size at the new DPI.
    /// </summary>
    public static bool MoveTo(IntPtr h, RECT r)
    {
        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        bool ok = SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, flags);
        if (!ok) return false;
        if (GetWindowRect(h, out var now) && (now.Left != r.Left || now.Top != r.Top || now.Width != r.Width || now.Height != r.Height))
            ok = SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, flags);
        return ok;
    }

    /// <summary>Visible-frame rect → window rect (adds the invisible resize borders), so windows sit flush.</summary>
    private static RECT WithMargins(IntPtr h, RECT visible)
    {
        var m = FrameMargins(h);
        return new RECT(visible.Left - m.Left, visible.Top - m.Top, visible.Right + m.Right, visible.Bottom + m.Bottom);
    }

    private static void RestoreIfNeeded(IntPtr h)
    {
        if (IsIconic(h) || IsZoomed(h)) ShowWindow(h, SW_SHOWNOACTIVATE);
    }

    public static string? MoveToZone(IntPtr h, ZoneLayout layout, int zoneNumber, int gap)
    {
        if (zoneNumber < 1 || zoneNumber > layout.Zones.Count) return $"Layout \"{layout.Name}\" has zones 1 to {layout.Zones.Count}.";
        var mon = MonitorOf(h);
        if (mon == null) return "Could not find the window's monitor.";
        var target = ZoneRectOn(mon, layout.Zones[zoneNumber - 1], gap);
        RestoreIfNeeded(h);
        if (!MoveTo(h, WithMargins(h, target))) return AccessError();
        // Border widths scale with DPI: correct once more if the window crossed into another DPI.
        var fixedRect = WithMargins(h, target);
        if (GetWindowRect(h, out var now) && (now.Left != fixedRect.Left || now.Width != fixedRect.Width)) MoveTo(h, fixedRect);
        return null;
    }

    public static RECT ZoneRectOn(MonitorArea mon, ZoneRect z, int gap)
    {
        var w = mon.Work;
        double g = gap * mon.Dpi / 96.0 / 2;
        int left = (int)Math.Round(w.Left + w.Width * z.X / 100 + g);
        int top = (int)Math.Round(w.Top + w.Height * z.Y / 100 + g);
        int right = (int)Math.Round(w.Left + w.Width * (z.X + z.W) / 100 - g);
        int bottom = (int)Math.Round(w.Top + w.Height * (z.Y + z.H) / 100 - g);
        return new RECT(left, top, Math.Max(right, left + 50), Math.Max(bottom, top + 50));
    }

    /// <summary>Moves a window to the next (or previous) monitor, keeping its relative position and size.</summary>
    public static string? MoveToMonitor(IntPtr h, int direction)
    {
        var monitors = Monitors();
        if (monitors.Count < 2) return "Only one monitor is connected.";
        var current = MonitorOf(h);
        int index = Math.Max(0, monitors.FindIndex(m => m.Device == current?.Device));
        var target = monitors[(index + direction + monitors.Count) % monitors.Count];
        var source = monitors[index];

        bool wasMax = IsZoomed(h);
        RestoreIfNeeded(h);
        if (!GetWindowRect(h, out var r)) return "Could not read the window position.";
        double sx = (double)target.Work.Width / Math.Max(1, source.Work.Width);
        double sy = (double)target.Work.Height / Math.Max(1, source.Work.Height);
        int width = Math.Min((int)Math.Round(r.Width * sx), target.Work.Width);
        int height = Math.Min((int)Math.Round(r.Height * sy), target.Work.Height);
        int left = target.Work.Left + (int)Math.Round((r.Left - source.Work.Left) * sx);
        int top = target.Work.Top + (int)Math.Round((r.Top - source.Work.Top) * sy);
        left = Math.Clamp(left, target.Work.Left, target.Work.Right - width);
        top = Math.Clamp(top, target.Work.Top, target.Work.Bottom - height);
        if (!MoveTo(h, new RECT(left, top, left + width, top + height))) return AccessError();
        if (wasMax) ShowWindow(h, SW_MAXIMIZE);
        return null;
    }

    private static string AccessError() =>
        System.Runtime.InteropServices.Marshal.GetLastWin32Error() == 5
            ? "Windows blocked the move (the window belongs to an app running as administrator)."
            : "The window could not be moved.";

    // ---------- Layouts ----------

    /// <summary>Snapshot of the open windows; titleFilter (optional) keeps only windows whose title contains it.</summary>
    public WindowLayout Capture(string name, string? titleFilter = null)
    {
        var monitors = Monitors();
        var layout = new WindowLayout { Id = Guid.NewGuid().ToString("N")[..10], Name = name, Saved = DateTime.Now };
        foreach (var w in List())
        {
            if (!string.IsNullOrEmpty(titleFilter) && !w.Title.Contains(titleFilter, StringComparison.OrdinalIgnoreCase)) continue;
            var h = new IntPtr(w.Hwnd);
            var placement = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf<WINDOWPLACEMENT>() };
            RECT normal;
            if (GetWindowPlacement(h, ref placement)) normal = WorkspaceToScreen(placement.rcNormalPosition, h);
            else normal = new RECT(w.X, w.Y, w.X + w.Width, w.Y + w.Height);
            var mon = Monitor(MonitorFromRect(ref normal, MONITOR_DEFAULTTONEAREST));
            if (w.State == "maximized") mon = MonitorOf(h) ?? mon;
            layout.Windows.Add(new LayoutWindow
            {
                ProcessPath = w.ProcessPath,
                ProcessName = w.ProcessName,
                Title = w.Title,
                ClassName = w.ClassName,
                Monitor = mon?.Device ?? "",
                MonitorIndex = mon == null ? 0 : monitors.FindIndex(m => m.Device == mon.Device),
                MonitorBounds = mon == null ? new int[4] : new[] { mon.Bounds.Left, mon.Bounds.Top, mon.Bounds.Right, mon.Bounds.Bottom },
                Rect = new[] { normal.Left, normal.Top, normal.Right, normal.Bottom },
                State = w.State,
                Dpi = mon?.Dpi ?? 96
            });
        }
        return layout;
    }

    /// <summary>Title similarity 0..1: token overlap (Dice), plus credit when one title contains the other.</summary>
    public static double TitleSimilarity(string a, string b)
    {
        static HashSet<string> Tokens(string s) => s.ToLowerInvariant()
            .Split(s.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return 1;
        var ta = Tokens(a);
        var tb = Tokens(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        double dice = 2.0 * ta.Intersect(tb).Count() / (ta.Count + tb.Count);
        if (a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase)) dice = Math.Max(dice, 0.8);
        return dice;
    }

    private static bool SameProcess(LayoutWindow saved, WindowInfo w) =>
        saved.ProcessPath.Length > 0 && w.ProcessPath.Length > 0
            ? string.Equals(saved.ProcessPath, w.ProcessPath, StringComparison.OrdinalIgnoreCase)
            : string.Equals(saved.ProcessName, w.ProcessName, StringComparison.OrdinalIgnoreCase) && saved.ProcessName.Length > 0;

    /// <summary>Pairs saved entries with open windows: same process required; best title (and class) match first.</summary>
    public static List<(LayoutWindow Saved, WindowInfo? Window)> Match(WindowLayout layout, List<WindowInfo> open)
    {
        var candidates = new List<(int S, int W, double Score)>();
        for (int s = 0; s < layout.Windows.Count; s++)
        {
            for (int w = 0; w < open.Count; w++)
            {
                if (!SameProcess(layout.Windows[s], open[w])) continue;
                double score = 0.2 + 0.6 * TitleSimilarity(layout.Windows[s].Title, open[w].Title)
                               + (layout.Windows[s].ClassName == open[w].ClassName ? 0.2 : 0);
                candidates.Add((s, w, score));
            }
        }
        var usedS = new HashSet<int>();
        var usedW = new HashSet<int>();
        var result = new WindowInfo?[layout.Windows.Count];
        foreach (var c in candidates.OrderByDescending(c => c.Score))
        {
            if (usedS.Contains(c.S) || usedW.Contains(c.W)) continue;
            usedS.Add(c.S);
            usedW.Add(c.W);
            result[c.S] = open[c.W];
        }
        return layout.Windows.Select((s, i) => (s, result[i])).ToList();
    }

    /// <summary>Puts one window where the layout had it, scaling the rect if that monitor changed or is gone.</summary>
    public static string? Place(IntPtr h, LayoutWindow saved)
    {
        var monitors = Monitors();
        var target = monitors.FirstOrDefault(m => m.Device == saved.Monitor)
                     ?? (saved.MonitorIndex >= 0 && saved.MonitorIndex < monitors.Count ? monitors[saved.MonitorIndex] : null)
                     ?? monitors.FirstOrDefault(m => m.Primary);
        if (target == null) return "No monitor.";

        var r = new RECT(saved.Rect[0], saved.Rect[1], saved.Rect[2], saved.Rect[3]);
        var mb = new RECT(saved.MonitorBounds[0], saved.MonitorBounds[1], saved.MonitorBounds[2], saved.MonitorBounds[3]);
        if (mb.Width > 0 && mb.Height > 0 && (mb.Left != target.Bounds.Left || mb.Top != target.Bounds.Top
                                              || mb.Width != target.Bounds.Width || mb.Height != target.Bounds.Height))
        {
            double sx = (double)target.Bounds.Width / mb.Width, sy = (double)target.Bounds.Height / mb.Height;
            int left = target.Bounds.Left + (int)Math.Round((r.Left - mb.Left) * sx);
            int top = target.Bounds.Top + (int)Math.Round((r.Top - mb.Top) * sy);
            r = new RECT(left, top, left + (int)Math.Round(r.Width * sx), top + (int)Math.Round(r.Height * sy));
        }

        RestoreIfNeeded(h);
        if (!MoveTo(h, r)) return AccessError();

        if (saved.State == "maximized")
        {
            ShowWindow(h, SW_MAXIMIZE);
        }
        else if (saved.State == "minimized")
        {
            ShowWindow(h, SW_SHOWMINNOACTIVE);
        }
        return null;
    }

    // ---------- Pin on top ----------

    public static bool IsPinned(IntPtr h) => (ExStyle(h) & WS_EX_TOPMOST) != 0;

    public static string? Pin(IntPtr h, bool on)
    {
        bool ok = SetWindowPos(h, on ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        if (!ok || IsPinned(h) != on) return AccessError().Replace("moved", "changed").Replace("the move", "the change");
        return null;
    }

    // ---------- Opacity ----------

    public int GetOpacity(IntPtr h)
    {
        lock (_gate)
        {
            if (_opacity.TryGetValue(h, out var o)) return o.Percent;
        }
        if ((ExStyle(h) & WS_EX_LAYERED) != 0 && GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & LWA_ALPHA) != 0)
            return (int)Math.Round(alpha * 100 / 255.0);
        return 100;
    }

    /// <summary>
    /// 10-100 %. Adds WS_EX_LAYERED as needed and remembers the original style; at 100 % the original
    /// extended style (and any original layered attributes) is put back.
    /// </summary>
    public string? SetOpacity(IntPtr h, int percent)
    {
        percent = Math.Clamp(percent, 10, 100);
        lock (_gate)
        {
            _opacity.TryGetValue(h, out var original);
            if (percent >= 100)
            {
                if (original == null) return null;
                _opacity.Remove(h);
                return Restore(h, original);
            }

            if (original == null)
            {
                long ex = ExStyle(h);
                bool layered = (ex & WS_EX_LAYERED) != 0;
                uint key = 0, flags = 0;
                byte alpha = 255;
                if (layered) GetLayeredWindowAttributes(h, out key, out alpha, out flags);
                original = new OpacityOriginal(layered, key, alpha, flags, percent);
                if (!layered) SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex | WS_EX_LAYERED));
            }

            byte a = (byte)Math.Round(percent * 255 / 100.0);
            uint lwa = LWA_ALPHA | (original.Flags & LWA_COLORKEY);
            if (!SetLayeredWindowAttributes(h, original.Key, a, lwa))
            {
                Restore(h, original);
                _opacity.Remove(h);
                return AccessError().Replace("moved", "changed").Replace("the move", "the change");
            }
            _opacity[h] = original with { Percent = percent };
            return null;
        }
    }

    private static string? Restore(IntPtr h, OpacityOriginal o)
    {
        if (!IsWindow(h)) return null;
        if (o.HadLayered)
        {
            SetLayeredWindowAttributes(h, o.Key, o.Alpha, o.Flags == 0 ? LWA_ALPHA : o.Flags);
        }
        else
        {
            long ex = ExStyle(h);
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex & ~WS_EX_LAYERED));
            // Repaint the frame now that the window is no longer layered.
            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        return null;
    }

    /// <summary>Puts every window this app made transparent back to normal (on exit).</summary>
    public void RestoreAll()
    {
        lock (_gate)
        {
            foreach (var (h, o) in _opacity) { try { Restore(h, o); } catch { } }
            _opacity.Clear();
        }
    }
}
