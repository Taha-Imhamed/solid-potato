using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace MultiKeyDashboard.Modules.Capture;

/// <summary>
/// Capture: instant replay, screen recorder, GIF maker, recordings library and a key overlay. Video comes from
/// ffmpeg (Desktop Duplication + hardware H.264), downloaded on first use; sound from NAudio (WASAPI loopback
/// and mic) through a named pipe. Page: wwwroot/modules/capture.js.
/// </summary>
public sealed class CaptureModule : IAppModule
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> ProtectedSettings = new(StringComparer.OrdinalIgnoreCase)
    {
        "folder", "workingEncoders", "zeroCopyEncoders", "encodersTestedWith", "replayArea"
    };

    private ModuleContext _ctx = null!;
    private CaptureSettings _s = new();
    private CaptureLog _log = null!;
    private FfmpegTool _ff = null!;
    private ReplayBuffer _replay = null!;
    private ScreenRecorder _recorder = null!;
    private GifMaker _gif = null!;
    private RecordingLibrary _library = null!;
    private KeyOverlayController _overlay = null!;
    private DispatcherTimer? _stats;
    private readonly CancellationTokenSource _cts = new();
    private bool _watching;
    private bool _detecting;
    private string _detectLog = "";
    private DateTime _lastStatePost;
    private bool _statePending;
    private string? _gifBrowsed;
    private string _gifError = "";
    private string _gifPreview = "";
    private long _gifPreviewSize;
    private long _gifEstimate = -1;
    private CancellationTokenSource? _estimateCts;
    private TimeSpan _appCpu;
    private DateTime _appCpuAt;
    private bool _disposed;

    public string Id => "capture";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _s = context.GetSettings<CaptureSettings>();
        _s.Clamp();
        _log = new CaptureLog(Path.Combine(context.DataDirectory, "capture", "capture.log"));
        _ff = new FfmpegTool(context.DataDirectory, _log);
        _ff.Changed += OnFfmpegChanged;
        _replay = new ReplayBuffer(_ff, _log, context.DataDirectory);
        _replay.Changed += PostStateSoon;
        _recorder = new ScreenRecorder(_ff, _log, context, context.DataDirectory);
        _recorder.Changed += () => { PostStateSoon(); UpdateStatsTimer(); };
        _recorder.Finished += OnRecordingFinished;
        _gif = new GifMaker(_ff);
        _gif.Changed += PostGif;
        _library = new RecordingLibrary(_ff, context.IconsDirectory, context.DataDirectory);
        _overlay = new KeyOverlayController(context);
        _overlay.Shown += text => { if (_watching) _ctx.Post("capture.key", new { text }); };

        context.RegisterAction("capture.replay", target =>
        {
            switch (target)
            {
                case "save": _ctx.OnUi(SaveReplay); return null;
                case "toggle": _ctx.OnUi(() => SetReplay(!_s.ReplayEnabled)); return null;
                default: return "Unknown replay action: " + target;
            }
        });
        context.RegisterAction("capture.record", target =>
        {
            if (target is not ("toggle" or "region" or "window")) return "Unknown record action: " + target;
            // Grab the foreground window now, before anything else can take focus.
            IntPtr fg = target == "window" ? CaptureNative.GetAncestor(CaptureNative.GetForegroundWindow(), 2 /* GA_ROOT */) : IntPtr.Zero;
            _ctx.OnUi(() =>
            {
                if (_recorder.Busy) { _recorder.Stop(); return; }
                StartRecording(target == "toggle" ? _s.RecMode : target, fg);
            });
            return null;
        });
        context.RegisterAction("capture.keyoverlay", target =>
        {
            if (target != "toggle") return "Unknown key overlay action: " + target;
            _ctx.OnUi(() => SetOverlay(!_overlay.On));
            return null;
        });

        _ = Task.Run(() =>
        {
            _ff.Initialize();
            if (_ff.Ready) EnsureEncoders();
            if (_s.ReplayEnabled && _ff.Ready)
            {
                Thread.Sleep(4000);
                _ctx.OnUi(() => { if (_s.ReplayEnabled && !_disposed) StartReplay(); });
            }
        });
    }

    public void OnPageReady()
    {
        PostState();
        PostGif();
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get": PostState(); PostGif(); break;
            case "watch":
                _watching = ModuleContext.GetBool(payload, "on");
                UpdateStatsTimer();
                if (_watching) { PostState(); SendDevices(); }
                break;
            case "installFfmpeg": _ff.StartInstall(); break;
            case "cancelInstall": _ff.CancelInstall(); break;
            case "reinstallFfmpeg":
                if (_replay.State != "off" || _recorder.Busy) { _ctx.Toast("Stop recording first.", "error"); break; }
                _ff.Uninstall();
                _s.WorkingEncoders.Clear();
                _s.ZeroCopyEncoders.Clear();
                _s.EncodersTestedWith = "";
                _ctx.SaveSettings(_s);
                _ff.StartInstall();
                break;
            case "detectEncoders": EnsureEncoders(force: true); break;
            case "settings": ApplySettings(payload); break;
            case "devices": SendDevices(); break;
            case "windows": _ctx.Post("capture.windows", CaptureTargets.Windows().Select(w => new { id = w.Handle.ToString(), title = w.Title, process = w.Process })); break;

            case "replay": SetReplay(ModuleContext.GetBool(payload, "on")); break;
            case "replaySave": SaveReplay(); break;
            case "replayArea": PickReplayArea(); break;
            case "replayAreaClear":
                _s.ReplayArea = null;
                _ctx.SaveSettings(_s);
                if (_s.ReplayEnabled) StartReplay();
                PostState();
                break;

            case "recordStart":
                if (_recorder.Busy) break;
                string mode = ModuleContext.GetString(payload, "mode");
                long.TryParse(ModuleContext.GetString(payload, "window"), out long hwnd);
                StartRecording(mode.Length > 0 ? mode : _s.RecMode, new IntPtr(hwnd));
                break;
            case "recordStop": _recorder.Stop(); break;
            case "recordPause": _recorder.TogglePause(); break;

            case "gifRecord": StartGifRecording(); break;
            case "gifConvert": payload = payload.Clone(); ConvertGif(payload); break;
            case "gifEstimate": payload = payload.Clone(); EstimateGif(payload); break;
            case "gifBrowse": BrowseGifSource(); break;
            case "gifSource": payload = payload.Clone(); ProbeGifSource(payload); break;

            case "library": RefreshLibrary(); break;
            case "play":
                if (FindItem(payload) is { } play && UserLauncher.Open(play.Path) is { } playError) _ctx.Toast(playError, "error");
                break;
            case "rename":
                if (FindItem(payload) is { } item)
                {
                    string? error = RecordingLibrary.Rename(item, ModuleContext.GetString(payload, "name"));
                    if (error != null) _ctx.Toast(error, "error"); else _ctx.Toast("Renamed.", "success");
                    RefreshLibrary();
                }
                break;
            case "delete":
                if (FindItem(payload) is { } del)
                {
                    string? error = RecordingLibrary.Recycle(del.Path);
                    if (error != null) _ctx.Toast("Could not delete: " + error, "error"); else _ctx.Toast("Moved to the Recycle Bin.", "success");
                    RefreshLibrary();
                }
                break;
            case "openFolder":
                try { Directory.CreateDirectory(_s.EffectiveFolder); } catch { }
                if (UserLauncher.Open(_s.EffectiveFolder) is { } folderError) _ctx.Toast(folderError, "error");
                break;
            case "chooseFolder": ChooseFolder(); break;
            case "resetFolder":
                _s.Folder = "";
                _ctx.SaveSettings(_s);
                PostState();
                RefreshLibrary();
                break;

            case "overlay": SetOverlay(ModuleContext.GetBool(payload, "on")); break;
            case "overlayDemo": OverlayDemo(); break;
            case "overlaySnapshot":
                // Test copies only: renders the overlay window (and nothing else) to a PNG for a self-check.
                if (ModuleHost.IsTestInstance)
                {
                    string path = Path.Combine(_ctx.DataDirectory, "overlay-snapshot.png");
                    _ctx.Post("capture.snapshot", new { ok = _overlay.Snapshot(path), path });
                }
                break;
            case "openLog":
                if (File.Exists(_log.Path)) UserLauncher.Open(_log.Path);
                break;
        }
    }

    // ================= ffmpeg + encoders =================

    private void OnFfmpegChanged()
    {
        PostStateSoon();
        if (_ff.Ready && (_s.WorkingEncoders.Count == 0 || _s.EncodersTestedWith != _ff.Build)) EnsureEncoders();
    }

    private void EnsureEncoders(bool force = false)
    {
        if (!_ff.Ready || _detecting) return;
        if (!force && _s.WorkingEncoders.Count > 0 && _s.EncodersTestedWith == _ff.Build) return;
        _detecting = true;
        PostStateSoon();
        _ = Task.Run(async () =>
        {
            try
            {
                var (working, zero, log) = await Encoders.DetectAsync(_ff, _cts.Token);
                _detectLog = log;
                _log.Write("Encoder test:\n" + log);
                _ctx.OnUi(() =>
                {
                    _s.WorkingEncoders = working;
                    _s.ZeroCopyEncoders = zero;
                    _s.EncodersTestedWith = _ff.Build;
                    _ctx.SaveSettings(_s);
                    if (force) _ctx.Toast($"Encoder test: {string.Join(", ", working.Select(Encoders.Label))}.", "success");
                });
            }
            catch (Exception ex)
            {
                _detectLog = ex.Message;
            }
            finally
            {
                _detecting = false;
                PostStateSoon();
            }
        });
    }

    /// <summary>The encoder to use: the user's choice if it works, else the best working one.</summary>
    private string PickEncoder()
    {
        var working = _s.WorkingEncoders;
        if (_s.Encoder != "auto" && working.Contains(_s.Encoder)) return _s.Encoder;
        return Encoders.All.FirstOrDefault(working.Contains) ?? "libx264";
    }

    // ================= Instant replay =================

    private void SetReplay(bool on)
    {
        if (on && !_ff.Ready)
        {
            _ctx.Toast("Download ffmpeg first (Capture tab).", "error");
            PostState();
            return;
        }
        _s.ReplayEnabled = on;
        _ctx.SaveSettings(_s);
        if (on) StartReplay(); else _replay.Stop();
        PostState();
    }

    private void StartReplay()
    {
        var settings = _s;
        _replay.Start(settings.ReplaySeconds, () =>
        {
            var displays = CaptureTargets.Displays();
            var display = CaptureTargets.Find(displays, settings.ReplayDisplay);
            if (display == null) return null;
            var area = CaptureArea.Full(display);
            if (settings.ReplayArea is { } a && string.Equals(a.Display, display.Device, StringComparison.OrdinalIgnoreCase))
            {
                area = CaptureArea.FromDesktopRect(display, display.X + a.X, display.Y + a.Y, display.X + a.X + a.Width, display.Y + a.Y + a.Height) ?? area;
            }
            string encoder = PickEncoder();
            return new CaptureJobSpec
            {
                Area = area, Fps = settings.ReplayFps, Quality = settings.ReplayQuality, Encoder = encoder,
                ZeroCopy = settings.ZeroCopyEncoders.Contains(encoder), SystemAudio = settings.ReplaySystemAudio,
                MicId = settings.ReplayMic ? MicArg() : null, Output = new()
            };
        });
    }

    private string MicArg() => string.IsNullOrEmpty(_s.MicId) ? "default" : _s.MicId;

    private void SaveReplay()
    {
        if (_replay.State != "running")
        {
            string msg = _s.ReplayEnabled ? "The replay buffer is still starting." : "Instant replay is off.";
            _ctx.Toast(msg, "error");
            if (!_ctx.IsWindowVisible) _ctx.Notify("Instant replay", msg);
            return;
        }
        string folder = _s.EffectiveFolder;
        _ = Task.Run(async () =>
        {
            try
            {
                string file = await _replay.SaveAsync(folder, _cts.Token);
                Saved(file, "replay");
            }
            catch (Exception ex)
            {
                _ctx.Toast(ex.Message, "error");
                if (!_ctx.IsWindowVisible) _ctx.Notify("Instant replay", ex.Message);
            }
        });
    }

    private void PickReplayArea()
    {
        RegionSelector.Show(CapturePalette.Create(CapturePalette.AppIsDark(_ctx)), "Drag the area to keep in the replay buffer · Esc to cancel", area =>
        {
            if (area == null) return;
            _s.ReplayArea = new SavedArea { Display = area.Display.Device, X = area.OffsetX, Y = area.OffsetY, Width = area.Width, Height = area.Height };
            _s.ReplayDisplay = area.Display.Device;
            _ctx.SaveSettings(_s);
            if (_s.ReplayEnabled) StartReplay();
            PostState();
        });
    }

    private void Saved(string file, string kind)
    {
        _ctx.Post("capture.saved", new { name = Path.GetFileName(file), kind, folder = Path.GetDirectoryName(file) });
        if (!_ctx.IsWindowVisible)
        {
            _ctx.Notify(kind switch { "replay" => "Replay saved", "gif" => "GIF saved", _ => "Recording saved" }, Path.GetFileName(file));
        }
        RefreshLibrary();
    }

    // ================= Screen recorder =================

    private CaptureJobSpec Template(CaptureArea area, int fps, int quality, bool audio, bool webcam)
    {
        string encoder = PickEncoder();
        return new CaptureJobSpec
        {
            Area = area, Fps = fps, Quality = quality, Encoder = encoder, ZeroCopy = _s.ZeroCopyEncoders.Contains(encoder),
            DrawMouse = _s.RecCursor, SystemAudio = audio && _s.RecSystemAudio, MicId = audio && _s.RecMic ? MicArg() : null,
            WebcamName = webcam && _s.Webcam && _s.WebcamName.Length > 0 ? _s.WebcamName : null,
            WebcamSize = _s.WebcamSize, WebcamPosition = _s.WebcamPosition, Output = new()
        };
    }

    private void StartRecording(string mode, IntPtr hwnd)
    {
        if (!_ff.Ready) { _ctx.Toast("Download ffmpeg first (Capture tab).", "error"); return; }
        if (_recorder.Busy) return;
        if (mode == "region")
        {
            RegionSelector.Show(CapturePalette.Create(CapturePalette.AppIsDark(_ctx)), "Drag to select the area to record · Esc to cancel", area =>
            {
                if (area != null) BeginVideo(area, "Region");
            });
            return;
        }
        CaptureArea? target;
        string label;
        if (mode == "window")
        {
            target = CaptureTargets.AreaForWindow(hwnd, out string? error);
            if (target == null) { _ctx.Toast(error ?? "Pick a window.", "error"); return; }
            label = CaptureNative.WindowTitle(hwnd);
        }
        else
        {
            var display = CaptureTargets.Find(CaptureTargets.Displays(), _s.RecDisplay);
            if (display == null) { _ctx.Toast("No display to record.", "error"); return; }
            target = CaptureArea.Full(display);
            label = display.Label;
        }
        BeginVideo(target, label);
    }

    private void BeginVideo(CaptureArea area, string label)
    {
        if (_s.Webcam && _s.WebcamName.Length > 0 && !_webcams.Contains(_s.WebcamName))
        {
            _ctx.Toast("The webcam is not connected; recording without it.", "info");
        }
        bool webcamOk = _webcams.Contains(_s.WebcamName);
        var request = new RecordRequest
        {
            Kind = "video", Template = Template(area, _s.RecFps, _s.RecQuality, audio: true, webcam: webcamOk),
            CountdownSeconds = _s.Countdown, Folder = _s.EffectiveFolder, Label = label
        };
        string? err = _recorder.Begin(request);
        if (err != null) _ctx.Toast(err, "error");
        PostState();
    }

    private void OnRecordingFinished(string? file, string? error)
    {
        if (error != null)
        {
            _ctx.Toast(error, "error");
            if (!_ctx.IsWindowVisible) _ctx.Notify("Recording", error);
        }
        if (file != null) Saved(file, "recording");
        PostStateSoon();
    }

    // ================= GIF maker =================

    private void StartGifRecording()
    {
        if (!_ff.Ready) { _ctx.Toast("Download ffmpeg first.", "error"); return; }
        if (_recorder.Busy || _gif.Busy) { _ctx.Toast("Finish the current recording first.", "error"); return; }
        int fps = _s.GifFps, width = _s.GifWidth, max = _s.GifMaxSeconds;
        string folder = _s.EffectiveFolder;
        RegionSelector.Show(CapturePalette.Create(CapturePalette.AppIsDark(_ctx)), $"Drag the area for your GIF (up to {max} s) · Esc to cancel", area =>
        {
            if (area == null) return;
            var request = new RecordRequest
            {
                Kind = "gif", Template = Template(area, 30, 3, audio: false, webcam: false), CountdownSeconds = 3, MaxSeconds = max, Label = "GIF",
                OnClip = async clip =>
                {
                    var (duration, _, _, _, _) = await _ff.ProbeAsync(clip, _cts.Token);
                    await MakeGif(clip, 0, duration > 0 ? duration : max, fps, width, folder);
                }
            };
            string? err = _recorder.Begin(request);
            if (err != null) _ctx.Toast(err, "error");
            PostState();
        });
    }

    private async Task MakeGif(string input, double start, double end, int fps, int width, string folder)
    {
        _gifError = "";
        try
        {
            Directory.CreateDirectory(folder);
            string output = ReplayBuffer.UniquePath(folder, $"GIF {DateTime.Now:yyyy-MM-dd HH-mm-ss}", ".gif");
            await _gif.ConvertAsync(input, start, end, fps, width, output, _cts.Token);
            _gifPreviewSize = new FileInfo(output).Length;
            _gifPreview = "";
            if (_gifPreviewSize < 40L * 1024 * 1024)
            {
                string dir = Path.Combine(_ctx.IconsDirectory, "capture");
                Directory.CreateDirectory(dir);
                foreach (var old in Directory.EnumerateFiles(dir, "preview-*.gif")) { try { File.Delete(old); } catch { } }
                string name = $"preview-{DateTime.UtcNow.Ticks}.gif";
                File.Copy(output, Path.Combine(dir, name), true);
                _gifPreview = "https://icons.local/capture/" + name;
            }
            _gifPreviewName = Path.GetFileName(output);
            Saved(output, "gif");
        }
        catch (Exception ex)
        {
            _gifError = ex.Message;
            _ctx.Toast(ex.Message, "error");
        }
        PostGif();
    }

    private string _gifPreviewName = "";
    private string _gifSourceName = "";
    private double _gifSourceDuration;

    /// <summary>The clip the page means: a library item by id, or the file picked with Browse ("browsed").</summary>
    private string? GifSourcePath(JsonElement payload)
    {
        string id = ModuleContext.GetString(payload, "id");
        if (id == "browsed") return _gifBrowsed;
        return _library.Find(id)?.Path;
    }

    private void ProbeGifSource(JsonElement payload)
    {
        string? path = GifSourcePath(payload);
        if (path == null || !File.Exists(path)) { _gifSourceDuration = 0; _gifSourceName = ""; PostGif(); return; }
        _ = Task.Run(async () =>
        {
            var (duration, w, h, _, _) = await _ff.ProbeAsync(path, _cts.Token);
            _gifSourceDuration = duration;
            _gifSourceName = Path.GetFileName(path);
            _gifSourceSize = w > 0 ? $"{w} × {h}" : "";
            PostGif();
        });
    }

    private string _gifSourceSize = "";

    private void BrowseGifSource()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a video for the GIF",
            Filter = "Videos|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.gif|All files|*.*",
            InitialDirectory = Directory.Exists(_s.EffectiveFolder) ? _s.EffectiveFolder : ""
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        _gifBrowsed = dialog.FileName;
        _ctx.Post("capture.gifBrowsed", new { name = Path.GetFileName(dialog.FileName) });
        using var doc = JsonDocument.Parse("{\"id\":\"browsed\"}");
        ProbeGifSource(doc.RootElement.Clone());
    }

    private (string? Path, double Start, double End, int Fps, int Width) GifArgs(JsonElement p)
    {
        string? path = GifSourcePath(p);
        double start = Math.Max(0, ModuleContext.GetDouble(p, "start"));
        double end = ModuleContext.GetDouble(p, "end");
        if (_gifSourceDuration > 0) end = Math.Min(end <= 0 ? _gifSourceDuration : end, _gifSourceDuration);
        int fps = Math.Clamp(ModuleContext.GetInt(p, "fps", _s.GifFps), 5, 30);
        int width = ModuleContext.GetInt(p, "width", _s.GifWidth);
        width = width <= 0 ? 0 : Math.Clamp(width, 160, 1920);
        return (path, start, end, fps, width);
    }

    private void ConvertGif(JsonElement payload)
    {
        var (path, start, end, fps, width) = GifArgs(payload);
        if (path == null || !File.Exists(path)) { _ctx.Toast("Choose a clip first.", "error"); return; }
        if (end - start > 60) { _ctx.Toast("Keep GIFs to 60 seconds or less: trim the clip.", "error"); return; }
        if (_gif.Busy) return;
        string folder = _s.EffectiveFolder;
        _ = Task.Run(() => MakeGif(path, start, end, fps, width, folder));
    }

    private void EstimateGif(JsonElement payload)
    {
        var (path, start, end, fps, width) = GifArgs(payload);
        _estimateCts?.Cancel();
        if (path == null || !File.Exists(path) || end - start <= 0.1 || !_ff.Ready) return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _estimateCts = cts;
        _gifEstimate = -1;
        PostGif();
        _ = Task.Run(async () =>
        {
            try
            {
                long size = await _gif.EstimateAsync(path, start, end, fps, width, cts.Token);
                if (!cts.IsCancellationRequested) { _gifEstimate = size; PostGif(); }
            }
            catch { }
        });
    }

    private void PostGif()
    {
        _ctx.Post("capture.gif", new
        {
            busy = _gif.Busy, progress = _gif.Progress, stage = _gif.Stage, error = _gifError,
            preview = _gifPreview, previewName = _gifPreviewName, previewSize = _gifPreviewSize,
            estimate = _gifEstimate, sourceName = _gifSourceName, sourceDuration = _gifSourceDuration, sourceSize = _gifSourceSize
        });
    }

    // ================= Library =================

    private LibraryItem? FindItem(JsonElement payload) => _library.Find(ModuleContext.GetString(payload, "id"));

    private void RefreshLibrary()
    {
        string folder = _s.EffectiveFolder;
        _ = Task.Run(async () =>
        {
            _library.Scan(folder);
            PostLibrary();
            var last = DateTime.MinValue;
            await _library.FillAsync(() =>
            {
                if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(400)) { last = DateTime.UtcNow; PostLibrary(); }
            }, _cts.Token);
            PostLibrary();
        });
    }

    private void PostLibrary()
    {
        var items = _library.Items;
        _ctx.Post("capture.library", new
        {
            folder = _s.EffectiveFolder,
            items = items.Select(i => new
            {
                id = i.Id, name = i.Name, kind = i.Kind, size = i.Size, modified = i.Modified, duration = i.Duration,
                width = i.Width, height = i.Height, thumb = i.Thumb, probed = i.Probed
            }),
            totalSize = items.Sum(i => i.Size)
        });
    }

    private void ChooseFolder()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Folder for replays, recordings and GIFs",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_s.EffectiveFolder) ? _s.EffectiveFolder : ""
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        _s.Folder = dialog.SelectedPath;
        _ctx.SaveSettings(_s);
        PostState();
        RefreshLibrary();
    }

    // ================= Key overlay =================

    private void SetOverlay(bool on)
    {
        _overlayKeptOn = on;
        if (on)
        {
            string? error = _overlay.Enable(_s);
            if (error != null) _ctx.Toast(error, "error");
        }
        else
        {
            _overlay.Disable();
        }
        PostState();
    }

    private void OverlayDemo()
    {
        bool wasOn = _overlay.On;
        if (!wasOn && _overlay.Enable(_s) is { } error) { _ctx.Toast(error, "error"); return; }
        string[][] demo = { new[] { "Ctrl", "Shift", "S" }, new[] { "Alt", "Tab" }, new[] { "Left click" } };
        for (int i = 0; i < demo.Length; i++)
        {
            var parts = demo[i];
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250 + i * 450) };
            t.Tick += (_, _) => { t.Stop(); _overlay.Display(parts); };
            t.Start();
        }
        if (!wasOn)
        {
            var off = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
            off.Tick += (_, _) => { off.Stop(); if (!_overlayKeptOn) _overlay.Disable(); PostState(); };
            _overlayKeptOn = false;
            off.Start();
        }
        PostState();
    }

    private bool _overlayKeptOn = true;

    // ================= Settings =================

    private void ApplySettings(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        var old = _s;
        var node = JsonSerializer.SerializeToNode(_s, Json)!.AsObject();
        foreach (var p in payload.EnumerateObject())
        {
            string name = char.ToLowerInvariant(p.Name[0]) + p.Name[1..];
            if (ProtectedSettings.Contains(name) || !node.ContainsKey(name)) continue;
            node[name] = JsonNode.Parse(p.Value.GetRawText());
        }
        CaptureSettings next;
        try
        {
            next = node.Deserialize<CaptureSettings>(Json) ?? old;
        }
        catch
        {
            _ctx.Toast("That setting could not be applied.", "error");
            return;
        }
        next.Clamp();
        if (next.Encoder != "auto" && !Encoders.All.Contains(next.Encoder)) next.Encoder = "auto";
        _s = next;
        _ctx.SaveSettings(_s);

        bool replayChanged = old.ReplaySeconds != next.ReplaySeconds || old.ReplayDisplay != next.ReplayDisplay || old.ReplayFps != next.ReplayFps ||
                             old.ReplayQuality != next.ReplayQuality || old.ReplaySystemAudio != next.ReplaySystemAudio || old.ReplayMic != next.ReplayMic ||
                             old.Encoder != next.Encoder || (old.MicId != next.MicId && next.ReplayMic);
        if (old.ReplayDisplay != next.ReplayDisplay && next.ReplayArea != null && next.ReplayArea.Display != next.ReplayDisplay) _s.ReplayArea = null;
        if (replayChanged && _s.ReplayEnabled) StartReplay();
        if (_overlay.On && (old.OverlayPosition != next.OverlayPosition || old.OverlayDisplay != next.OverlayDisplay || old.OverlayScale != next.OverlayScale ||
                            old.OverlayHideTyping != next.OverlayHideTyping || old.OverlayMouse != next.OverlayMouse))
        {
            _overlay.Enable(_s);
        }
        PostState();
    }

    // ================= Devices =================

    private List<string> _webcams = new();
    private bool _webcamsListed;

    private void SendDevices()
    {
        _ = Task.Run(async () =>
        {
            var mics = new List<object>();
            try
            {
                using var e = new MMDeviceEnumerator();
                foreach (var d in e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    using (d) mics.Add(new { id = d.ID, name = d.FriendlyName });
                }
            }
            catch { }
            if (_ff.Ready)
            {
                var (_, _, err) = await _ff.RunAsync(new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }, TimeSpan.FromSeconds(15), _cts.Token);
                _webcams = Regex.Matches(err, "\"([^\"]+)\"\\s*\\(video\\)").Select(m => m.Groups[1].Value).Distinct().ToList();
                _webcamsListed = true;
            }
            _ctx.Post("capture.devices", new { mics, webcams = _webcams, webcamsListed = _webcamsListed });
        });
    }

    // ================= State =================

    private void PostStateSoon()
    {
        // Coalesce bursts (download progress, replay restarts) to ~4 posts a second.
        if (_statePending) return;
        var wait = TimeSpan.FromMilliseconds(250) - (DateTime.UtcNow - _lastStatePost);
        if (wait <= TimeSpan.Zero) { PostState(); return; }
        _statePending = true;
        Task.Delay(wait).ContinueWith(_ => { _statePending = false; PostState(); }, TaskScheduler.Default);
    }

    private void PostState()
    {
        if (_disposed) return;
        _lastStatePost = DateTime.UtcNow;
        var displays = CaptureTargets.Displays();
        string encoder = _ff.Ready ? PickEncoder() : "";
        var a = _s.ReplayArea;
        _ctx.Post("capture.state", new
        {
            elevated = _ctx.IsElevated,
            ffmpeg = new
            {
                state = _ff.State, progress = _ff.Progress, downloaded = _ff.DownloadedBytes, total = _ff.TotalBytes,
                error = _ff.Error, build = _ff.Build, sha256 = _ff.Sha256
            },
            encoders = new
            {
                detecting = _detecting, working = _s.WorkingEncoders, zeroCopy = _s.ZeroCopyEncoders, chosen = encoder,
                label = encoder.Length > 0 ? Encoders.Label(encoder) : "", hardware = encoder.Length > 0 && Encoders.IsHardware(encoder),
                log = _detectLog
            },
            displays = displays.Select(d => new { id = d.Device, label = d.Label, width = d.Width, height = d.Height, primary = d.Primary }),
            settings = _s,
            folder = _s.EffectiveFolder,
            defaultFolder = CaptureSettings.DefaultFolder,
            replay = new
            {
                state = _replay.State, error = _replay.Error, seconds = _replay.Seconds, buffered = _replay.BufferedSeconds,
                saving = _replay.Saving, encoder = _replay.Encoder.Length > 0 ? Encoders.Label(_replay.Encoder) : "", gpu = _replay.GpuPath,
                area = _replay.Area, audioWarning = _replay.AudioWarning,
                customArea = a == null ? null : $"{a.Width} × {a.Height} at {a.X}, {a.Y}"
            },
            recorder = new
            {
                state = _recorder.State, kind = _recorder.Kind, label = _recorder.Label, elapsed = _recorder.Elapsed.TotalSeconds,
                encoder = _recorder.Encoder.Length > 0 ? Encoders.Label(_recorder.Encoder) : "", excluded = _recorder.ExcludedFromCapture,
                audioWarning = _recorder.AudioWarning
            },
            overlay = new { on = _overlay.On },
            webcams = _webcams
        });
    }

    private void UpdateStatsTimer()
    {
        bool need = _watching || _recorder.Busy;
        if (need && _stats == null)
        {
            _stats = new DispatcherTimer(DispatcherPriority.Background, _ctx.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _stats.Tick += (_, _) => PostStats();
            _stats.Start();
            SampleAppCpu();
        }
        else if (!need && _stats != null)
        {
            _stats.Stop();
            _stats = null;
        }
    }

    private double SampleAppCpu()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            var cpu = p.TotalProcessorTime;
            var now = DateTime.UtcNow;
            double wall = (now - _appCpuAt).TotalSeconds;
            double result = _appCpuAt == default || wall <= 0 ? 0 : 100 * (cpu - _appCpu).TotalSeconds / wall / Environment.ProcessorCount;
            _appCpu = cpu;
            _appCpuAt = now;
            return Math.Max(0, result);
        }
        catch
        {
            return 0;
        }
    }

    private void PostStats()
    {
        if (_recorder.Busy && !_watching)
        {
            // Only the recorder timer matters while the page is hidden.
            return;
        }
        var (rs, rm) = _replay.TakePeaks();
        var (cs, cm) = _recorder.TakePeaks();
        _ctx.Post("capture.stats", new
        {
            replay = new
            {
                state = _replay.State, buffered = _replay.BufferedSeconds, seconds = _replay.Seconds, disk = _replay.DiskBytes,
                ffmpegCpu = _replay.SampleCpu(), system = rs, mic = rm
            },
            recorder = new { state = _recorder.State, elapsed = _recorder.Elapsed.TotalSeconds, ffmpegCpu = _recorder.SampleCpu(), system = cs, mic = cm },
            appCpu = SampleAppCpu()
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        _stats?.Stop();
        try { _overlay?.Dispose(); } catch { }
        try { _recorder?.Dispose(); } catch { }
        try { _replay?.Dispose(); } catch { }
        try { _ff?.Dispose(); } catch { }
    }
}
