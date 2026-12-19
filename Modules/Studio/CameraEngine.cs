using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>What the engine does to each frame. Immutable: swap the whole record to change it.</summary>
internal sealed record CameraOptions(
    string Effect, int Blur, byte R, byte G, byte B, string ImagePath, int Edge, int Temporal, bool Mirror, bool AutoFrame)
{
    public static CameraOptions From(CameraSettings s)
    {
        var (r, g, b) = StudioColor.Parse(s.Color);
        return new CameraOptions(s.Effect, s.BlurStrength, r, g, b, s.ImagePath, s.EdgeSmooth, s.Temporal, s.Mirror, s.AutoFrame);
    }
}

/// <summary>
/// The background blur / removal pipeline, on its own thread at up to 30 frames per second:
/// source frame -> crop (cover or auto-framing), mirror and scale to 1280 x 720 -> person mask from the
/// segmentation model (256 x 256) -> temporal and edge smoothing -> background (mask-weighted blur, image,
/// colour or transparent) -> composite. A second thread encodes JPEGs for the feed server, only while
/// someone is watching. Everything stays in memory; nothing is recorded or sent anywhere.
/// </summary>
internal sealed class CameraEngine : IDisposable
{
    public const int W = 1280, H = 720;
    public const int AlphaW = 640, AlphaH = 360;
    private const int QW = 320, QH = 180;
    private const double FramePeriodMs = 1000.0 / 30.0;

    private readonly ParallelOptions _parallel = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
    private readonly byte[] _work = new byte[W * H * 4];
    private readonly byte[] _out = new byte[W * H * 4];
    private readonly byte[] _quarter = new byte[QW * QH * 3];
    private readonly int[] _qb = new int[QW * QH], _qg = new int[QW * QH], _qr = new int[QW * QH], _qw = new int[QW * QH];
    private readonly int[][] _qt = { new int[QW * QH], new int[QW * QH], new int[QW * QH], new int[QW * QH] };
    private readonly int[] _qx0 = new int[W], _qx1 = new int[W], _qxf = new int[W];
    private readonly byte[] _colorRow = new byte[W * 3];
    private readonly byte[] _checkerA = new byte[W * 3], _checkerB = new byte[W * 3];
    private int[] _mx0 = Array.Empty<int>(), _mx1 = Array.Empty<int>(), _mxf = Array.Empty<int>();
    private float[] _raw = Array.Empty<float>(), _smooth = Array.Empty<float>(), _blurTemp = Array.Empty<float>();
    private byte[] _mask = Array.Empty<byte>();
    private int _mw, _mh;
    private bool _maskPrimed;
    private byte[]? _background; // BGR, W x H
    private string _backgroundPath = "";
    private string? _backgroundError;
    private double _cropX, _cropY, _cropW, _cropH; // current auto-framing crop, source pixels
    private bool _cropPrimed;

    private Thread? _thread;
    private Thread? _encoder;
    private volatile bool _run;
    private volatile CameraOptions _options;
    private volatile IFrameSource? _source;
    private volatile Segmenter? _segmenter;
    private IntPtr _timer;

    // Encoder hand-off.
    private readonly object _encLock = new();
    private readonly byte[] _encOpaque = new byte[W * H * 4];
    private readonly byte[] _encColor = new byte[W * H * 4];
    private byte[] _encMask = Array.Empty<byte>();
    private int _encMaskW, _encMaskH;
    private bool _encHasOpaque, _encHasAlpha;

    public CameraEngine(CameraOptions options)
    {
        _options = options;
        for (int x = 0; x < W; x++)
        {
            Tap(x, W, QW, out _qx0[x], out _qx1[x], out _qxf[x]);
            bool light = ((x >> 4) & 1) == 0;
            for (int c = 0; c < 3; c++)
            {
                _checkerA[x * 3 + c] = light ? (byte)0xC4 : (byte)0x8E;
                _checkerB[x * 3 + c] = light ? (byte)0x8E : (byte)0xC4;
            }
        }
    }

