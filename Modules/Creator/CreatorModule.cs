using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiKeyDashboard.Modules.Capture;
using MultiKeyDashboard.Modules.Streaming;

namespace MultiKeyDashboard.Modules.Creator;

/// <summary>Creator settings (config.json, "creator").</summary>
internal sealed class CreatorSettings
{
    /// <summary>Encoders that passed a test encode (used only when the Capture module has no list yet).</summary>
    public List<string> WorkingEncoders { get; set; } = new();
    public string EncodersTestedWith { get; set; } = "";
    /// <summary>Page-side choices (model, language, caption style, export options).</summary>
    public Dictionary<string, JsonElement> Prefs { get; set; } = new();
}

/// <summary>What ffprobe says about a file.</summary>
internal sealed class MediaInfo
{
    public string Path { get; init; } = "";
    public double Duration { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double Fps { get; init; }
    public string VideoCodec { get; init; } = "";
    public string AudioCodec { get; init; } = "";
    public long Size { get; init; }
    public bool HasVideo => VideoCodec.Length > 0 && Width > 0;
    public bool HasAudio => AudioCodec.Length > 0;
}

/// <summary>
/// Creator: local auto captions (whisper.cpp), a clip editor with Shorts export, a thumbnail maker and
/// recording markers. Reuses the Capture module's verified ffmpeg, encoder list and captures folder.
/// Page: wwwroot/modules/creator.js.
/// </summary>
public sealed partial class CreatorModule : IAppModule
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    internal static readonly string[] VideoExt = { ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".ts" };
    internal static readonly string[] AudioExt = { ".mp3", ".wav", ".m4a", ".flac", ".ogg", ".opus", ".aac" };
    internal static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif" };

    private ModuleContext _ctx = null!;
    private CreatorSettings _s = new();
    private CaptureLog _log = null!;
    private FfmpegTool _ff = null!;
    private WhisperTool _whisper = null!;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, MediaInfo> _probes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _opening = new();
    private readonly SemaphoreSlim _proxyGate = new(1, 1);
    private volatile bool _disposed;
    private string _dataDir = "";
    private string _workRoot = "";
    private string _proxyDir = "";

    // Shared settings read on the UI thread, used from any thread.
    private volatile string _folder = CaptureSettings.DefaultFolder;
    private volatile string _captureEncoder = "auto";
    private volatile List<string> _working = new();
    private volatile StreamingSettings? _streaming;

    public string Id => "creator";

    private static string F(double v) => CreatorText.F(v);

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _s = context.GetSettings<CreatorSettings>();
        _s.WorkingEncoders ??= new();
        _s.Prefs = (_s.Prefs ?? new()).ToDictionary(kv => kv.Key, kv => kv.Value.Clone());
        _dataDir = Path.Combine(context.DataDirectory, "creator");
        _workRoot = Path.Combine(_dataDir, "work");
        _proxyDir = Path.Combine(context.IconsDirectory, "creator", "proxy");
        _log = new CaptureLog(Path.Combine(_dataDir, "creator.log"));
        _ff = new FfmpegTool(context.DataDirectory, _log);
        _ff.Changed += PostStateSoon;
        _whisper = new WhisperTool(context.DataDirectory, _log);
        _whisper.Changed += PostStateSoon;
        RefreshShared();

        context.RegisterAction("creator.marker", target =>
        {
            string label = target ?? "";
            _ = Task.Run(() => MarkAsync(label, fromKey: true));
            return null;
        });
        context.RegisterAction("creator.captions", target => OpenCommand("captions", target));
        context.RegisterAction("creator.shorts", target => OpenCommand("shorts", target));

