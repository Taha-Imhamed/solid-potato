using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>Small audio helpers shared by the recorder and the mic test.</summary>
internal static class AudioBits
{
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    public static bool IsFloat(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
        || (format is WaveFormatExtensible ext && ext.SubFormat == FloatSubFormat);

    /// <summary>Converts captured bytes (8/16/24/32-bit PCM or 32-bit float) to float samples. Returns the sample count.</summary>
    public static int ToFloat(byte[] data, int bytes, WaveFormat format, ref float[] dest)
    {
        int bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample == 0) return 0;
        int samples = bytes / bytesPerSample;
        if (dest.Length < samples) dest = new float[samples];
        bool isFloat = IsFloat(format) && bytesPerSample == 4;
        if (isFloat)
        {
            Buffer.BlockCopy(data, 0, dest, 0, samples * 4);
            return samples;
        }
        for (int i = 0; i < samples; i++)
        {
            int o = i * bytesPerSample;
            dest[i] = bytesPerSample switch
            {
                2 => BitConverter.ToInt16(data, o) / 32768f,
                3 => ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608f,
                4 => BitConverter.ToInt32(data, o) / 2147483648f,
                1 => (data[o] - 128) / 128f,
                _ => 0f
            };
        }
        return samples;
    }

    /// <summary>Converts to the given rate and channel count (mono/stereo in between; extra channels silent).</summary>
    public static ISampleProvider Adapt(ISampleProvider source, int sampleRate, int channels)
    {
        ISampleProvider result = source;
        int mid = Math.Clamp(channels, 1, 2);
        if (result.WaveFormat.Channels != mid) result = new ChannelFold(result, mid);
        if (result.WaveFormat.SampleRate != sampleRate) result = new WdlResamplingSampleProvider(result, sampleRate);
        if (channels > mid) result = new ChannelFold(result, channels);
        return result;
    }

    /// <summary>A shared-mode output for a device that plays <paramref name="source"/> in the device's own mix format.</summary>
    public static WasapiOut CreateOutput(MMDevice device, ISampleProvider source, int latencyMs = 60)
    {
        WaveFormat deviceFormat = device.AudioClient.MixFormat;
        var output = new WasapiOut(device, AudioClientShareMode.Shared, true, latencyMs);
        if (deviceFormat.BitsPerSample == 32 && IsFloat(deviceFormat))
            output.Init(new FloatBytes(Adapt(source, deviceFormat.SampleRate, deviceFormat.Channels), deviceFormat));
        else
            output.Init(new SampleToWaveProvider(Adapt(source, deviceFormat.SampleRate, Math.Min(2, deviceFormat.Channels))));
        return output;
    }

    public static float Db(float linear) => linear <= 1e-6f ? -120f : 20f * MathF.Log10(linear);

    /// <summary>Mono/stereo/surround to <c>outChannels</c> (surround folds into stereo).</summary>
    private sealed class ChannelFold : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _in;
        private readonly int _out;
        private float[] _scratch = Array.Empty<float>();

        public ChannelFold(ISampleProvider source, int outChannels)
        {
            _source = source;
            _in = source.WaveFormat.Channels;
            _out = outChannels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, outChannels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / _out;
            int needed = frames * _in;
            if (_scratch.Length < needed) _scratch = new float[needed];
            int readFrames = _source.Read(_scratch, 0, needed) / _in;
            for (int f = 0; f < readFrames; f++)
            {
                int i = f * _in;
                int o = offset + f * _out;
                float left = _scratch[i];
                float right = _in > 1 ? _scratch[i + 1] : left;
                if (_in >= 3)
                {
                    float centre = _scratch[i + 2] * 0.7071f;
                    left = Math.Clamp(left + centre + (_in > 4 ? _scratch[i + 4] * 0.7071f : 0), -1f, 1f);
                    right = Math.Clamp(right + centre + (_in > 5 ? _scratch[i + 5] * 0.7071f : 0), -1f, 1f);
                }
                if (_out == 1)
                {
                    buffer[o] = (left + right) * 0.5f;
                    continue;
                }
                buffer[o] = left;
                buffer[o + 1] = right;
                for (int c = 2; c < _out; c++) buffer[o + c] = 0f;
            }
            return readFrames * _out;
        }
    }

    private sealed class FloatBytes : IWaveProvider
    {
        private readonly ISampleProvider _source;
        private float[] _scratch = Array.Empty<float>();

        public FloatBytes(ISampleProvider source, WaveFormat format)
        {
            _source = source;
            WaveFormat = format;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            int samples = count / 4;
            if (_scratch.Length < samples) _scratch = new float[samples];
            int read = _source.Read(_scratch, 0, samples);
            if (read <= 0) return 0; // End of a finite source: lets WasapiOut stop.
            if (read < samples) Array.Clear(_scratch, read, samples - read);
            Buffer.BlockCopy(_scratch, 0, buffer, offset, samples * 4);
            return samples * 4;
        }
    }
}

