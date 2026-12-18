using NAudio.Dsp;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Immutable mic processing settings. The UI thread builds a new instance for every change and
/// publishes it through <see cref="MicFxShared.Current"/>; the audio thread picks it up on its next
/// buffer. Nothing here is ever mutated after construction, so no locks are needed.
/// </summary>
public sealed record MicFxParams
{
    public static readonly MicFxParams Off = new();

    public bool HighPass { get; init; }
    /// <summary>High-pass corner, 40–250 Hz.</summary>
    public float HighPassHz { get; init; } = 90f;

    public bool Denoise { get; init; }
    /// <summary>Spectral noise reduction strength, 0–1.</summary>
    public float DenoiseStrength { get; init; } = 0.5f;

    public bool Gate { get; init; }
    /// <summary>Gate opening level in dBFS (RMS).</summary>
    public float GateThresholdDb { get; init; } = -45f;
    public float GateAttackMs { get; init; } = 3f;
    public float GateHoldMs { get; init; } = 150f;
    public float GateReleaseMs { get; init; } = 120f;
    /// <summary>How far a closed gate turns the mic down, in dB (negative).</summary>
    public float GateRangeDb { get; init; } = -50f;
    /// <summary>Raise the threshold to sit above the measured background noise.</summary>
    public bool GateAdaptive { get; init; }

    /// <summary>Voice effect preset id (see <see cref="VoicePresets"/>); "off" for none.</summary>
    public string Preset { get; init; } = "off";
    /// <summary>Effect wet/dry mix, 0–1.</summary>
    public float Mix { get; init; } = 1f;

    /// <summary>"Boost quiet mic": gain (or auto level), compressor and brickwall limiter.</summary>
    public bool Boost { get; init; }
    /// <summary>Auto level instead of the fixed <see cref="BoostGainDb"/>.</summary>
    public bool BoostAuto { get; init; }
    /// <summary>Fixed boost, 0–24 dB.</summary>
    public float BoostGainDb { get; init; }
    /// <summary>Auto level target, dBFS RMS.</summary>
    public float BoostTargetDb { get; init; } = -18f;

    /// <summary>"Studio voice" chain (EQ, de-esser, compressor, limiter); <see cref="StudioParams.Off"/> for none.</summary>
    public StudioParams Studio { get; init; } = StudioParams.Off;

    /// <summary>True when the boost / studio stage (with its limiter) runs.</summary>
    public bool VoiceChainOn => Boost || Studio.Enabled;

    /// <summary>True when the processor leaves the signal untouched.</summary>
    public bool IsBypass => !HighPass && !Denoise && !Gate && Preset == "off" && !VoiceChainOn;
}

/// <summary>The voice effect presets, in display order.</summary>
public static class VoicePresets
{
    public static readonly (string Id, string Name)[] All =
    {
        ("pitchup", "Pitch up"),
        ("pitchdown", "Pitch down"),
        ("deep", "Deep voice"),
        ("robot", "Robot"),
        ("echo", "Echo"),
        ("reverb", "Reverb"),
        ("radio", "Radio"),
        ("telephone", "Telephone")
    };

    /// <summary>Allocation-free (called on the audio thread).</summary>
    public static bool IsKnown(string? id)
    {
        if (id == "off") return true;
        foreach (var preset in All)
        {
            if (preset.Id == id) return true;
        }
        return false;
    }

    public static string NameOf(string id)
    {
        foreach (var preset in All)
        {
            if (preset.Id == id) return preset.Name;
        }
        return "Off";
    }
}

/// <summary>Shared between the UI and every running mic processor: settings in, meters out.</summary>
public sealed class MicFxShared
{
    private volatile MicFxParams _current = MicFxParams.Off;
    private float _levelDb = -120f;
    private float _gateGain = 1f;
    private float _thresholdDb = -45f;
    private float _outLevelDb = -120f;
    private float _boostGainDb;
    private float _limiterDb;
    private float _compDb;
    private float _deEssDb;
    private int _autoLearning;
    private long _lastActivityTicks;

    public MicFxParams Current
    {
        get => _current;
        set => _current = value ?? MicFxParams.Off;
    }

