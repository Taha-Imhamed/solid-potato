using System.Text.Json.Serialization;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>What starts a rule. One flat shape for every trigger type; unused fields stay empty.</summary>
public sealed class AutoTrigger
{
    /// <summary>One of <see cref="AutoTypes.Triggers"/>, e.g. "app.start" or "time.at".</summary>
    public string Type { get; set; } = "manual";
    /// <summary>Exe name ("notepad.exe"), device id, USB id or Wi-Fi name. Empty means "any" where that makes sense.</summary>
    public string Target { get; set; } = "";
    /// <summary>Display name of the target (device name, app name).</summary>
    public string Label { get; set; } = "";
    /// <summary>Device triggers: "audio" or "bluetooth".</summary>
    public string Kind { get; set; } = "";
    /// <summary>time.at: "HH:mm".</summary>
    public string Time { get; set; } = "";
    /// <summary>time.*: weekdays 0 (Sunday) to 6. Empty means every day.</summary>
    public List<int> Days { get; set; } = new();
    /// <summary>time.every and idle.start: minutes.</summary>
    public int Minutes { get; set; }
    /// <summary>power.batterybelow: percent.</summary>
    public int Percent { get; set; }
    /// <summary>time.sunrise and time.sunset: minutes after (+) or before (-) the event.</summary>
    public int Offset { get; set; }
}

/// <summary>A check that must pass before a rule's actions run.</summary>
public sealed class AutoCondition
{
    /// <summary>One of <see cref="AutoTypes.Conditions"/>.</summary>
    public string Type { get; set; } = "";
    public string Target { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>time.window: "HH:mm". A window may pass midnight (22:00 to 06:00).</summary>
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>weekday: 0 (Sunday) to 6.</summary>
    public List<int> Days { get; set; } = new();
}

/// <summary>One action of a rule: a built-in ("auto.*") or any action type of the host registry.</summary>
public sealed class AutoStep
{
    public string Type { get; set; } = "";
    public string Target { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class AutoRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public AutoTrigger Trigger { get; set; } = new();
    /// <summary>"all" or "any".</summary>
    public string Match { get; set; } = "all";
    public List<AutoCondition> Conditions { get; set; } = new();
    public List<AutoStep> Steps { get; set; } = new();
    /// <summary>Seconds to wait between two steps.</summary>
    public double StepDelaySeconds { get; set; }
    /// <summary>Seconds during which the rule does not fire again.</summary>
    public int CooldownSeconds { get; set; }
    public bool StopOnError { get; set; }
}

/// <summary>Stored in config.json under "automations".</summary>
public sealed class AutoSettings
{
    public List<AutoRule> Rules { get; set; } = new();
    /// <summary>A rule that fires more often than this in one minute is turned off.</summary>
    public int MaxRunsPerMinute { get; set; } = 12;
    /// <summary>Seconds one step may take before it counts as failed.</summary>
    public int StepTimeoutSeconds { get; set; } = 30;
    /// <summary>Stops every trigger (manual runs still work).</summary>
    public bool Paused { get; set; }
    /// <summary>Location for sunrise and sunset. Null: taken from the Displays tab when it has one.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

public sealed class AutoStepResult
{
    public string Label { get; set; } = "";
    /// <summary>"ok", "error", "timeout" or "skipped".</summary>
    public string Status { get; set; } = "ok";
    public string? Message { get; set; }
    public long Ms { get; set; }
}

public sealed class AutoRunRecord
{
    public long Seq { get; set; }
    public DateTime Time { get; set; }
    public string RuleId { get; set; } = "";
    public string RuleName { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>"ok", "error" (a step failed), "blocked" (conditions) or "disabled" (loop protection).</summary>
    public string Status { get; set; } = "ok";
    public string? Message { get; set; }
    public List<AutoStepResult> Steps { get; set; } = new();
    public long Ms { get; set; }
}

/// <summary>Something that happened: a watcher or the scheduler reports it, the engine finds the rules.</summary>
public sealed record AutoEvent(string Type, string Target = "", string Reason = "", string Label = "", int Value = 0);

/// <summary>Why a rule is asked to run; decides which checks apply.</summary>
public enum AutoSource
{
    /// <summary>A watcher or the scheduler: needs enabled, cooldown and conditions.</summary>
    Trigger,
    /// <summary>A macro key or button (automations.run): needs enabled, cooldown and conditions.</summary>
    Manual,
    /// <summary>"Run now" in the page: runs the actions without any check.</summary>
    Forced,
    /// <summary>A "run another rule" step: needs enabled and conditions, no cooldown.</summary>
    Chain
}

public sealed class AutoRuleStatus
{
    public DateTime? LastRun { get; set; }
    public string LastStatus { get; set; } = "";
    public string LastReason { get; set; } = "";
    public string LastMessage { get; set; } = "";
    public int Runs { get; set; }
    public bool Running { get; set; }
    public DateTime? NextDue { get; set; }
    [JsonIgnore] public DateTime LastFired { get; set; } = DateTime.MinValue;
    [JsonIgnore] public Queue<DateTime> Recent { get; } = new();
}

public static class AutoTypes
{
    public static readonly string[] Triggers =
    {
        "app.start", "app.close", "app.focus",
        "game.on", "game.off",
        "device.connect", "device.disconnect", "usb.plug", "usb.unplug", "audio.default",
        "time.at", "time.every", "time.sunrise", "time.sunset",
        "power.unlock", "power.lock", "power.wake", "power.battery", "power.plugged", "power.batterybelow",
        "net.wifi.connect", "net.wifi.leave", "net.offline", "net.online",
        "idle.start", "idle.end",
        "startup",
        "media.play", "media.stop",
        "manual"
    };

