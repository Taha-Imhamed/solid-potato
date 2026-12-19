using System.Threading;
using System.Windows;

namespace MultiKeyDashboard;

public partial class App : System.Windows.Application
{

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Called by the setup program after installing: register the scheduled tasks and exit.
        if (e.Args.Any(a => string.Equals(a, "--register-tasks", StringComparison.OrdinalIgnoreCase)))
        {
            bool autostart = !e.Args.Any(a => string.Equals(a, "--no-autostart", StringComparison.OrdinalIgnoreCase));
            Shutdown(Modules.Core.AppModule.RegisterForSetup(autostart));
            return;
        }

        // Called by the uninstaller: put back the DNS servers the ad blocker replaced, then exit.
        if (e.Args.Any(a => string.Equals(a, "--restore-dns", StringComparison.OrdinalIgnoreCase)))
        {
            int code;
            try { code = Modules.Privacy.PrivacyModule.RestoreDnsForSetup(); }
            catch { code = 1; }
            Shutdown(code);
            return;
        }

        bool startMinimized = e.Args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        // Only one instance may hold the interception context at a time.
        // Test copies (MKD_DATA_DIR set) get their own mutex so they run beside the real app.
        string instanceKey = Modules.ModuleHost.IsTestInstance
            ? "MultiKeyDashboard.Test." + Modules.ModuleHost.DataDirectory.ToLowerInvariant().Replace('\\', '_').Replace(':', '_')
            : "MultiKeyDashboard.SingleInstance";
        _singleInstanceMutex = new Mutex(true, instanceKey, out bool createdNew);
        if (!createdNew)
        {
            // Already running (maybe hidden in the tray): ask it to show its window.
            if (!startMinimized && EventWaitHandle.TryOpenExisting(instanceKey + ".Show", out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
            Shutdown();
            return;
        }

        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;

        // Later launches (desktop shortcut, Start menu) signal this event.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, instanceKey + ".Show");
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(() => window.ShowDashboard()), null, Timeout.Infinite, false);

        // "--minimized" (used at Windows sign-in) starts straight to the tray.
        // Interception runs from the constructor; the dashboard UI loads on first Show().
        if (!startMinimized)
        {
            window.Show();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
