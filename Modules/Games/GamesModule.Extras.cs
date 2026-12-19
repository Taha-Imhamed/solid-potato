using System.Text.Json;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>
/// Games extras: free games alerts, price watch, crosshair overlay, RTSS FPS limiter and keyboard-to-controller.
/// Page messages are "games.&lt;feature&gt;.&lt;command&gt;"; host messages are games.deals, games.prices,
/// games.crosshair, games.fps, games.controller (+ games.priceSearch, games.padState, games.selfTest).
/// </summary>
public sealed partial class GamesModule
{
    private GamesHttp? _http;
    private FreeGamesService? _deals;
    private PriceWatchService? _prices;
    private CrosshairService? _crosshair;
    private RtssService? _rtss;
    private ControllerService? _controller;

    private void StartExtras()
    {
        Action save = () => _ctx.SaveSettings(_settings);
        _http = new GamesHttp(_ctx.IconsDirectory);
        _deals = new FreeGamesService(_ctx, _http, () => _settings, save);
        _prices = new PriceWatchService(_ctx, _http, () => _settings, save);
        _crosshair = new CrosshairService(_ctx, () => _settings, save);
        _rtss = new RtssService(_ctx, () => _settings, save);
        _controller = new ControllerService(_ctx, _http, () => _settings, save);
        _deals.Start();
        _prices.Start();

        // The crosshair was on when the app closed: show it again once start-up is done.
        if (_settings.Crosshair.Visible)
        {
            _ = Task.Delay(3000).ContinueWith(_ => _ctx.OnUi(() => { if (!_disposed) _crosshair.Show(true); }), TaskScheduler.Default);
        }

        _ctx.RegisterAction("games.crosshair", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            _ctx.OnUi(() =>
            {
                if (_disposed) return;
                if (t == "on") _crosshair.Show(true);
                else if (t == "off") _crosshair.Show(false);
                else _crosshair.Toggle();
            });
            return null;
        });

        _ctx.RegisterAction("games.fpslimit", target =>
        {
            var (fps, exe, error) = RtssProfile.ParseTarget(target);
            if (fps == null) return error;
            if (!_ctx.IsElevated) return "Changing RTSS profiles needs administrator rights.";
            if (RtssService.FindInstallDir() == null) return "RivaTuner Statistics Server is not installed.";
            _ = Task.Run(() =>
            {
                string? err = _rtss.SetLimit(fps.Value, exe, out string summary);
                if (err != null) _ctx.Notify("FPS limit", err);
                else _ctx.Notify("FPS limit", summary);
                PostFps();
            });
            return null;
        });