    /// <summary>RMS input level of the last buffer, dBFS.</summary>
    public float LevelDb => Volatile.Read(ref _levelDb);
    /// <summary>Gate gain of the last buffer, 0–1 (1 when the gate is off).</summary>
    public float GateGain => Volatile.Read(ref _gateGain);
    /// <summary>The threshold in use (the adaptive one when adaptive gating is on).</summary>
    public float EffectiveThresholdDb => Volatile.Read(ref _thresholdDb);
    /// <summary>True if a processor ran in the last half second (soundboard mic or "hear myself" live).</summary>
    public bool Active => Environment.TickCount64 - Volatile.Read(ref _lastActivityTicks) < 500;

    /// <summary>RMS output level of the last buffer, dBFS (after every stage).</summary>
    public float OutLevelDb => Volatile.Read(ref _outLevelDb);
    /// <summary>Boost gain in use, dB (auto level's current gain in auto mode).</summary>
    public float BoostGainDb => Volatile.Read(ref _boostGainDb);
    /// <summary>Limiter gain reduction of the last buffer, dB (≤ 0).</summary>
    public float LimiterDb => Volatile.Read(ref _limiterDb);
    /// <summary>Compressor gain reduction of the last buffer, dB (≤ 0).</summary>
    public float CompressorDb => Volatile.Read(ref _compDb);
    /// <summary>De-esser reduction of the last buffer, dB (≤ 0).</summary>
    public float DeEssDb => Volatile.Read(ref _deEssDb);
    /// <summary>True while auto level heard voice in the last buffer (false = frozen).</summary>
    public bool AutoLearning => Volatile.Read(ref _autoLearning) != 0;

    internal void ReportChain(float outLevelDb, float boostGainDb, float limiterDb, float compDb, float deEssDb, bool learning)
    {
        Volatile.Write(ref _outLevelDb, outLevelDb);
        Volatile.Write(ref _boostGainDb, boostGainDb);
        Volatile.Write(ref _limiterDb, limiterDb);
        Volatile.Write(ref _compDb, compDb);
        Volatile.Write(ref _deEssDb, deEssDb);
        Volatile.Write(ref _autoLearning, learning ? 1 : 0);
    }

    internal void Report(float levelDb, float gateGain, float thresholdDb)
    {
        Volatile.Write(ref _levelDb, levelDb);
        Volatile.Write(ref _gateGain, gateGain);
        Volatile.Write(ref _thresholdDb, thresholdDb);
        Volatile.Write(ref _lastActivityTicks, Environment.TickCount64);
    }
}

/// <summary>
/// Mic chain: high-pass -> spectral noise reduction -> noise gate -> voice effect (wet/dry) ->
/// studio voice / boost (<see cref="VoiceChain"/>, ending in a -1 dBFS brickwall limiter) -> soft limiter
/// (skipped while the brickwall limiter is fully in).
/// Works on a mono mix of the input (mics are mono) and writes the result back to every channel.
/// Turning a stage on or off cross-fades it over about 10 ms, so live changes never click.
/// All buffers are allocated up front; <see cref="Process"/> allocates nothing in steady state.
/// </summary>
public sealed class MicFxProcessor : IMicProcessor
{
    private const int InitialFrames = 4096;

    private readonly MicFxShared _shared;
    private readonly float _rate;
    private readonly float _stageStep;

    private MicFxParams? _params;
    private float[] _mono = new float[InitialFrames];
    private float[] _pre = new float[InitialFrames];
    private float[] _dry = new float[InitialFrames];

    // Stages and their on/off cross-fade amounts (0..1).
    private BiQuadFilter _hp1;
    private BiQuadFilter _hp2;
    private float _hpMix;
    private readonly SpectralDenoiser _denoiser;
    private float _dnMix;
    private readonly NoiseGate _gate;
    private readonly VoiceEffect _effect;
    private readonly VoiceChain _chain;
    private float[] _chainDry = new float[InitialFrames];
    private float _chainMix;

    public MicFxProcessor(MicFxShared shared, int sampleRate)
    {
        _shared = shared;
        _rate = sampleRate;
        _stageStep = 1f / (0.01f * sampleRate);
        _hp1 = BiQuadFilter.HighPassFilter(_rate, 90f, 0.5412f);
        _hp2 = BiQuadFilter.HighPassFilter(_rate, 90f, 1.3066f);
        _denoiser = new SpectralDenoiser(_rate);
        _gate = new NoiseGate(_rate);
        _effect = new VoiceEffect(_rate);
        _chain = new VoiceChain(_rate);
    }

    /// <summary>True when every stage is off and finished fading.</summary>
    private bool Idle(MicFxParams p) =>
        p.IsBypass && _hpMix <= 0f && _dnMix <= 0f && !_gate.IsClosing && !_effect.IsBusy && _chainMix <= 0f;

