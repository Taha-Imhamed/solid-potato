using System.Diagnostics;
using System.Globalization;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>Which H.264 encoders work on this PC (1-frame test encodes) and how to call them.</summary>
internal static class Encoders
{
    public static readonly string[] Hardware = { "h264_qsv", "h264_nvenc", "h264_amf" };
    public static readonly string[] All = { "h264_qsv", "h264_nvenc", "h264_amf", "libx264" };

    public static string Label(string encoder) => encoder switch
    {
        "h264_qsv" => "Intel Quick Sync",
        "h264_nvenc" => "NVIDIA NVENC",
        "h264_amf" => "AMD AMF",
        "libx264" => "x264 (CPU)",
        _ => encoder
    };

    public static bool IsHardware(string encoder) => encoder != "libx264";

    /// <summary>
    /// Tests every encoder with a 1-frame encode of a black test pattern (no screen content), then for the hardware
    /// ones that pass, a 1-frame encode straight from Desktop Duplication GPU frames (128×128, discarded) to see
    /// whether the zero-copy path works.
    /// </summary>
    public static async Task<(List<string> Working, List<string> ZeroCopy, string Log)> DetectAsync(FfmpegTool ff, CancellationToken ct)
    {
        var working = new List<string>();
        var zeroCopy = new List<string>();
        var log = new System.Text.StringBuilder();
        foreach (string enc in All)
        {
            var (code, _, err) = await ff.RunAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=256x256:r=30",
                "-frames:v", "1", "-c:v", enc, "-f", "null", "-"
            }, TimeSpan.FromSeconds(20), ct);
            bool ok = code == 0;
            log.AppendLine($"{enc}: {(ok ? "ok" : "unavailable")}{(ok ? "" : " - " + FirstLine(err))}");
            if (!ok) continue;
            working.Add(enc);
            if (!IsHardware(enc)) continue;
            string chain = "ddagrab=output_idx=0:framerate=30:video_size=128x128:draw_mouse=0" + (enc == "h264_qsv" ? ",hwmap=derive_device=qsv,format=qsv" : "");
            var (code2, _, err2) = await ff.RunAsync(new[]
            {
                "-hide_banner", "-loglevel", "error", "-filter_complex", chain, "-frames:v", "1", "-c:v", enc, "-f", "null", "-"
            }, TimeSpan.FromSeconds(20), ct);
            if (code2 == 0) zeroCopy.Add(enc);
            log.AppendLine($"{enc} zero-copy: {(code2 == 0 ? "ok" : "no - " + FirstLine(err2))}");
        }
        return (working, zeroCopy, log.ToString());
    }

    private static string FirstLine(string s)
    {
        var line = s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 160 ? line[..160] : line;
    }

    /// <summary>Encoder arguments. Quality 0 = small, 1 = balanced, 2 = high, 3 = near-lossless (GIF source).</summary>
    public static List<string> VideoArgs(string encoder, int quality)
    {
        int q = Math.Clamp(quality, 0, 3);
        return encoder switch
        {
            "h264_qsv" => new() { "-c:v", "h264_qsv", "-preset", "veryfast", "-global_quality", new[] { "28", "24", "20", "16" }[q], "-look_ahead", "0" },
            "h264_nvenc" => new() { "-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", new[] { "30", "26", "22", "17" }[q], "-b:v", "0" },
            "h264_amf" => new() { "-c:v", "h264_amf", "-usage", "transcoding", "-quality", "speed", "-rc", "cqp",
                "-qp_i", new[] { "28", "24", "20", "16" }[q], "-qp_p", new[] { "30", "26", "22", "18" }[q] },
            _ => new() { "-c:v", "libx264", "-preset", "veryfast", "-crf", new[] { "28", "23", "19", "15" }[q], "-pix_fmt", "yuv420p" }
        };
    }
}

/// <summary>Everything one ffmpeg capture run needs.</summary>
internal sealed class CaptureJobSpec
{
    public required CaptureArea Area { get; init; }
    public int Fps { get; init; } = 30;
    public int Quality { get; init; } = 1;
    public required string Encoder { get; init; }
    public bool ZeroCopy { get; init; }
    public bool DrawMouse { get; init; } = true;
    public bool SystemAudio { get; init; }
    public string? MicId { get; init; }
    public string? WebcamName { get; init; }
    public int WebcamSize { get; init; } = 220;
    public string WebcamPosition { get; init; } = "bottom-right";
    /// <summary>Output arguments (format and path), appended last.</summary>
    public required List<string> Output { get; init; }
}

