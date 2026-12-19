using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using MultiKeyDashboard.Modules.AudioPlus;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// The camera half of Studio: source (webcam, or a video / picture file for testing), the blur / removal
/// engine, the loopback feed server, and the output route. Route "obs": OBS shows our feed page in a browser
/// source and its Virtual Camera makes it a webcam other apps can pick. Route "window": a "MultiKey Camera"
/// window to share or capture, used when OBS isn't reachable. The camera only runs while the user previews
/// it or the virtual camera is on.
/// </summary>
public sealed partial class StudioModule
{
    private static readonly string[] BackgroundCycle = { "blur", "image", "none" };

    private readonly CameraServer _server = new();
    private readonly ObsLink _obs = new();
    private CameraEngine? _engine;
    private IFrameSource? _source;
    private string? _sourceError;
    private CameraWindow? _camWindow;
    private DispatcherTimer? _camTimer;
    private List<CameraFrameSource.CameraInfo> _cameras = new();
    private bool _camerasKnown;
    private bool _watching;
    private bool _previewOn;
    private bool _vcam;
    private bool _vcamBusy;
    private string _route = "none";
    private string? _restoreScene;
    private string? _camError;
    private string _modelState = "missing"; // missing, downloading, loading, ready, error
    private double _modelProgress;
    private string? _modelError;
    private bool _obsRunning;
    private bool _obsInstalled;
    private int _tick;
    private TimeSpan _lastCpu;
    private long _lastCpuAt;
    private double _cpu;

    private void StartCamera()
    {
        _modelState = SegmentationModel.Verify(SegmentationModel.PathIn(_ctx.DataDirectory)) ? "ready" : "missing";
        _obs.Changed += () => _ctx.OnUi(() =>
        {
            if (_disposed) return;
            if (_obs.State == "connected" && !_s.Camera.ObsKnown)
            {
                _s.Camera.ObsKnown = true;
                Save();
            }
            PostCamera();
        });
        _server.ClientsChanged += () => _ctx.OnUi(PostCamera);

        _ctx.RegisterAction("studio.camera", target =>
        {
            string cmd = (target ?? "").Trim().ToLowerInvariant();
            if (cmd is not ("toggle" or "start" or "stop")) return "Unknown camera action: " + target;
            _ctx.OnUi(() =>
            {
                bool on = cmd == "toggle" ? !_vcam : cmd == "start";
                if (on) StartVirtualCamera();
                else StopVirtualCamera();
            });
            return null;
        });
        _ctx.RegisterAction("studio.background", target =>
        {
            string cmd = (target ?? "").Trim().ToLowerInvariant();
            if (cmd != "cycle" && !CameraSettings.Effects.Contains(cmd)) return "Unknown background: " + target;
            _ctx.OnUi(() =>
            {
                if (cmd == "cycle")
                {
                    int i = Array.IndexOf(BackgroundCycle, _s.Camera.Effect);
                    cmd = BackgroundCycle[(i + 1) % BackgroundCycle.Length];
                    if (cmd == "image" && string.IsNullOrEmpty(_s.Camera.ImagePath)) cmd = "none";
                }
                _s.Camera.Effect = cmd;
                ApplyCameraSettings();
            });
            return null;
        });
    }

    private void DisposeCamera()
    {
        _camTimer?.Stop();
        _camTimer = null;
        try { _camWindow?.Close(); } catch { }
        _camWindow = null;
        // Leave OBS as the user has it, but give the camera back and stop serving.
        _engine?.Dispose();
        _engine = null;
        _source?.Dispose();
        _source = null;
        _server.Dispose();
        _obs.Dispose();
        _vcam = false;
        _previewOn = false;
    }

    private void HandleCamera(string type, JsonElement p)
    {
        switch (type)
        {
            case "set":
            {
                string before = _s.Camera.Source + "|" + _s.Camera.CameraId + "|" + _s.Camera.FilePath;
                _s.Camera = Merge(_s.Camera, p, "obsPasswordProtected", "obsKnown", "feedToken", "feedPort", "filePath", "imagePath", "obsHost", "obsPort");
                _s.Camera.Sanitize();
                ApplyCameraSettings();
                if (before != _s.Camera.Source + "|" + _s.Camera.CameraId + "|" + _s.Camera.FilePath) RebuildSource();
                break;
            }
            case "pickFile":
                PickFile();
                break;
            case "pickImage":
                PickImage();
                break;
            case "refresh":
                _camerasKnown = false;
                RefreshCameras();
                break;
            case "preview":
                SetPreview(ModuleContext.GetBool(p, "on"));
                break;
            case "start":
                StartVirtualCamera();
                break;
            case "stop":
                StopVirtualCamera();
                break;
            case "model":
                EnsureModel(download: true);
                break;
            case "obs":
                SetObs(p);
                break;
            case "obsFill":
                FillFromObs();
                break;
            case "setup":
                PostSetup();
                break;
            case "open":
                if (ModuleContext.GetString(p, "target") == "obs") UserLauncher.Open("https://obsproject.com/download");
                break;
        }
    }

