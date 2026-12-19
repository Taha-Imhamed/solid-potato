using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using MultiKeyDashboard.Modules;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MultiKeyDashboard;

public partial class MainWindow : Window
{
    private readonly InterceptionService _service = new();
    private readonly ConfigStore _configStore = new();
    private readonly AppConfig _config;
    private readonly IconService _icons = new();
    private readonly AudioService? _audio;
    private readonly ModuleHost _modules;
    private BridgeApi? _bridge;
    private string? _pendingView;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _trayPauseItem;
    private bool _reallyExit;

    public MainWindow()
    {
        InitializeComponent();

        _config = _configStore.Load();
        _service.UpdateConfiguration(_config);
        if (!Modules.ModuleHost.IsTestInstance) _service.Start();

        // Audio starts with the app (not the dashboard) so routing and the
        // soundboard also work when the app launches straight to the tray.
        try
        {
            _audio = new AudioService();
            _audio.Apply(_config.Audio);
            ActionExecutor.SoundPlayer = _audio.PlaySound;
            _audio.DevicesChanged += () => Dispatcher.BeginInvoke(() =>
            {
                _audio?.Apply(_config.Audio);
                _bridge?.SendAudioState();
            });
        }
        catch
        {
            _audio = null; // No audio subsystem: the Audio tab explains this.
        }

        SetUpTray();

        // Feature modules (System, Devices, Network, ...) also start with the app, not the page.
        _modules = new ModuleHost(this, _config, _icons, _audio, _service,
            saveConfig: () =>
            {
                _configStore.Save(_config);
                _service.UpdateConfiguration(_config);
            },
            post: PostToPage,
            notify: (title, message) => Dispatcher.BeginInvoke(() =>
                _tray?.ShowBalloonTip(4000, title, message, Forms.ToolTipIcon.None)),
            showDashboard: view => Dispatcher.BeginInvoke(() => ShowDashboard(view)));
        _modules.SetTrayText = text => Dispatcher.BeginInvoke(() =>
        {
            if (_tray == null) return;
            string value = string.IsNullOrWhiteSpace(text) ? "MultiKey Dashboard" : text;
            _tray.Text = value.Length > 127 ? value[..127] : value;
        });
        // Modules may add tray menu items (above the separator) and exit the app (restart).
        _modules.AddTrayItem = (text, onClick) =>
        {
            var menu = _tray?.ContextMenuStrip;
            if (menu == null) return;
            int index = Math.Max(0, menu.Items.Count - 2);
            menu.Items.Insert(index, new Forms.ToolStripMenuItem(text, null, (_, _) => onClick()));
        };
        _modules.ExitApp = ExitApplication;
        _modules.StartAll();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataFolder = Modules.ModuleHost.IsTestInstance
                ? Path.Combine(Modules.ModuleHost.DataDirectory, "WebView2")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MultiKeyDashboard", "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await WebView.EnsureCoreWebView2Async(environment);

            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;

            string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot))
            {
                throw new DirectoryNotFoundException(
                    "The dashboard assets were not found at: " + wwwroot);
            }
            core.SetVirtualHostNameToFolderMapping(
                "app.local", wwwroot, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(
                IconService.HostName, _icons.RootDirectory, CoreWebView2HostResourceAccessKind.Allow);

            // The window only ever shows the dashboard. A file dropped outside the drop zones, or a
            // stray link, would otherwise navigate away from it: links open in the browser instead.
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) { e.Cancel = true; return; }
                if (uri.Scheme == Uri.UriSchemeHttps && uri.Host.Equals("app.local", StringComparison.OrdinalIgnoreCase)) return;
                e.Cancel = true;
                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) UserLauncher.Open(uri.AbsoluteUri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) UserLauncher.Open(uri.AbsoluteUri);
            };

            // The dashboard's own page may use the camera (webcam preview), microphone and
            // clipboard without a prompt. Anything else, or any other origin, keeps the default.
            core.PermissionRequested += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
                    || uri.Scheme != Uri.UriSchemeHttps
                    || !uri.Host.Equals("app.local", StringComparison.OrdinalIgnoreCase)) return;
                if (e.PermissionKind is CoreWebView2PermissionKind.Camera
                    or CoreWebView2PermissionKind.Microphone
                    or CoreWebView2PermissionKind.ClipboardRead)
                {
                    e.State = CoreWebView2PermissionState.Allow;
                }
            };

            _bridge = new BridgeApi(core, _service, _configStore, _config, this, HideToTray, _icons, _audio, _modules);
            _bridge.PageReady += () =>
            {
                if (_pendingView != null) _bridge?.PostMessage("navigate", new { view = _pendingView });
                _pendingView = null;
            };
            _bridge.PausedStateChanged += paused =>
            {
                if (_trayPauseItem != null) _trayPauseItem.Checked = paused;
            };

            core.Navigate("https://app.local/index.html");
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            System.Windows.MessageBox.Show(
                "Microsoft Edge WebView2 Runtime is not installed.\n\n" +
                "Download the Evergreen Standalone Installer from:\n" +
                "https://developer.microsoft.com/microsoft-edge/webview2/\n\n" +
                "Install it, then start MultiKey Dashboard again.",
                "WebView2 Runtime required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            ExitApplication();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                "The dashboard could not start:\n\n" + ex.Message,
                "MultiKey Dashboard",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            ExitApplication();
        }
    }

    private void SetUpTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "MultiKey Dashboard",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Dashboard", null, (_, _) => ShowDashboard());

        _trayPauseItem = new Forms.ToolStripMenuItem("Pause interception")
        {
            CheckOnClick = true,
            Checked = _service.IsPaused
        };
        _trayPauseItem.Click += (_, _) => _bridge?.SetPaused(_trayPauseItem.Checked);
        menu.Items.Add(_trayPauseItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowDashboard();
    }

    private static Drawing.Icon LoadAppIcon()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(processPath);
                if (icon != null) return icon;
            }
        }
        catch
        {
            // Fall back to the stock icon below.
        }

        return Drawing.SystemIcons.Application;
    }

    /// <summary>Sends a message to the page from any thread (dropped until the page has loaded).</summary>
    private void PostToPage(string type, object? payload)
    {
        if (Dispatcher.CheckAccess()) _bridge?.PostMessage(type, payload);
        else Dispatcher.BeginInvoke(() => _bridge?.PostMessage(type, payload));
    }

    /// <summary>Shows the window and, if given, switches the dashboard to a view.</summary>
    public void ShowDashboard(string? view)
    {
        ShowDashboard();
        if (view == null) return;
        if (_bridge != null && _bridge.IsPageReady) _bridge.PostMessage("navigate", new { view });
        else _pendingView = view;
    }

    public void ShowDashboard()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void HideToTray() => Hide();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_reallyExit) return;
        e.Cancel = true;
        HideToTray();
    }

    private void ExitApplication()
    {
        _reallyExit = true;

        _bridge?.Dispose();
        _bridge = null;

        _modules.Dispose();
        _service.Dispose();

        ActionExecutor.SoundPlayer = null;
        _audio?.Dispose();

        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        System.Windows.Application.Current.Shutdown();
    }
}