    // ----- Wiring (set before Start; read on the engine threads) -----

    /// <summary>Who wants JPEGs: (Motion JPEG viewers, WebSocket viewers that can show transparency).</summary>
    public Func<(bool Opaque, bool Alpha)>? JpegDemand { get; set; }

    /// <summary>A frame was encoded: (jpeg, colour jpeg for transparency, mask jpeg). Encoder thread.</summary>
    public Action<byte[]?, byte[]?, byte[]?>? JpegReady { get; set; }

    /// <summary>A finished BGRA frame (W x H). Engine thread; copy it before returning.</summary>
    public Action<byte[]>? FrameReady { get; set; }

    public CameraOptions Options
    {
        get => _options;
        set => _options = value;
    }

    /// <summary>The frame source. The caller disposes the previous one.</summary>
    public IFrameSource? Source
    {
        get => _source;
        set => _source = value;
    }

    public Segmenter? Segmenter
    {
        get => _segmenter;
        set => _segmenter = value;
    }

    // ----- Readouts (any thread) -----

    public bool Running => _run;
    public volatile bool HasFrames;
    public volatile bool PersonFound;
    public double Fps { get; private set; }
    public double FrameMs { get; private set; }
    public double InferMs { get; private set; }
    public double EncodeMs { get; private set; }
    public int SourceWidth { get; private set; }
    public int SourceHeight { get; private set; }
    public string? BackgroundError => _backgroundError;

    public void Start()
    {
        if (_run) return;
        _run = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Studio camera engine" };
        _encoder = new Thread(EncodeLoop) { IsBackground = true, Name = "Studio camera encoder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        _encoder.Start();
    }

    public void Stop()
    {
        if (!_run) return;
        _run = false;
        lock (_encLock) Monitor.PulseAll(_encLock);
        _thread?.Join(2000);
        _encoder?.Join(2000);
        _thread = null;
        _encoder = null;
        HasFrames = false;
        Fps = FrameMs = InferMs = EncodeMs = 0;
    }

    public void Dispose()
    {
        Stop();
        _segmenter?.Dispose();
        _segmenter = null;
    }

    // ----- The loop -----

    private void Loop()
    {
        _timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* high resolution */, 0x1F0003);
        var clock = Stopwatch.StartNew();
        byte[] src = Array.Empty<byte>();
        long sequence = 0;
        IFrameSource? last = null;
        double next = 0, windowStart = 0, sumFrame = 0, sumInfer = 0;
        int frames = 0;
        try
        {
            while (_run)
            {
                var source = _source;
                if (!ReferenceEquals(source, last))
                {
                    last = source;
                    sequence = 0;
                    _maskPrimed = false;
                    _cropPrimed = false;
                    HasFrames = false;
                }
                if (source == null || !source.TryRead(ref src, ref sequence, out int sw, out int sh) || sw < 2 || sh < 2)
                {
                    HasFrames = false;
                    Fps = 0;
                    Thread.Sleep(20);
                    next = clock.Elapsed.TotalMilliseconds;
                    windowStart = next;
                    frames = 0;
                    sumFrame = sumInfer = 0;
                    continue;
                }

                double t0 = clock.Elapsed.TotalMilliseconds;
                double infer;
                try
                {
                    infer = Process(src, sw, sh, clock);
                }
                catch
                {
                    // A frame that can't be processed (for example a source that changed size mid-copy): skip it.
                    Thread.Sleep(5);
                    continue;
                }
                double t1 = clock.Elapsed.TotalMilliseconds;
                SourceWidth = sw;
                SourceHeight = sh;
                HasFrames = true;
                frames++;
                sumFrame += t1 - t0;
                sumInfer += infer;
                if (t1 - windowStart >= 1000)
                {
                    Fps = frames * 1000.0 / (t1 - windowStart);
                    FrameMs = sumFrame / frames;
                    InferMs = sumInfer / frames;
                    frames = 0;
                    sumFrame = sumInfer = 0;
                    windowStart = t1;
                }

                next += FramePeriodMs;
                if (next < t1) next = t1; // running behind: don't try to catch up
                WaitUntil(clock, next);
            }
        }
        finally
        {
            if (_timer != IntPtr.Zero) CloseHandle(_timer);
            _timer = IntPtr.Zero;
        }
    }