    // ----- Status -----

    private object CameraStatus()
    {
        var e = _engine;
        bool running = e is { Running: true };
        var c = _s.Camera;
        return new
        {
            running,
            preview = _previewOn,
            vcam = _vcam,
            busy = _vcamBusy,
            route = _vcam ? _route : "none",
            // What Start would use right now.
            nextRoute = _obs.Client != null ? "obs" : "window",
            hasFrames = e?.HasFrames ?? false,
            person = e?.PersonFound ?? false,
            error = _camError ?? _sourceError ?? _source?.Error ?? (c.Effect == "image" ? e?.BackgroundError : null),
            fps = running ? Math.Round(e!.Fps, 1) : 0,
            frameMs = running ? Math.Round(e!.FrameMs, 1) : 0,
            inferMs = running ? Math.Round(e!.InferMs, 1) : 0,
            encodeMs = running ? Math.Round(e!.EncodeMs, 1) : 0,
            cpu = running ? Math.Round(_cpu, 1) : 0,
            sourceSize = running && e!.HasFrames ? $"{e.SourceWidth} x {e.SourceHeight}" : "",
            previewUrl = running && _server.Running ? _server.StreamUrl + "?preview=1" : "",
            feedUrl = _server.Running ? _server.PageUrl : "",
            feedClients = _server.FeedClients,
            cameras = _cameras.Select(x => new { id = x.Id, name = x.Name }),
            camerasKnown = _camerasKnown,
            fileName = string.IsNullOrEmpty(c.FilePath) ? "" : Path.GetFileName(c.FilePath),
            imageName = string.IsNullOrEmpty(c.ImagePath) ? "" : Path.GetFileName(c.ImagePath),
            model = new { state = _modelState, progress = _modelProgress, error = _modelError, name = SegmentationModel.Name, license = SegmentationModel.License, page = SegmentationModel.Page },
            obs = new
            {
                installed = _obsInstalled,
                running = _obsRunning,
                state = _obs.State,
                error = _obs.Error,
                version = _obs.ObsVersion,
                host = c.ObsHost,
                port = c.ObsPort,
                hasPassword = c.ObsPasswordProtected.Length > 0
            },
            settings = new
            {
                source = c.Source, cameraId = c.CameraId, effect = c.Effect, blurStrength = c.BlurStrength, color = c.Color,
                edgeSmooth = c.EdgeSmooth, temporal = c.Temporal, mirror = c.Mirror, autoFrame = c.AutoFrame, restoreScene = c.RestoreScene
            }
        };
    }

    private void PostCamera()
    {
        if (_disposed) return;
        _ctx.Post("studio.camera", CameraStatus());
    }

    private void Watch(bool on, string tab)
    {
        _watching = on && tab == "camera";
        if (_watching)
        {
            RefreshCameras();
            ProbeObs();
        }
        else if (!_vcam)
        {
            _obs.Disconnect();
            // The preview lives in the page: when the page is hidden nothing is watching it.
            if (_previewOn) SetPreview(false);
        }
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        bool want = !_disposed && (_watching || _engine is { Running: true });
        if (want && _camTimer == null)
        {
            _camTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _camTimer.Tick += (_, _) => Tick();
            _lastCpuAt = 0;
            _camTimer.Start();
        }
        else if (!want && _camTimer != null)
        {
            _camTimer.Stop();
            _camTimer = null;
        }
    }

    private void Tick()
    {
        // CPU of the whole app, as a share of all cores.
        try
        {
            using var me = Process.GetCurrentProcess();
            long now = Stopwatch.GetTimestamp();
            TimeSpan cpu = me.TotalProcessorTime;
            if (_lastCpuAt != 0)
            {
                double wall = Stopwatch.GetElapsedTime(_lastCpuAt, now).TotalMilliseconds;
                if (wall > 0) _cpu = Math.Clamp((cpu - _lastCpu).TotalMilliseconds / wall / Environment.ProcessorCount * 100, 0, 100);
            }
            _lastCpu = cpu;
            _lastCpuAt = now;
        }
        catch { }
        if (++_tick % 4 == 0 && (_watching || _vcam)) ProbeObs();
        if (_vcam && _route == "window" && _camWindow == null) StopVirtualCamera();
        PostCamera();
    }

