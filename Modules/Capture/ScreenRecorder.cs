using System.IO;
using System.Windows.Threading;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>What to record and what to do with it.</summary>
internal sealed class RecordRequest
{
    /// <summary>"video" (MP4 to the output folder) or "gif" (a temporary clip handed to <see cref="OnClip"/>).</summary>
    public string Kind { get; init; } = "video";
    public required CaptureJobSpec Template { get; init; }
    public int CountdownSeconds { get; init; }
    public int MaxSeconds { get; init; }
    public string Folder { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>For "gif": called (background thread) with the finished clip; the clip is deleted afterwards.</summary>
    public Func<string, Task>? OnClip { get; init; }
}

/// <summary>
/// The screen recorder: countdown, then ffmpeg into MKV parts (robust if anything crashes). Pause closes the
/// current part, resume starts a new one, and Stop joins the parts and remuxes them into an MP4 (stream copy).
/// A small topmost indicator, excluded from capture, shows the timer with pause and stop.
/// </summary>
internal sealed class ScreenRecorder : IDisposable
{
    private readonly FfmpegTool _ff;
    private readonly CaptureLog _log;
    private readonly ModuleContext _ctx;
    private readonly string _workRoot;
    private readonly List<string> _parts = new();
    private readonly object _lock = new();
    private RecordRequest? _request;
    private FfmpegCapture? _capture;
    private RecordingIndicator? _indicator;
    private DispatcherTimer? _timer;
    private string _work = "";
    private TimeSpan _done;
    private DateTime _partStart;
    private int _countdown;

    public ScreenRecorder(FfmpegTool ff, CaptureLog log, ModuleContext ctx, string dataDir)
    {
        _ff = ff;
        _log = log;
        _ctx = ctx;
        _workRoot = Path.Combine(dataDir, "capture", "work");
    }

    /// <summary>idle, countdown, recording, pausing, paused, saving.</summary>
    public string State { get; private set; } = "idle";
    public string Kind => _request?.Kind ?? "";
    public string Label => _request?.Label ?? "";
    public bool Busy => State != "idle";
    public string Encoder { get; private set; } = "";
    public bool ExcludedFromCapture => _indicator?.ExcludedFromCapture ?? false;
    public string? AudioWarning { get; private set; }

    public TimeSpan Elapsed => State == "recording" ? _done + (DateTime.UtcNow - _partStart) : _done;

    public event Action? Changed;
    /// <summary>Recording finished: (file or null, error or null). Background thread.</summary>
    public event Action<string?, string?>? Finished;

    public double SampleCpu() => _capture?.SampleCpu() ?? 0;
    public (float System, float Mic) TakePeaks() => _capture?.TakePeaks() ?? (-1, -1);

