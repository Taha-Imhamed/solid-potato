using System.IO;
using System.Text;
using System.Text.Json;
using MultiKeyDashboard.Modules.Capture;

namespace MultiKeyDashboard.Modules.Creator;

/// <summary>One piece of the timeline: part of a source file, in seconds.</summary>
internal sealed class ExportSegment
{
    public string Path { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
}

/// <summary>An export request from the clip editor.</summary>
internal sealed class ExportSpec
{
    public List<ExportSegment> Segments { get; set; } = new();
    /// <summary>original, 1080p (1920×1080), shorts (1080×1920) or square (1080×1080).</summary>
    public string Preset { get; set; } = "original";
    /// <summary>How a picture of another shape fills the frame: crop, blur (blurred background) or fit (black bars).</summary>
    public string Mode { get; set; } = "crop";
    /// <summary>Crop position, 0 (left/top) to 1 (right/bottom).</summary>
    public double CropX { get; set; } = 0.5;
    public double CropY { get; set; } = 0.5;
    /// <summary>0 = same as the source.</summary>
    public int Fps { get; set; }
    public int Quality { get; set; } = 2;
    /// <summary>Stream copy: no re-encode, cuts land on keyframes.</summary>
    public bool Fast { get; set; }
    /// <summary>Percent, 0 to 300.</summary>
    public double Volume { get; set; } = 100;
    public bool Mute { get; set; }
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }
    public bool Normalize { get; set; }
    /// <summary>Optional words for the file name.</summary>
    public string Name { get; set; } = "";
    public string Tag { get; set; } = "";
}