    /// <summary>Looks for OBS off the UI thread and keeps the WebSocket link up while it runs.</summary>
    private void ProbeObs()
    {
        _ = Task.Run(() =>
        {
            bool running = ObsCamera.Running();
            bool installed = running || ObsCamera.Installed();
            _ctx.OnUi(() =>
            {
                if (_disposed) return;
                bool changed = running != _obsRunning || installed != _obsInstalled;
                _obsRunning = running;
                _obsInstalled = installed;
                if ((running || _s.Camera.ObsKnown) && !_obs.Wanted && (_watching || _vcam)) ConnectObs();
                if (changed) PostCamera();
            });
        });
    }

    private void ConnectObs()
    {
        var c = _s.Camera;
        _obs.Connect(c.ObsHost, c.ObsPort, StudioSecret.Unprotect(c.ObsPasswordProtected));
    }

    private void SetObs(JsonElement p)
    {
        var c = _s.Camera;
        string host = ModuleContext.GetString(p, "host");
        if (host.Length > 0) c.ObsHost = host;
        int port = ModuleContext.GetInt(p, "port", c.ObsPort);
        c.ObsPort = port;
        if (p.TryGetProperty("password", out var pw) && pw.ValueKind == JsonValueKind.String)
            c.ObsPasswordProtected = StudioSecret.Protect(pw.GetString() ?? "");
        c.Sanitize();
        Save();
        ConnectObs();
        PostCamera();
    }

    private void FillFromObs()
    {
        var cfg = ObsCamera.ReadConfig();
        if (!cfg.Found)
        {
            _ctx.Toast("OBS's WebSocket settings were not found. Open OBS > Tools > WebSocket Server Settings once.", "info");
            return;
        }
        var c = _s.Camera;
        c.ObsHost = "127.0.0.1";
        c.ObsPort = cfg.Port;
        c.ObsPasswordProtected = cfg.AuthRequired ? StudioSecret.Protect(cfg.Password) : "";
        Save();
        if (!cfg.Enabled) _ctx.Toast("OBS has its WebSocket server switched off. Turn it on in Tools > WebSocket Server Settings.", "info");
        else _ctx.Toast("Connection settings read from OBS.", "success");
        ConnectObs();
        PostCamera();
    }

    private void PostSetup()
    {
        string modelPath = SegmentationModel.PathIn(_ctx.DataDirectory);
        bool connected = _obs.Client != null;
        string source = _s.Camera.Source;
        string file = _s.Camera.FilePath;
        _ = Task.Run(async () =>
        {
            bool running = ObsCamera.Running();
            bool installed = running || ObsCamera.Installed();
            var cfg = ObsCamera.ReadConfig();
            var cameras = await CameraFrameSource.ListAsync().ConfigureAwait(false);
            bool model = SegmentationModel.Verify(modelPath);
            bool sourceOk = source == "file" ? File.Exists(file) : cameras.Count > 0;
            _ctx.Post("studio.setup", new
            {
                obsInstalled = installed,
                obsRunning = running,
                wsReachable = connected,
                wsFound = cfg.Found,
                wsEnabled = cfg.Enabled,
                wsPort = cfg.Port,
                modelReady = model,
                source,
                sourceOk,
                cameras = cameras.Count,
                vcam = _vcam,
                route = _route
            });
        });
    }

    // ----- Source -----

    private void RefreshCameras()
    {
        _ = Task.Run(async () =>
        {
            var list = await CameraFrameSource.ListAsync().ConfigureAwait(false);
            _ctx.OnUi(() =>
            {
                if (_disposed) return;
                _cameras = list;
                _camerasKnown = true;
                PostCamera();
            });
        });
    }