    public void Process(float[] buffer, int offset, int count, int channels)
    {
        if (channels < 1 || count < channels) return;
        var p = _shared.Current;
        if (!ReferenceEquals(p, _params)) Configure(p);

        int frames = count / channels;
        if (_mono.Length < frames)
        {
            // Only if the device asks for an unusually large buffer; then never again.
            _mono = new float[frames];
            _pre = new float[frames];
            _dry = new float[frames];
            _chainDry = new float[frames];
        }

        // Mono mix in, measuring the input level (RMS, the same scale as the gate threshold).
        double energy = 0;
        float scale = 1f / channels;
        for (int f = 0, i = offset; f < frames; f++, i += channels)
        {
            float sum = 0f;
            for (int c = 0; c < channels; c++) sum += buffer[i + c];
            float x = sum * scale;
            if (!float.IsFinite(x)) x = 0f;
            _mono[f] = x;
            energy += x * x;
        }
        float levelDb = Db(MathF.Sqrt((float)(energy / frames)));

        if (Idle(p))
        {
            _shared.Report(levelDb, 1f, p.GateThresholdDb);
            _shared.ReportChain(levelDb, 0f, 0f, 0f, 0f, false);
            return; // Leave the buffer bit-exact.
        }

        // High-pass (24 dB/octave).
        if (p.HighPass || _hpMix > 0f)
        {
            float target = p.HighPass ? 1f : 0f;
            for (int f = 0; f < frames; f++)
            {
                float x = _mono[f];
                float y = _hp2.Transform(_hp1.Transform(x));
                _hpMix = Ramp(_hpMix, target);
                _mono[f] = x + (y - x) * _hpMix;
            }
        }

        // Spectral noise reduction (adds ~11 ms latency while on).
        if (p.Denoise || _dnMix > 0f)
        {
            Array.Copy(_mono, _pre, frames);
            long primedFrom = _denoiser.PrimedAfter - _denoiser.Consumed; // first sample of real output in this block
            _denoiser.Process(_mono, frames, p.DenoiseStrength);
            for (int f = 0; f < frames; f++)
            {
                // Fade in only once the STFT has real output (it starts with one window of silence).
                _dnMix = Ramp(_dnMix, p.Denoise && f >= primedFrom ? 1f : 0f);
                _mono[f] = _pre[f] + (_mono[f] - _pre[f]) * _dnMix;
            }
            if (!p.Denoise && _dnMix <= 0f) _denoiser.Reset();
        }

        // Noise gate (when switched off it simply opens smoothly).
        float gateGain = _gate.Process(_mono, frames, p);

        _effect.Process(_mono, _dry, frames, p);

        // Studio voice / boost, cross-faded in and out like the other stages.
        bool chainOn = p.VoiceChainOn;
        if (chainOn || _chainMix > 0f)
        {
            Array.Copy(_mono, _chainDry, frames);
            _chain.Process(_mono, frames, p, p.Gate && gateGain < 0.5f);
            float target = chainOn ? 1f : 0f;
            for (int f = 0; f < frames; f++)
            {
                _chainMix = Ramp(_chainMix, target);
                if (_chainMix >= 1f) continue; // fully limited
                // Cross-fading (10 ms): keep the blend under the limiter's ceiling too.
                _mono[f] = SoftClipTo(_chainDry[f] + (_mono[f] - _chainDry[f]) * _chainMix, VoiceChainCeiling);
            }
            if (!chainOn && _chainMix <= 0f) _chain.Reset();
        }
        bool brickwall = chainOn || _chainMix > 0f; // every sample above is limited or soft-limited under -1 dBFS

        // Soft limiter (unless the brickwall limiter is fully in), NaN guard, and back out to every channel.
        bool bad = false;
        double outEnergy = 0;
        for (int f = 0, i = offset; f < frames; f++, i += channels)
        {
            float y = _mono[f];
            if (!float.IsFinite(y))
            {
                y = 0f;
                bad = true;
            }
            if (!brickwall) y = SoftClip(y);
            outEnergy += y * y;
            for (int c = 0; c < channels; c++) buffer[i + c] = y;
        }
        if (bad) ResetState();

        _shared.ReportChain(Db(MathF.Sqrt((float)(outEnergy / frames))), chainOn && p.Boost ? _chain.BoostGainDb : 0f,
            chainOn ? _chain.LimiterReductionDb : 0f, chainOn ? _chain.CompressorReductionDb : 0f,
            chainOn ? _chain.DeEssReductionDb : 0f, chainOn && p.Boost && p.BoostAuto && _chain.AutoLearning);

        _shared.Report(levelDb, gateGain, p.Gate ? _gate.EffectiveThresholdDb : p.GateThresholdDb);
    }

