using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>Where the camera engine gets its pictures from: BGRA frames, newest only.</summary>
internal interface IFrameSource : IDisposable
{
    /// <summary>
    /// Copies the newest frame into <paramref name="buffer"/> (grown as needed). Returns false until the
    /// first frame exists. <paramref name="sequence"/> changes when the picture changed.
    /// </summary>
    bool TryRead(ref byte[] buffer, ref long sequence, out int width, out int height);

    /// <summary>Why no frames come, for the user; null while fine.</summary>
    string? Error { get; }
}

/// <summary>The newest frame of a source, shared between its producer and the engine.</summary>
internal sealed class FrameBox
{
    private readonly object _lock = new();
    private byte[] _data = Array.Empty<byte>();
    private int _width, _height;
    private long _sequence;

    /// <summary>Lets the producer write a frame in place. The writer must fill width * height * 4 bytes.</summary>
    public void Write(int width, int height, Action<byte[]> fill)
    {
        lock (_lock)
        {
            int size = width * height * 4;
            if (_data.Length != size) _data = new byte[size];
            fill(_data);
            _width = width;
            _height = height;
            _sequence++;
        }
    }

    public bool TryRead(ref byte[] buffer, ref long sequence, out int width, out int height)
    {
        lock (_lock)
        {
            width = _width;
            height = _height;
            if (_sequence == 0) return false;
            if (sequence == _sequence && buffer.Length == _data.Length) return true;
            if (buffer.Length != _data.Length) buffer = new byte[_data.Length];
            Buffer.BlockCopy(_data, 0, buffer, 0, _data.Length);
            sequence = _sequence;
            return true;
        }
    }
}

internal static class StudioImages
{
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif", ".tif", ".tiff" };
    public static readonly string[] VideoExtensions = { ".mp4", ".mov", ".m4v", ".wmv", ".avi", ".mkv", ".webm" };
    private const long MaxImageBytes = 64L * 1024 * 1024;

    public static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Decodes an image to BGRA, scaled down so that it is at most <paramref name="maxWidth"/> wide.</summary>
    public static byte[] Load(string path, int maxWidth, out int width, out int height)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("The file is gone: " + Path.GetFileName(path));
        if (info.Length > MaxImageBytes) throw new InvalidOperationException("That image is too large (64 MB at most).");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        if (frame.PixelWidth > 16384 || frame.PixelHeight > 16384) throw new InvalidOperationException("That image is too large.");
        if (frame.PixelWidth > maxWidth)
        {
            double k = maxWidth / (double)frame.PixelWidth;
            frame = new TransformedBitmap(frame, new ScaleTransform(k, k));
        }
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
        width = bgra.PixelWidth;
        height = bgra.PixelHeight;
        if (width < 2 || height < 2) throw new InvalidOperationException("That image is too small.");
        var data = new byte[width * height * 4];
        bgra.CopyPixels(data, width * 4, 0);
        return data;
    }
}

/// <summary>A still image as the source ("Test with an image").</summary>
internal sealed class ImageFrameSource : IFrameSource
{
    private readonly FrameBox _box = new();

    public ImageFrameSource(string path)
    {
        try
        {
            byte[] data = StudioImages.Load(path, 1920, out int w, out int h);
            _box.Write(w, h, target => Buffer.BlockCopy(data, 0, target, 0, data.Length));
        }
        catch (Exception ex)
        {
            Error = ex is NotSupportedException or FileFormatException ? "Windows can't read that image." : ex.Message;
        }
    }

    public string? Error { get; }

    public bool TryRead(ref byte[] buffer, ref long sequence, out int width, out int height) =>
        _box.TryRead(ref buffer, ref sequence, out width, out height);

    public void Dispose() { }
}

/// <summary>
/// A video file as the source ("Test with a video file"), played in a loop without sound by Windows'
/// own decoders (WPF MediaPlayer) on a thread of its own, and copied out frame by frame.
/// </summary>
internal sealed class VideoFrameSource : IFrameSource
{
    private const int MaxWidth = 1280;
    private readonly FrameBox _box = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Dispatcher? _dispatcher;
    private volatile string? _error;

    public VideoFrameSource(string path)
    {
        _thread = new Thread(() => Run(path)) { IsBackground = true, Name = "Studio video source" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(3000);
    }

    public string? Error => _error;

    public bool TryRead(ref byte[] buffer, ref long sequence, out int width, out int height) =>
        _box.TryRead(ref buffer, ref sequence, out width, out height);

    private void Run(string path)
    {
        MediaPlayer? player = null;
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            if (!File.Exists(path)) throw new FileNotFoundException("The file is gone: " + Path.GetFileName(path));
            player = new MediaPlayer { IsMuted = true, Volume = 0, ScrubbingEnabled = true };
            RenderTargetBitmap? target = null;
            var visual = new DrawingVisual();
            int w = 0, h = 0;
            byte[] scratch = Array.Empty<byte>();
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            var opened = false;
            player.MediaOpened += (_, _) =>
            {
                if (!player.HasVideo || player.NaturalVideoWidth < 2)
                {
                    _error = "That file has no video Windows can play.";
                    return;
                }
                double k = Math.Min(1, MaxWidth / (double)player.NaturalVideoWidth);
                w = Math.Max(2, (int)Math.Round(player.NaturalVideoWidth * k)) & ~1;
                h = Math.Max(2, (int)Math.Round(player.NaturalVideoHeight * k)) & ~1;
                target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                scratch = new byte[w * h * 4];
                opened = true;
                player.Play();
                timer.Start();
            };
            player.MediaEnded += (_, _) =>
            {
                player.Position = TimeSpan.Zero;
                player.Play();
            };
            player.MediaFailed += (_, e) => _error = "Windows can't play that video (" + (e.ErrorException?.Message ?? "unknown format") + "). MP4 (H.264) works best.";
            timer.Tick += (_, _) =>
            {
                if (!opened || target == null) return;
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, w, h));
                    dc.DrawVideo(player, new Rect(0, 0, w, h));
                }
                target.Clear();
                target.Render(visual);
                target.CopyPixels(scratch, w * 4, 0);
                _box.Write(w, h, data => Buffer.BlockCopy(scratch, 0, data, 0, scratch.Length));
            };
            player.Open(new Uri(path, UriKind.Absolute));
            _ready.Set();
            Dispatcher.Run();
            timer.Stop();
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
        finally
        {
            _ready.Set();
            try { player?.Close(); } catch { }
        }
    }

    public void Dispose()
    {
        try { _dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); } catch { }
        if (_thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(1500);
        _ready.Dispose();
    }
}

