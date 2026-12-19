using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MultiKeyDashboard.Modules.Studio;

/// <summary>
/// The "MultiKey Camera" window: the processed picture in a plain window, for apps that can share or capture
/// a window (OBS window capture, Discord, Zoom, Teams) when the OBS route isn't set up. It is an ordinary
/// window on purpose, so capture tools list it by name.
/// </summary>
internal sealed class CameraWindow : Window
{
    public const string WindowTitle = "MultiKey Camera";
    private readonly WriteableBitmap _bitmap = new(CameraEngine.W, CameraEngine.H, 96, 96, PixelFormats.Bgr32, null);
    private readonly byte[] _frame = new byte[CameraEngine.W * CameraEngine.H * 4];
    private readonly object _lock = new();
    private bool _queued;
    private volatile bool _closed;

    public CameraWindow()
    {
        Title = WindowTitle;
        Width = 976;
        Height = 588;
        MinWidth = 320;
        MinHeight = 200;
        Background = System.Windows.Media.Brushes.Black;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var image = new System.Windows.Controls.Image { Source = _bitmap, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        Content = image;
        Closed += (_, _) => _closed = true;
    }

    /// <summary>Takes a finished frame from the engine thread and shows it on the UI thread.</summary>
    public void Push(byte[] bgra)
    {
        if (_closed) return;
        lock (_lock)
        {
            Buffer.BlockCopy(bgra, 0, _frame, 0, _frame.Length);
            if (_queued) return;
            _queued = true;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            lock (_lock)
            {
                _queued = false;
                _bitmap.WritePixels(new Int32Rect(0, 0, CameraEngine.W, CameraEngine.H), _frame, CameraEngine.W * 4, 0);
            }
        }, System.Windows.Threading.DispatcherPriority.Render);
    }
}
