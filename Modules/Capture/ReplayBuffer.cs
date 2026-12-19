using System.Globalization;
using System.IO;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>
/// Instant replay: records continuously into a ring of 2-second MPEG-TS segments (ffmpeg's segment muxer with
/// -segment_wrap, so disk use is fixed), and on Save concatenates the newest segments that cover the last N
/// seconds into an MP4 (stream copy, no re-encode). ffmpeg is restarted with backoff if it stops on its own
/// (display change, secure desktop, driver reset).
/// </summary>
internal sealed class ReplayBuffer : IDisposable
{
    private const int SegmentSeconds = 2;
    private static readonly int[] BackoffSeconds = { 2, 5, 15, 30, 60 };

    private readonly FfmpegTool _ff;
    private readonly CaptureLog _log;
    private readonly string _ringDir;
    private readonly string _workDir;
    private readonly object _lock = new();
    private FfmpegCapture? _capture;
    private Func<CaptureJobSpec?>? _specFactory;
    private CancellationTokenSource? _restartCts;
    private int _failures;
    private bool _wanted;
    private int _saving;
    private Task _stopTask = Task.CompletedTask;

    public ReplayBuffer(FfmpegTool ff, CaptureLog log, string dataDir)
    {
        _ff = ff;
        _log = log;
        _ringDir = Path.Combine(dataDir, "capture", "ring");
        _workDir = Path.Combine(dataDir, "capture", "work");
    }

    /// <summary>off, starting, running, restarting, error.</summary>
    public string State { get; private set; } = "off";
    public string Error { get; private set; } = "";
    public int Seconds { get; private set; } = 30;
    public string Encoder { get; private set; } = "";
    public bool GpuPath { get; private set; }
    public string Area { get; private set; } = "";
    public DateTime? Since { get; private set; }
    public bool Saving => _saving == 1;
    public string? AudioWarning => _capture?.AudioWarning;

    public event Action? Changed;