/// <summary>A webcam through Windows.Media.Capture (MediaCapture + MediaFrameReader), frames in BGRA.</summary>
internal sealed class CameraFrameSource : IFrameSource
{
    private readonly FrameBox _box = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private volatile string? _error;
    private bool _disposed;

    public CameraFrameSource(string deviceId)
    {
        _ = Task.Run(() => StartAsync(deviceId));
    }

    public string? Error => _error;

    public bool TryRead(ref byte[] buffer, ref long sequence, out int width, out int height) =>
        _box.TryRead(ref buffer, ref sequence, out width, out height);

    public sealed record CameraInfo(string Id, string Name);

    /// <summary>The webcams Windows lists, without OBS's own virtual camera (that would feed back).</summary>
    public static async Task<List<CameraInfo>> ListAsync()
    {
        var list = new List<CameraInfo>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            foreach (var d in devices)
            {
                if (!d.IsEnabled || string.IsNullOrEmpty(d.Id)) continue;
                if (d.Name.Contains("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new CameraInfo(d.Id, d.Name));
            }
        }
        catch
        {
            // No camera stack (N editions without the Media Feature Pack): an empty list.
        }
        return list;
    }

    private async Task StartAsync(string deviceId)
    {
        MediaCapture? capture = null;
        MediaFrameReader? reader = null;
        try
        {
            capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                VideoDeviceId = deviceId,
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl
            });
            var source = capture.FrameSources.Values
                             .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                             .OrderBy(s => s.Info.MediaStreamType == MediaStreamType.VideoRecord ? 0 : 1)
                             .FirstOrDefault()
                         ?? throw new InvalidOperationException("That camera has no colour video stream.");

            // The format closest to 1280 x 720 at 30 fps.
            var format = source.SupportedFormats
                .Where(f => f.VideoFormat.Width >= 320 && f.FrameRate.Denominator > 0)
                .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - 1280) + Math.Abs((int)f.VideoFormat.Height - 720))
                .ThenBy(f => Math.Abs(f.FrameRate.Numerator / (double)f.FrameRate.Denominator - 30))
                .FirstOrDefault();
            if (format != null)
            {
                try { await source.SetFormatAsync(format); } catch { /* keep the camera's current format */ }
            }

            reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += OnFrame;
            capture.Failed += (_, e) => _error = "The camera stopped: " + e.Message;
            var status = await reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
                throw new InvalidOperationException("The camera could not start (" + status + "). Another app may be using it.");

            lock (_lock)
            {
                if (!_disposed)
                {
                    _capture = capture;
                    _reader = reader;
                    capture = null;
                    reader = null;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            _error = "Windows blocks camera access. Turn on Settings > Privacy & security > Camera > Let desktop apps access your camera.";
        }
        catch (Exception ex)
        {
            _error = "Can't open the camera: " + ex.Message;
        }
        finally
        {
            // Disposed while starting, or failed: release the camera at once.
            if (reader != null) await StopReader(reader);
            capture?.Dispose();
        }
    }

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap == null) return;
            SoftwareBitmap? converted = null;
            try
            {
                if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                    bitmap = converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
                if (w < 2 || h < 2 || w > 8192 || h > 8192) return;
                var source = bitmap;
                _box.Write(w, h, data => source.CopyToBuffer(data.AsBuffer()));
            }
            finally
            {
                converted?.Dispose();
            }
        }
        catch
        {
            // One bad frame: wait for the next.
        }
    }

    private static async Task StopReader(MediaFrameReader reader)
    {
        try { await reader.StopAsync(); } catch { }
        try { reader.Dispose(); } catch { }
    }

    public void Dispose()
    {
        MediaCapture? capture;
        MediaFrameReader? reader;
        lock (_lock)
        {
            _disposed = true;
            capture = _capture;
            reader = _reader;
            _capture = null;
            _reader = null;
        }
        _cts.Cancel();
        _cts.Dispose();
        if (reader != null) reader.FrameArrived -= OnFrame;
        // Release the camera (and its light) off the caller's thread, but without delay.
        _ = Task.Run(async () =>
        {
            if (reader != null) await StopReader(reader);
            try { capture?.Dispose(); } catch { }
        });
    }
}