    private float Ramp(float value, float target) =>
        value < target ? Math.Min(target, value + _stageStep) : value > target ? Math.Max(target, value - _stageStep) : value;

    private void Configure(MicFxParams p)
    {
        bool hpChanged = _params == null || Math.Abs(_params.HighPassHz - p.HighPassHz) > 0.01f;
        if (hpChanged)
        {
            float hz = Math.Clamp(p.HighPassHz, 20f, 400f);
            // Two cascaded 2nd-order sections with Butterworth Qs: a 4th-order Butterworth high-pass.
            _hp1.SetHighPassFilter(_rate, hz, 0.5412f);
            _hp2.SetHighPassFilter(_rate, hz, 1.3066f);
        }
        _params = p;
    }

    /// <summary>Recovers from a numeric blow-up (should never happen): fresh filter state.</summary>
    private void ResetState()
    {
        float hz = Math.Clamp(_params?.HighPassHz ?? 90f, 20f, 400f);
        _hp1 = BiQuadFilter.HighPassFilter(_rate, hz, 0.5412f);
        _hp2 = BiQuadFilter.HighPassFilter(_rate, hz, 1.3066f);
        _denoiser.Reset();
        _gate.Reset();
        _effect.Reset();
        _chain.Reset();
    }

    private static readonly float VoiceChainCeiling = MathF.Pow(10f, VoiceChain.CeilingDb / 20f);

    /// <summary>Linear below 80 % of <paramref name="ceiling"/>, then a tanh knee up to the ceiling.</summary>
    internal static float SoftClipTo(float x, float ceiling)
    {
        float a = Math.Abs(x);
        float knee = 0.8f * ceiling;
        if (a <= knee) return x;
        float room = ceiling - knee;
        float y = knee + room * MathF.Tanh((a - knee) / room);
        return x < 0 ? -y : y;
    }

    /// <summary>Linear below 0.8, then a tanh knee up to a 0.98 ceiling.</summary>
    internal static float SoftClip(float x)
    {
        float a = Math.Abs(x);
        if (a <= 0.8f) return x;
        float y = 0.8f + 0.18f * MathF.Tanh((a - 0.8f) / 0.18f);
        return x < 0 ? -y : y;
    }

    internal static float Db(float linear) => linear <= 1e-6f ? -120f : 20f * MathF.Log10(linear);
}

/// <summary>
/// Noise gate on a 10 ms RMS detector, with hysteresis and attack/hold/release given as real times
/// (attack: floor to fully open; release: fully open to the floor, linear in dB). The optional adaptive
/// threshold sits a margin above the background noise floor: the quietest 10 ms block of the last 2 s.
/// </summary>
internal sealed class NoiseGate
{
    private const float HysteresisDb = 4f;
    private const float AdaptiveMarginDb = 8f;
    private const int FloorBlocks = 200; // 2 s of 10 ms blocks

    private readonly float _rate;
    private readonly float _envCoef;
    private readonly int _blockLen;
    private float _ms;          // mean square (detector)
    private float _gain = 1f;
    private bool _open = true;
    private int _holdLeft;

    // Adaptive noise floor
    private readonly float[] _blockDb = new float[FloorBlocks];
    private int _blockIndex;
    private int _blocksSeen;
    private float _floorDb = -70f;
    private double _blockSum;
    private int _blockCount;

    public NoiseGate(float rate)
    {
        _rate = rate;
        _envCoef = 1f - MathF.Exp(-1f / (0.010f * rate));
        _blockLen = Math.Max(1, (int)(rate * 0.01f));
    }

    public float EffectiveThresholdDb { get; private set; } = -45f;

    /// <summary>True while the gate is still turning the mic down (so it can't be bypassed yet).</summary>
    public bool IsClosing => _gain < 1f;

    public void Reset()
    {
        _ms = 0f;
        _gain = 1f;
        _open = true;
        _holdLeft = 0;
        _floorDb = -70f;
        _blockIndex = 0;
        _blocksSeen = 0;
        _blockSum = 0;
        _blockCount = 0;
    }