/// <summary>
/// One running ffmpeg capture: Desktop Duplication (ddagrab, GPU) for video, the <see cref="AudioTap"/> pipe for
/// sound. Stop() asks ffmpeg to finish ("q" on stdin) so the file is closed properly.
/// </summary>
internal sealed class FfmpegCapture : IDisposable
{
    private readonly FfmpegTool _ff;
    private readonly CaptureLog _log;
    private readonly Queue<string> _errors = new();
    private Process? _process;
    private AudioTap? _tap;
    private TimeSpan _lastCpu;
    private DateTime _lastCpuAt;
    private volatile bool _stopping;

    public FfmpegCapture(FfmpegTool ff, CaptureLog log)
    {
        _ff = ff;
        _log = log;
    }

    /// <summary>ffmpeg ended (exit code, last error lines). Raised once, any thread, also after Stop.</summary>
    public event Action<int, string>? Exited;

    public bool Running => _process is { HasExited: false };
    public string? AudioWarning => _tap?.Warning;
    public DateTime StartedUtc { get; private set; }
    public int ProcessId { get; private set; }

    public (float System, float Mic) TakePeaks() => _tap?.TakePeaks() ?? (-1, -1);

    /// <summary>Builds the command line. Exposed for tests and the log.</summary>
    public static List<string> BuildArgs(CaptureJobSpec s, long startMicros, string? audioPipe)
    {
        var a = new List<string> { "-hide_banner", "-nostats", "-loglevel", "warning", "-copyts" };
        int nextInput = 0;
        int camInput = -1, audioInput = -1;
        if (!string.IsNullOrEmpty(s.WebcamName))
        {
            a.AddRange(new[] { "-f", "dshow", "-rtbufsize", "64M", "-i", "video=" + s.WebcamName });
            camInput = nextInput++;
        }
        if (audioPipe != null)
        {
            a.AddRange(new[] { "-f", "f32le", "-ar", AudioTap.Rate.ToString(CultureInfo.InvariantCulture), "-ac", "2", "-i", audioPipe });
            audioInput = nextInput++;
        }

        string clock = $"setpts=(RTCTIME-{startMicros})/(TB*1000000)";
        var area = s.Area;
        string src = $"ddagrab=output_idx={area.Display.OutputIndex}:framerate={s.Fps}:draw_mouse={(s.DrawMouse ? 1 : 0)}";
        if (!area.IsFullDisplay) src += $":video_size={area.Width}x{area.Height}:offset_x={area.OffsetX}:offset_y={area.OffsetY}";
        src += "," + clock;

        bool gpu = s.ZeroCopy && camInput < 0 && Encoders.IsHardware(s.Encoder);
        string cpuFormat = s.Encoder == "libx264" ? "yuv420p" : "nv12";
        string graph;
        if (gpu)
        {
            graph = src + (s.Encoder == "h264_qsv" ? ",hwmap=derive_device=qsv,format=qsv" : "") + "[v]";
        }
        else if (camInput >= 0)
        {
            int size = Math.Clamp(s.WebcamSize, 120, 480) & ~1;
            string pos = s.WebcamPosition switch
            {
                "bottom-left" => "x=24:y=H-h-24",
                "top-left" => "x=24:y=24",
                "top-right" => "x=W-w-24:y=24",
                _ => "x=W-w-24:y=H-h-24"
            };
            graph = src + ",hwdownload,format=bgra[desk];" +
                    $"[{camInput}:v]{clock},scale={size}:{size}:force_original_aspect_ratio=increase,crop={size}:{size},format=yuva420p," +
                    "geq=lum='lum(X,Y)':cb='cb(X,Y)':cr='cr(X,Y)':a='if(lte(hypot(X-W/2,Y-H/2),W/2-1),255,0)'[cam];" +
                    $"[desk][cam]overlay={pos}:eof_action=pass:repeatlast=1,format={cpuFormat}[v]";
        }
        else
        {
            graph = src + $",hwdownload,format=bgra,format={cpuFormat}[v]";
        }
        a.AddRange(new[] { "-filter_complex", graph, "-map", "[v]" });
        if (audioInput >= 0) a.AddRange(new[] { "-map", $"{audioInput}:a" });
        a.AddRange(Encoders.VideoArgs(s.Encoder, s.Quality));
        a.AddRange(new[] { "-fps_mode", "cfr", "-r", s.Fps.ToString(CultureInfo.InvariantCulture), "-g", (s.Fps * 2).ToString(CultureInfo.InvariantCulture) });
        if (audioInput >= 0) a.AddRange(new[] { "-c:a", "aac", "-b:a", "160k" });
        a.AddRange(s.Output);
        return a;
    }

