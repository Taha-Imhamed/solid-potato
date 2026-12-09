using System.Diagnostics;
using System.IO;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace MultiKeyDashboard.Modules.AudioPlus;

/// <summary>
/// Records one app's sound (process loopback) or the whole PC (default output loopback), optionally with
/// the microphone mixed in or as a separate track. Everything is resampled to 48 kHz stereo and written as
/// 16-bit WAV on a dedicated thread; an MP3 copy is made afterwards with Media Foundation when available.
/// <para>Sources are kept in sync on the wall clock (<see cref="TimelineFifo"/>) and written 250 ms behind
/// real time, so late packets and silent gaps never shift one track against another.</para>
/// </summary>
internal sealed class AppRecorder : IDisposable
{
    public const int Rate = 48000;
    private const int LagMs = 250;
    private static readonly WaveFormat FileFormat = new(Rate, 16, 2);

    private readonly object _lock = new();
    private Session? _session;

    public sealed class Request
    {
        public string Source { get; init; } = "app";
        public int ProcessId { get; init; }
        public string Label { get; init; } = "";
        public bool IncludeMic { get; init; }
        public string MicId { get; init; } = "";
        public bool MicSeparate { get; init; }
        public string Folder { get; init; } = "";
        public bool Mp3 { get; init; }
    }

    public sealed record Result(List<string> Files, string? Error, string? Warning, double Seconds, string Label);

    /// <summary>~10 times a second while recording: app/system peak, mic peak (0..1, -1 = no mic), seconds. Recorder thread.</summary>
    public event Action<float, float, double>? Levels;

    /// <summary>A recording ended (stopped, failed or the app closed) and its files are complete. Background thread.</summary>
    public event Action<Result>? Finished;

    public bool IsRecording
    {
        get { lock (_lock) return _session != null; }
    }

    /// <summary>What is being recorded and for how long, or null.</summary>
    public (string Label, double Seconds, string File, bool Mic, bool MicSeparate, string Source)? Current
    {
        get
        {
            lock (_lock)
            {
                var s = _session;
                return s == null ? null : (s.Request.Label, s.Clock.Elapsed.TotalSeconds, Path.GetFileName(s.MainPath), s.Request.IncludeMic, s.Request.MicSeparate, s.Request.Source);
            }
        }
    }

    /// <summary>Starts recording (blocks up to a few seconds while Windows sets the capture up). Returns an error or null.</summary>
    public string? Start(Request request)
    {
        lock (_lock)
        {
            if (_session != null) return "Already recording.";
        }
        try
        {
            Directory.CreateDirectory(request.Folder);
        }
        catch (Exception ex)
        {
            return "The recordings folder can't be used: " + ex.Message;
        }

        var session = new Session(this, request);
        string? error = session.Start();
        if (error != null) return error;
        lock (_lock) _session = session;
        return null;
    }

    public void Stop()
    {
        Session? session;
        lock (_lock) session = _session;
        session?.RequestStop();
    }

    private void OnSessionEnded(Session session, Result result)
    {
        lock (_lock)
        {
            if (ReferenceEquals(_session, session)) _session = null;
        }
        try { Finished?.Invoke(result); } catch { }
    }

    public void Dispose()
    {
        Session? session;
        lock (_lock) session = _session;
        if (session == null) return;
        session.RequestStop(encodeMp3: false);
        session.Join(4000);
    }

    // ================= MP3 =================

    private static bool? _mp3Available;

    /// <summary>True when Windows has a Media Foundation MP3 encoder (standard on Windows 10/11, missing on "N" editions).</summary>
    public static bool Mp3Available
    {
        get
        {
            if (_mp3Available.HasValue) return _mp3Available.Value;
            try
            {
                MediaFoundationApi.Startup();
                _mp3Available = MediaFoundationEncoder.GetOutputMediaTypes(AudioSubtypes.MFAudioFormat_MP3).Length > 0;
            }
            catch
            {
                _mp3Available = false;
            }
            return _mp3Available.Value;
        }
    }

    /// <summary>Encodes a WAV to MP3 (192 kbps). Returns an error or null.</summary>
    public static string? EncodeMp3(string wavPath, string mp3Path)
    {
        try
        {
            MediaFoundationApi.Startup();
            using var reader = new WaveFileReader(wavPath);
            MediaFoundationEncoder.EncodeToMp3(reader, mp3Path, 192000);
            return null;
        }
        catch (Exception ex)
        {
            try { File.Delete(mp3Path); } catch { }
            return ex.Message;
        }
    }

    // ================= A recording =================