    /// <summary>Gates x in place and returns the final gain. With the gate off it eases back to unity.</summary>
    public float Process(float[] x, int frames, MicFxParams p)
    {
        float attackStep = 1f / Math.Max(1f, p.GateAttackMs * 0.001f * _rate);
        if (!p.Gate)
        {
            if (_gain >= 1f) return 1f;
            for (int i = 0; i < frames; i++)
            {
                _gain = Math.Min(1f, _gain + attackStep);
                x[i] *= _gain;
            }
            _open = true;
            return _gain;
        }

        float threshold = p.GateThresholdDb;
        if (p.GateAdaptive && _blocksSeen >= 20) threshold = Math.Max(threshold, _floorDb + AdaptiveMarginDb);
        threshold = Math.Clamp(threshold, -90f, 0f);
        EffectiveThresholdDb = threshold;

        // Compare mean squares, so no square root per sample.
        float openMs = MathF.Pow(10f, threshold / 10f);
        float closeMs = MathF.Pow(10f, (threshold - HysteresisDb) / 10f);
        float rangeDb = Math.Clamp(p.GateRangeDb, -90f, -1f);
        float floorGain = MathF.Pow(10f, rangeDb / 20f);
        float releaseMul = MathF.Pow(floorGain, 1f / Math.Max(1f, p.GateReleaseMs * 0.001f * _rate));
        int hold = (int)(Math.Max(0f, p.GateHoldMs) * _rate / 1000f);

        for (int i = 0; i < frames; i++)
        {
            float s = x[i];
            _ms += (s * s - _ms) * _envCoef;

            if (_ms >= openMs)
            {
                _open = true;
                _holdLeft = hold;
            }
            else if (_open && _ms >= closeMs)
            {
                _holdLeft = hold; // Between the two levels: stay open.
            }
            else if (_holdLeft > 0)
            {
                _holdLeft--;
            }
            else
            {
                _open = false;
            }

            if (_open)
            {
                if (_gain < floorGain) _gain = floorGain;
                _gain = Math.Min(1f, _gain + attackStep);
            }
            else
            {
                _gain = Math.Max(floorGain, _gain * releaseMul);
            }
            x[i] = s * _gain;

            if (++_blockCount >= _blockLen) TrackFloor();
            _blockSum += s * s;
        }
        return _gain;
    }

    private void TrackFloor()
    {
        float rmsDb = MicFxProcessor.Db(MathF.Sqrt((float)(_blockSum / Math.Max(1, _blockCount))));
        _blockSum = 0;
        _blockCount = 0;
        _blockDb[_blockIndex] = rmsDb;
        _blockIndex = (_blockIndex + 1) % FloorBlocks;
        if (_blocksSeen < FloorBlocks) _blocksSeen++;

        float min = 0f;
        for (int b = 0; b < _blocksSeen; b++) min = Math.Min(min, _blockDb[b]);
        _floorDb += (Math.Clamp(min, -100f, -10f) - _floorDb) * 0.2f;
    }
}

/// <summary>
/// STFT noise reduction (512-point FFT, 50% overlap, sqrt-Hann analysis/synthesis windows; about 11 ms
/// latency at 48 kHz). Per bin: the noise power is learned from frames without speech (with a slow
/// forced rise so it can't get stuck), and a decision-directed Wiener gain (Ephraim-Malah a priori SNR)
/// with a strength-dependent floor is applied. This is the classic DSP approach, not ML (see README).
/// </summary>
internal sealed class SpectralDenoiser
{
    private const int N = 512;
    private const int Log2N = 9;
    private const int Hop = N / 2;
    private const int Bins = N / 2 + 1;
    private const float Alpha = 0.96f;        // decision-directed smoothing
    private const float SpeechRatio = 4f;     // smoothed power above 4x noise = speech, don't learn
    private const int LearnFrames = 12;       // ~65 ms to seed the noise estimate

    private readonly float[] _window = new float[N];
    private readonly float[] _inFifo = new float[N];
    private readonly float[] _outFifo = new float[Hop];
    private readonly float[] _ola = new float[N];
    private readonly Complex[] _fft = new Complex[N];
    private readonly float[] _smooth = new float[Bins];
    private readonly float[] _noise = new float[Bins];
    private readonly float[] _prevClean = new float[Bins];
    private readonly float _riseFactor;
    private readonly float _scale;
    private int _fill;
    private int _frames;