    private void Set(string state, string? error = null)
    {
        State = state;
        if (error != null) Error = error;
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Seconds of video in the ring (up to the replay length).</summary>
    public double BufferedSeconds => Since is { } s && State == "running" ? Math.Min(Seconds, (DateTime.UtcNow - s).TotalSeconds) : 0;

    public long DiskBytes
    {
        get
        {
            try { return new DirectoryInfo(_ringDir).EnumerateFiles("seg*.ts").Sum(f => f.Length); } catch { return 0; }
        }
    }

    public double SampleCpu() => _capture?.SampleCpu() ?? 0;
    public (float System, float Mic) TakePeaks() => _capture?.TakePeaks() ?? (-1, -1);

    /// <summary>Starts (or restarts with new settings). <paramref name="specFactory"/> builds the job each (re)start, with the ring output filled in here.</summary>
    public void Start(int seconds, Func<CaptureJobSpec?> specFactory)
    {
        lock (_lock)
        {
            _wanted = true;
            _failures = 0;
            Seconds = Math.Clamp(seconds, 15, 120);
            _specFactory = specFactory;
            StopCaptureLocked();
        }
        _ = Task.Run(() => RunOnce());
    }

    public void Stop()
    {
        lock (_lock)
        {
            _wanted = false;
            StopCaptureLocked();
        }
        Since = null;
        Set("off", "");
        var pending = _stopTask;
        _ = Task.Run(() => { try { pending.Wait(6000); } catch { } ClearRing(); });
    }

    private void StopCaptureLocked()
    {
        try { _restartCts?.Cancel(); } catch { }
        _restartCts = null;
        var c = _capture;
        _capture = null;
        if (c != null) _stopTask = Task.Run(() => { c.Stop(3000); c.Dispose(); });
    }

    private void ClearRing()
    {
        try
        {
            if (!Directory.Exists(_ringDir)) return;
            foreach (var f in Directory.EnumerateFiles(_ringDir)) { try { File.Delete(f); } catch { } }
        }
        catch { }
    }

    private void RunOnce()
    {
        FfmpegCapture capture;
        try { _stopTask.Wait(6000); } catch { }
        lock (_lock)
        {
            if (!_wanted) return;
            Set("starting", "");
            if (!_ff.Ready)
            {
                Set("error", "ffmpeg is not installed. Download it above first.");
                return;
            }
            var spec0 = _specFactory?.Invoke();
            if (spec0 == null)
            {
                Set("error", "No display to capture.");
                return;
            }
            // Fresh ring: old segments belong to another timeline.
            ClearRing();
            Directory.CreateDirectory(_ringDir);
            int wrap = (int)Math.Ceiling(Seconds / (double)SegmentSeconds) + 3;
            var spec = new CaptureJobSpec
            {
                Area = spec0.Area, Fps = spec0.Fps, Quality = spec0.Quality, Encoder = spec0.Encoder, ZeroCopy = spec0.ZeroCopy,
                DrawMouse = spec0.DrawMouse, SystemAudio = spec0.SystemAudio, MicId = spec0.MicId,
                Output = new List<string>
                {
                    "-f", "segment", "-segment_time", SegmentSeconds.ToString(CultureInfo.InvariantCulture),
                    "-segment_wrap", wrap.ToString(CultureInfo.InvariantCulture), "-reset_timestamps", "1",
                    "-segment_format", "mpegts", Path.Combine(_ringDir, "seg%03d.ts")
                }
            };
            Encoder = spec.Encoder;
            GpuPath = spec.ZeroCopy && Encoders.IsHardware(spec.Encoder);
            Area = spec.Area.IsFullDisplay ? spec.Area.Display.Label : $"{spec.Area.Width} × {spec.Area.Height} area on {spec.Area.Display.Label}";
            capture = new FfmpegCapture(_ff, _log);
            _capture = capture;
            _log.Begin($"Replay buffer start ({Seconds} s, {Encoders.Label(spec.Encoder)})");
            string? error = capture.Start(spec);
            if (error != null)
            {
                _capture = null;
                Set("error", error);
                return;
            }
            Since = DateTime.UtcNow;
            capture.Exited += (code, _) => OnExited(capture, code);
        }
        // Running only once ffmpeg has written something; a quick failure shows the error instead.
        _ = Task.Delay(2500).ContinueWith(_ =>
        {
            if (_capture == capture && capture.Running) { _failures = 0; Set("running", ""); }
        }, TaskScheduler.Default);
    }

    private void OnExited(FfmpegCapture capture, int code)
    {
        CancellationToken ct;
        int wait;
        lock (_lock)
        {
            if (_capture != capture || !_wanted) return; // stopped or replaced on purpose
            _capture = null;
            wait = BackoffSeconds[Math.Min(_failures, BackoffSeconds.Length - 1)];
            _failures++;
            _restartCts = new CancellationTokenSource();
            ct = _restartCts.Token;
        }
        string why = capture.LastError;
        capture.Dispose();
        Since = null;
        Set(_failures > 4 ? "error" : "restarting",
            $"ffmpeg stopped (code {code}){(why.Length > 0 ? ": " + why : "")}. Retrying in {wait} s.");
        Task.Delay(TimeSpan.FromSeconds(wait), ct).ContinueWith(t => { if (!t.IsCanceled) RunOnce(); }, TaskScheduler.Default);
    }

    /// <summary>Saves the last N seconds to <paramref name="folder"/>. Returns the file, or throws with a message.</summary>
    public async Task<string> SaveAsync(string folder, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _saving, 1) == 1) throw new InvalidOperationException("Already saving a replay.");
        Changed?.Invoke();
        string work = Path.Combine(_workDir, "replay-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            if (State != "running" || Since == null) throw new InvalidOperationException("The replay buffer is not running.");
            var files = new DirectoryInfo(_ringDir).EnumerateFiles("seg*.ts")
                .Where(f => f.Length > 4096)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            if (files.Count == 0) throw new InvalidOperationException("Nothing buffered yet.");
            // Newest first: the segment being written plus enough finished ones to cover N seconds.
            int need = (int)Math.Ceiling(Seconds / (double)SegmentSeconds) + 1;
            var chosen = files.Take(need).Reverse().ToList();

            // Copy first, so the writer can keep wrapping while we concatenate.
            Directory.CreateDirectory(work);
            var list = new List<string>();
            for (int i = 0; i < chosen.Count; i++)
            {
                string copy = Path.Combine(work, $"{i:D3}.ts");
                using (var src = new FileStream(chosen[i].FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var dst = new FileStream(copy, FileMode.CreateNew, FileAccess.Write))
                {
                    await src.CopyToAsync(dst, ct);
                }
                list.Add($"file '{copy.Replace("'", "'\\''")}'");
            }
            string listPath = Path.Combine(work, "list.txt");
            await File.WriteAllLinesAsync(listPath, list, ct);

            Directory.CreateDirectory(folder);
            string output = UniquePath(folder, $"Replay {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".mp4");
            var (code, _, err) = await _ff.RunAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", listPath,
                "-map", "0", "-c", "copy", "-movflags", "+faststart", "-avoid_negative_ts", "make_zero", "-y", output
            }, TimeSpan.FromMinutes(2), ct);
            if (code != 0 || !File.Exists(output) || new FileInfo(output).Length < 1024)
            {
                try { File.Delete(output); } catch { }
                throw new InvalidOperationException("Could not save the replay: " + err.Split('\n').FirstOrDefault()?.Trim());
            }
            _log.Write("Replay saved: " + output);
            return output;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            Interlocked.Exchange(ref _saving, 0);
            Changed?.Invoke();
        }
    }

    public static string UniquePath(string folder, string baseName, string ext)
    {
        string path = Path.Combine(folder, baseName + ext);
        for (int i = 2; File.Exists(path) && i < 1000; i++) path = Path.Combine(folder, $"{baseName} ({i}){ext}");
        return path;
    }

    public void Dispose()
    {
        FfmpegCapture? c;
        lock (_lock)
        {
            _wanted = false;
            try { _restartCts?.Cancel(); } catch { }
            c = _capture;
            _capture = null;
        }
        if (c != null) { c.Stop(2000); c.Dispose(); }
        ClearRing();
    }
}
