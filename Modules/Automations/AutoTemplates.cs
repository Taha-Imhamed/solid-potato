namespace MultiKeyDashboard.Modules.Automations;

/// <summary>A starter rule for the gallery. <see cref="Needs"/> lists the action types it uses.</summary>
internal sealed class AutoTemplate
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Icon { get; init; } = "lightning";
    /// <summary>What the user still has to choose in the editor ("" when the rule is complete).</summary>
    public string Todo { get; init; } = "";
    public string[] Needs { get; init; } = Array.Empty<string>();
    public AutoRule Rule { get; init; } = new();
}

internal static class AutoTemplates
{
    private static AutoStep Step(string type, string target, string label) => new() { Type = type, Target = target, Label = label };

    public static List<AutoTemplate> All() => new()
    {
        new AutoTemplate
        {
            Id = "game-mode", Icon = "gamepad-2", Needs = new[] { "games.gamemode" },
            Title = "When a game starts: Game mode on",
            Description = "Turns Game mode on when the game you choose starts.",
            Todo = "Choose the game's app.",
            Rule = new AutoRule
            {
                Name = "Game mode when my game starts",
                Trigger = new AutoTrigger { Type = "app.start" },
                Steps = { Step("games.gamemode", "on", "Game mode on") },
                CooldownSeconds = 30
            }
        },
        new AutoTemplate
        {
            Id = "headset-output", Icon = "headphones", Needs = new[] { AutoTypes.SetOutput },
            Title = "When my headset connects: make it the output",
            Description = "Switches the sound to your headset as soon as it connects.",
            Todo = "Choose your headset.",
            Rule = new AutoRule
            {
                Name = "Headset becomes the output",
                Trigger = new AutoTrigger { Type = "device.connect", Kind = "audio" },
                Steps = { Step(AutoTypes.SetOutput, "", "Make it the sound output") },
                CooldownSeconds = 5
            }
        },
        new AutoTemplate
        {
            Id = "dark-23", Icon = "moon", Needs = new[] { "system.toggle" },
            Title = "At 23:00: dark mode",
            Description = "Switches between dark and light at 23:00. The action is a toggle: start from the light theme.",
            Rule = new AutoRule
            {
                Name = "Dark mode at 23:00",
                Trigger = new AutoTrigger { Type = "time.at", Time = "23:00" },
                Steps = { Step("system.toggle", "darkmode", "Toggle dark mode") }
            }
        },
        new AutoTemplate
        {
            Id = "obs-replay", Icon = "radio", Needs = new[] { "streaming.replay" },
            Title = "When OBS starts: start replay buffer",
            Description = "Waits a few seconds for OBS to load, then starts the replay buffer.",
            Rule = new AutoRule
            {
                Name = "Replay buffer when OBS starts",
                Trigger = new AutoTrigger { Type = "app.start", Target = "obs64.exe", Label = "OBS Studio" },
                Steps = { Step(AutoTypes.Wait, "10", "Wait 10 s"), Step("streaming.replay", "start", "OBS: start replay buffer") },
                CooldownSeconds = 60
            }
        },
        new AutoTemplate
        {
            Id = "keyboard-toast", Icon = "keyboard", Needs = new[] { AutoTypes.Notify },
            Title = "When I plug in my second keyboard: toast",
            Description = "Shows a notification when a USB device is plugged in.",
            Todo = "Choose the keyboard, or leave it on any USB device.",
            Rule = new AutoRule
            {
                Name = "Second keyboard plugged in",
                Trigger = new AutoTrigger { Type = "usb.plug" },
                Steps = { Step(AutoTypes.Notify, "Second keyboard connected", "") },
                CooldownSeconds = 5
            }
        },
        new AutoTemplate
        {
            Id = "idle-pause", Icon = "pause", Needs = new[] { "media" },
            Title = "When idle 10 min: pause media",
            Description = "Presses Play / Pause after 10 minutes without input, only if something is playing.",
            Rule = new AutoRule
            {
                Name = "Pause media when idle",
                Trigger = new AutoTrigger { Type = "idle.start", Minutes = 10 },
                Conditions = { new AutoCondition { Type = "media.playing" } },
                Steps = { Step("media", "playpause", "Play / Pause") }
            }
        },
        new AutoTemplate
        {
            Id = "lock-pause", Icon = "lock", Needs = new[] { "media" },
            Title = "When I lock the PC: pause media",
            Description = "Presses Play / Pause when you lock the PC, only if something is playing.",
            Rule = new AutoRule
            {
                Name = "Pause media when locked",
                Trigger = new AutoTrigger { Type = "power.lock" },
                Conditions = { new AutoCondition { Type = "media.playing" } },
                Steps = { Step("media", "playpause", "Play / Pause") }
            }
        },
        new AutoTemplate
        {
            Id = "battery-low", Icon = "battery-low", Needs = new[] { AutoTypes.Notify },
            Title = "When the battery is below 20%: notify",
            Description = "Shows a notification when the battery drops below 20% while unplugged.",
            Rule = new AutoRule
            {
                Name = "Battery below 20%",
                Trigger = new AutoTrigger { Type = "power.batterybelow", Percent = 20 },
                Steps = { Step(AutoTypes.Notify, "Battery is below 20%. Plug in the charger.", "") }
            }
        },
        new AutoTemplate
        {
            Id = "internet-lost", Icon = "wifi-off", Needs = new[] { AutoTypes.Notify },
            Title = "When the internet is lost: notify",
            Description = "Shows a notification when the internet connection drops.",
            Rule = new AutoRule
            {
                Name = "Internet lost",
                Trigger = new AutoTrigger { Type = "net.offline" },
                Steps = { Step(AutoTypes.Notify, "The internet connection was lost.", "") },
                CooldownSeconds = 60
            }
        }
    };
}