    /// <summary>Starts audio capture and ffmpeg. Returns an error or null.</summary>
    public string? Start(CaptureJobSpec spec)
    {
        try
        {
            bool audio = spec.SystemAudio || !string.IsNullOrEmpty(spec.MicId);
            if (audio)
            {
                _tap = new AudioTap(spec.SystemAudio, spec.MicId, _log);
                if (!_tap.HasSources)
                {
                    string? w = _tap.Warning;
                    _tap.Dispose();
                    _tap = null;
                    _log.Write("No audio source: " + w);
                }
            }
            long start = _tap?.StartMicros ?? AudioTap.NowMicros();
            var args = BuildArgs(spec, start, _tap?.PipePath);
            _log.Write("ffmpeg " + CaptureLog.Join(args));
            StartedUtc = DateTime.UtcNow;
            _process = _ff.Start(args, OnStderr, stdin: true);
            ProcessId = _process.Id;
            _lastCpu = TimeSpan.Zero;
            _lastCpuAt = DateTime.UtcNow;
            var process = _process;
            process.Exited += (_, _) => OnExited(process);
            if (process.HasExited) OnExited(process);
            if (_tap != null)
            {
                _tap.Failed += reason =>
                {
                    _log.Write("Audio: " + reason);
                    if (!_stopping) Kill();
                };
                _tap.BeginWriting(process.Id);
            }
            return null;
        }
        catch (Exception ex)
        {
            Dispose();
            return ex.Message;
        }
    }

    private int _exitRaised;

    private void OnExited(Process p)
    {
        if (Interlocked.Exchange(ref _exitRaised, 1) == 1) return;
        int code = -1;
        try { p.WaitForExit(2000); code = p.ExitCode; } catch { }
        _tap?.Dispose();
        string errors;
        lock (_errors) errors = string.Join("\n", _errors);
        if (code != 0 && !_stopping) _log.Write($"ffmpeg exited with {code}: {errors}");
        try { Exited?.Invoke(code, errors); } catch { }
    }

    private void OnStderr(string line)
    {
        if (line.Length == 0) return;
        lock (_errors)
        {
            _errors.Enqueue(line.Length > 300 ? line[..300] : line);
            while (_errors.Count > 8) _errors.Dequeue();
        }
    }

    /// <summary>The short error to show the user.</summary>
    public string LastError
    {
        get
        {
            lock (_errors) return _errors.LastOrDefault(l => !l.Contains("non monotonically", StringComparison.OrdinalIgnoreCase)) ?? "";
        }
    }

    /// <summary>ffmpeg CPU use since the last call, in % of the whole CPU.</summary>
    public double SampleCpu()
    {
        try
        {
            var p = _process;
            if (p == null || p.HasExited) return 0;
            p.Refresh();
            var cpu = p.TotalProcessorTime;
            var now = DateTime.UtcNow;
            double wall = (now - _lastCpuAt).TotalSeconds;
            double used = (cpu - _lastCpu).TotalSeconds;
            _lastCpu = cpu;
            _lastCpuAt = now;
            return wall > 0.2 ? Math.Max(0, 100 * used / wall / Environment.ProcessorCount) : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Asks ffmpeg to finish the file and waits (blocking, call off the UI thread).</summary>
    public void Stop(int waitMs = 8000)
    {
        _stopping = true;
        var p = _process;
        if (p == null) return;
        try
        {
            if (!p.HasExited)
            {
                p.StandardInput.Write("q");
                p.StandardInput.Flush();
            }
        }
        catch
        {
            // stdin gone: fall through to kill.
        }
        // ffmpeg finishes once its inputs drain; the audio pipe must close for it to see the end.
        try { if (!p.WaitForExit(Math.Min(waitMs, 1500))) _tap?.Dispose(); } catch { }
        try { if (!p.WaitForExit(waitMs)) p.Kill(true); } catch { }
        try { p.WaitForExit(2000); } catch { }
        OnExited(p);
    }

    public void Kill()
    {
        _stopping = true;
        try { if (_process is { HasExited: false } p) p.Kill(true); } catch { }
    }

    public void Dispose()
    {
        if (_process != null && Running) Kill();
        _tap?.Dispose();
        _tap = null;
        try { _process?.Dispose(); } catch { }
    }
}