// Clip editor exports: trim, split, delete, reorder and join are all a list of segments. "Exact" re-encodes
// (hardware encoder when one works, else x264); "fast" stream-copies and cuts on keyframes.
public sealed partial class CreatorModule
{
    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);

    private void Export(JsonElement p)
    {
        ExportSpec? spec;
        try { spec = p.Deserialize<ExportSpec>(Json); }
        catch { spec = null; }
        if (spec == null) return;
        StartExport(spec);
    }

    private void StartExport(ExportSpec spec)
    {
        if (!_ff.Ready) { _ctx.Toast("ffmpeg is not installed yet.", "error"); return; }
        spec.Segments = (spec.Segments ?? new()).Where(s => s.End - s.Start >= 0.05 && File.Exists(s.Path) && HasExt(s.Path, VideoExt)).Take(200).ToList();
        if (spec.Segments.Count == 0) { _ctx.Toast("There is nothing on the timeline to export.", "error"); return; }
        if (spec.Preset is not ("original" or "1080p" or "shorts" or "square")) spec.Preset = "original";
        if (spec.Mode is not ("crop" or "blur" or "fit")) spec.Mode = "crop";
        spec.CropX = Math.Clamp(spec.CropX, 0, 1);
        spec.CropY = Math.Clamp(spec.CropY, 0, 1);
        spec.Fps = spec.Fps is 24 or 25 or 30 or 50 or 60 ? spec.Fps : 0;
        spec.Quality = Math.Clamp(spec.Quality, 0, 3);
        spec.Volume = Math.Clamp(spec.Volume, 0, 300);
        spec.FadeIn = Math.Clamp(spec.FadeIn, 0, 30);
        spec.FadeOut = Math.Clamp(spec.FadeOut, 0, 30);

        string first = Path.GetFileNameWithoutExtension(spec.Segments[0].Path);
        bool joined = spec.Segments.Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        string what = CreatorText.SafeName(spec.Name) is { Length: > 0 } custom ? custom : spec.Preset switch
        {
            "shorts" => "Shorts 9x16",
            "1080p" => "1080p",
            "square" => "Square 1x1",
            _ => joined ? "Joined" : spec.Segments.Count > 1 ? "Cut" : "Trim"
        };
        if (first.Length > 70) first = first[..70].Trim();

        Enqueue(new Job
        {
            Kind = "export",
            Label = $"Export: {first} ({what})",
            Tag = spec.Tag,
            Run = async (job, ct) =>
            {
                var infos = new Dictionary<string, MediaInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var seg in spec.Segments)
                {
                    if (infos.ContainsKey(seg.Path)) continue;
                    var info = await ProbeAsync(seg.Path, ct);
                    if (info == null || !info.HasVideo) return new JobResult($"{Path.GetFileName(seg.Path)} has no video ffmpeg can read.");
                    infos[seg.Path] = info;
                }
                foreach (var seg in spec.Segments)
                {
                    double length = infos[seg.Path].Duration;
                    seg.Start = Math.Clamp(seg.Start, 0, Math.Max(0, length - 0.05));
                    seg.End = Math.Clamp(seg.End, seg.Start + 0.05, Math.Max(seg.Start + 0.05, length));
                }
                double total = spec.Segments.Sum(s => s.End - s.Start);
                string folder = _folder;
                Directory.CreateDirectory(folder);
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss");

                if (spec.Fast)
                {
                    string? reason = FastBlocked(spec, infos);
                    if (reason != null) return new JobResult(reason);
                    string ext = HasExt(spec.Segments[0].Path, new[] { ".mp4", ".mov", ".m4v" }) ? ".mp4" : ".mkv";
                    string fastOut = ReplayBuffer.UniquePath(folder, $"{first} - {what} {stamp}", ext);
                    SetStage(job, "Copying without re-encoding", 0);
                    string? fastError = await FastExportAsync(job, spec, fastOut, total, ct);
                    return fastError != null ? new JobResult(fastError) : new JobResult(null, fastOut);
                }

                string output = ReplayBuffer.UniquePath(folder, $"{first} - {what} {stamp}", ".mp4");
                SetStage(job, "Encoding", 0);
                string? error = await EncodeAsync(job, encoder => ExactArgs(spec, infos, encoder, output), total, 0, 1, ct);
                return error != null ? new JobResult(error) : new JobResult(null, output);
            }
        });
    }

    /// <summary>Why this export can't be a stream copy, or null when it can.</summary>
    internal static string? FastBlocked(ExportSpec spec, IReadOnlyDictionary<string, MediaInfo> infos)
    {
        if (spec.Preset != "original") return "Fast mode keeps the original picture size. Choose Exact for another size.";
        if (spec.Fps != 0) return "Fast mode keeps the original frame rate.";
        if (spec.Mute || spec.Normalize || spec.FadeIn > 0 || spec.FadeOut > 0 || Math.Abs(spec.Volume - 100) > 0.5) return "Fast mode can't change the sound. Choose Exact.";
        var first = infos[spec.Segments[0].Path];
        foreach (var info in infos.Values)
        {
            if (info.VideoCodec != first.VideoCodec || info.AudioCodec != first.AudioCodec || info.Width != first.Width || info.Height != first.Height || Math.Abs(info.Fps - first.Fps) > 0.01)
            {
                return "Fast mode can only join clips with the same size, frame rate and codecs. Choose Exact.";
            }
        }
        return null;
    }

    private async Task<string?> FastExportAsync(Job job, ExportSpec spec, string output, double total, CancellationToken ct)
    {
        try
        {
            if (spec.Segments.Count == 1)
            {
                var seg = spec.Segments[0];
                var (code, err) = await RunFfmpegAsync(job, CopyArgs(seg, output, faststart: true), total, 0, 1, ct);
                return code == 0 && File.Exists(output) ? null : Fail(output, err);
            }
            // Each piece is copied out, then the pieces are joined by the concat demuxer.
            var list = new StringBuilder();
            double done = 0;
            for (int i = 0; i < spec.Segments.Count; i++)
            {
                var seg = spec.Segments[i];
                string part = Path.Combine(job.Work, $"part{i:000}.mkv");
                double length = seg.End - seg.Start;
                var (code, err) = await RunFfmpegAsync(job, CopyArgs(seg, part, faststart: false), length, 0.9 * done / total, 0.9 * length / total, ct);
                if (code != 0 || !File.Exists(part)) return Fail(output, err);
                list.Append("file '").Append(part.Replace("\\", "/").Replace("'", "'\\''")).Append("'\n");
                done += length;
            }
            string listPath = Path.Combine(job.Work, "list.txt");
            await File.WriteAllTextAsync(listPath, list.ToString(), Utf8NoBom, ct);
            var join = new List<string> { "-f", "concat", "-safe", "0", "-i", listPath, "-map", "0", "-c", "copy" };
            if (output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) join.AddRange(new[] { "-movflags", "+faststart" });
            join.AddRange(new[] { "-y", output });
            var (joinCode, joinErr) = await RunFfmpegAsync(job, join, total, 0.9, 0.1, ct);
            return joinCode == 0 && File.Exists(output) ? null : Fail(output, joinErr);
        }
        catch (OperationCanceledException)
        {
            try { File.Delete(output); } catch { }
            throw;
        }

        static string Fail(string file, string err)
        {
            try { File.Delete(file); } catch { }
            return "ffmpeg failed: " + LastLine(err);
        }
    }

    private static List<string> CopyArgs(ExportSegment seg, string output, bool faststart)
    {
        // -ss before -i seeks to the keyframe at or before the start, so nothing has to be re-encoded.
        var args = new List<string>
        {
            "-ss", F(seg.Start), "-i", seg.Path, "-t", F(seg.End - seg.Start), "-map", "0:v:0", "-map", "0:a:0?",
            "-c", "copy", "-avoid_negative_ts", "make_zero"
        };
        if (faststart && output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) args.AddRange(new[] { "-movflags", "+faststart" });
        args.AddRange(new[] { "-y", output });
        return args;
    }

    /// <summary>The picture part of one segment's filter chain, ending in [v{i}].</summary>
    internal static string VideoChain(int i, MediaInfo source, int width, int height, ExportSpec spec, double fps)
    {
        string input = $"[{i}:v:0]";
        string tail = $"fps={F(fps)},setsar=1,format=yuv420p,setpts=PTS-STARTPTS[v{i}]";
        if (source.Width == width && source.Height == height) return input + tail;
        switch (spec.Mode)
        {
            case "blur":
            {
                int bw = Even(width / 4.0), bh = Even(height / 4.0);
                return $"{input}split[b{i}][f{i}];" +
                       $"[b{i}]scale={bw}:{bh}:force_original_aspect_ratio=increase,crop={bw}:{bh},boxblur=10:2,scale={width}:{height}[bb{i}];" +
                       $"[f{i}]scale={width}:{height}:force_original_aspect_ratio=decrease[ff{i}];" +
                       $"[bb{i}][ff{i}]overlay=(W-w)/2:(H-h)/2," + tail;
            }
            case "crop":
                return $"{input}scale={width}:{height}:force_original_aspect_ratio=increase," +
                       $"crop={width}:{height}:(iw-{width})*{F(spec.CropX)}:(ih-{height})*{F(spec.CropY)}," + tail;
            default:
                return $"{input}scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2," + tail;
        }
    }

    /// <summary>The frame size and rate an export produces.</summary>
    internal static (int Width, int Height, double Fps) Target(ExportSpec spec, MediaInfo first)
    {
        var (w, h) = spec.Preset switch
        {
            "1080p" => (1920, 1080),
            "shorts" => (1080, 1920),
            "square" => (1080, 1080),
            _ => (Even(first.Width), Even(first.Height))
        };
        double fps = spec.Fps > 0 ? spec.Fps : Math.Clamp(Math.Round(first.Fps, 3), 1, 120);
        return (w, h, fps);
    }

    /// <summary>The full ffmpeg argument list for a re-encoded export. The output file is the last argument.</summary>
    internal static List<string> ExactArgs(ExportSpec spec, IReadOnlyDictionary<string, MediaInfo> infos, string encoder, string output)
    {
        var segs = spec.Segments;
        var (width, height, fps) = Target(spec, infos[segs[0].Path]);
        // "Original" with clips of several sizes: the first clip's size, the others fitted into it.
        var shape = spec.Preset == "original" ? new ExportSpec { Mode = "fit" } : spec;
        bool audio = !spec.Mute && segs.Any(s => infos[s.Path].HasAudio);

        var args = new List<string>();
        foreach (var seg in segs) args.AddRange(new[] { "-ss", F(seg.Start), "-t", F(seg.End - seg.Start), "-i", seg.Path });
        // Silence for clips without sound, so every piece has an audio stream to join.
        var silent = new Dictionary<int, int>();
        if (audio)
        {
            for (int i = 0; i < segs.Count; i++)
            {
                if (infos[segs[i].Path].HasAudio) continue;
                silent[i] = segs.Count + silent.Count;
                args.AddRange(new[] { "-f", "lavfi", "-t", F(segs[i].End - segs[i].Start), "-i", "anullsrc=r=48000:cl=stereo" });
            }
        }

        var graph = new StringBuilder();
        var pads = new StringBuilder();
        for (int i = 0; i < segs.Count; i++)
        {
            graph.Append(VideoChain(i, infos[segs[i].Path], width, height, shape, fps)).Append(';');
            pads.Append($"[v{i}]");
            if (!audio) continue;
            string source = silent.TryGetValue(i, out int index) ? $"[{index}:a:0]" : $"[{i}:a:0]";
            graph.Append($"{source}aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=PTS-STARTPTS[a{i}];");
            pads.Append($"[a{i}]");
        }
        graph.Append(pads).Append($"concat=n={segs.Count}:v=1:a={(audio ? 1 : 0)}[vcat]{(audio ? "[acat]" : "")};");
        graph.Append("[vcat]").Append(Encoders.IsHardware(encoder) ? "format=nv12" : "null").Append("[v]");
        if (audio)
        {
            double total = segs.Sum(s => s.End - s.Start);
            var chain = new List<string>();
            if (Math.Abs(spec.Volume - 100) > 0.5) chain.Add("volume=" + F(spec.Volume / 100));
            // Loudness first, so the fades stay as set.
            if (spec.Normalize) chain.Add("loudnorm=I=-14:TP=-1.5:LRA=11,aresample=48000");
            if (spec.FadeIn > 0) chain.Add($"afade=t=in:st=0:d={F(Math.Min(spec.FadeIn, total))}");
            if (spec.FadeOut > 0)
            {
                double d = Math.Min(spec.FadeOut, total);
                chain.Add($"afade=t=out:st={F(total - d)}:d={F(d)}");
            }
            graph.Append(";[acat]").Append(chain.Count > 0 ? string.Join(",", chain) : "anull").Append("[a]");
        }

        args.AddRange(new[] { "-filter_complex", graph.ToString(), "-map", "[v]" });
        if (audio) args.AddRange(new[] { "-map", "[a]" });
        args.AddRange(Encoders.VideoArgs(encoder, spec.Quality));
        int gop = Math.Max(2, (int)Math.Round(fps * 2));
        args.AddRange(new[] { "-r", F(fps), "-g", gop.ToString(Inv) });
        if (audio) args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k", "-ar", "48000" });
        args.AddRange(new[] { "-movflags", "+faststart", "-y", output });
        return args;
    }
}