    public SpectralDenoiser(float rate)
    {
        for (int i = 0; i < N; i++) _window[i] = MathF.Sqrt(0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / N)); // periodic sqrt-Hann
        _riseFactor = MathF.Pow(10f, 1.5f / 10f / (rate / Hop)); // noise estimate creeps up ~1.5 dB/s during speech
        _scale = RoundTripScale();
        Reset();
    }

    /// <summary>Samples taken in since the last reset.</summary>
    public long Consumed { get; private set; }

    /// <summary>Output is silent until this many samples have gone in (one full window).</summary>
    public long PrimedAfter => N;

    public void Reset()
    {
        Consumed = 0;
        Array.Clear(_inFifo);
        Array.Clear(_outFifo);
        Array.Clear(_ola);
        Array.Clear(_smooth);
        Array.Clear(_noise);
        Array.Clear(_prevClean);
        _fill = 0;
        _frames = 0;
    }

    public void Process(float[] x, int frames, float strength)
    {
        strength = Math.Clamp(strength, 0f, 1f);
        Consumed += frames;
        for (int i = 0; i < frames; i++)
        {
            _inFifo[N - Hop + _fill] = x[i];
            x[i] = _outFifo[_fill];
            if (++_fill == Hop)
            {
                _fill = 0;
                ProcessFrame(strength);
            }
        }
    }

    private void ProcessFrame(float strength)
    {
        for (int i = 0; i < N; i++)
        {
            _fft[i].X = _inFifo[i] * _window[i];
            _fft[i].Y = 0f;
        }
        FastFourierTransform.FFT(true, Log2N, _fft);

        float over = 1f + 1.5f * strength;                                  // noise over-estimation
        float floor = MathF.Pow(10f, -(6f + 24f * strength) / 20f);         // max attenuation -6 .. -30 dB
        bool learning = _frames < LearnFrames;
        _frames++;

        for (int k = 0; k < Bins; k++)
        {
            float re = _fft[k].X;
            float im = _fft[k].Y;
            float power = re * re + im * im;
            _smooth[k] = learning && _frames == 1 ? power : 0.7f * _smooth[k] + 0.3f * power;

            if (learning)
            {
                _noise[k] += (power - _noise[k]) / _frames; // running mean
            }
            else if (_smooth[k] < SpeechRatio * _noise[k])
            {
                _noise[k] += 0.05f * (power - _noise[k]);   // no speech here: learn
            }
            else
            {
                _noise[k] *= _riseFactor;                    // speech (or a new, louder noise): creep up
            }

            float lambda = Math.Max(_noise[k] * over, 1e-20f);
            float post = power / lambda;                                   // a posteriori SNR
            float prior = Alpha * (_prevClean[k] / lambda) + (1f - Alpha) * Math.Max(post - 1f, 0f);
            float gain = prior / (1f + prior);                             // Wiener
            if (gain < floor) gain = floor;
            if (learning) gain = 1f;
            _prevClean[k] = gain * gain * power;

            _fft[k].X = re * gain;
            _fft[k].Y = im * gain;
            if (k > 0 && k < N / 2)
            {
                // Keep the spectrum conjugate-symmetric so the output is real.
                _fft[N - k].X = _fft[k].X;
                _fft[N - k].Y = -_fft[k].Y;
            }
        }

        FastFourierTransform.FFT(false, Log2N, _fft);

        for (int i = 0; i < N; i++) _ola[i] += _fft[i].X * _window[i] * _scale;
        Array.Copy(_ola, 0, _outFifo, 0, Hop);
        Array.Copy(_ola, Hop, _ola, 0, N - Hop);
        Array.Clear(_ola, N - Hop, Hop);
        Array.Copy(_inFifo, Hop, _inFifo, 0, N - Hop);
    }

    /// <summary>Measures NAudio's forward+inverse FFT scaling once, so unity gain is exact.</summary>
    private static float RoundTripScale()
    {
        var data = new Complex[N];
        data[3].X = 1f;
        FastFourierTransform.FFT(true, Log2N, data);
        FastFourierTransform.FFT(false, Log2N, data);
        float v = data[3].X;
        return Math.Abs(v) > 1e-12f ? 1f / v : 1f;
    }
}

/// <summary>
/// One voice effect at a time with a wet/dry mix. Switching presets fades the old effect out and the
/// new one in (about 15 ms each), so changes never click. All delay lines are preallocated.
/// </summary>
internal sealed class VoiceEffect
{
    private const int MaxDelaySeconds = 1;

