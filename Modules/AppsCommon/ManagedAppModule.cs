using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.AppsCommon;

/// <summary>Settings every bundled-app tab has (config.json, under the module id). Modules extend it.</summary>
public class ManagedAppSettings
{
    /// <summary>Offer pre-releases as updates.</summary>
    public bool Beta { get; set; }
}

/// <summary>
/// Base for the bundled-app tabs. Handles the messages every tab shares ("&lt;id&gt;.get", watch, check, install, cancel,
/// uninstall, close, openFolder, openUrl, setBeta) and posts "&lt;id&gt;.state" = { app: ManagedApp.Snapshot(), ...Extra() }.
/// Polls (3 s) only while the tab is visible.
/// </summary>
public abstract class ManagedAppModule<TSettings> : IAppModule where TSettings : ManagedAppSettings, new()
{
    private System.Threading.Timer? _poll;
    private bool _wasRunning;
    private int _posting;

    protected ModuleContext Ctx { get; private set; } = null!;
    protected TSettings Settings { get; private set; } = new();
    internal ManagedApp App { get; private set; } = null!;
    protected bool Visible { get; private set; }

    public abstract string Id { get; }

    /// <summary>Upstream description of the app and its managed layout.</summary>
    internal abstract ManagedAppSpec CreateSpec();

    /// <summary>URL prefixes the page may open through "openUrl".</summary>
    protected abstract string[] UrlPrefixes { get; }

    public void Start(ModuleContext context)
    {
        Ctx = context;
        Settings = Ctx.GetSettings<TSettings>();
        App = new ManagedApp(CreateSpec()) { IncludeBeta = Settings.Beta };
        App.Changed += PostState;
        OnStart();
    }

    protected virtual void OnStart() { }

    public void OnPageReady() => PostState();

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                break;
            case "watch":
                SetVisible(ModuleContext.GetBool(payload, "on"));
                break;
            case "check":
                _ = App.CheckAsync(force: true);
                break;
            case "install":
                if (BeforeInstall() is { } why) { Ctx.Toast(why, "error"); break; }
                App.StartInstall(release =>
                {
                    OnInstalled(release);
                    Ctx.Toast($"{App.Spec.Name} {release.Version} installed.", "success");
                });
                break;
            case "cancel":
                App.Cancel();
                break;
            case "uninstall":
                bool keep = ModuleContext.GetBool(payload, "keepData");
                if (BeforeUninstall() is { } refuse) { Ctx.Toast(refuse, "error"); break; }
                App.StartUninstall(keep, () =>
                {
                    OnUninstalled(keep);
                    Ctx.Toast(keep ? $"{App.Spec.Name} removed. Its settings were kept." : $"{App.Spec.Name} and its settings were removed.", "success");
                });
                break;
            case "close":
                _ = Task.Run(() =>
                {
                    try
                    {
                        OnClosing();
                        int forced = App.CloseAll();
                        Ctx.Toast(forced > 0 ? $"{App.Spec.Name} closed ({forced} process(es) ended)." : $"{App.Spec.Name} closed.", "success");
                    }
                    catch (Exception ex)
                    {
                        Ctx.Toast(App.Spec.Name + ": " + ex.Message, "error");
                    }
                    PostState();
                });
                break;
            case "openFolder":
                if (Directory.Exists(App.InstallDir)) Report(UserLauncher.Open(App.InstallDir));
                break;
            case "openUrl":
                string url = ModuleContext.GetString(payload, "url");
                if (UrlPrefixes.Any(p => url.StartsWith(p, StringComparison.Ordinal)) && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                {
                    Report(UserLauncher.Open(url));
                }
                break;
            case "setBeta":
                Settings.Beta = ModuleContext.GetBool(payload, "on");
                App.IncludeBeta = Settings.Beta;
                SaveSettings();
                _ = App.CheckAsync(force: true);
                break;
            default:
                HandleMore(type, payload);
                break;
        }
    }

    /// <summary>Messages specific to the tab.</summary>
    protected virtual void HandleMore(string type, JsonElement payload) { }

    /// <summary>Extra fields merged into "&lt;id&gt;.state" (any thread; keep it cheap).</summary>
    protected virtual Dictionary<string, object?> Extra() => new();

    /// <summary>A reason not to install now, or null.</summary>
    protected virtual string? BeforeInstall() => null;

    /// <summary>A reason not to uninstall now (for example a Windows registration that points into the folder), or null.</summary>
    protected virtual string? BeforeUninstall() => null;

    private protected virtual void OnInstalled(GitHubRelease release) { }

    protected virtual void OnUninstalled(bool keepData) { }

    /// <summary>Before Close ends the app's processes (for example: ask Syncthing to shut down cleanly first).</summary>
    protected virtual void OnClosing() { }

    /// <summary>Every 3 s while the tab is visible (thread pool). Default: post when running changes.</summary>
    protected virtual void OnVisibleTick()
    {
        if (App.IsRunning() != _wasRunning) PostState();
    }

    protected virtual void OnVisibleChanged(bool visible) { }

    protected void SaveSettings() => Ctx.OnUi(() => Ctx.SaveSettings(Settings));

    protected void Report(string? error)
    {
        if (error != null) Ctx.Toast(App.Spec.Name + ": " + error, "error");
    }

    protected bool IsRunningCached => _wasRunning;

    /// <summary>Posts "&lt;id&gt;.state". Safe from any thread; never throws.</summary>
    protected void PostState()
    {
        if (Interlocked.Exchange(ref _posting, 1) == 1)
        {
            // Another thread is building the state right now; post again once it is done.
            _ = Task.Run(async () => { await Task.Delay(150); PostState(); });
            return;
        }
        try
        {
            bool running = App.IsRunning();
            _wasRunning = running;
            var payload = new Dictionary<string, object?>
            {
                ["app"] = App.Snapshot(),
                ["running"] = running,
                ["elevated"] = Ctx.IsElevated,
                ["testInstance"] = ModuleHost.IsTestInstance
            };
            foreach (var (k, v) in Extra()) payload[k] = v;
            Ctx.Post(Id + ".state", payload);
        }
        catch (Exception ex)
        {
            Ctx.Toast(App.Spec.Name + ": " + ex.Message, "error");
        }
        finally
        {
            Interlocked.Exchange(ref _posting, 0);
        }
    }

    private void SetVisible(bool on)
    {
        Visible = on;
        OnVisibleChanged(on);
        if (on)
        {
            _ = Task.Run(PostState);
            if (App.CheckDue) _ = App.CheckAsync(force: false);
            _poll ??= new System.Threading.Timer(_ =>
            {
                try
                {
                    if (Visible) OnVisibleTick();
                }
                catch
                {
                    // Never throw from a timer.
                }
            }, null, 3000, 3000);
        }
        else
        {
            _poll?.Dispose();
            _poll = null;
        }
    }

    public virtual void Dispose()
    {
        _poll?.Dispose();
        _poll = null;
        App?.Dispose();
    }
}
