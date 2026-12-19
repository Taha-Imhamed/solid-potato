using NAudio.CoreAudioApi;
using Windows.Media.Control;

namespace MultiKeyDashboard.Modules.WindowTools;

internal sealed class PanicSettings
{
    public bool PauseMedia { get; set; } = true;
    public bool Mute { get; set; } = true;
    public bool MinimizeAll { get; set; } = true;
    public bool Lock { get; set; } = true;
}

internal sealed record PanicStep(string Step, bool Enabled, bool Ok, string Detail);

/// <summary>
/// Panic button: pause media (only if something is playing), mute the default speakers (Core Audio endpoint
/// mute), minimize all windows (Shell.Application.MinimizeAll) and lock the PC. Each step is optional.
/// A dry run checks every step and reports what would happen without changing anything.
/// </summary>
internal static class PanicService
{
    public static async Task<List<PanicStep>> RunAsync(PanicSettings s, bool dryRun, ModuleContext ctx)
    {
        var steps = new List<PanicStep>();

        // 1. Media first, so nothing keeps playing behind the lock screen.
        if (s.PauseMedia)
        {
            var (playing, app) = await IsMediaPlayingAsync();
            if (playing == null) steps.Add(new PanicStep("media", true, true, "Could not read media sessions; skipped."));
            else if (playing == false) steps.Add(new PanicStep("media", true, true, "Nothing is playing; skipped."));
            else if (dryRun) steps.Add(new PanicStep("media", true, true, $"Would pause {app}."));
            else
            {
                string? err = ctx.RunAction("media", "playpause");
                steps.Add(new PanicStep("media", true, err == null, err ?? $"Paused {app}."));
            }
        }
        else steps.Add(new PanicStep("media", false, true, "Off."));

        // 2. Mute.
        if (s.Mute)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                bool muted = device.AudioEndpointVolume.Mute;
                if (dryRun) steps.Add(new PanicStep("mute", true, true, muted ? $"{device.FriendlyName} is already muted." : $"Would mute {device.FriendlyName}."));
                else
                {
                    device.AudioEndpointVolume.Mute = true;
                    steps.Add(new PanicStep("mute", true, true, $"Muted {device.FriendlyName}."));
                }
            }
            catch (Exception ex)
            {
                steps.Add(new PanicStep("mute", true, false, "No speakers to mute: " + ex.Message));
            }
        }
        else steps.Add(new PanicStep("mute", false, true, "Off."));

        // 3. Minimize all (Shell COM object: STA, so on the UI thread).
        if (s.MinimizeAll)
        {
            var tcs = new TaskCompletionSource<string?>();
            ctx.OnUi(() =>
            {
                object? shell = null;
                try
                {
                    var type = Type.GetTypeFromProgID("Shell.Application");
                    if (type == null) { tcs.TrySetResult("Shell.Application is not available."); return; }
                    shell = Activator.CreateInstance(type);
                    if (!dryRun) ((dynamic)shell!).MinimizeAll();
                    tcs.TrySetResult(null);
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(ex.Message);
                }
                finally
                {
                    if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
                }
            });
            string? err = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : "Timed out.");
            steps.Add(new PanicStep("minimize", true, err == null, err ?? (dryRun ? "Would minimize all windows (Shell.Application is available)." : "Minimized all windows.")));
        }
        else steps.Add(new PanicStep("minimize", false, true, "Off."));

        // 4. Lock last.
        if (s.Lock)
        {
            if (dryRun) steps.Add(new PanicStep("lock", true, true, "Would lock the PC."));
            else
            {
                if (s.MinimizeAll) await Task.Delay(150); // let the minimize animation start first
                bool ok = WinNative.LockWorkStation();
                steps.Add(new PanicStep("lock", true, ok, ok ? "Locked." : "Windows refused to lock (error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ")."));
            }
        }
        else steps.Add(new PanicStep("lock", false, true, "Off."));

        return steps;
    }

    /// <summary>True when the current media session is playing; null if media sessions can't be read.</summary>
    private static async Task<(bool? Playing, string App)> IsMediaPlayingAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            var session = manager.GetCurrentSession();
            if (session == null) return (false, "");
            var status = session.GetPlaybackInfo()?.PlaybackStatus;
            string app = session.SourceAppUserModelId ?? "media";
            if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app = app[..^4];
            return (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, app);
        }
        catch
        {
            return (null, "");
        }
    }
}