    private readonly float _rate;
    private readonly float _mixStep;

    // Pitch (NAudio's SMB phase-vocoder pitch shifter, driven directly so nothing is allocated per buffer).
    private SmbPitchShifter _pitch = new();
    private const long PitchFft = 1024;
    private const long PitchOversample = 8;

    // Shared filters, reconfigured on preset switch (no allocation: NAudio's Set* methods).
    private readonly BiQuadFilter _f1;
    private readonly BiQuadFilter _f2;
    private readonly BiQuadFilter _f3;
    private readonly BiQuadFilter _f4;
    private readonly BiQuadFilter _deepShelf;

    // Delay-based effects
    private readonly float[] _delay;
    private int _delayPos;
    private float _fbLowpass;
    private readonly Comb[] _combs;
    private readonly AllPass[] _allpasses;
    private readonly float[] _robotComb;
    private int _robotPos;
    private double _phase;

    private string _active = "off";
    private float _mix;   // current wet amount (smoothed)

    public VoiceEffect(float rate)
    {
        _rate = rate;
        _mixStep = 1f / (0.015f * rate);
        _f1 = BiQuadFilter.HighPassFilter(rate, 300f, 0.7071f);
        _f2 = BiQuadFilter.HighPassFilter(rate, 300f, 0.7071f);
        _f3 = BiQuadFilter.LowPassFilter(rate, 3400f, 0.7071f);
        _f4 = BiQuadFilter.LowPassFilter(rate, 3400f, 0.7071f);
        _deepShelf = BiQuadFilter.LowShelf(rate, 220f, 1f, 5f);
        _delay = new float[(int)(rate * MaxDelaySeconds)];
        float s = rate / 44100f;
        _combs = new[] { new Comb((int)(1116 * s)), new Comb((int)(1188 * s)), new Comb((int)(1277 * s)), new Comb((int)(1356 * s)) };
        _allpasses = new[] { new AllPass((int)(556 * s)), new AllPass((int)(441 * s)) };
        _robotComb = new float[(int)(rate * 0.006f)];
    }

    /// <summary>True while an effect is still running or fading out.</summary>
    public bool IsBusy => _active != "off" || _mix > 0f;

    public void Reset()
    {
        _pitch = new SmbPitchShifter(); // Recovery path only.
        ClearState();
    }

    private void ClearState()
    {
        Array.Clear(_delay);
        Array.Clear(_robotComb);
        foreach (var c in _combs) c.Clear();
        foreach (var a in _allpasses) a.Clear();
        _delayPos = 0;
        _robotPos = 0;
        _fbLowpass = 0f;
        _phase = 0;
    }

    public void Process(float[] x, float[] dry, int frames, MicFxParams p)
    {
        string wanted = VoicePresets.IsKnown(p.Preset) ? p.Preset : "off";
        if (_active == "off" && wanted == "off") return;

        if (_active == "off" && wanted != "off") Activate(wanted);

        Array.Copy(x, dry, frames);
        Render(x, frames);

        float targetMix = _active == wanted ? Math.Clamp(p.Mix, 0f, 1f) : 0f;
        for (int i = 0; i < frames; i++)
        {
            if (_mix < targetMix) _mix = Math.Min(targetMix, _mix + _mixStep);
            else if (_mix > targetMix) _mix = Math.Max(targetMix, _mix - _mixStep);
            x[i] = dry[i] + (x[i] - dry[i]) * _mix;
        }

        if (_active != wanted && _mix <= 0f)
        {
            // Old effect fully faded out: switch (the new one fades in from the next buffer).
            if (wanted == "off") _active = "off";
            else Activate(wanted);
        }
    }

    private void Activate(string preset)
    {
        _active = preset;
        ClearState();
        switch (preset)
        {
            case "radio":
                _f1.SetHighPassFilter(_rate, 450f, 0.7071f);
                _f2.SetHighPassFilter(_rate, 450f, 0.7071f);
                _f3.SetLowPassFilter(_rate, 2800f, 0.7071f);
                _f4.SetLowPassFilter(_rate, 2800f, 0.7071f);
                break;
            case "telephone":
                _f1.SetHighPassFilter(_rate, 300f, 0.7071f);
                _f2.SetHighPassFilter(_rate, 300f, 0.7071f);
                _f3.SetLowPassFilter(_rate, 3400f, 0.7071f);
                _f4.SetLowPassFilter(_rate, 3400f, 0.7071f);
                break;
            case "deep":
                _f3.SetLowPassFilter(_rate, 6000f, 0.7071f);
                break;
            case "robot":
                _f3.SetLowPassFilter(_rate, 7000f, 0.7071f);
                break;
        }
    }

