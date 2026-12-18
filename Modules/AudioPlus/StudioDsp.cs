namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Second-order IIR section with RBJ "Audio EQ Cookbook" coefficients (transposed direct form II,
/// double precision so low shelves stay clean). Changing coefficients keeps the state, so a running
/// filter can be retuned without allocating.
/// </summary>
internal sealed class Biquad
{
    private double _b0 = 1, _b1, _b2, _a1, _a2;
    private double _z1, _z2;

    public void Reset()
    {
        _z1 = 0;
        _z2 = 0;
    }

    public void SetIdentity()
    {
        _b0 = 1;
        _b1 = _b2 = _a1 = _a2 = 0;
    }

    public void SetHighPass(double rate, double hz, double q)
    {
        Prepare(rate, hz, q, out double cos, out double alpha);
        double a0 = 1 + alpha;
        Set((1 + cos) / 2 / a0, -(1 + cos) / a0, (1 + cos) / 2 / a0, -2 * cos / a0, (1 - alpha) / a0);
    }

    public void SetLowPass(double rate, double hz, double q)
    {
        Prepare(rate, hz, q, out double cos, out double alpha);
        double a0 = 1 + alpha;
        Set((1 - cos) / 2 / a0, (1 - cos) / a0, (1 - cos) / 2 / a0, -2 * cos / a0, (1 - alpha) / a0);
    }

    /// <summary>Band-pass with 0 dB gain at the centre.</summary>
    public void SetBandPass(double rate, double hz, double q)
    {
        Prepare(rate, hz, q, out double cos, out double alpha);
        double a0 = 1 + alpha;
        Set(alpha / a0, 0, -alpha / a0, -2 * cos / a0, (1 - alpha) / a0);
    }

    public void SetPeaking(double rate, double hz, double q, double gainDb)
    {
        Prepare(rate, hz, q, out double cos, out double alpha);
        double a = Math.Pow(10, gainDb / 40);
        double a0 = 1 + alpha / a;
        Set((1 + alpha * a) / a0, -2 * cos / a0, (1 - alpha * a) / a0, -2 * cos / a0, (1 - alpha / a) / a0);
    }

    /// <summary>Low shelf, shelf slope S = 1 (the steepest without overshoot).</summary>
    public void SetLowShelf(double rate, double hz, double gainDb)
    {
        double a = Math.Pow(10, gainDb / 40);
        Prepare(rate, hz, 0.7071, out double cos, out _);
        double alpha = Math.Sin(W0(rate, hz)) / 2 * Math.Sqrt(2);
        double s = 2 * Math.Sqrt(a) * alpha;
        double a0 = (a + 1) + (a - 1) * cos + s;
        Set(a * ((a + 1) - (a - 1) * cos + s) / a0,
            2 * a * ((a - 1) - (a + 1) * cos) / a0,
            a * ((a + 1) - (a - 1) * cos - s) / a0,
            -2 * ((a - 1) + (a + 1) * cos) / a0,
            ((a + 1) + (a - 1) * cos - s) / a0);
    }

    /// <summary>High shelf, shelf slope S = 1.</summary>
    public void SetHighShelf(double rate, double hz, double gainDb)
    {
        double a = Math.Pow(10, gainDb / 40);
        Prepare(rate, hz, 0.7071, out double cos, out _);
        double alpha = Math.Sin(W0(rate, hz)) / 2 * Math.Sqrt(2);
        double s = 2 * Math.Sqrt(a) * alpha;
        double a0 = (a + 1) - (a - 1) * cos + s;
        Set(a * ((a + 1) + (a - 1) * cos + s) / a0,
            -2 * a * ((a - 1) + (a + 1) * cos) / a0,
            a * ((a + 1) + (a - 1) * cos - s) / a0,
            2 * ((a - 1) - (a + 1) * cos) / a0,
            ((a + 1) - (a - 1) * cos - s) / a0);
    }

    public float Process(float x)
    {
        double y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        return (float)y;
    }

    /// <summary>Exact magnitude response at <paramref name="hz"/>, in dB (for tests and the UI).</summary>
    public double MagnitudeDb(double rate, double hz)
    {
        double w = 2 * Math.PI * hz / rate;
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
        double nr = _b0 + _b1 * c1 + _b2 * c2, ni = -(_b1 * s1 + _b2 * s2);
        double dr = 1 + _a1 * c1 + _a2 * c2, di = -(_a1 * s1 + _a2 * s2);
        double mag2 = (nr * nr + ni * ni) / Math.Max(1e-30, dr * dr + di * di);
        return 10 * Math.Log10(Math.Max(1e-30, mag2));
    }

    private void Set(double b0, double b1, double b2, double a1, double a2)
    {
        _b0 = b0;
        _b1 = b1;
        _b2 = b2;
        _a1 = a1;
        _a2 = a2;
    }

    private static double W0(double rate, double hz) => 2 * Math.PI * Math.Clamp(hz, 10, rate * 0.45) / rate;

    private static void Prepare(double rate, double hz, double q, out double cos, out double alpha)
    {
        double w0 = W0(rate, hz);
        cos = Math.Cos(w0);
        alpha = Math.Sin(w0) / (2 * Math.Max(0.1, q));
    }
}

/// <summary>
/// Feed-forward compressor: RMS-style detector (power envelope with separate attack and release),
/// soft-knee static curve, make-up gain. Allocation-free.
/// </summary>
internal sealed class Compressor
{
    private readonly float _rate;
    private float _env;          // smoothed power
    private float _atk;
    private float _rel;
    private float _thresholdDb = -20f;
    private float _ratio = 3f;
    private float _kneeDb = 6f;
    private float _makeup = 1f;

    public Compressor(float rate)
    {
        _rate = rate;
        SetTimes(5f, 120f);
    }

    /// <summary>Gain reduction of the last sample, dB (0 or negative).</summary>
    public float ReductionDb { get; private set; }

    public void Reset()
    {
        _env = 0f;
        ReductionDb = 0f;
    }

    public void SetTimes(float attackMs, float releaseMs)
    {
        _atk = 1f - MathF.Exp(-1f / (Math.Max(0.1f, attackMs) * 0.001f * _rate));
        _rel = 1f - MathF.Exp(-1f / (Math.Max(1f, releaseMs) * 0.001f * _rate));
    }

    public void Configure(float thresholdDb, float ratio, float kneeDb, float makeupDb)
    {
        _thresholdDb = thresholdDb;
        _ratio = Math.Max(1f, ratio);
        _kneeDb = Math.Max(0f, kneeDb);
        _makeup = MathF.Pow(10f, makeupDb / 20f);
    }

    /// <summary>Static curve: gain change in dB (≤ 0) for a detector level.</summary>
    public static float CurveDb(float levelDb, float thresholdDb, float ratio, float kneeDb)
    {
        float over = levelDb - thresholdDb;
        float slope = 1f / Math.Max(1f, ratio) - 1f;
        if (kneeDb > 0f && 2f * Math.Abs(over) <= kneeDb)
        {
            float t = over + kneeDb / 2f;
            return slope * t * t / (2f * kneeDb);
        }
        return over > 0f ? slope * over : 0f;
    }

    public void Process(float[] x, int frames)
    {
        float min = 0f;
        for (int i = 0; i < frames; i++)
        {
            float s = x[i];
            float p = s * s;
            _env += (p - _env) * (p > _env ? _atk : _rel);
            float levelDb = _env <= 1e-12f ? -120f : 10f * MathF.Log10(_env);
            float gr = CurveDb(levelDb, _thresholdDb, _ratio, _kneeDb);
            if (gr < min) min = gr;
            x[i] = s * (gr < 0f ? MathF.Pow(10f, gr / 20f) : 1f) * _makeup;
        }
        ReductionDb = min;
    }
}

/// <summary>
/// Split-band de-esser. A band-pass side chain (about 6.5 kHz) drives the reduction, which is applied
/// only above about 4.5 kHz: y = g * x + (1 - g) * lowpass(x). With no sibilance g = 1 and the output
/// equals the input exactly; below the crossover lowpass(x) is x, so the voice body is never touched.
/// </summary>
internal sealed class DeEsser
{
    private readonly float _rate;
    private readonly Biquad _side = new();
    private readonly Biquad _low = new();
    private readonly float _atk;
    private readonly float _rel;
    private readonly float _gainSmooth;
    private float _env;
    private float _gain = 1f;
    private float _thresholdDb = -30f;
    private float _maxReductionDb = 8f;

    public DeEsser(float rate)
    {
        _rate = rate;
        _side.SetBandPass(rate, 6500, 1.1);
        _low.SetLowPass(rate, 4500, 0.7071);
        _atk = 1f - MathF.Exp(-1f / (0.0005f * rate));
        _rel = 1f - MathF.Exp(-1f / (0.060f * rate));
        _gainSmooth = 1f - MathF.Exp(-1f / (0.002f * rate));
    }

    public float ReductionDb { get; private set; }

    /// <summary>amount 0–1: 0 = off, 1 = strong (threshold -42 dB, up to 12 dB less sibilance).</summary>
    public void Configure(float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        _thresholdDb = -20f - 22f * amount;
        _maxReductionDb = 4f + 8f * amount;
    }

    public void Reset()
    {
        _side.Reset();
        _low.Reset();
        _env = 0f;
        _gain = 1f;
        ReductionDb = 0f;
    }

    public void Process(float[] x, int frames)
    {
        float min = 0f;
        for (int i = 0; i < frames; i++)
        {
            float s = x[i];
            float a = Math.Abs(_side.Process(s));
            _env += (a - _env) * (a > _env ? _atk : _rel);
            float envDb = _env <= 1e-6f ? -120f : 20f * MathF.Log10(_env);
            float red = Math.Min(_maxReductionDb, Math.Max(0f, envDb - _thresholdDb) * 0.75f); // 4:1 above threshold
            float target = red > 0f ? MathF.Pow(10f, -red / 20f) : 1f;
            _gain += (target - _gain) * _gainSmooth;
            float lp = _low.Process(s);
            x[i] = _gain * s + (1f - _gain) * lp;
            if (-red < min) min = -red;
        }
        ReductionDb = min;
    }
}

/// <summary>
/// Brickwall look-ahead limiter. Every sample's required gain (ceiling / |x|) goes through a sliding
/// minimum over the look-ahead window, an exponential release, and a moving average over the same
/// window; the audio is delayed by the window minus one sample. The averaged gain therefore reaches
/// each peak's required gain exactly when that peak leaves the delay line, so nothing ever exceeds the
/// ceiling (a final clamp catches float rounding). About 3 ms latency.
/// </summary>
internal sealed class BrickwallLimiter
{
    private readonly int _window;
    private readonly float[] _delay;
    private int _delayPos;
    private readonly float[] _targets;
    private readonly float[] _hold;
    private int _pos;
    private float _min = 1f;
    private int _minAge;
    private double _sum;
    private float _held = 1f;
    private readonly float _releaseCoef;
    private float _ceiling = 0.8912509f; // -1 dBFS

    public BrickwallLimiter(float rate, float lookaheadMs = 3f, float releaseMs = 80f)
    {
        _window = Math.Max(2, (int)MathF.Round(rate * lookaheadMs / 1000f));
        _delay = new float[_window - 1];
        _targets = new float[_window];
        _hold = new float[_window];
        _releaseCoef = 1f - MathF.Exp(-1f / (releaseMs * 0.001f * rate));
        Reset();
    }

    /// <summary>Latency in samples.</summary>
    public int Latency => _window - 1;

    public float Ceiling => _ceiling;

    /// <summary>Lowest gain of the last buffer, dB (0 = not limiting).</summary>
    public float ReductionDb { get; private set; }

    public void SetCeilingDb(float db) => _ceiling = MathF.Pow(10f, Math.Clamp(db, -24f, 0f) / 20f);

    public void Reset()
    {
        Array.Clear(_delay);
        Array.Fill(_targets, 1f);
        Array.Fill(_hold, 1f);
        _delayPos = 0;
        _pos = 0;
        _min = 1f;
        _minAge = 0;
        _sum = _window;
        _held = 1f;
        ReductionDb = 0f;
    }

    public void Process(float[] x, int frames)
    {
        float lowest = 1f;
        float ceiling = _ceiling;
        for (int i = 0; i < frames; i++)
        {
            float s = x[i];
            float a = Math.Abs(s);
            float t = a > ceiling ? ceiling / a : 1f;

            // Sliding minimum of the required gains over the window.
            _targets[_pos] = t;
            if (t <= _min)
            {
                _min = t;
                _minAge = 0;
            }
            else if (++_minAge >= _window)
            {
                _min = 1f;
                _minAge = 0;
                for (int k = 0; k < _window; k++)
                {
                    int idx = _pos - k;
                    if (idx < 0) idx += _window;
                    if (_targets[idx] < _min)
                    {
                        _min = _targets[idx];
                        _minAge = k;
                    }
                }
            }

            // Release (never above the held minimum), then the moving average.
            float h = _held + (1f - _held) * _releaseCoef;
            if (h > _min) h = _min;
            _held = h;
            _sum += h - _hold[_pos];
            _hold[_pos] = h;
            if (++_pos >= _window) _pos = 0;
            if (_pos == 0) _sum = Recount(); // stop float drift once per window
            float g = (float)(_sum / _window);
            if (g < lowest) lowest = g;

            float delayed;
            if (_delay.Length > 0)
            {
                delayed = _delay[_delayPos];
                _delay[_delayPos] = s;
                if (++_delayPos >= _delay.Length) _delayPos = 0;
            }
            else
            {
                delayed = s;
            }

            float y = delayed * g;
            if (y > ceiling) y = ceiling;
            else if (y < -ceiling) y = -ceiling;
            x[i] = y;
        }
        ReductionDb = lowest >= 1f ? 0f : 20f * MathF.Log10(Math.Max(lowest, 1e-6f));
    }

    private double Recount()
    {
        double sum = 0;
        for (int k = 0; k < _window; k++) sum += _hold[k];
        return sum;
    }
}

/// <summary>
/// Automatic gain control for a quiet mic. Works on 10 ms blocks: it only learns while the block is
/// clearly above the background (the gate is open and the level is at least 9 dB over a tracked noise
/// floor), and otherwise freezes its gain, so silence and room noise never get pumped up. The gain moves
/// in dB with a fast attack (turning down, ~0.25 s) and a slow release (turning up, ~1.2 s), and is
/// interpolated per sample so it never zippers.
/// </summary>
internal sealed class AutoLevel
{
    private const float ActiveMarginDb = 9f;
    private const float FloorRiseDbPerSec = 2f;
    private const float FloorCeilingDb = -45f;
    private const float AbsoluteMinDb = -70f;
    private const int SeedBlocks = 20;

    private readonly int _blockLen;
    private readonly float _blockSeconds;
    private readonly float _levelCoef;
    private readonly float _attackCoef;
    private readonly float _releaseCoef;
    private double _blockSum;
    private int _blockCount;
    private int _blocksSeen;
    private float _floorDb = 0f;
    private float _speechDb = -120f;
    private bool _haveSpeech;
    private float _gainDb;
    private float _gain = 1f;      // applied (interpolated) linear gain
    private float _gainTarget = 1f;
    private float _gainStep;

    public AutoLevel(float rate)
    {
        _blockLen = Math.Max(1, (int)(rate * 0.01f));
        _blockSeconds = _blockLen / rate;
        _levelCoef = 1f - MathF.Exp(-_blockSeconds / 0.3f);
        _attackCoef = 1f - MathF.Exp(-_blockSeconds / 0.25f);
        _releaseCoef = 1f - MathF.Exp(-_blockSeconds / 1.2f);
    }

    public float GainDb => _gainDb;
    public float FloorDb => _floorDb;
    /// <summary>True while the last block counted as voice (the gain was allowed to move).</summary>
    public bool Learning { get; private set; }

    public void Reset(float startGainDb = 0f)
    {
        _blockSum = 0;
        _blockCount = 0;
        _blocksSeen = 0;
        _floorDb = 0f;
        _speechDb = -120f;
        _haveSpeech = false;
        _gainDb = startGainDb;
        _gain = _gainTarget = MathF.Pow(10f, startGainDb / 20f);
        _gainStep = 0f;
        Learning = false;
    }

    /// <summary>Applies the gain in place. <paramref name="gateClosed"/> freezes learning for this buffer.</summary>
    public void Process(float[] x, int frames, float targetDb, float minGainDb, float maxGainDb, bool gateClosed)
    {
        for (int i = 0; i < frames; i++)
        {
            float s = x[i];
            _blockSum += s * s;
            if (++_blockCount >= _blockLen) EndBlock(targetDb, minGainDb, maxGainDb, gateClosed);

            if (_gainStep != 0f)
            {
                _gain += _gainStep;
                if ((_gainStep > 0f && _gain >= _gainTarget) || (_gainStep < 0f && _gain <= _gainTarget))
                {
                    _gain = _gainTarget;
                    _gainStep = 0f;
                }
            }
            x[i] = s * _gain;
        }
    }

    private void EndBlock(float targetDb, float minGainDb, float maxGainDb, bool gateClosed)
    {
        float blockDb = MicFxProcessor.Db(MathF.Sqrt((float)(_blockSum / _blockCount)));
        _blockSum = 0;
        _blockCount = 0;

        // Noise floor: seeded from the quietest of the first 200 ms, then follows drops at once
        // and rises only slowly (a long steady sound is treated as background after a while).
        if (_blocksSeen < SeedBlocks)
        {
            _floorDb = _blocksSeen == 0 ? blockDb : Math.Min(_floorDb, blockDb);
            _blocksSeen++;
        }
        else if (blockDb < _floorDb)
        {
            _floorDb = blockDb;
        }
        else
        {
            _floorDb += Math.Min(FloorRiseDbPerSec * _blockSeconds, blockDb - _floorDb);
        }
        _floorDb = Math.Min(_floorDb, FloorCeilingDb);

        bool active = !gateClosed && _blocksSeen >= SeedBlocks && blockDb > AbsoluteMinDb && blockDb > _floorDb + ActiveMarginDb;
        Learning = active;
        if (active)
        {
            if (!_haveSpeech)
            {
                _speechDb = blockDb;
                _haveSpeech = true;
            }
            else
            {
                _speechDb += (blockDb - _speechDb) * _levelCoef;
            }
            float desired = Math.Clamp(targetDb - _speechDb, minGainDb, maxGainDb);
            _gainDb += (desired - _gainDb) * (desired < _gainDb ? _attackCoef : _releaseCoef);
        }
        _gainDb = Math.Clamp(_gainDb, minGainDb, maxGainDb);

        float target = MathF.Pow(10f, _gainDb / 20f);
        if (MathF.Abs(target - _gainTarget) > 1e-7f || MathF.Abs(target - _gain) > 1e-7f)
        {
            _gainTarget = target;
            _gainStep = (target - _gain) / _blockLen;
        }
    }
}

/// <summary>
/// "Studio voice" and "Boost quiet mic" as one stage of the mic chain:
/// EQ (low cut, warmth shelf, presence peak, air shelf) -> de-esser -> studio compressor ->
/// boost (fixed gain or auto level) -> boost compressor -> brickwall limiter (-1 dBFS, 3 ms look-ahead).
/// Stages that are switched off are skipped. Allocation-free.
/// </summary>
internal sealed class VoiceChain
{
    public const float CeilingDb = -1f;

    private readonly float _rate;
    private readonly Biquad _lowCut = new();
    private readonly Biquad _warmth = new();
    private readonly Biquad _presence = new();
    private readonly Biquad _air = new();
    private readonly DeEsser _deEsser;
    private readonly Compressor _studioComp;
    private readonly AutoLevel _auto;
    private readonly Compressor _boostComp;
    private readonly BrickwallLimiter _limiter;
    private StudioParams? _studio;
    private float _manualGain = 1f;
    private float _manualTarget = 1f;
    private readonly float _manualStep;
    private bool _autoWasOn;

    public VoiceChain(float rate)
    {
        _rate = rate;
        _deEsser = new DeEsser(rate);
        _studioComp = new Compressor(rate);
        _auto = new AutoLevel(rate);
        _boostComp = new Compressor(rate);
        _boostComp.SetTimes(5f, 150f);
        _boostComp.Configure(-14f, 4f, 6f, 0f);
        _limiter = new BrickwallLimiter(rate, 3f, 80f);
        _limiter.SetCeilingDb(CeilingDb);
        _manualStep = 1f / (0.05f * rate); // gain slider changes glide over ~50 ms per unit
    }

    /// <summary>Current boost gain in dB (auto level's gain in auto mode).</summary>
    public float BoostGainDb { get; private set; }
    public float LimiterReductionDb => _limiter.ReductionDb;
    public float CompressorReductionDb => Math.Min(_studioComp.ReductionDb, _boostComp.ReductionDb);
    public float DeEssReductionDb => _deEsser.ReductionDb;
    public bool AutoLearning => _auto.Learning;

    public void Reset()
    {
        _lowCut.Reset();
        _warmth.Reset();
        _presence.Reset();
        _air.Reset();
        _deEsser.Reset();
        _studioComp.Reset();
        _boostComp.Reset();
        _limiter.Reset();
        _auto.Reset();
        _autoWasOn = false;
        _manualGain = _manualTarget;
    }

    private void ConfigureStudio(StudioParams s)
    {
        if (ReferenceEquals(s, _studio)) return;
        _studio = s;
        if (s.LowCutHz > 0) _lowCut.SetHighPass(_rate, s.LowCutHz, 0.7071); else _lowCut.SetIdentity();
        _warmth.SetLowShelf(_rate, s.WarmthHz, s.WarmthDb);
        _presence.SetPeaking(_rate, s.PresenceHz, 1.0, s.PresenceDb);
        _air.SetHighShelf(_rate, s.AirHz, s.AirDb);
        _deEsser.Configure(s.DeEss);
        _studioComp.SetTimes(8f, 160f);
        _studioComp.Configure(s.CompThresholdDb, s.CompRatio, 6f, s.MakeupDb);
    }

    /// <summary>Processes mono samples in place.</summary>
    public void Process(float[] x, int frames, MicFxParams p, bool gateClosed)
    {
        var s = p.Studio;
        if (s.Enabled)
        {
            ConfigureStudio(s);
            for (int i = 0; i < frames; i++)
            {
                float v = x[i];
                if (s.LowCutHz > 0) v = _lowCut.Process(v);
                v = _warmth.Process(v);
                v = _presence.Process(v);
                x[i] = _air.Process(v);
            }
            if (s.DeEss > 0f) _deEsser.Process(x, frames);
            if (s.CompRatio > 1f) _studioComp.Process(x, frames);
            else if (s.MakeupDb != 0f)
            {
                float g = MathF.Pow(10f, s.MakeupDb / 20f);
                for (int i = 0; i < frames; i++) x[i] *= g;
            }
        }

        if (p.Boost)
        {
            if (p.BoostAuto)
            {
                if (!_autoWasOn) _auto.Reset(0f);
                _autoWasOn = true;
                _auto.Process(x, frames, p.BoostTargetDb, -12f, 24f, gateClosed);
                BoostGainDb = _auto.GainDb;
                _manualGain = MathF.Pow(10f, _auto.GainDb / 20f); // switching back to manual glides from here
            }
            else
            {
                _autoWasOn = false;
                _manualTarget = MathF.Pow(10f, Math.Clamp(p.BoostGainDb, 0f, 24f) / 20f);
                float step = Math.Max(_manualStep, MathF.Abs(_manualTarget - _manualGain) / Math.Max(1, frames));
                for (int i = 0; i < frames; i++)
                {
                    if (_manualGain < _manualTarget) _manualGain = Math.Min(_manualTarget, _manualGain + step);
                    else if (_manualGain > _manualTarget) _manualGain = Math.Max(_manualTarget, _manualGain - step);
                    x[i] *= _manualGain;
                }
                BoostGainDb = MicFxProcessor.Db(_manualGain);
            }
            _boostComp.Process(x, frames);
        }
        else
        {
            BoostGainDb = 0f;
            _autoWasOn = false;
        }

        _limiter.Process(x, frames);
    }
}