    private sealed class Session
    {
        private readonly AppRecorder _owner;
        private readonly List<IDisposable> _captures = new();
        private readonly ManualResetEventSlim _ready = new();
        private Thread? _thread;
        private volatile bool _stop;
        private volatile bool _encodeMp3 = true;
        private string? _startError;
        private string? _warning;
        private Source? _main;
        private Source? _mic;
        private MMDeviceEnumerator? _enumerator;

        public Session(AppRecorder owner, Request request)
        {
            _owner = owner;
            Request = request;
            MainPath = UniquePath(request.Folder, request.Label, "");
            MicPath = request.IncludeMic && request.MicSeparate ? Path.ChangeExtension(MainPath, null) + " (mic).wav" : null;
        }

        public Request Request { get; }
        public Stopwatch Clock { get; } = new();
        public string MainPath { get; }
        public string? MicPath { get; }

        public string? Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "AudioPlus recorder", Priority = ThreadPriority.AboveNormal };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
            if (!_ready.Wait(9000))
            {
                _stop = true;
                return "Windows did not start the recording in time.";
            }
            return _startError;
        }

        public void RequestStop(bool encodeMp3 = true)
        {
            if (!encodeMp3) _encodeMp3 = false;
            _stop = true;
        }

        public void Join(int ms) => _thread?.Join(ms);

        private void Run()
        {
            WaveFileWriter? mainWriter = null;
            WaveFileWriter? micWriter = null;
            string? error = null;
            bool started = false;
            try
            {
                Clock.Start();
                _enumerator = new MMDeviceEnumerator();
                _main = Request.Source == "system" ? OpenSystem() : OpenApp(Request.ProcessId);
                if (Request.IncludeMic)
                {
                    try
                    {
                        _mic = OpenMic(Request.MicId);
                    }
                    catch (Exception ex)
                    {
                        _warning = "The microphone could not be recorded: " + ex.Message;
                    }
                }

                mainWriter = new WaveFileWriter(MainPath, FileFormat);
                if (MicPath != null && _mic != null) micWriter = new WaveFileWriter(MicPath, FileFormat);
                started = true;
                _ready.Set();

                WriteLoop(mainWriter, micWriter);
            }
            catch (Exception ex)
            {
                if (!started) _startError = ex.Message;
                else error = "Recording stopped: " + ex.Message;
            }
            finally
            {
                foreach (var capture in _captures)
                {
                    try { capture.Dispose(); } catch { }
                }
                try { _enumerator?.Dispose(); } catch { }
                double seconds = mainWriter != null ? mainWriter.TotalTime.TotalSeconds : 0;
                try { mainWriter?.Dispose(); } catch { }
                try { micWriter?.Dispose(); } catch { }
                _ready.Set();

                if (!started)
                {
                    try { if (File.Exists(MainPath)) File.Delete(MainPath); } catch { }
                }
                else
                {
                    Finish(seconds, error);
                }
            }
        }

        private void Finish(double seconds, string? error)
        {
            var files = new List<string>();
            if (File.Exists(MainPath)) files.Add(MainPath);
            if (MicPath != null && File.Exists(MicPath)) files.Add(MicPath);

            string? warning = _warning;
            if (Request.Mp3 && _encodeMp3 && seconds > 0.05 && Mp3Available)
            {
                foreach (string wav in files.ToList())
                {
                    string mp3 = Path.ChangeExtension(wav, ".mp3");
                    string? mp3Error = EncodeMp3(wav, mp3);
                    if (mp3Error == null) files.Add(mp3);
                    else warning ??= "MP3 copy failed: " + mp3Error;
                }
            }
            _owner.OnSessionEnded(this, new Result(files, error, warning, seconds, Request.Label));
        }

        /// <summary>Writes 20 ms steps on the wall clock, LagMs behind it, mixing or splitting the mic.</summary>
        private void WriteLoop(WaveFileWriter mainWriter, WaveFileWriter? micWriter)
        {
            long written = 0;
            float[] main = new float[Rate * 2];
            float[] mic = new float[Rate * 2];
            short[] pcm = new short[Rate * 2];
            byte[] bytes = new byte[Rate * 4];
            float mainPeak = 0f;
            float micPeak = 0f;
            long lastLevels = 0;
            var source = _main ?? throw new InvalidOperationException("No source to record.");
            bool mixMic = _mic != null && micWriter == null;
            // Opening the sources took a moment: don't keep that silence at the start of the file.
            long skipUntil = (long)(Math.Max(0, Clock.Elapsed.TotalSeconds - LagMs / 1000.0) * Rate);

            while (true)
            {
                bool stopping = _stop || source.Ended;
                if (!stopping) Thread.Sleep(20);

                // On stop, flush up to now so the last moments are kept.
                double lag = stopping ? 0.03 : LagMs / 1000.0;
                long target = (long)(Math.Max(0, Clock.Elapsed.TotalSeconds - lag) * Rate);
                long frames = Math.Min(target - written, Rate); // at most 1 s per step
                if (frames > 0)
                {
                    int n = (int)frames * 2;
                    source.Output.Read(main, 0, n);
                    mainPeak = Math.Max(mainPeak, Peak(main, n));
                    if (_mic != null)
                    {
                        _mic.Output.Read(mic, 0, n);
                        micPeak = Math.Max(micPeak, Peak(mic, n));
                        if (mixMic)
                        {
                            for (int i = 0; i < n; i++) main[i] += mic[i];
                        }
                    }

                    if (written + frames > skipUntil)
                    {
                        WritePcm(mainWriter, main, n, pcm, bytes);
                        if (micWriter != null) WritePcm(micWriter, mic, n, pcm, bytes);
                    }
                    written += frames;
                }

                long now = Clock.ElapsedMilliseconds;
                if (now - lastLevels >= 100)
                {
                    lastLevels = now;
                    try { _owner.Levels?.Invoke(mainPeak, _mic != null ? micPeak : -1f, Math.Max(0, written - skipUntil) / (double)Rate); } catch { }
                    mainPeak = 0f;
                    micPeak = 0f;
                }

                if (stopping && (frames <= 0 || target - written <= 0)) break;
            }
            if (source.Ended && !_stop) _warning ??= "The app closed, so the recording stopped.";
        }

        private static float Peak(float[] data, int count)
        {
            float peak = 0f;
            for (int i = 0; i < count; i++)
            {
                float v = Math.Abs(data[i]);
                if (v > peak) peak = v;
            }
            return peak;
        }

        private static void WritePcm(WaveFileWriter writer, float[] data, int count, short[] pcm, byte[] bytes)
        {
            for (int i = 0; i < count; i++)
            {
                float v = data[i];
                // Gentle limit instead of hard clipping when the mic is mixed on top of loud app audio.
                if (v > 0.95f) v = 0.95f + 0.05f * MathF.Tanh((v - 0.95f) * 20f);
                else if (v < -0.95f) v = -0.95f + 0.05f * MathF.Tanh((v + 0.95f) * 20f);
                pcm[i] = (short)Math.Clamp((int)MathF.Round(v * 32767f), short.MinValue, short.MaxValue);
            }
            Buffer.BlockCopy(pcm, 0, bytes, 0, count * 2);
            writer.Write(bytes, 0, count * 2);
        }

        // ---------- Sources ----------

        private Source OpenApp(int pid)
        {
            var capture = new ProcessLoopbackCapture(pid, includeTree: true);
            _captures.Add(capture);
            capture.Start();
            var source = new Source(capture.WaveFormat, Clock);
            capture.DataAvailable += source.Add;
            capture.Stopped += _ => source.Ended = true;
            return source;
        }

        private Source OpenSystem()
        {
            if (!_enumerator!.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                throw new InvalidOperationException("There is no sound output to record.");
            var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _captures.Add(device);
            var capture = new WasapiLoopbackCapture(device);
            var source = new Source(capture.WaveFormat, Clock);
            capture.DataAvailable += (_, e) => source.Add(e.Buffer, e.BytesRecorded);
            capture.RecordingStopped += (_, e) => { if (e.Exception != null) source.Ended = true; };
            _captures.Add(new CaptureHandle(capture));
            capture.StartRecording();
            return source;
        }

        private Source OpenMic(string micId)
        {
            MMDevice? device = null;
            if (!string.IsNullOrEmpty(micId))
            {
                try
                {
                    device = _enumerator!.GetDevice(micId);
                    if (device.State != DeviceState.Active) { device.Dispose(); device = null; }
                }
                catch
                {
                    device = null;
                }
            }
            if (device == null)
            {
                if (!_enumerator!.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
                    throw new InvalidOperationException("no microphone is connected.");
                device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            _captures.Add(device);
            var capture = new WasapiCapture(device, true, 20);
            var source = new Source(capture.WaveFormat, Clock);
            capture.DataAvailable += (_, e) => source.Add(e.Buffer, e.BytesRecorded);
            _captures.Add(new CaptureHandle(capture));
            capture.StartRecording();
            return source;
        }

        private static string UniquePath(string folder, string label, string suffix)
        {
            string safe = string.Concat((label.Length > 0 ? label : "Recording").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
            if (safe.Length > 60) safe = safe[..60].Trim();
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");
            string path = Path.Combine(folder, $"{safe} {stamp}{suffix}.wav");
            for (int i = 2; File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".mp3")); i++)
                path = Path.Combine(folder, $"{safe} {stamp} ({i}){suffix}.wav");
            return path;
        }
    }

    /// <summary>One captured stream: raw bytes in, 48 kHz stereo float out (on the shared timeline).</summary>
    private sealed class Source
    {
        private readonly WaveFormat _format;
        private readonly TimelineFifo _fifo;
        private float[] _scratch = Array.Empty<float>();

        public Source(WaveFormat format, Stopwatch clock)
        {
            _format = format;
            _fifo = new TimelineFifo(format.SampleRate, format.Channels, clock);
            Output = AudioBits.Adapt(_fifo, Rate, 2);
        }

        public ISampleProvider Output { get; }
        public volatile bool Ended;

        public void Add(byte[] data, int bytes)
        {
            int samples = AudioBits.ToFloat(data, bytes, _format, ref _scratch);
            _fifo.Write(_scratch, samples);
        }
    }

    /// <summary>Stops and disposes an NAudio capture.</summary>
    private sealed class CaptureHandle : IDisposable
    {
        private readonly IWaveIn _capture;
        public CaptureHandle(IWaveIn capture) => _capture = capture;

        public void Dispose()
        {
            try { _capture.StopRecording(); } catch { }
            try { _capture.Dispose(); } catch { }
        }
    }
}

