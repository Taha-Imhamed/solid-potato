namespace MultiKeyDashboard.Modules.Games;

/// <summary>One crosshair part in pixels, relative to the centre pixel (0,0 is the centre pixel's top-left).</summary>
internal readonly record struct CrosshairShape(bool Ring, bool Round, int X, int Y, int W, int H, int Stroke);

/// <summary>
/// Crosshair geometry in whole pixels. The page preview (games.tools.js, crosshairShapes) uses the same rules,
/// so what the editor shows is what the overlay draws.
/// Bars are <c>Thickness</c> wide and centred on the centre pixel; arms start <c>Gap</c> pixels from the bar edge
/// and are <c>Size</c> long. Circle: radius <c>Size</c>, stroke <c>Thickness</c>. Dot: <c>Thickness</c> x 2 wide.
/// </summary>
internal static class CrosshairGeometry
{
    public static List<CrosshairShape> Shapes(CrosshairStyle s)
    {
        int t = s.Thickness, g = s.Gap, len = s.Size;
        int off = -(t / 2);
        var list = new List<CrosshairShape>();
        switch (s.Style)
        {
            case "dot":
            {
                int d = Math.Max(2, t * 2);
                int o = -(d / 2);
                list.Add(new CrosshairShape(false, true, o, o, d, d, 0));
                return list;
            }
            case "circle":
            {
                int r = len;
                list.Add(new CrosshairShape(true, true, -r, -r, r * 2 + 1, r * 2 + 1, t));
                break;
            }
            default: // cross and t
                if (s.Style != "t") list.Add(new CrosshairShape(false, false, off, off - g - len, t, len, 0)); // up
                list.Add(new CrosshairShape(false, false, off, off + t + g, t, len, 0));                       // down
                list.Add(new CrosshairShape(false, false, off - g - len, off, len, t, 0));                     // left
                list.Add(new CrosshairShape(false, false, off + t + g, off, len, t, 0));                       // right
                break;
        }
        if (s.CenterDot) list.Add(new CrosshairShape(false, false, off, off, t, t, 0));
        return list;
    }

    /// <summary>Same shape grown by <paramref name="o"/> pixels on every side (the outline behind it).</summary>
    public static CrosshairShape Grow(CrosshairShape s, int o) =>
        s.Ring ? s with { X = s.X - o, Y = s.Y - o, W = s.W + o * 2, H = s.H + o * 2, Stroke = s.Stroke + o * 2 }
               : s with { X = s.X - o, Y = s.Y - o, W = s.W + o * 2, H = s.H + o * 2 };

    /// <summary>Half the window size in pixels: the furthest pixel from the centre plus the outline and a margin.</summary>
    public static int Extent(CrosshairStyle s)
    {
        int max = 0;
        foreach (var p in Shapes(s))
        {
            max = Math.Max(max, Math.Max(Math.Max(-p.X, p.X + p.W), Math.Max(-p.Y, p.Y + p.H)));
        }
        return max + s.Outline + 3;
    }
}