/// <summary>
/// A capture FIFO that keeps its audio on the wall-clock timeline: when a source delivers nothing for a
/// while (Windows loopback sends no packets while an app is silent) the gap is filled with silence, so
/// several sources recorded together stay in sync. Reads never block and always return the full count
/// (silence where nothing arrived); audio that arrives after its slot was read is dropped.
/// </summary>
internal sealed class TimelineFifo : ISampleProvider
{
    private readonly object _lock = new();
    private readonly Stopwatch _clock;
    private readonly int _channels;
    private readonly int _rate;
    private readonly float[] _ring;
    private readonly int _capacityFrames;
    private readonly long _toleranceFrames;
    private long _writeFrame;
    private long _readFrame;

    public TimelineFifo(int sampleRate, int channels, Stopwatch clock, int capacitySeconds = 4)
    {
        _rate = sampleRate;
        _channels = Math.Max(1, channels);
        _clock = clock;
        _capacityFrames = sampleRate * capacitySeconds;
        _ring = new float[_capacityFrames * _channels];
        _toleranceFrames = sampleRate * 40L / 1000;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, _channels);
        // Every FIFO starts at clock zero, so sources opened at different moments still line up.
    }

    public WaveFormat WaveFormat { get; }

    private long NowFrame() => (long)(_clock.Elapsed.TotalSeconds * _rate);

    /// <summary>Adds interleaved samples that just arrived (capture thread).</summary>
    public void Write(float[] data, int samples)
    {
        int frames = samples / _channels;
        if (frames <= 0) return;
        long arrivalStart = NowFrame() - frames;
        lock (_lock)
        {
            // A gap (the source was silent and sent nothing): fill it with silence up to where this packet belongs.
            if (_writeFrame < arrivalStart - _toleranceFrames)
            {
                long gap = arrivalStart - _writeFrame;
                if (gap >= _capacityFrames)
                {
                    Array.Clear(_ring);
                    _writeFrame = arrivalStart;
                }
                else
                {
                    for (long f = 0; f < gap; f++) ClearFrame(_writeFrame + f);
                    _writeFrame = arrivalStart;
                }
            }

            int skip = 0;
            if (_writeFrame < _readFrame)
            {
                skip = (int)Math.Min(frames, _readFrame - _writeFrame); // too late: already played out
                _writeFrame += skip;
            }
            for (int f = skip; f < frames; f++)
            {
                int slot = (int)(_writeFrame % _capacityFrames) * _channels;
                Array.Copy(data, f * _channels, _ring, slot, _channels);
                _writeFrame++;
            }
            if (_writeFrame - _readFrame > _capacityFrames) _readFrame = _writeFrame - _capacityFrames;
        }
    }

    private void ClearFrame(long frame)
    {
        int slot = (int)(frame % _capacityFrames) * _channels;
        Array.Clear(_ring, slot, _channels);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / _channels;
        lock (_lock)
        {
            long available = Math.Clamp(_writeFrame - _readFrame, 0, frames);
            for (long f = 0; f < available; f++)
            {
                int slot = (int)((_readFrame + f) % _capacityFrames) * _channels;
                Array.Copy(_ring, slot, buffer, offset + (int)f * _channels, _channels);
            }
            Array.Clear(buffer, offset + (int)available * _channels, (int)(frames - available) * _channels);
            _readFrame += frames;
        }
        return frames * _channels;
    }
}