/// <summary>The recordings folder as a list: one entry per recording (WAV, MP3 and the separate mic track together).</summary>
internal static class RecordingLibrary
{
    private static readonly string[] Extensions = { ".wav", ".mp3" };
    private const string MicSuffix = " (mic)";

    public sealed record Item(string Id, string Name, DateTime Created, double Seconds, long Bytes, List<RecordingFile> Files);
    public sealed record RecordingFile(string Kind, string Name, long Bytes);

    public static List<Item> List(string folder, int max = 50)
    {
        var items = new List<Item>();
        if (!Directory.Exists(folder)) return items;
        List<FileInfo> files;
        try
        {
            files = new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => Extensions.Contains(f.Extension.ToLowerInvariant()))
                .ToList();
        }
        catch
        {
            return items;
        }

        foreach (var group in files.GroupBy(f => BaseName(f.Name), StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Max(f => f.LastWriteTimeUtc)).Take(max))
        {
            var list = group.OrderBy(f => f.Name.Contains(MicSuffix) ? 1 : 0).ThenBy(f => f.Extension == ".wav" ? 0 : 1).ToList();
            var main = list.FirstOrDefault(f => !f.Name.Contains(MicSuffix + ".", StringComparison.OrdinalIgnoreCase)) ?? list[0];
            items.Add(new Item(group.Key, group.Key, group.Min(f => f.CreationTime), Duration(main), list.Sum(f => f.Length),
                list.Select(f => new RecordingFile(Kind(f.Name), f.Name, f.Length)).ToList()));
        }
        return items;
    }

    /// <summary>Files of one recording, by id (validated against the folder listing, so ids can't escape it).</summary>
    public static List<string> FilesOf(string folder, string id)
    {
        if (string.IsNullOrEmpty(id) || !Directory.Exists(folder)) return new List<string>();
        return new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => Extensions.Contains(f.Extension.ToLowerInvariant()) && string.Equals(BaseName(f.Name), id, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.FullName)
            .ToList();
    }

    /// <summary>The file to play: MP3 if there is one (smaller, opens everywhere), else the WAV; the main track first.</summary>
    public static string? PlayableOf(string folder, string id) =>
        FilesOf(folder, id)
            .OrderBy(f => Path.GetFileName(f).Contains(MicSuffix) ? 1 : 0)
            .ThenBy(f => Path.GetExtension(f).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();

    private static string BaseName(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        return name.EndsWith(MicSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^MicSuffix.Length] : name;
    }

    private static string Kind(string fileName)
    {
        bool mic = Path.GetFileNameWithoutExtension(fileName).EndsWith(MicSuffix, StringComparison.OrdinalIgnoreCase);
        string ext = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        return mic ? "Mic " + ext : ext;
    }

    private static double Duration(FileInfo file)
    {
        try
        {
            if (file.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new WaveFileReader(file.FullName);
                return reader.TotalTime.TotalSeconds;
            }
            return file.Length * 8.0 / 192000; // Our MP3s are 192 kbps CBR.
        }
        catch
        {
            return 0;
        }
    }
}