        _ = Task.Run(async () =>
        {
            try
            {
                // Work folders left by a crash.
                if (Directory.Exists(_workRoot)) Directory.Delete(_workRoot, true);
            }
            catch { }
            _ff.Initialize();
            _whisper.Initialize();
            LoadPending();
            if (_ff.Ready) await EnsureEncodersAsync();
        });
    }

    public void OnPageReady() => PostState();

    /// <summary>Capture's folder and encoder list, and Streaming's OBS settings (UI thread).</summary>
    private void RefreshShared()
    {
        try
        {
            if (_ctx.Config.Modules.TryGetValue("capture", out var element) && element.Deserialize<CaptureSettings>(Json) is { } capture)
            {
                _folder = capture.EffectiveFolder;
                _captureEncoder = capture.Encoder ?? "auto";
                if (capture.WorkingEncoders is { Count: > 0 } list) _working = list.Where(e => Encoders.All.Contains(e)).ToList();
                else if (_s.WorkingEncoders.Count > 0) _working = _s.WorkingEncoders.ToList();
            }
            else
            {
                _folder = CaptureSettings.DefaultFolder;
                if (_s.WorkingEncoders.Count > 0) _working = _s.WorkingEncoders.ToList();
            }
            _streaming = _ctx.Config.Modules.TryGetValue("streaming", out var st) ? st.Deserialize<StreamingSettings>(Json) : null;
        }
        catch
        {
            // Settings from another version: keep the last values.
        }
    }

    // ================= Encoders =================

    /// <summary>The encoder for exports: Capture's choice when it works here, else the first hardware one, else x264.</summary>
    private string PickEncoder()
    {
        var working = _working;
        string wanted = _captureEncoder;
        if (wanted != "auto" && working.Contains(wanted)) return wanted;
        return working.FirstOrDefault(Encoders.IsHardware) ?? "libx264";
    }

    /// <summary>
    /// When Capture has not tested the encoders yet, test them here with a one-frame encode of a black
    /// test pattern (never the screen) and remember the result.
    /// </summary>
    private async Task EnsureEncodersAsync()
    {
        try
        {
            if (_working.Count > 0 && (_s.WorkingEncoders.Count == 0 || _s.EncodersTestedWith == _ff.Build)) return;
            var working = new List<string>();
            foreach (string encoder in Encoders.All)
            {
                var (code, _, _) = await _ff.RunAsync(new[]
                {
                    "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=black:s=256x256:r=30",
                    "-frames:v", "1", "-c:v", encoder, "-f", "null", "-"
                }, TimeSpan.FromSeconds(20), _cts.Token);
                if (code == 0) working.Add(encoder);
            }
            _log.Write("Encoder test: " + string.Join(", ", working));
            _ctx.OnUi(() =>
            {
                if (_disposed) return;
                _s.WorkingEncoders = working;
                _s.EncodersTestedWith = _ff.Build;
                _ctx.SaveSettings(_s);
                RefreshShared();
                PostState();
            });
        }
        catch
        {
            // x264 is the fallback.
        }
    }

    // ================= State =================

    private int _statePending;

    private void PostStateSoon()
    {
        if (_disposed || Interlocked.Exchange(ref _statePending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(150);
            Interlocked.Exchange(ref _statePending, 0);
            if (!_disposed) PostState();
        });
    }

    private void PostState()
    {
        string encoder = PickEncoder();
        _ctx.Post("creator.state", new
        {
            ffmpeg = new { state = _ff.State, progress = _ff.Progress, error = _ff.Error, installing = _ff.Installing },
            whisper = new
            {
                state = _whisper.State,
                error = _whisper.Error,
                build = _whisper.Build,
                sha256 = _whisper.Sha256,
                downloading = _whisper.Downloading,
                progress = _whisper.Progress,
                downloaded = _whisper.DownloadedBytes,
                total = _whisper.TotalBytes,
                modelError = _whisper.ModelError,
                busy = _whisper.Busy,
                models = WhisperTool.Models.Select(m => new { id = m.Id, label = m.Label, bytes = m.Bytes, note = m.Note, installed = _whisper.ModelInstalled(m) })
            },
            encoder = new { id = encoder, label = Encoders.Label(encoder), hardware = Encoders.IsHardware(encoder) },
            folder = _folder,
            elevated = _ctx.IsElevated,
            prefs = _s.Prefs,
            session = SessionInfo()
        });
        PostJobs();
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        payload = payload.Clone();
        RefreshShared();
        switch (type)
        {
            case "get": PostState(); break;
            case "prefs": SavePrefs(payload); break;
            case "ffmpegInstall": InstallFfmpeg(); break;
            case "whisperInstall": _whisper.StartInstall(ModuleContext.GetString(payload, "model") is { Length: > 0 } m ? m : null); PostStateSoon(); break;
            case "whisperCancel": _whisper.Cancel(); break;
            case "whisperReinstall":
                if (JobsBusy("captions")) { _ctx.Toast("Wait for the transcription to finish first.", "error"); break; }
                _whisper.Uninstall();
                _whisper.StartInstall(null);
                break;
            case "modelDelete":
                if (WhisperTool.Model(ModuleContext.GetString(payload, "model")) is { } model && _whisper.DeleteModel(model) is { } deleteError) _ctx.Toast(deleteError, "error");
                PostState();
                break;

            case "library": PostLibrary(); break;
            case "pick": Pick(ModuleContext.GetString(payload, "purpose"), ModuleContext.GetString(payload, "kind")); break;
            case "open": Open(ModuleContext.GetString(payload, "path"), ModuleContext.GetString(payload, "purpose")); break;
            case "reveal": Reveal(ModuleContext.GetString(payload, "path")); break;
            case "play":
                if (ModuleContext.GetString(payload, "path") is { Length: > 0 } play && File.Exists(play) && IsMedia(play) && UserLauncher.Open(play) is { } playError) _ctx.Toast(playError, "error");
                break;
            case "jobCancel": CancelJob(ModuleContext.GetString(payload, "id")); break;

            case "transcribe": Transcribe(payload); break;
            case "captionsSave": SaveCaptions(payload); break;
            case "burn": BurnIn(payload); break;

            case "export": Export(payload); break;

            case "frame": GrabFrame(payload); break;
            case "image": ImportImage(payload); break;
            case "fonts": PostFonts(); break;
            case "thumbExport": ExportThumbnail(payload); break;
            case "projects": PostProjects(); break;
            case "projectSave": SaveProject(payload); break;
            case "projectLoad": LoadProject(ModuleContext.GetString(payload, "name")); break;
            case "projectDelete": DeleteProject(ModuleContext.GetString(payload, "name")); break;

            case "markers": PostMarkers(); break;
            case "markersSave": SaveMarkers(payload); break;
            case "markerAttach": AttachPending(ModuleContext.GetString(payload, "id"), ModuleContext.GetString(payload, "path")); break;
            case "pendingDelete": DeletePending(ModuleContext.GetString(payload, "id")); break;
            case "sessionStart": StartSession(ModuleContext.GetString(payload, "label")); break;
            case "sessionStop": StopSession(); break;
            case "mark":
            {
                string label = ModuleContext.GetString(payload, "label");
                _ = Task.Run(() => MarkAsync(label, fromKey: false));
                break;
            }
            case "markersExport": ExportMarkers(payload); break;
            case "markerCut": CutAroundMarker(payload); break;
        }
    }

    private void SavePrefs(JsonElement payload)
    {
        if (!payload.TryGetProperty("prefs", out var prefs) || prefs.ValueKind != JsonValueKind.Object) return;
        if (prefs.GetRawText().Length > 16 * 1024) return;
        _s.Prefs = prefs.EnumerateObject().Take(64).ToDictionary(p => p.Name, p => p.Value.Clone());
        _ctx.SaveSettings(_s);
    }

    /// <summary>
    /// ffmpeg belongs to the Capture module. When Capture is running, it does the download (so its own copy
    /// of the state stays right) and this module waits for the files; otherwise this module's tool does it.
    /// </summary>
    private void InstallFfmpeg()
    {
        if (_ff.Ready || _ff.Installing) return;
        if (!_ctx.Host.IsRunning("capture"))
        {
            _ff.StartInstall();
            return;
        }
        _ctx.Host.Route("capture.installFfmpeg", default);
        _ctx.Toast("ffmpeg is downloading in the Capture tab.", "info");
        _ctx.ShowDashboard("capture");
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 900 && !_disposed && !_ff.Ready; i++)
            {
                await Task.Delay(2000);
                _ff.Initialize();
            }
            if (_ff.Ready) await EnsureEncodersAsync();
        });
    }

    // ================= Files =================

    internal static bool HasExt(string path, string[] list) => list.Contains(Path.GetExtension(path).ToLowerInvariant());

    internal static bool IsMedia(string path) => HasExt(path, VideoExt) || HasExt(path, AudioExt);

    /// <summary>Videos (and audio files) in the captures folder, newest first.</summary>
    private List<FileInfo> FolderFiles(bool videoOnly)
    {
        try
        {
            string folder = _folder;
            if (!Directory.Exists(folder)) return new();
            return new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => HasExt(f.Name, VideoExt) || (!videoOnly && HasExt(f.Name, AudioExt)))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(300).ToList();
        }
        catch
        {
            return new();
        }
    }

    private void PostLibrary()
    {
        _ = Task.Run(() =>
        {
            var files = FolderFiles(videoOnly: false);
            _ctx.Post("creator.library", new
            {
                folder = _folder,
                items = files.Select(f => new
                {
                    path = f.FullName,
                    name = f.Name,
                    size = f.Length,
                    modified = f.LastWriteTime,
                    kind = HasExt(f.Name, AudioExt) ? "audio" : "video",
                    markers = File.Exists(SidecarPath(f.FullName)),
                    captions = File.Exists(Path.ChangeExtension(f.FullName, ".srt"))
                })
            });
        });
    }

    private void Pick(string purpose, string kind)
    {
        string filter = kind switch
        {
            "image" => "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif",
            "video" => "Videos|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v;*.ts",
            _ => "Video and audio|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.m4v;*.ts;*.mp3;*.wav;*.m4a;*.flac;*.ogg;*.opus;*.aac"
        };
        string folder = _folder;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = kind == "image" ? "Choose an image" : "Choose a file",
            Filter = filter + "|All files|*.*",
            InitialDirectory = kind != "image" && Directory.Exists(folder) ? folder : ""
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        _ctx.Post("creator.picked", new { purpose, kind, path = dialog.FileName, name = Path.GetFileName(dialog.FileName) });
    }

    private void Reveal(string path)
    {
        try
        {
            if (File.Exists(path)) UserLauncher.Start("explorer.exe", "/select,\"" + path + "\"");
            else if (Directory.Exists(path)) UserLauncher.Open(path);
            else if (Directory.Exists(_folder)) UserLauncher.Open(_folder);
        }
        catch (Exception ex)
        {
            _ctx.Toast(ex.Message, "error");
        }
    }

    /// <summary>The newest video in the captures folder, or the given path when it is a media file.</summary>
    private string? ResolveTarget(string? target)
    {
        target = (target ?? "").Trim();
        if (target.Length == 0 || target.Equals("last", StringComparison.OrdinalIgnoreCase))
        {
            return FolderFiles(videoOnly: true).FirstOrDefault()?.FullName;
        }
        return File.Exists(target) && IsMedia(target) ? target : null;
    }

    /// <summary>creator.captions / creator.shorts: opens the dashboard on the file. Keyboard thread.</summary>
    private string? OpenCommand(string command, string? target)
    {
        _ = Task.Run(() =>
        {
            string? path = ResolveTarget(target);
            if (path == null)
            {
                _ctx.Toast("No recording found in the captures folder.", "error");
                _ctx.Notify("Creator", "No recording found in the captures folder.");
                return;
            }
            _ctx.OnUi(() => _ctx.ShowDashboard("creator"));
            _ctx.Post("creator.command", new { command, path, name = Path.GetFileName(path), at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
        });
        return null;
    }

    // ================= Probe, proxy and thumbnail strip =================

    private static string CacheKey(FileInfo f) => $"{f.FullName.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}";

    private static string IdOf(string key) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

    private static double ParseRate(string rate)
    {
        string[] parts = rate.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, Inv, out double n) && double.TryParse(parts[1], NumberStyles.Float, Inv, out double d) && d > 0) return n / d;
        return double.TryParse(rate, NumberStyles.Float, Inv, out double v) ? v : 0;
    }

    /// <summary>Duration, size (after rotation), frame rate and codecs. Null when ffprobe can't read the file.</summary>
    internal async Task<MediaInfo?> ProbeAsync(string path, CancellationToken ct)
    {
        FileInfo file;
        try
        {
            file = new FileInfo(path);
            if (!file.Exists) return null;
        }
        catch
        {
            return null;
        }
        string key = CacheKey(file);
        if (_probes.TryGetValue(key, out var cached)) return cached;
        var (code, json, _) = await _ff.RunAsync(new[]
        {
            "-v", "error", "-show_entries",
            "format=duration:stream=codec_type,codec_name,width,height,avg_frame_rate,r_frame_rate,duration:stream_disposition=attached_pic:stream_side_data=rotation",
            "-of", "json", path
        }, TimeSpan.FromSeconds(30), ct, probe: true);
        if (code != 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            double duration = 0;
            if (doc.RootElement.TryGetProperty("format", out var format)) double.TryParse(ModuleContext.GetString(format, "duration"), NumberStyles.Float, Inv, out duration);
            int w = 0, h = 0;
            double fps = 0;
            string vc = "", ac = "";
            if (doc.RootElement.TryGetProperty("streams", out var streams))
            {
                foreach (var s in streams.EnumerateArray())
                {
                    string kind = ModuleContext.GetString(s, "codec_type");
                    string name = ModuleContext.GetString(s, "codec_name");
                    if (kind == "video" && vc.Length == 0)
                    {
                        if (s.TryGetProperty("disposition", out var disposition) && ModuleContext.GetInt(disposition, "attached_pic") == 1) continue;
                        vc = name;
                        w = ModuleContext.GetInt(s, "width");
                        h = ModuleContext.GetInt(s, "height");
                        fps = ParseRate(ModuleContext.GetString(s, "avg_frame_rate"));
                        if (fps <= 0 || fps > 240) fps = ParseRate(ModuleContext.GetString(s, "r_frame_rate"));
                        if (fps <= 0 || fps > 240) fps = 30;
                        if (s.TryGetProperty("side_data_list", out var side) && side.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in side.EnumerateArray())
                            {
                                // ffmpeg turns the picture while decoding, so the size it delivers is swapped.
                                if (Math.Abs(ModuleContext.GetInt(item, "rotation")) % 180 == 90) (w, h) = (h, w);
                            }
                        }
                        if (duration <= 0) double.TryParse(ModuleContext.GetString(s, "duration"), NumberStyles.Float, Inv, out duration);
                    }
                    else if (kind == "audio" && ac.Length == 0)
                    {
                        ac = name;
                    }
                }
            }
            if (vc.Length == 0 && ac.Length == 0) return null;
            var info = new MediaInfo { Path = file.FullName, Duration = Math.Max(0, duration), Width = w, Height = h, Fps = fps, VideoCodec = vc, AudioCodec = ac, Size = file.Length };
            if (_probes.Count > 200) _probes.Clear();
            _probes[key] = info;
            return info;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a file for one of the tools. The page can't read local files, so a small preview copy
    /// (360p H.264, a keyframe every half second for quick scrubbing) and a strip of thumbnails are made in
    /// IconsDirectory\creator\proxy and served from https://icons.local/. Edits and exports always use the original.
    /// </summary>
    private void Open(string path, string purpose)
    {
        if (purpose.Length == 0 || purpose.Length > 24) return;
        if (!_ff.Ready)
        {
            _ctx.Post("creator.media", new { purpose, path, error = "ffmpeg is not installed yet." });
            return;
        }
        CancellationTokenSource cts;
        lock (_opening)
        {
            if (_opening.Remove(purpose, out var old)) { try { old.Cancel(); } catch { } }
            cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            _opening[purpose] = cts;
        }
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            string name = Path.GetFileName(path);
            try
            {
                if (!File.Exists(path) || !IsMedia(path)) throw new InvalidOperationException("That is not a video or audio file.");
                var info = await ProbeAsync(path, ct) ?? throw new InvalidOperationException("ffmpeg can't read this file.");
                if (info.Duration <= 0) throw new InvalidOperationException("This file has no length ffmpeg can read.");
                string id = IdOf(CacheKey(new FileInfo(path)));
                string proxy = Path.Combine(_proxyDir, id + ".mp4");
                string strip = Path.Combine(_proxyDir, id + ".jpg");
                int stripCount = info.HasVideo ? 30 : 0;

                await _proxyGate.WaitAsync(ct);
                try
                {
                    Directory.CreateDirectory(_proxyDir);
                    if (!File.Exists(proxy))
                    {
                        _ctx.Post("creator.opening", new { purpose, path, name, progress = 0.0 });
                        string temp = proxy + ".part.mp4";
                        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1", "-i", path };
                        if (info.HasVideo)
                        {
                            args.AddRange(new[]
                            {
                                "-map", "0:v:0", "-vf", $"scale=-2:360,fps={F(Math.Min(30, info.Fps))}", "-c:v", "libx264", "-preset", "ultrafast",
                                "-crf", "30", "-pix_fmt", "yuv420p", "-g", "15"
                            });
                        }
                        else
                        {
                            args.Add("-vn");
                        }
                        if (info.HasAudio) args.AddRange(new[] { "-map", "0:a:0", "-c:a", "aac", "-b:a", "96k", "-ac", "2", "-ar", "48000" });
                        args.AddRange(new[] { "-movflags", "+faststart", "-y", temp });
                        var last = DateTime.MinValue;
                        var (code, _, err) = await _ff.RunAsync(args, TimeSpan.FromHours(2), ct, onStdout: line =>
                        {
                            if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) || !long.TryParse(line[12..], out long us)) return;
                            if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(300)) return;
                            last = DateTime.UtcNow;
                            _ctx.Post("creator.opening", new { purpose, path, name, progress = Math.Clamp(us / 1e6 / info.Duration, 0, 1) });
                        });
                        if (code != 0 || !File.Exists(temp))
                        {
                            try { File.Delete(temp); } catch { }
                            throw new InvalidOperationException("The preview could not be made: " + LastLine(err));
                        }
                        File.Move(temp, proxy, overwrite: true);
                    }
                    else
                    {
                        try { File.SetLastWriteTimeUtc(proxy, DateTime.UtcNow); } catch { }
                    }
                    if (info.HasVideo && !File.Exists(strip))
                    {
                        await _ff.RunAsync(new[]
                        {
                            "-hide_banner", "-loglevel", "error", "-skip_frame", "nokey", "-i", proxy,
                            "-vf", $"fps={F(stripCount / Math.Max(0.5, info.Duration))},scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2,tile={stripCount}x1",
                            "-frames:v", "1", "-q:v", "6", "-y", strip
                        }, TimeSpan.FromMinutes(5), ct);
                    }
                    TrimProxies(keep: id);
                }
                finally
                {
                    _proxyGate.Release();
                }

                List<Caption>? captions = null;
                if (purpose == "captions")
                {
                    string srt = Path.ChangeExtension(path, ".srt");
                    try { if (File.Exists(srt) && new FileInfo(srt).Length < 4 * 1024 * 1024) captions = CreatorText.ParseSrt(File.ReadAllText(srt)); } catch { }
                }
                _ctx.Post("creator.media", new
                {
                    purpose,
                    path,
                    name,
                    folder = Path.GetDirectoryName(path),
                    duration = info.Duration,
                    width = info.Width,
                    height = info.Height,
                    fps = Math.Round(info.Fps, 3),
                    videoCodec = info.VideoCodec,
                    audioCodec = info.AudioCodec,
                    hasVideo = info.HasVideo,
                    hasAudio = info.HasAudio,
                    size = info.Size,
                    proxy = $"https://icons.local/creator/proxy/{id}.mp4",
                    strip = File.Exists(strip) ? $"https://icons.local/creator/proxy/{id}.jpg" : "",
                    stripCount,
                    captions,
                    markers = ReadSidecar(path)
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _ctx.Post("creator.media", new { purpose, path, name, error = ex.Message });
            }
            finally
            {
                lock (_opening)
                {
                    if (_opening.TryGetValue(purpose, out var current) && current == cts) _opening.Remove(purpose);
                }
                cts.Dispose();
            }
        });
    }

    /// <summary>Keeps the 10 most recently used previews.</summary>
    private void TrimProxies(string keep)
    {
        try
        {
            var old = new DirectoryInfo(_proxyDir).EnumerateFiles("*.mp4")
                .Where(f => !f.Name.StartsWith(keep, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(9).ToList();
            foreach (var f in old)
            {
                try { f.Delete(); } catch { }
                try { File.Delete(Path.ChangeExtension(f.FullName, ".jpg")); } catch { }
            }
        }
        catch
        {
            // Cache only.
        }
    }

    internal static string LastLine(string s)
    {
        string line = s.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "unknown error";
        return line.Length > 220 ? line[..220] : line;
    }

    // ================= Jobs: one at a time, the rest wait =================

    private sealed record JobResult(string? Error, string? Output = null, object? Data = null);

    private sealed class Job
    {
        public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
        public string Kind { get; init; } = "";
        public string Label { get; init; } = "";
        /// <summary>Page-side tag echoed back in creator.jobDone.</summary>
        public string Tag { get; init; } = "";
        public required Func<Job, CancellationToken, Task<JobResult>> Run { get; init; }
        public CancellationTokenSource Cts { get; } = new();
        public volatile string Stage = "";
        public double Progress;
        public DateTime StartedUtc;
        /// <summary>When the current stage began, and at what progress, for the time-left estimate.</summary>
        public DateTime StageUtc;
        public double StageFrom;
        public string Work = "";
    }

    private readonly object _jobLock = new();
    private readonly List<Job> _queue = new();
    private Job? _current;
    private DateTime _lastJobPost;

    private bool JobsBusy(string kind)
    {
        lock (_jobLock) return _current?.Kind == kind || _queue.Any(j => j.Kind == kind);
    }

    private void Enqueue(Job job)
    {
        bool start;
        lock (_jobLock)
        {
            if (_queue.Count >= 20)
            {
                _ctx.Toast("The queue is full. Wait for a job to finish.", "error");
                return;
            }
            _queue.Add(job);
            start = _current == null;
            if (start) _current = job;
        }
        PostJobs();
        if (start) _ = Task.Run(PumpAsync);
    }

    private async Task PumpAsync()
    {
        for (;;)
        {
            Job job;
            lock (_jobLock)
            {
                if (_disposed || _queue.Count == 0)
                {
                    _current = null;
                    break;
                }
                job = _queue[0];
                _current = job;
            }
            job.StartedUtc = job.StageUtc = DateTime.UtcNow;
            job.Work = Path.Combine(_workRoot, "job-" + job.Id);
            PostJobs();
            JobResult result;
            bool cancelled = false;
            try
            {
                Directory.CreateDirectory(job.Work);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cts.Token, _cts.Token);
                result = await job.Run(job, linked.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                result = new JobResult("Cancelled.");
            }
            catch (Exception ex)
            {
                _log.Write($"Job {job.Kind} failed: {ex}");
                result = new JobResult(ex.Message);
            }
            try { Directory.Delete(job.Work, true); } catch { }
            if (cancelled && result.Output == null) { /* partial outputs are removed by the job */ }
            lock (_jobLock) _queue.Remove(job);
            long size = 0;
            try { if (result.Output != null && File.Exists(result.Output)) size = new FileInfo(result.Output).Length; } catch { }
            _ctx.Post("creator.jobDone", new
            {
                id = job.Id,
                kind = job.Kind,
                label = job.Label,
                tag = job.Tag,
                ok = result.Error == null,
                cancelled,
                error = result.Error,
                output = result.Output,
                name = result.Output == null ? null : Path.GetFileName(result.Output),
                size,
                seconds = Math.Round((DateTime.UtcNow - job.StartedUtc).TotalSeconds, 1),
                data = result.Data
            });
            if (result.Error == null && result.Output != null && !_ctx.IsWindowVisible) _ctx.Notify("Creator", Path.GetFileName(result.Output) + " is ready.");
            job.Cts.Dispose();
        }
        PostJobs(force: true);
    }

    private void CancelJob(string id)
    {
        lock (_jobLock)
        {
            var job = id.Length == 0 ? _current : _queue.FirstOrDefault(j => j.Id == id);
            if (job == null) return;
            if (job == _current) { try { job.Cts.Cancel(); } catch { } }
            else _queue.Remove(job);
        }
        PostJobs(force: true);
    }

    private void SetStage(Job job, string stage, double progress)
    {
        job.Stage = stage;
        job.Progress = progress;
        job.StageUtc = DateTime.UtcNow;
        job.StageFrom = progress;
        PostJobs(force: true);
    }

    private void SetProgress(Job job, double progress)
    {
        job.Progress = Math.Clamp(progress, 0, 1);
        PostJobs();
    }

    private void PostJobs(bool force = true)
    {
        if (_disposed) return;
        object? current;
        object[] queued;
        lock (_jobLock)
        {
            if (!force && DateTime.UtcNow - _lastJobPost < TimeSpan.FromMilliseconds(250)) return;
            _lastJobPost = DateTime.UtcNow;
            var job = _current;
            if (job == null || job.StartedUtc == default)
            {
                current = null;
            }
            else
            {
                double elapsed = (DateTime.UtcNow - job.StartedUtc).TotalSeconds;
                double stageElapsed = (DateTime.UtcNow - job.StageUtc).TotalSeconds;
                double done = job.Progress - job.StageFrom;
                // Time left, from the speed of the current stage.
                double eta = done > 0.02 && stageElapsed > 1.5 ? stageElapsed * (1 - job.Progress) / done : -1;
                current = new { id = job.Id, kind = job.Kind, label = job.Label, tag = job.Tag, stage = job.Stage, progress = job.Progress, elapsed, eta };
            }
            queued = _queue.Where(j => j != _current).Select(j => (object)new { id = j.Id, kind = j.Kind, label = j.Label, tag = j.Tag }).ToArray();
        }
        _ctx.Post("creator.jobs", new { current, queued });
    }

    /// <summary>Runs ffmpeg for a job, mapping its output time onto progress from..from+span.</summary>
    private async Task<(int Code, string Err)> RunFfmpegAsync(Job job, List<string> args, double totalSeconds, double from, double span, CancellationToken ct)
    {
        var all = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1" };
        all.AddRange(args);
        _log.Write("ffmpeg " + CaptureLog.Join(all));
        var last = DateTime.MinValue;
        var (code, _, err) = await _ff.RunAsync(all, TimeSpan.FromHours(12), ct, onStdout: line =>
        {
            if (totalSeconds <= 0 || !line.StartsWith("out_time_us=", StringComparison.Ordinal) || !long.TryParse(line[12..], out long us)) return;
            if (DateTime.UtcNow - last < TimeSpan.FromMilliseconds(200)) return;
            last = DateTime.UtcNow;
            job.Progress = from + span * Math.Clamp(us / 1e6 / totalSeconds, 0, 1);
            PostJobs(force: false);
        });
        if (code != 0) _log.Write($"ffmpeg exited with {code}: {LastLine(err)}");
        return (code, err);
    }

    /// <summary>
    /// Encodes with the hardware encoder and, if that fails, once more with x264. <paramref name="build"/>
    /// returns the full argument list for an encoder; the output file is its last argument.
    /// </summary>
    private async Task<string?> EncodeAsync(Job job, Func<string, List<string>> build, double totalSeconds, double from, double span, CancellationToken ct)
    {
        string encoder = PickEncoder();
        for (;;)
        {
            var args = build(encoder);
            string output = args[^1];
            int code;
            string err;
            try
            {
                (code, err) = await RunFfmpegAsync(job, args, totalSeconds, from, span, ct);
            }
            catch (OperationCanceledException)
            {
                try { File.Delete(output); } catch { }
                throw;
            }
            bool ok = false;
            try { ok = code == 0 && new FileInfo(output).Length > 0; } catch { }
            if (ok) return null;
            try { File.Delete(output); } catch { }
            if (encoder == "libx264") return "ffmpeg failed: " + LastLine(err);
            _log.Write($"{encoder} failed; trying x264.");
            encoder = "libx264";
            SetStage(job, job.Stage + " (CPU encoder)", from);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        lock (_jobLock)
        {
            foreach (var job in _queue) { try { job.Cts.Cancel(); } catch { } }
        }
        lock (_opening)
        {
            foreach (var cts in _opening.Values) { try { cts.Cancel(); } catch { } }
        }
        DisposeMarkers();
        _whisper.Dispose();
        _ff.Dispose();
    }
}