    public static readonly string[] Conditions =
    {
        "time.window", "weekday", "app.running", "app.notrunning", "game.on", "game.off",
        "battery", "plugged", "device.connected", "net.wifi", "media.playing"
    };

    /// <summary>Built-in steps, run by the engine itself.</summary>
    public const string Notify = "auto.notify";
    public const string Wait = "auto.wait";
    public const string Open = "auto.open";
    public const string RunRule = "auto.runrule";
    public const string EnableRule = "auto.enable";
    public const string DisableRule = "auto.disable";
    public const string SetOutput = "auto.setoutput";

    public static readonly string[] BuiltInSteps = { Notify, Wait, Open, RunRule, EnableRule, DisableRule, SetOutput };

    /// <summary>Trigger types whose Target must be filled in.</summary>
    public static bool TriggerNeedsTarget(string type) => type is "app.start" or "app.close" or "app.focus"
        or "device.connect" or "device.disconnect" or "net.wifi.connect" or "net.wifi.leave";

    /// <summary>The watcher a trigger or condition type needs ("" for none).</summary>
    public static string WatcherOf(string type)
    {
        if (type.StartsWith("app.", StringComparison.Ordinal)) return "app";
        if (type.StartsWith("game.", StringComparison.Ordinal)) return "game";
        if (type is "device.connect" or "device.disconnect" or "device.connected") return "device";
        if (type == "audio.default") return "audio";
        if (type.StartsWith("usb.", StringComparison.Ordinal)) return "usb";
        if (type.StartsWith("time.", StringComparison.Ordinal) && type != "time.window") return "time";
        if (type is "power.unlock" or "power.lock" or "power.wake") return "session";
        if (type is "power.battery" or "power.plugged" or "power.batterybelow") return "battery";
        if (type.StartsWith("net.", StringComparison.Ordinal)) return "network";
        if (type.StartsWith("idle.", StringComparison.Ordinal)) return "idle";
        if (type.StartsWith("media.", StringComparison.Ordinal)) return "media";
        return "";
    }

    public static string NormalizeExe(string value)
    {
        value = (value ?? "").Trim().Trim('"');
        int slash = value.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) value = value[(slash + 1)..];
        value = value.ToLowerInvariant();
        if (value.Length > 0 && !value.EndsWith(".exe", StringComparison.Ordinal)) value += ".exe";
        return value;
    }
}