    private void WaitUntil(Stopwatch clock, double untilMs)
    {
        double left = untilMs - clock.Elapsed.TotalMilliseconds;
        if (left <= 0.2) return;
        if (_timer != IntPtr.Zero)
        {
            long due = -(long)(left * 10_000); // relative, 100 ns units
            if (SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                WaitForSingleObject(_timer, 200);
                return;
            }
        }
        Thread.Sleep((int)Math.Max(1, left));
    }

    private double Process(byte[] src, int sw, int sh, Stopwatch clock)
    {
        var o = _options;
        var seg = _segmenter;
        bool needMask = seg != null && (o.Effect != "none" || o.AutoFrame);

        // 1. Crop, mirror, scale.
        Cover(sw, sh, out double cx, out double cy, out double cw, out double ch);
        if (o.AutoFrame && needMask && _cropPrimed)
        {
            cx = _cropX;
            cy = _cropY;
            cw = _cropW;
            ch = _cropH;
        }
        else
        {
            _cropX = cx;
            _cropY = cy;
            _cropW = cw;
            _cropH = ch;
            _cropPrimed = true;
        }
        ScaleInto(src, sw, sh, cx, cy, cw, ch, o.Mirror);

        // 2. Mask.
        double infer = 0;
        if (needMask)
        {
            EnsureMaskBuffers(seg!);
            double a = clock.Elapsed.TotalMilliseconds;
            seg!.Run(_work, W, H, _raw);
            infer = clock.Elapsed.TotalMilliseconds - a;
            PostMask(o);
            if (o.AutoFrame) UpdateAutoFrame(sw, sh, o.Mirror);
        }
        else
        {
            PersonFound = false;
        }

        // 3. Background and composite.
        byte[] result = _out;
        string effect = needMask ? o.Effect : "none";
        switch (effect)
        {
            case "blur":
                BuildBlur(o.Blur);
                Compose(BackgroundKind.Quarter);
                break;
            case "image":
                LoadBackground(o.ImagePath);
                if (_background != null) Compose(BackgroundKind.Image);
                else
                {
                    FillColorRow(0x20, 0x20, 0x20);
                    Compose(BackgroundKind.Color);
                }
                break;
            case "color":
                FillColorRow(o.R, o.G, o.B);
                Compose(BackgroundKind.Color);
                break;
            case "remove":
                Compose(BackgroundKind.Checker);
                break;
            default:
                result = _work;
                break;
        }

        // 4. Hand out.
        FrameReady?.Invoke(result);
        var demand = JpegDemand?.Invoke() ?? (false, false);
        bool alpha = demand.Alpha && effect == "remove";
        bool opaque = demand.Opaque || (demand.Alpha && !alpha);
        if (opaque || alpha)
        {
            lock (_encLock)
            {
                _encHasOpaque = opaque;
                _encHasAlpha = alpha;
                if (opaque) Buffer.BlockCopy(result, 0, _encOpaque, 0, result.Length);
                if (alpha)
                {
                    Buffer.BlockCopy(_work, 0, _encColor, 0, _work.Length);
                    if (_encMask.Length != _mask.Length) _encMask = new byte[_mask.Length];
                    Buffer.BlockCopy(_mask, 0, _encMask, 0, _mask.Length);
                    _encMaskW = _mw;
                    _encMaskH = _mh;
                }
                Monitor.Pulse(_encLock);
            }
        }
        return infer;
    }

    /// <summary>The largest centred 16:9 part of the source.</summary>
    private static void Cover(int sw, int sh, out double x, out double y, out double w, out double h)
    {
        const double aspect = W / (double)H;
        if (sw / (double)sh > aspect)
        {
            h = sh;
            w = sh * aspect;
        }
        else
        {
            w = sw;
            h = sw / aspect;
        }
        x = (sw - w) / 2;
        y = (sh - h) / 2;
    }

