using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// "Find my PC" for the phone remote: status (uptime, battery, locked, user), a message on the PC screen
/// and a 10-second ring that plays even when the PC is muted (volume and mute are put back afterwards).
/// In test copies with MKD_REMOTE_POWER_DRYRUN=1 the ring only writes to remote-find.log: no sound and
/// no volume change.
/// </summary>
internal sealed class RemoteFindPc : IDisposable
{
    public const int RingSeconds = 10;
    public const int MaxMessageLength = 300;

    private readonly string _logPath;
    private readonly Dispatcher _ui;
    private readonly object _lock = new();
    private CancellationTokenSource? _ring;
    private Window? _message;
    private bool _disposed;

    /// <summary>Ringing or a message on screen changed (any thread).</summary>
    public event Action? Changed;

    public RemoteFindPc(string dataDirectory, Dispatcher ui)
    {
        _logPath = Path.Combine(dataDirectory, "remote-find.log");
        _ui = ui;
    }

    public bool Ringing
    {
        get { lock (_lock) return _ring != null; }
    }

    public bool MessageShown { get; private set; }

    // ---------- Status ----------

    /// <summary>Battery: null without one. Locked: null when Windows doesn't say.</summary>
    public static (int? Percent, bool Charging, bool Present) Battery()
    {
        if (!GetSystemPowerStatus(out var status)) return (null, false, false);
        bool present = status.BatteryFlag != 128 && status.BatteryFlag != 255;
        int? percent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null;
        return (present ? percent : null, status.ACLineStatus == 1, present);
    }