    private void PickFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a video or picture to test with",
            Filter = "Videos and pictures|*.mp4;*.mov;*.m4v;*.wmv;*.avi;*.mkv;*.webm;*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.tif;*.tiff|All files|*.*"
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        SetFile(dialog.FileName);
    }

    private void SetFile(string path)
    {
        _s.Camera.FilePath = path;
        _s.Camera.Source = "file";
        Save();
        RebuildSource();
        PostCamera();
    }

    private void PickImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a background picture",
            Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif;*.tif;*.tiff|All files|*.*"
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        _s.Camera.ImagePath = dialog.FileName;
        _s.Camera.Effect = "image";
        ApplyCameraSettings();
    }

    private void ApplyCameraSettings()
    {
        _s.Camera.Sanitize();
        Save();
        if (_engine != null) _engine.Options = CameraOptions.From(_s.Camera);
        if (_s.Camera.Effect != "none" || _s.Camera.AutoFrame) EnsureModel(download: _engine is { Running: true });
        PostCamera();
    }

    /// <summary>Opens the chosen source. The previous one (and its camera) is released first.</summary>
    private void RebuildSource()
    {
        if (_engine == null) return;
        var old = _source;
        _engine.Source = null;
        _source = null;
        old?.Dispose();
        _sourceError = null;
        if (!_engine.Running) return;

        var c = _s.Camera;
        if (c.Source == "file")
        {
            if (string.IsNullOrEmpty(c.FilePath)) _sourceError = "Choose a video or picture to test with.";
            else if (!File.Exists(c.FilePath)) _sourceError = "The test file is gone: " + Path.GetFileName(c.FilePath);
            else if (StudioImages.IsImage(c.FilePath)) _source = new ImageFrameSource(c.FilePath);
            else if (StudioImages.IsVideo(c.FilePath)) _source = new VideoFrameSource(c.FilePath);
            else _sourceError = "That file type isn't supported. Use a video (MP4) or a picture.";
        }
        else if (!_camerasKnown)
        {
            // The camera list isn't in yet (a macro key before the page ever opened): get it, then come back.
            var engine = _engine;
            _ = Task.Run(async () =>
            {
                var list = await CameraFrameSource.ListAsync().ConfigureAwait(false);
                _ctx.OnUi(() =>
                {
                    if (_disposed) return;
                    _cameras = list;
                    _camerasKnown = true;
                    if (ReferenceEquals(engine, _engine) && engine.Running && _source == null && _s.Camera.Source == "camera") RebuildSource();
                    PostCamera();
                });
            });
        }
        else
        {
            string id = _cameras.Any(x => x.Id == c.CameraId) ? c.CameraId : _cameras.FirstOrDefault()?.Id ?? "";
            if (id.Length == 0) _sourceError = "No camera is connected. Plug one in, or test with a video or picture file.";
            else _source = new CameraFrameSource(id);
        }
        _engine.Source = _source;
    }

    // ----- Model -----

    /// <summary>Loads the segmentation model, downloading it first when asked to and it is missing.</summary>
    private void EnsureModel(bool download)
    {
        if (_engine == null || _engine.Segmenter != null || _modelState is "downloading" or "loading") return;
        string path = SegmentationModel.PathIn(_ctx.DataDirectory);
        var engine = _engine;
        _modelError = null;
        _modelState = "loading";
        PostCamera();
        _ = Task.Run(async () =>
        {
            string state = "ready";
            string? error = null;
            Segmenter? segmenter = null;
            try
            {
                if (!SegmentationModel.Verify(path))
                {
                    if (!download)
                    {
                        _ctx.OnUi(() => { _modelState = "missing"; PostCamera(); });
                        return;
                    }
                    _ctx.OnUi(() => { _modelState = "downloading"; _modelProgress = 0; PostCamera(); });
                    double last = 0;
                    await SegmentationModel.DownloadAsync(path, f =>
                    {
                        if (f - last < 0.1 && f < 1) return;
                        last = f;
                        _ctx.OnUi(() => { _modelProgress = f; PostCamera(); });
                    }, CancellationToken.None).ConfigureAwait(false);
                    _ctx.OnUi(() => { _modelState = "loading"; PostCamera(); });
                }
                segmenter = Segmenter.Load(path);
            }
            catch (Exception ex)
            {
                state = "error";
                error = ex is System.Net.Http.HttpRequestException or TaskCanceledException
                    ? "The model could not be downloaded. Check the internet connection and try again."
                    : ex is DllNotFoundException or TypeInitializationException
                        ? "ONNX Runtime could not start on this PC: " + ex.Message
                        : ex.Message;
            }
            _ctx.OnUi(() =>
            {
                if (segmenter != null)
                {
                    if (_disposed || !ReferenceEquals(engine, _engine) || engine.Segmenter != null) segmenter.Dispose();
                    else engine.Segmenter = segmenter;
                }
                _modelState = state;
                _modelError = error;
                PostCamera();
            });
        });
    }

    // ----- Engine, preview and the virtual camera -----

    private bool EnsureEngine()
    {
        if (_engine is { Running: true }) return true;
        _camError = _server.Start(_s.Camera.FeedPort, _s.Camera.FeedToken);
        if (_camError != null) return false;
        if (_engine == null)
        {
            var engine = new CameraEngine(CameraOptions.From(_s.Camera));
            engine.JpegDemand = () => (_server.AnyMjpeg, _server.AnyWebSocket);
            engine.JpegReady = _server.Publish;
            engine.FrameReady = frame => _camWindow?.Push(frame);
            _engine = engine;
        }
        _engine.Options = CameraOptions.From(_s.Camera);
        _engine.Start();
        RebuildSource();
        EnsureModel(download: true);
        UpdateTimer();
        return true;
    }

    private void StopEngineIfIdle()
    {
        if (_previewOn || _vcam || _engine == null) return;
        _engine.Stop();
        _engine.Source = null;
        _source?.Dispose();
        _source = null;
        _sourceError = null;
        _server.Stop();
        UpdateTimer();
    }

    private void SetPreview(bool on)
    {
        _previewOn = on;
        if (on)
        {
            EnsureEngine();
        }
        else
        {
            StopEngineIfIdle();
        }
        PostCamera();
    }

    private void StartVirtualCamera()
    {
        if (_vcam || _vcamBusy || _disposed) return;
        _camError = null;
        if (!EnsureEngine())
        {
            _ctx.Toast(_camError ?? "The camera could not start.", "error");
            PostCamera();
            return;
        }
        _vcamBusy = true;
        _vcam = true;
        PostCamera();
        bool tryObs = _obs.Client != null || _s.Camera.ObsKnown;
        string url = _server.PageUrl + "?v=" + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _ = Task.Run(async () =>
        {
            string route = "window";
            string? restore = null, problem = null;
            try
            {
                if (tryObs || ObsCamera.Running())
                {
                    _ctx.OnUi(() => { if (!_obs.Wanted) ConnectObs(); });
                    // Up to four seconds for OBS to answer; a refused connection ends the wait at once.
                    ObsWebSocket? client = null;
                    for (int i = 0; i < 40 && client == null; i++)
                    {
                        await Task.Delay(100).ConfigureAwait(false);
                        client = _obs.Client;
                        if (client == null && i > 3 && _obs.State == "error") break;
                    }
                    if (client == null)
                    {
                        problem = ObsCamera.Running() ? _obs.Error ?? "OBS did not answer. Is its WebSocket server on?" : null;
                    }
                    else
                    {
                        try
                        {
                            var result = await ObsCamera.StartAsync(client, url).ConfigureAwait(false);
                            restore = result.PreviousScene;
                            route = "obs";
                        }
                        catch (Exception ex)
                        {
                            problem = ex.Message;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }
            _ctx.OnUi(() =>
            {
                _vcamBusy = false;
                if (_disposed || !_vcam) return;
                _route = route;
                _restoreScene = restore;
                if (route == "window")
                {
                    OpenCameraWindow();
                    _ctx.Toast(problem != null
                        ? "OBS route failed (" + problem + "). Showing the MultiKey Camera window instead."
                        : "OBS isn't running, so the picture is in the MultiKey Camera window. Share or capture that window.", problem != null ? "error" : "info");
                }
                else
                {
                    _ctx.Toast("Virtual camera on. Pick \"OBS Virtual Camera\" in your app.", "success");
                }
                PostCamera();
            });
        });
    }

    private void OpenCameraWindow()
    {
        if (_camWindow != null) return;
        var window = new CameraWindow();
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_camWindow, window)) return;
            _camWindow = null;
            if (_vcam && _route == "window") StopVirtualCamera();
        };
        _camWindow = window;
        window.Show();
    }

    private void StopVirtualCamera()
    {
        if (!_vcam || _vcamBusy) return;
        _vcam = false;
        string route = _route;
        _route = "none";
        var window = _camWindow;
        _camWindow = null;
        try { window?.Close(); } catch { }
        if (route == "obs" && _obs.Client is { } client)
        {
            string? restore = _s.Camera.RestoreScene ? _restoreScene : null;
            _ = Task.Run(async () =>
            {
                try
                {
                    await ObsCamera.StopAsync(client, restore).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _ctx.Toast("OBS: " + ex.Message, "error");
                }
                _ctx.OnUi(() => { if (!_watching && !_vcam) _obs.Disconnect(); });
            });
        }
        else if (!_watching)
        {
            _obs.Disconnect();
        }
        _restoreScene = null;
        StopEngineIfIdle();
        PostCamera();
    }
}