        _ctx.RegisterAction("games.controller", target =>
        {
            string t = (target ?? "").Trim().ToLowerInvariant();
            _ctx.OnUi(() =>
            {
                if (_disposed) return;
                bool on = t == "on" || (t != "off" && !_controller.Active);
                _controller.SetActive(on);
            });
            return null;
        });
    }

    private void PostExtras()
    {
        _deals?.Post();
        _prices?.Post();
        _crosshair?.Post();
        _controller?.Post();
        PostFps();
    }

    private void PostFps()
    {
        var rtss = _rtss;
        if (rtss == null || _disposed) return;
        _ = Task.Run(() =>
        {
            try { _ctx.Post("games.fps", rtss.Status()); }
            catch (Exception ex) { _ctx.Post("games.fps", new { installed = false, error = ex.Message }); }
        });
    }

    /// <summary>Returns false when the type is not an extras message.</summary>
    private bool HandleExtras(string type, JsonElement payload)
    {
        if (_deals == null || _prices == null || _crosshair == null || _rtss == null || _controller == null) return false;
        string S(string name) => ModuleContext.GetString(payload, name);
        switch (type)
        {
            case "extrasGet":
                PostExtras();
                return true;

            // Free games
            case "deals.check":
                _ = _deals.CheckAsync(manual: true);
                return true;
            case "deals.claim":
                _deals.Claim(S("id"));
                return true;
            case "deals.options":
                _deals.SaveOptions(payload);
                return true;

            // Price watch
            case "prices.check":
                _ = _prices.CheckAsync(manual: true);
                return true;
            case "prices.profile":
                _prices.SetProfile(S("input"), S("country"));
                return true;
            case "prices.search":
                _prices.Search(S("query"));
                return true;
            case "prices.add":
                _prices.AddWatch(payload);
                return true;
            case "prices.remove":
                _prices.RemoveWatch(S("id"));
                return true;
            case "prices.target":
                _prices.SetTarget(S("id"), ModuleContext.GetDouble(payload, "target"));
                return true;
            case "prices.options":
                _prices.SaveOptions(payload);
                return true;
            case "prices.open":
                _prices.Open(S("key"));
                return true;

            // Crosshair
            case "crosshair.show":
                _crosshair.Show(ModuleContext.GetBool(payload, "on"), Math.Clamp(ModuleContext.GetInt(payload, "seconds"), 0, 30));
                return true;
            case "crosshair.update":
                _crosshair.Update(ModuleContext.Read<CrosshairUpdate>(payload) ?? new CrosshairUpdate());
                return true;
            case "crosshair.savePreset":
                _crosshair.SavePreset(S("name"));
                return true;
            case "crosshair.applyPreset":
                _crosshair.ApplyPreset(S("id"));
                return true;
            case "crosshair.deletePreset":
                _crosshair.DeletePreset(S("id"));
                return true;

            // FPS limit (RTSS)
            case "fps.get":
                PostFps();
                return true;
            case "fps.set":
            {
                int fps = Math.Clamp(ModuleContext.GetInt(payload, "fps"), 0, 1000);
                string exe = S("exe");
                if (fps is > 0 and < 10) { _ctx.Toast("Use at least 10 FPS.", "error"); return true; }
                var rtss = _rtss;
                _ = Task.Run(() =>
                {
                    string? error = rtss.SetLimit(fps, exe, out string summary);
                    _ctx.Toast(error ?? summary, error == null ? "success" : "error");
                    PostFps();
                });
                return true;
            }
            case "fps.restart":
            {
                var rtss = _rtss;
                _ = Task.Run(() =>
                {
                    string? error = rtss.Restart();
                    _ctx.Toast(error ?? "RTSS restarted.", error == null ? "success" : "error");
                    Thread.Sleep(1500);
                    PostFps();
                });
                return true;
            }
            case "fps.download":
                OpenUrl(RtssService.DownloadPage);
                return true;

            // Controller
            case "controller.toggle":
                _controller.SetActive(ModuleContext.GetBool(payload, "on"));
                return true;
            case "controller.saveProfile":
                _controller.SaveProfile(payload);
                return true;
            case "controller.deleteProfile":
                _controller.DeleteProfile(S("id"));
                return true;
            case "controller.selectProfile":
                _controller.SelectProfile(S("id"));
                return true;
            case "controller.options":
                _controller.SaveOptions(payload);
                return true;
            case "controller.install":
                _ = Task.Run(_controller.InstallDriverAsync);
                return true;
            case "controller.project":
                OpenUrl(ControllerService.ProjectPage);
                return true;
            case "controller.watch":
                _controller.Watch(ModuleContext.GetBool(payload, "on"));
                return true;
            case "controller.selfTest":
                if (_controller.Active) { _ctx.Toast("Turn the controller mapping off before the self-test.", "error"); return true; }
                _ = Task.Run(() => _ctx.Post("games.selfTest", ControllerService.SelfTest()));
                return true;
        }
        return false;
    }

    private void OpenUrl(string url)
    {
        string? error = UserLauncher.Open(url);
        if (error != null) _ctx.Toast("Could not open the page: " + error, "error");
    }

    private void DisposeExtras()
    {
        _controller?.Dispose();
        _crosshair?.Dispose();
        _deals?.Dispose();
        _prices?.Dispose();
        _http?.Dispose();
    }
}