    /// <summary>Is this app's Windows session locked? (WTSSessionInfoEx; null if unknown.)</summary>
    public static bool? SessionLocked()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
            if (!WTSQuerySessionInformation(IntPtr.Zero, session, WtsSessionInfoEx, out buffer, out int bytes) || bytes < 24) return null;
            // WTSINFOEXW: DWORD Level, then (8-byte aligned) WTSINFOEX_LEVEL1_W { SessionId, SessionState, SessionFlags, ... }.
            int level = Marshal.ReadInt32(buffer, 0);
            if (level != 1) return null;
            int flags = Marshal.ReadInt32(buffer, 16);
            return flags switch
            {
                0 => true,  // WTS_SESSIONSTATE_LOCK
                1 => false, // WTS_SESSIONSTATE_UNLOCK
                _ => null
            };
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
    }

    // ---------- Message on screen ----------

    /// <summary>Shows (or replaces) a full-screen message on the PC until someone dismisses it there.</summary>
    public void ShowMessage(string text, string from)
    {
        if (_disposed) return;
        _ui.BeginInvoke(() =>
        {
            try
            {
                var old = _message;
                var window = BuildMessageWindow(text, from);
                window.Closed += (_, _) =>
                {
                    if (!ReferenceEquals(_message, window)) return;
                    _message = null;
                    MessageShown = false;
                    Changed?.Invoke();
                };
                _message = window;
                old?.Close();
                MessageShown = true;
                window.Show();
                window.Activate();
                Log($"message shown ({text.Length} characters, from {from})");
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Log("message failed: " + ex.Message);
            }
        });
    }

    public void DismissMessage()
    {
        _ui.BeginInvoke(() =>
        {
            var window = _message;
            window?.Close();
        });
    }

    private static Window BuildMessageWindow(string text, string from)
    {
        // Opaque: the screen behind (maybe private) stays hidden while the message shows.
        var dim = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A));
        var card = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11));
        var line = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26));
        var muted = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xA1));
        var white = new SolidColorBrush(Color.FromRgb(0xED, 0xED, 0xED));
        var font = new FontFamily("Segoe UI Variable Display, Segoe UI");

        var label = new TextBlock
        {
            Text = "Message from your phone" + (from.Length > 0 ? " · " + from : ""),
            Foreground = muted,
            FontSize = 16,
            FontFamily = font,
            Margin = new Thickness(0, 0, 0, 14)
        };
        var body = new TextBlock
        {
            Text = text,
            Foreground = white,
            FontSize = 34,
            FontWeight = FontWeights.SemiBold,
            FontFamily = font,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 44
        };
        var time = new TextBlock
        {
            Text = DateTime.Now.ToString("t"),
            Foreground = muted,
            FontSize = 14,
            FontFamily = font,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var dismiss = new Button
        {
            Content = "Dismiss",
            FontSize = 16,
            FontFamily = font,
            Padding = new Thickness(26, 10, 26, 10),
            Margin = new Thickness(0, 26, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsDefault = true,
            IsCancel = true,
            Cursor = Cursors.Hand
        };
        var stack = new StackPanel();
        stack.Children.Add(label);
        stack.Children.Add(body);
        stack.Children.Add(time);
        stack.Children.Add(dismiss);
        var border = new Border
        {
            Background = card,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(40, 34, 40, 34),
            MaxWidth = 900,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack
        };
        var window = new Window
        {
            Title = "Message from your phone",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = dim,
            Topmost = true,
            ShowInTaskbar = true,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = SystemParameters.VirtualScreenWidth,
            Height = SystemParameters.VirtualScreenHeight,
            // The window covers every monitor; the card sits in the middle of the primary one.
            Content = new Grid
            {
                Children =
                {
                    new Grid
                    {
                        Margin = new Thickness(-SystemParameters.VirtualScreenLeft, -SystemParameters.VirtualScreenTop, 0, 0),
                        Width = SystemParameters.PrimaryScreenWidth,
                        Height = SystemParameters.PrimaryScreenHeight,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Children = { border }
                    }
                }
            }
        };
        dismiss.Click += (_, _) => window.Close();
        window.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) window.Close();
        };
        return window;
    }

    // ---------- Ring ----------

    /// <summary>Starts a 10-second ring (restarts it if one is playing). Returns an error or null.</summary>
    public string? Ring(bool dryRun)
    {
        if (_disposed) return "Stopped.";
        CancellationTokenSource cts;
        lock (_lock)
        {
            _ring?.Cancel();
            _ring = cts = new CancellationTokenSource();
        }
        Changed?.Invoke();
        _ = Task.Run(() => RingAsync(cts, dryRun));
        return null;
    }

    public void StopRing()
    {
        lock (_lock) _ring?.Cancel();
    }

    private async Task RingAsync(CancellationTokenSource cts, bool dryRun)
    {
        float? oldVolume = null;
        bool? oldMute = null;
        MMDevice? device = null;
        WaveOutEvent? output = null;
        try
        {
            if (dryRun)
            {
                Log($"ring {RingSeconds} s (dry run: no sound, volume unchanged)");
                await Task.Delay(TimeSpan.FromSeconds(RingSeconds), cts.Token);
                return;
            }
            Log($"ring {RingSeconds} s");
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var endpoint = device.AudioEndpointVolume;
                oldVolume = endpoint.MasterVolumeLevelScalar;
                oldMute = endpoint.Mute;
                endpoint.Mute = false;
                endpoint.MasterVolumeLevelScalar = 1f;
            }
            catch (Exception ex)
            {
                Log("ring: could not change the volume: " + ex.Message);
            }
            output = new WaveOutEvent { DesiredLatency = 200 };
            output.Init(new RingTone(44100, RingSeconds));
            output.Volume = 1f;
            output.Play();
            await Task.Delay(TimeSpan.FromSeconds(RingSeconds) + TimeSpan.FromMilliseconds(300), cts.Token);
        }
        catch (OperationCanceledException)
        {
            Log("ring stopped");
        }
        catch (Exception ex)
        {
            Log("ring failed: " + ex.Message);
        }
        finally
        {
            try { output?.Stop(); } catch { }
            output?.Dispose();
            if (device != null)
            {
                try
                {
                    var endpoint = device.AudioEndpointVolume;
                    if (oldVolume != null) endpoint.MasterVolumeLevelScalar = oldVolume.Value;
                    if (oldMute != null) endpoint.Mute = oldMute.Value;
                }
                catch (Exception ex)
                {
                    Log("ring: could not restore the volume: " + ex.Message);
                }
                device.Dispose();
            }
            lock (_lock)
            {
                if (ReferenceEquals(_ring, cts)) _ring = null;
            }
            cts.Dispose();
            Changed?.Invoke();
        }
    }

    /// <summary>A two-tone alarm: 0.18 s at 1046 Hz, 0.18 s at 1568 Hz, 0.24 s pause, repeated.</summary>
    private sealed class RingTone : ISampleProvider
    {
        private readonly int _rate;
        private readonly long _total;
        private long _pos;

        public RingTone(int rate, int seconds)
        {
            _rate = rate;
            _total = (long)rate * seconds;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, _total - _pos);
            for (int i = 0; i < n; i++, _pos++)
            {
                double t = (double)_pos / _rate;
                double cycle = t % 0.6;
                double freq = cycle < 0.18 ? 1046.5 : cycle < 0.36 ? 1568.0 : 0;
                double local = cycle < 0.18 ? cycle : cycle - 0.18;
                // 8 ms fade in and out per tone: no clicks.
                double env = freq == 0 ? 0 : Math.Min(1, Math.Min(local / 0.008, (0.18 - local) / 0.008));
                buffer[offset + i] = (float)(Math.Sin(2 * Math.PI * freq * t) * 0.9 * Math.Max(0, env));
            }
            return n;
        }
    }

    private void Log(string message)
    {
        try
        {
            File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging is best effort.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        StopRing();
        try
        {
            _ui.Invoke(() => _message?.Close(), System.Windows.Threading.DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Shutting down.
        }
    }

    // ---------- Native ----------

    private const int WtsSessionInfoEx = 25;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