    private static void Tap(int index, int outSize, int inSize, out int i0, out int i1, out int frac)
    {
        double s = (index + 0.5) * inSize / outSize - 0.5;
        if (s < 0) s = 0;
        if (s > inSize - 1) s = inSize - 1;
        i0 = (int)s;
        i1 = Math.Min(i0 + 1, inSize - 1);
        frac = (int)((s - i0) * 256);
    }

    /// <summary>Bilinear crop-and-scale of the source into the 1280 x 720 working frame.</summary>
    private void ScaleInto(byte[] src, int sw, int sh, double cx, double cy, double cw, double ch, bool mirror)
    {
        if (src.Length < sw * sh * 4) throw new InvalidOperationException("Short frame.");
        if (!mirror && sw == W && sh == H && cx == 0 && cy == 0 && cw == W && ch == H)
        {
            Buffer.BlockCopy(src, 0, _work, 0, _work.Length);
            return;
        }
        var x0 = new int[W];
        var xf = new int[W];
        var x1 = new int[W];
        for (int x = 0; x < W; x++)
        {
            int dx = mirror ? W - 1 - x : x;
            double s = cx + (dx + 0.5) * cw / W - 0.5;
            s = Math.Clamp(s, 0, sw - 1);
            int i = (int)s;
            x0[x] = i * 4;
            x1[x] = Math.Min(i + 1, sw - 1) * 4;
            xf[x] = (int)((s - i) * 256);
        }
        byte[] work = _work;
        Parallel.For(0, H, _parallel, y =>
        {
            double s = Math.Clamp(cy + (y + 0.5) * ch / H - 0.5, 0, sh - 1);
            int iy = (int)s;
            int fy = (int)((s - iy) * 256);
            int r0 = iy * sw * 4, r1 = Math.Min(iy + 1, sh - 1) * sw * 4;
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                int a = r0 + x0[x], b = r0 + x1[x], c = r1 + x0[x], d = r1 + x1[x];
                int f = xf[x], g = 256 - f;
                for (int k = 0; k < 3; k++)
                {
                    int top = src[a + k] * g + src[b + k] * f;
                    int bottom = src[c + k] * g + src[d + k] * f;
                    work[o + k] = (byte)((top * (256 - fy) + bottom * fy + 32768) >> 16);
                }
                work[o + 3] = 255;
            }
        });
    }

    private void EnsureMaskBuffers(Segmenter seg)
    {
        if (_mw == seg.Width && _mh == seg.Height) return;
        _mw = seg.Width;
        _mh = seg.Height;
        int n = _mw * _mh;
        _raw = new float[n];
        _smooth = new float[n];
        _blurTemp = new float[n];
        _mask = new byte[n];
        _mx0 = new int[W];
        _mx1 = new int[W];
        _mxf = new int[W];
        for (int x = 0; x < W; x++) Tap(x, W, _mw, out _mx0[x], out _mx1[x], out _mxf[x]);
        _maskPrimed = false;
    }

    /// <summary>Temporal smoothing (less flicker), edge smoothing (softer outline), then 0..255.</summary>
    private void PostMask(CameraOptions o)
    {
        int n = _mw * _mh;
        float keep = _maskPrimed ? o.Temporal / 100f * 0.8f : 0f;
        float[] raw = _raw, smooth = _smooth;
        for (int i = 0; i < n; i++)
        {
            float cur = raw[i];
            if (cur < 0) cur = 0;
            else if (cur > 1) cur = 1;
            float prev = smooth[i];
            // Fast changes (movement) pass straight through; small ones (flicker) are averaged.
            float d = cur - prev;
            if (d < 0) d = -d;
            smooth[i] = d > 0.35f ? cur : prev * keep + cur * (1 - keep);
        }
        _maskPrimed = true;

        float[] m = smooth;
        int passes = o.Edge >= 70 ? 2 : o.Edge >= 20 ? 1 : 0;
        if (passes > 0)
        {
            // Blur a copy so the temporal state stays sharp.
            Array.Copy(smooth, raw, n);
            m = raw;
            for (int p = 0; p < passes; p++) Box3(m, _blurTemp, _mw, _mh);
        }

        // A soft threshold around 0.5: narrow = crisp outline, wide = feathered.
        float span = 0.12f + 0.6f * o.Edge / 100f;
        float lo = 0.5f - span / 2, inv = 1f / span;
        long sum = 0;
        byte[] mask = _mask;
        for (int i = 0; i < n; i++)
        {
            float t = (m[i] - lo) * inv;
            if (t <= 0) mask[i] = 0;
            else if (t >= 1)
            {
                mask[i] = 255;
                sum += 255;
            }
            else
            {
                byte v = (byte)(t * t * (3 - 2 * t) * 255f + 0.5f);
                mask[i] = v;
                sum += v;
            }
        }
        PersonFound = sum > n * 255L * 15 / 1000; // more than 1.5 % of the picture
    }

    private static void Box3(float[] data, float[] temp, int w, int h)
    {
        const float third = 1f / 3f;
        for (int y = 0; y < h; y++)
        {
            int r = y * w;
            temp[r] = (data[r] * 2 + data[r + 1]) * third;
            for (int x = 1; x < w - 1; x++) temp[r + x] = (data[r + x - 1] + data[r + x] + data[r + x + 1]) * third;
            temp[r + w - 1] = (data[r + w - 2] + data[r + w - 1] * 2) * third;
        }
        for (int y = 0; y < h; y++)
        {
            int r = y * w, up = Math.Max(0, y - 1) * w, down = Math.Min(h - 1, y + 1) * w;
            for (int x = 0; x < w; x++) data[r + x] = (temp[up + x] + temp[r + x] + temp[down + x]) * third;
        }
    }

    /// <summary>Simple auto-framing: a smoothed 16:9 crop around the person, at most about 1.8x zoom.</summary>
    private void UpdateAutoFrame(int sw, int sh, bool mirror)
    {
        Cover(sw, sh, out double fx, out double fy, out double fw, out double fh);
        double tx = fx, ty = fy, tw = fw, th = fh;
        if (PersonFound)
        {
            int minX = _mw, maxX = -1, minY = _mh, maxY = -1;
            for (int y = 0; y < _mh; y++)
            {
                int r = y * _mw;
                for (int x = 0; x < _mw; x++)
                {
                    if (_mask[r + x] < 128) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX >= minX && maxY >= minY)
            {
                // The mask describes the current crop: map the box back to source pixels.
                double nx0 = minX / (double)_mw, nx1 = (maxX + 1) / (double)_mw;
                if (mirror) (nx0, nx1) = (1 - nx1, 1 - nx0);
                double bx0 = _cropX + nx0 * _cropW, bx1 = _cropX + nx1 * _cropW;
                double by0 = _cropY + minY / (double)_mh * _cropH, by1 = _cropY + (maxY + 1) / (double)_mh * _cropH;
                double bodyH = by1 - by0;
                th = Math.Clamp(Math.Max(bodyH * 1.3, (bx1 - bx0) * 1.5 * H / W), fh * 0.55, fh);
                tw = th * W / H;
                tx = (bx0 + bx1) / 2 - tw / 2;
                ty = by0 - th * 0.12;
                tx = Math.Clamp(tx, fx, fx + fw - tw);
                ty = Math.Clamp(ty, fy, fy + fh - th);
            }
        }
        // Ignore small changes (no jitter), ease towards larger ones.
        double dead = fh * 0.03;
        if (Math.Abs(tx - _cropX) < dead && Math.Abs(ty - _cropY) < dead && Math.Abs(th - _cropH) < dead) return;
        const double ease = 0.06;
        _cropX += (tx - _cropX) * ease;
        _cropY += (ty - _cropY) * ease;
        _cropW += (tw - _cropW) * ease;
        _cropH += (th - _cropH) * ease;
    }

    // ----- Backgrounds -----

    /// <summary>
    /// The blurred background at quarter size. Each pixel is weighted by how much it is background, so the
    /// person's colours don't bleed into the blur as a halo.
    /// </summary>
    private void BuildBlur(int strength)
    {
        byte[] work = _work, mask = _mask;
        int mw = _mw, mh = _mh;
        Parallel.For(0, QH, _parallel, qy =>
        {
            int my = Math.Min(mh - 1, (qy * 2 + 1) * mh / (QH * 2));
            for (int qx = 0; qx < QW; qx++)
            {
                int b = 0, g = 0, r = 0;
                for (int dy = 0; dy < 4; dy += 2)
                {
                    int p = ((qy * 4 + dy) * W + qx * 4) * 4;
                    b += work[p] + work[p + 8];
                    g += work[p + 1] + work[p + 9];
                    r += work[p + 2] + work[p + 10];
                }
                int mx = Math.Min(mw - 1, (qx * 2 + 1) * mw / (QW * 2));
                int weight = 259 - mask[my * mw + mx]; // 4..259: never zero, so fully covered areas still get a colour
                int i = qy * QW + qx;
                _qb[i] = (b >> 2) * weight;
                _qg[i] = (g >> 2) * weight;
                _qr[i] = (r >> 2) * weight;
                _qw[i] = weight;
            }
        });

        int radius = (int)Math.Round(strength / 100.0 * 13);
        if (radius > 0)
        {
            // Three box passes are close to a Gaussian. The four planes are independent.
            int[][] planes = { _qb, _qg, _qr, _qw };
            Parallel.For(0, 4, _parallel, i =>
            {
                for (int pass = 0; pass < 3; pass++) BoxBlur(planes[i], _qt[i], radius);
            });
        }
        byte[] q = _quarter;
        for (int i = 0, o = 0; i < QW * QH; i++, o += 3)
        {
            int w = _qw[i];
            if (w <= 0) w = 1;
            q[o] = (byte)Math.Min(255, _qb[i] / w);
            q[o + 1] = (byte)Math.Min(255, _qg[i] / w);
            q[o + 2] = (byte)Math.Min(255, _qr[i] / w);
        }
    }

    /// <summary>A normalised box blur (horizontal, then vertical) with clamped edges, in place.</summary>
    private static void BoxBlur(int[] data, int[] temp, int radius)
    {
        // Divide by the window size with a multiply: sums stay below 2^26, so 64-bit maths has room.
        long scale = (1L << 24) / (radius * 2 + 1) + 1;
        for (int y = 0; y < QH; y++)
        {
            int row = y * QW;
            long sum = 0;
            for (int k = -radius; k <= radius; k++) sum += data[row + Math.Clamp(k, 0, QW - 1)];
            for (int x = 0; x < QW; x++)
            {
                temp[row + x] = (int)((sum * scale) >> 24);
                sum += data[row + Math.Min(QW - 1, x + radius + 1)] - data[row + Math.Max(0, x - radius)];
            }
        }
        for (int x = 0; x < QW; x++)
        {
            long sum = 0;
            for (int k = -radius; k <= radius; k++) sum += temp[Math.Clamp(k, 0, QH - 1) * QW + x];
            for (int y = 0; y < QH; y++)
            {
                data[y * QW + x] = (int)((sum * scale) >> 24);
                sum += temp[Math.Min(QH - 1, y + radius + 1) * QW + x] - temp[Math.Max(0, y - radius) * QW + x];
            }
        }
    }

    private void FillColorRow(byte r, byte g, byte b)
    {
        if (_colorRow[0] == b && _colorRow[1] == g && _colorRow[2] == r) return;
        for (int x = 0; x < W * 3; x += 3)
        {
            _colorRow[x] = b;
            _colorRow[x + 1] = g;
            _colorRow[x + 2] = r;
        }
    }

    /// <summary>Loads the background picture, scaled to cover 1280 x 720. Engine thread; cached by path.</summary>
    private void LoadBackground(string path)
    {
        if (path == _backgroundPath) return;
        _backgroundPath = path;
        _background = null;
        _backgroundError = null;
        if (string.IsNullOrEmpty(path))
        {
            _backgroundError = "Choose a background picture.";
            return;
        }
        try
        {
            byte[] image = StudioImages.Load(path, 2560, out int iw, out int ih);
            Cover(iw, ih, out double cx, out double cy, out double cw, out double ch);
            var bgr = new byte[W * H * 3];
            for (int y = 0; y < H; y++)
            {
                int sy = Math.Clamp((int)(cy + (y + 0.5) * ch / H), 0, ih - 1);
                for (int x = 0; x < W; x++)
                {
                    int sx = Math.Clamp((int)(cx + (x + 0.5) * cw / W), 0, iw - 1);
                    int s = (sy * iw + sx) * 4, d = (y * W + x) * 3;
                    bgr[d] = image[s];
                    bgr[d + 1] = image[s + 1];
                    bgr[d + 2] = image[s + 2];
                }
            }
            _background = bgr;
        }
        catch (Exception ex)
        {
            _backgroundError = ex is NotSupportedException or FileFormatException ? "Windows can't read that background picture." : ex.Message;
        }
    }

    private enum BackgroundKind { Quarter, Image, Color, Checker }

    private sealed class RowTemp
    {
        public readonly int[] Mask;
        public readonly int[] Quarter = new int[QW * 3];
        public readonly byte[] Row = new byte[W * 3];
        public RowTemp(int maskWidth) => Mask = new int[maskWidth];
    }

    /// <summary>out = person over background, with the mask upscaled bilinearly from model size.</summary>
    private void Compose(BackgroundKind kind)
    {
        byte[] work = _work, output = _out, mask = _mask, quarter = _quarter;
        byte[]? image = _background;
        int mw = _mw, mh = _mh;
        int[] mx0 = _mx0, mx1 = _mx1, mxf = _mxf, qx0 = _qx0, qx1 = _qx1, qxf = _qxf;
        Parallel.For(0, H, _parallel, () => new RowTemp(mw), (y, _, t) =>
        {
            // Mask row: vertical blend of two model rows (8.8 fixed point).
            Tap(y, H, mh, out int my0, out int my1, out int myf);
            int[] mrow = t.Mask;
            int a0 = my0 * mw, a1 = my1 * mw;
            for (int i = 0; i < mw; i++) mrow[i] = mask[a0 + i] * (256 - myf) + mask[a1 + i] * myf;

            byte[] row;
            int rowAt = 0;
            switch (kind)
            {
                case BackgroundKind.Quarter:
                {
                    Tap(y, H, QH, out int qy0, out int qy1, out int qyf);
                    int[] qrow = t.Quarter;
                    int b0 = qy0 * QW * 3, b1 = qy1 * QW * 3;
                    for (int i = 0; i < QW * 3; i++) qrow[i] = quarter[b0 + i] * (256 - qyf) + quarter[b1 + i] * qyf;
                    row = t.Row;
                    for (int x = 0, d = 0; x < W; x++, d += 3)
                    {
                        int i0 = qx0[x] * 3, i1 = qx1[x] * 3, f = qxf[x], g = 256 - f;
                        row[d] = (byte)((qrow[i0] * g + qrow[i1] * f) >> 16);
                        row[d + 1] = (byte)((qrow[i0 + 1] * g + qrow[i1 + 1] * f) >> 16);
                        row[d + 2] = (byte)((qrow[i0 + 2] * g + qrow[i1 + 2] * f) >> 16);
                    }
                    break;
                }
                case BackgroundKind.Image:
                    row = image!;
                    rowAt = y * W * 3;
                    break;
                case BackgroundKind.Checker:
                    row = ((y >> 4) & 1) == 0 ? _checkerA : _checkerB;
                    break;
                default:
                    row = _colorRow;
                    break;
            }

            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4, rowAt += 3)
            {
                int f = mxf[x];
                int alpha = (mrow[mx0[x]] * (256 - f) + mrow[mx1[x]] * f) >> 16; // 0..255
                alpha += alpha >> 7;                                                // 0..256
                int b = row[rowAt], g = row[rowAt + 1], r = row[rowAt + 2];
                output[o] = (byte)(b + (((work[o] - b) * alpha) >> 8));
                output[o + 1] = (byte)(g + (((work[o + 1] - g) * alpha) >> 8));
                output[o + 2] = (byte)(r + (((work[o + 2] - r) * alpha) >> 8));
                output[o + 3] = 255;
            }
            return t;
        }, _ => { });
    }

    // ----- JPEG encoder thread -----

    private void EncodeLoop()
    {
        var opaque = new byte[W * H * 4];
        var color = new byte[W * H * 4];
        var gray = new byte[AlphaW * AlphaH * 4];
        byte[] mask = Array.Empty<byte>();
        var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (codec == null) return;
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
        using var stream = new MemoryStream(512 * 1024);
        var clock = Stopwatch.StartNew();
        double sum = 0;
        int count = 0;
        while (_run)
        {
            bool hasOpaque, hasAlpha;
            int maskW, maskH;
            lock (_encLock)
            {
                while (_run && !_encHasOpaque && !_encHasAlpha) Monitor.Wait(_encLock, 500);
                if (!_run) return;
                hasOpaque = _encHasOpaque;
                hasAlpha = _encHasAlpha;
                maskW = _encMaskW;
                maskH = _encMaskH;
                if (hasOpaque) Buffer.BlockCopy(_encOpaque, 0, opaque, 0, opaque.Length);
                if (hasAlpha)
                {
                    Buffer.BlockCopy(_encColor, 0, color, 0, color.Length);
                    if (mask.Length != _encMask.Length) mask = new byte[_encMask.Length];
                    Buffer.BlockCopy(_encMask, 0, mask, 0, mask.Length);
                }
                _encHasOpaque = _encHasAlpha = false;
            }
            try
            {
                double t0 = clock.Elapsed.TotalMilliseconds;
                byte[]? jpeg = hasOpaque ? Encode(opaque, W, H, codec, quality, stream) : null;
                byte[]? colorJpeg = null, maskJpeg = null;
                if (hasAlpha && maskW > 0 && mask.Length >= maskW * maskH)
                {
                    colorJpeg = Encode(color, W, H, codec, quality, stream);
                    for (int y = 0; y < AlphaH; y++)
                    {
                        Tap(y, AlphaH, maskH, out int y0, out int y1, out int fy);
                        for (int x = 0; x < AlphaW; x++)
                        {
                            Tap(x, AlphaW, maskW, out int x0, out int x1, out int fx);
                            int top = mask[y0 * maskW + x0] * (256 - fx) + mask[y0 * maskW + x1] * fx;
                            int bottom = mask[y1 * maskW + x0] * (256 - fx) + mask[y1 * maskW + x1] * fx;
                            byte v = (byte)((top * (256 - fy) + bottom * fy) >> 16);
                            int o = (y * AlphaW + x) * 4;
                            gray[o] = gray[o + 1] = gray[o + 2] = v;
                            gray[o + 3] = 255;
                        }
                    }
                    maskJpeg = Encode(gray, AlphaW, AlphaH, codec, quality, stream);
                }
                sum += clock.Elapsed.TotalMilliseconds - t0;
                if (++count >= 30)
                {
                    EncodeMs = sum / count;
                    sum = 0;
                    count = 0;
                }
                JpegReady?.Invoke(jpeg, colorJpeg, maskJpeg);
            }
            catch
            {
                // Encoding one frame failed: the next one will do.
            }
        }
    }

    private static byte[] Encode(byte[] bgra, int width, int height, ImageCodecInfo codec, EncoderParameters parameters, MemoryStream stream)
    {
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            using var bitmap = new Bitmap(width, height, width * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
            stream.SetLength(0);
            bitmap.Save(stream, codec, parameters);
            return stream.ToArray();
        }
        finally
        {
            pin.Free();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
