using System.IO;
using System.Text;
using System.Text.Json;
using MultiKeyDashboard.Modules.Capture;

namespace MultiKeyDashboard.Modules.Creator;

// Auto captions: ffmpeg extracts 16 kHz mono audio, whisper.cpp transcribes it locally, the page edits the
// list, and this file writes .srt / .vtt next to the video or burns the captions into a copy.
public sealed partial class CreatorModule
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private void Transcribe(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        var model = WhisperTool.Model(ModuleContext.GetString(p, "model")) ?? WhisperTool.Model("base")!;
        string language = ModuleContext.GetString(p, "language").Trim().ToLowerInvariant();
        if (language.Length == 0 || language.Length > 12 || !language.All(c => c is >= 'a' and <= 'z')) language = "auto";
        bool translate = ModuleContext.GetBool(p, "translate");
        int maxLen = Math.Clamp(ModuleContext.GetInt(p, "maxLen"), 0, 200);

        if (!File.Exists(path) || !IsMedia(path)) { _ctx.Toast("Choose a video or audio file first.", "error"); return; }
        if (!_ff.Ready) { _ctx.Toast("ffmpeg is not installed yet.", "error"); return; }
        if (!_whisper.Ready) { _ctx.Toast("Install whisper.cpp first.", "error"); return; }
        if (!_whisper.ModelInstalled(model)) { _ctx.Toast($"Download the {model.Label} model first.", "error"); return; }
        if (JobsBusy("captions")) { _ctx.Toast("A transcription is already running or waiting.", "error"); return; }

        Enqueue(new Job
        {
            Kind = "captions",
            Label = "Captions: " + Path.GetFileName(path),
            Tag = path,
            Run = async (job, ct) =>
            {
                var info = await ProbeAsync(path, ct);
                if (info == null || !info.HasAudio) return new JobResult("This file has no audio track to transcribe.");
                SetStage(job, "Extracting audio", 0);
                string wav = Path.Combine(job.Work, "audio.wav");
                var (code, err) = await RunFfmpegAsync(job, new List<string>
                {
                    "-i", path, "-vn", "-map", "0:a:0", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-y", wav
                }, info.Duration, 0, 0.08, ct);
                if (code != 0 || !File.Exists(wav)) return new JobResult("The audio could not be read: " + LastLine(err));

                SetStage(job, $"Transcribing with the {model.Label} model", 0.08);
                var started = DateTime.UtcNow;
                string outBase = Path.Combine(job.Work, "result");
                string? error = await _whisper.TranscribeAsync(wav, model, language, translate, maxLen, outBase,
                    progress => { job.Progress = 0.08 + 0.92 * progress; PostJobs(force: false); }, ct);
                if (error != null) return new JobResult(error);
                double seconds = (DateTime.UtcNow - started).TotalSeconds;
                var (items, detected) = CreatorText.ParseWhisperJson(File.ReadAllText(outBase + ".json", Encoding.UTF8));
                _log.Write($"Transcribed {info.Duration:0.0} s of audio in {seconds:0.0} s ({model.Id}, {items.Count} captions, language {detected}).");
                return new JobResult(null, null, new
                {
                    path,
                    items,
                    language = detected,
                    translated = translate,
                    model = model.Id,
                    audioSeconds = info.Duration,
                    seconds = Math.Round(seconds, 2),
                    speed = seconds > 0 ? Math.Round(info.Duration / seconds, 1) : 0
                });
            }
        });
    }

    private static List<Caption> ReadCaptions(JsonElement p) =>
        p.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? CreatorText.Clean(items.Deserialize<List<Caption>>(Json))
            : new List<Caption>();

    /// <summary>Writes name.srt and/or name.vtt next to the video (UTF-8).</summary>
    private void SaveCaptions(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        var items = ReadCaptions(p);
        bool srt = ModuleContext.GetBool(p, "srt"), vtt = ModuleContext.GetBool(p, "vtt");
        if (!File.Exists(path) || !IsMedia(path)) { _ctx.Toast("The video is no longer there.", "error"); return; }
        if (items.Count == 0) { _ctx.Toast("There are no captions to save.", "error"); return; }
        if (!srt && !vtt) return;
        _ = Task.Run(() =>
        {
            try
            {
                var files = new List<string>();
                if (srt)
                {
                    string file = Path.ChangeExtension(path, ".srt");
                    File.WriteAllText(file, CreatorText.ToSrt(items), Utf8NoBom);
                    files.Add(file);
                }
                if (vtt)
                {
                    string file = Path.ChangeExtension(path, ".vtt");
                    File.WriteAllText(file, CreatorText.ToVtt(items), Utf8NoBom);
                    files.Add(file);
                }
                _ctx.Post("creator.captionsSaved", new { path, files, names = files.Select(Path.GetFileName) });
                _ctx.Toast("Saved " + string.Join(" and ", files.Select(Path.GetFileName)) + " next to the video.", "success");
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not save the captions: " + ex.Message, "error");
            }
        });
    }

    /// <summary>Burns the captions into a new copy of the video (libass through ffmpeg's subtitles filter).</summary>
    private void BurnIn(JsonElement p)
    {
        string path = ModuleContext.GetString(p, "path");
        var items = ReadCaptions(p);
        var style = (p.TryGetProperty("style", out var st) && st.ValueKind == JsonValueKind.Object ? st.Deserialize<CaptionStyle>(Json) : null) ?? new CaptionStyle();
        int quality = Math.Clamp(ModuleContext.GetInt(p, "quality", 2), 0, 3);
        if (!File.Exists(path) || !HasExt(path, VideoExt)) { _ctx.Toast("Burn-in needs a video file.", "error"); return; }
        if (items.Count == 0) { _ctx.Toast("There are no captions to burn in.", "error"); return; }
        if (!_ff.Ready) { _ctx.Toast("ffmpeg is not installed yet.", "error"); return; }

        Enqueue(new Job
        {
            Kind = "burn",
            Label = "Burn in: " + Path.GetFileName(path),
            Tag = path,
            Run = async (job, ct) =>
            {
                var info = await ProbeAsync(path, ct);
                if (info == null || !info.HasVideo) return new JobResult("This file has no video.");
                SetStage(job, "Burning in captions", 0);
                string ass = Path.Combine(job.Work, "captions.ass");
                await File.WriteAllTextAsync(ass, CreatorText.ToAss(items, style, info.Width, info.Height), Utf8NoBom, ct);
                string output = ReplayBuffer.UniquePath(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + " - captioned", ".mp4");
                string filter = "subtitles=filename=" + CreatorText.FilterPath(ass);
                string? error = await EncodeAsync(job, encoder =>
                {
                    var args = new List<string> { "-i", path, "-map", "0:v:0" };
                    if (info.HasAudio) args.AddRange(new[] { "-map", "0:a:0" });
                    args.AddRange(new[] { "-vf", filter + (Encoders.IsHardware(encoder) ? ",format=nv12" : "") });
                    args.AddRange(Encoders.VideoArgs(encoder, quality));
                    if (info.HasAudio) args.AddRange(info.AudioCodec == "aac" ? new[] { "-c:a", "copy" } : new[] { "-c:a", "aac", "-b:a", "192k" });
                    args.AddRange(new[] { "-movflags", "+faststart", "-y", output });
                    return args;
                }, info.Duration, 0, 1, ct);
                return error != null ? new JobResult(error) : new JobResult(null, output);
            }
        });
    }
}