    private void Set(string state)
    {
        State = state;
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Starts (UI thread). Returns an error or null.</summary>
    public string? Begin(RecordRequest request)
    {
        if (Busy) return "Already recording.";
        if (!_ff.Ready) return "ffmpeg is not installed yet.";
        _request = request;
        _parts.Clear();
        _done = TimeSpan.Zero;
        AudioWarning = null;
        Encoder = request.Template.Encoder;
        _work = Path.Combine(_workRoot, "rec-" + Guid.NewGuid().ToString("N")[..8]);
        try { Directory.CreateDirectory(_work); } catch (Exception ex) { return "Can't create a work folder: " + ex.Message; }

        var palette = CapturePalette.Create(CapturePalette.AppIsDark(_ctx));
        _indicator = new RecordingIndicator(palette, request.Template.Area.Display, request.Kind == "gif" ? "GIF" : "REC", canPause: request.Kind == "video");
        _indicator.StopClicked += Stop;
        _indicator.PauseClicked += TogglePause;
        _countdown = Math.Max(0, request.CountdownSeconds);
        if (_countdown > 0)
        {
            _indicator.ShowCountdown(_countdown);
            Set("countdown");
        }
        else
        {
            _indicator.ShowRecording(TimeSpan.Zero, false);
        }
        _indicator.Show();

        _timer = new DispatcherTimer(DispatcherPriority.Normal, _ctx.Dispatcher) { Interval = TimeSpan.FromMilliseconds(_countdown > 0 ? 1000 : 250) };
        _timer.Tick += OnTick;
        _timer.Start();
        if (_countdown == 0) StartPart();
        return null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (State == "countdown")
        {
            _countdown--;
            if (_countdown > 0) { _indicator?.ShowCountdown(_countdown); return; }
            _timer!.Interval = TimeSpan.FromMilliseconds(250);
            _indicator?.ShowRecording(TimeSpan.Zero, false);
            // Let the indicator repaint as the pill before the first frame is grabbed.
            StartPart();
            return;
        }
        _indicator?.ShowRecording(Elapsed, State is "paused" or "pausing", State == "saving" ? "Saving" : null);
        if (_request is { MaxSeconds: > 0 } r && State == "recording" && Elapsed.TotalSeconds >= r.MaxSeconds) Stop();
    }

    private void StartPart()
    {
        var request = _request;
        if (request == null) return;
        string part = Path.Combine(_work, $"part{_parts.Count + 1}.mkv");
        var t = request.Template;
        var spec = new CaptureJobSpec
        {
            Area = t.Area, Fps = t.Fps, Quality = t.Quality, Encoder = t.Encoder, ZeroCopy = t.ZeroCopy, DrawMouse = t.DrawMouse,
            SystemAudio = t.SystemAudio, MicId = t.MicId, WebcamName = t.WebcamName, WebcamSize = t.WebcamSize, WebcamPosition = t.WebcamPosition,
            Output = new List<string> { "-f", "matroska", "-y", part }
        };
        var capture = new FfmpegCapture(_ff, _log);
        _log.Begin($"Recording part {_parts.Count + 1} ({request.Kind})");
        string? error = capture.Start(spec);
        if (error != null)
        {
            capture.Dispose();
            Fail("Could not start recording: " + error);
            return;
        }
        AudioWarning ??= capture.AudioWarning;
        lock (_lock)
        {
            _capture = capture;
            _parts.Add(part);
        }
        _partStart = DateTime.UtcNow;
        capture.Exited += (code, _) =>
        {
            // ffmpeg stopped on its own (display change, error): keep what was recorded.
            if (_capture == capture && State == "recording")
            {
                _log.Write($"Recording ffmpeg exited by itself ({code}): {capture.LastError}");
                _ctx.OnUi(() => { if (_capture == capture) Stop(); });
            }
        };
        Set("recording");
    }

    public void TogglePause()
    {
        if (_request?.Kind != "video") return;
        if (State == "recording")
        {
            var capture = TakeCapture();
            _done += DateTime.UtcNow - _partStart;
            Set("pausing");
            Task.Run(() =>
            {
                capture?.Stop();
                capture?.Dispose();
                _ctx.OnUi(() => { if (State == "pausing") Set("paused"); });
            });
        }
        else if (State == "paused")
        {
            StartPart();
        }
    }

    private FfmpegCapture? TakeCapture()
    {
        lock (_lock)
        {
            var c = _capture;
            _capture = null;
            return c;
        }
    }

    /// <summary>Stops and saves (UI thread or any; the work runs in the background).</summary>
    public void Stop()
    {
        if (!_ctx.Dispatcher.CheckAccess()) { _ctx.OnUi(Stop); return; }
        if (State is "idle" or "saving") return;
        if (State == "countdown")
        {
            Cleanup();
            Set("idle");
            return;
        }
        var capture = TakeCapture();
        if (State == "recording") _done += DateTime.UtcNow - _partStart;
        Set("saving");
        _indicator?.ShowRecording(_done, false, "Saving");
        var request = _request!;
        string work = _work;
        var parts = _parts.ToList();
        Task.Run(async () =>
        {
            string? file = null, error = null;
            try
            {
                capture?.Stop();
                capture?.Dispose();
                await Task.Delay(100);
                var good = parts.Where(p => File.Exists(p) && new FileInfo(p).Length > 2048).ToList();
                if (good.Count == 0) throw new InvalidOperationException("Nothing was recorded.");
                if (request.Kind == "gif")
                {
                    string clip = Path.Combine(work, "clip.mkv");
                    await JoinAsync(good, clip, mp4: false);
                    if (request.OnClip != null) await request.OnClip(clip);
                }
                else
                {
                    Directory.CreateDirectory(request.Folder);
                    file = ReplayBuffer.UniquePath(request.Folder, $"Recording {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".mp4");
                    await JoinAsync(good, file, mp4: true);
                    _log.Write("Recording saved: " + file);
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                if (file != null) { try { File.Delete(file); } catch { } file = null; }
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
            _ctx.OnUi(() => { Cleanup(); Set("idle"); });
            try { Finished?.Invoke(file, error); } catch { }
        });
    }

    private async Task JoinAsync(List<string> parts, string output, bool mp4)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        if (parts.Count == 1)
        {
            args.AddRange(new[] { "-i", parts[0] });
        }
        else
        {
            string list = Path.Combine(Path.GetDirectoryName(parts[0])!, "parts.txt");
            await File.WriteAllLinesAsync(list, parts.Select(p => $"file '{p.Replace("'", "'\\''")}'"));
            args.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", list });
        }
        args.AddRange(new[] { "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero" });
        if (mp4) args.AddRange(new[] { "-movflags", "+faststart" });
        args.AddRange(new[] { "-y", output });
        var (code, _, err) = await _ff.RunAsync(args, TimeSpan.FromMinutes(10), CancellationToken.None);
        if (code != 0 || !File.Exists(output)) throw new InvalidOperationException("Could not finish the file: " + err.Split('\n').FirstOrDefault()?.Trim());
    }

    private void Fail(string error)
    {
        _log.Write(error);
        string work = _work;
        Cleanup();
        try { Directory.Delete(work, true); } catch { }
        Set("idle");
        try { Finished?.Invoke(null, error); } catch { }
    }

    private void Cleanup()
    {
        _timer?.Stop();
        _timer = null;
        try { _indicator?.Close(); } catch { }
        _indicator = null;
        var c = TakeCapture();
        if (c != null) Task.Run(() => { c.Kill(); c.Dispose(); });
        _request = null;
    }

    public void Dispose()
    {
        var c = TakeCapture();
        if (c != null) { c.Stop(3000); c.Dispose(); }
        try { _ctx.OnUi(() => { try { _indicator?.Close(); } catch { } }); } catch { }
        _timer?.Stop();
    }
}
