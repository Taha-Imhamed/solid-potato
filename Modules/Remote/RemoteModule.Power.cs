using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>Phone remote, part 4: power controls (phone, deck buttons and the "remote.power" macro action).</summary>
public sealed partial class RemoteModule
{
    private RemotePower _power = null!;

    private void StartPower()
    {
        _power = new RemotePower(_ctx.DataDirectory);
        _power.Changed += () =>
        {
            _server?.Broadcast("power", PowerPayload());
            _ctx.OnUi(SendState);
        };
        _power.Notice += (title, message) =>
        {
            _ctx.Notify(title, message);
            _ctx.Toast(message, "info");
        };

        // Macro action: target "shutdown", "restart", "sleep", "hibernate", "lock", "logoff" or "cancel",
        // optionally with a delay in seconds: "shutdown:60". Runs off the keyboard thread.
        _ctx.RegisterAction("remote.power", target =>
        {
            var (action, delay) = ParsePowerTarget(target);
            if (action == null) return "Unknown power action. Use shutdown, restart, sleep, hibernate, lock, logoff or cancel.";
            _ = Task.Run(() =>
            {
                string? error = _power.Run(action, delay, "macro key");
                if (error != null) _ctx.Toast("Power: " + error, "error");
            });
            return null;
        });
    }

    private void DisposePower()
    {
        try { _power?.Dispose(); } catch { }
    }

    internal static (string? Action, int Delay) ParsePowerTarget(string target)
    {
        string[] parts = (target ?? "").Trim().ToLowerInvariant().Split(':');
        string action = parts[0];
        if (!RemoteDeckRules.PowerActions.Contains(action)) return (null, 0);
        int delay = parts.Length > 1 && int.TryParse(parts[1], out int d) ? Math.Clamp(d, 0, RemotePower.MaxDelaySeconds) : 0;
        return (action, delay);
    }

    private bool HandlePower(string type, JsonElement payload)
    {
        switch (type)
        {
            case "setPowerEnabled":
                _settings.PowerEnabled = ModuleContext.GetBool(payload, "on");
                _ctx.SaveSettings(_settings);
                _server?.Broadcast("power", PowerPayload());
                SendState();
                return true;
            case "powerCancel":
                _ = Task.Run(() =>
                {
                    string? error = _power.Cancel("dashboard");
                    if (error != null) _ctx.Toast(error, "info");
                });
                return true;
            case "powerTest":
                // Only the test build's dry-run mode lets the dashboard trigger actions (for checking the flow).
                if (!RemotePower.DryRun) return true;
                string action = ModuleContext.GetString(payload, "action");
                int delay = ModuleContext.GetInt(payload, "delay");
                _ = Task.Run(() =>
                {
                    string? error = _power.Run(action, delay, "dashboard test");
                    if (error != null) _ctx.Toast(error, "error");
                });
                return true;
            default:
                return false;
        }
    }

    private object PowerPayload() => new
    {
        enabled = _settings.PowerEnabled,
        hibernate = RemotePower.HibernateAvailable,
        dryRun = RemotePower.DryRun,
        pending = _power.PendingPayload()
    };

    public Task<string?> PowerAsync(string action, int delaySeconds, bool remote)
    {
        if (!_settings.PowerEnabled) return Task.FromResult<string?>("Power controls are turned off on the PC.");
        return Task.Run(() => _power.Run(action, delaySeconds, remote ? "phone, from outside" : "phone"));
    }
}