    /// <summary>Replaces x with the fully wet effect output.</summary>
    private void Render(float[] x, int frames)
    {
        switch (_active)
        {
            case "pitchup":
                _pitch.PitchShift(1.3348f, frames, PitchFft, PitchOversample, _rate, x); // +5 semitones
                break;
            case "pitchdown":
                _pitch.PitchShift(0.7937f, frames, PitchFft, PitchOversample, _rate, x); // -4 semitones
                break;
            case "deep":
                _pitch.PitchShift(0.7071f, frames, PitchFft, PitchOversample, _rate, x); // -6 semitones
                for (int i = 0; i < frames; i++) x[i] = _f3.Transform(_deepShelf.Transform(x[i])) * 0.9f;
                break;
            case "robot":
                RenderRobot(x, frames);
                break;
            case "echo":
                RenderEcho(x, frames);
                break;
            case "reverb":
                RenderReverb(x, frames);
                break;
            case "radio":
                RenderBand(x, frames, drive: 4f, makeup: 1.1f);
                break;
            case "telephone":
                RenderBand(x, frames, drive: 1.8f, makeup: 1.25f);
                break;
        }
    }

    private void RenderRobot(float[] x, int frames)
    {
        // Ring modulation with a low carrier plus a short metallic comb.
        double step = 2 * Math.PI * 62.0 / _rate;
        int len = _robotComb.Length;
        for (int i = 0; i < frames; i++)
        {
            float ring = x[i] * (float)Math.Sin(_phase);
            _phase += step;
            if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
            float delayed = _robotComb[_robotPos];
            float y = ring + delayed * 0.55f;
            _robotComb[_robotPos] = y;
            if (++_robotPos >= len) _robotPos = 0;
            x[i] = _f3.Transform(y) * 1.4f;
        }
    }

    private void RenderEcho(float[] x, int frames)
    {
        int delay = (int)(0.28f * _rate);
        int len = _delay.Length;
        for (int i = 0; i < frames; i++)
        {
            int read = _delayPos - delay;
            if (read < 0) read += len;
            float d = _delay[read];
            _fbLowpass += 0.45f * (d - _fbLowpass); // darker repeats
            _delay[_delayPos] = x[i] + _fbLowpass * 0.42f;
            if (++_delayPos >= len) _delayPos = 0;
            x[i] = x[i] + d * 0.6f;
        }
    }

    private void RenderReverb(float[] x, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            float input = x[i] * 0.3f;
            float sum = 0f;
            for (int c = 0; c < _combs.Length; c++) sum += _combs[c].Process(input, 0.82f, 0.25f);
            for (int a = 0; a < _allpasses.Length; a++) sum = _allpasses[a].Process(sum);
            x[i] = x[i] * 0.6f + sum * 0.7f;
        }
    }

    private void RenderBand(float[] x, int frames, float drive, float makeup)
    {
        float norm = 1f / MathF.Tanh(drive);
        for (int i = 0; i < frames; i++)
        {
            float y = _f4.Transform(_f3.Transform(_f2.Transform(_f1.Transform(x[i]))));
            x[i] = MathF.Tanh(y * drive) * norm * 0.5f * makeup;
        }
    }

    private sealed class Comb
    {
        private readonly float[] _buf;
        private int _pos;
        private float _store;

        public Comb(int length) => _buf = new float[Math.Max(1, length)];

        public void Clear()
        {
            Array.Clear(_buf);
            _pos = 0;
            _store = 0f;
        }

        public float Process(float input, float feedback, float damp)
        {
            float output = _buf[_pos];
            _store = output * (1f - damp) + _store * damp;
            _buf[_pos] = input + _store * feedback;
            if (++_pos >= _buf.Length) _pos = 0;
            return output;
        }
    }

    private sealed class AllPass
    {
        private readonly float[] _buf;
        private int _pos;

        public AllPass(int length) => _buf = new float[Math.Max(1, length)];

        public void Clear()
        {
            Array.Clear(_buf);
            _pos = 0;
        }

        public float Process(float input)
        {
            float buffered = _buf[_pos];
            float output = buffered - input;
            _buf[_pos] = input + buffered * 0.5f;
            if (++_pos >= _buf.Length) _pos = 0;
            return output;
        }
    }
}
