using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace MultiKeyDashboard.Modules.Discord;

/// <summary>
/// Chat &amp; calls: Discord mute / deafen / push-to-talk / disconnect through Discord's own keybinds
/// (sent with SendInput), call status from Windows' microphone usage records, and favourite voice
/// channels opened through discord:// links. Discord's RPC voice control needs the rpc.voice.write
/// scope, which Discord only grants to approved apps, so it is not used.
/// </summary>
public sealed class DiscordModule : IAppModule
{
    private ModuleContext _ctx = null!;
    private DiscordSettings _settings = new();
    private readonly object _lock = new();

    // Key presses go through one worker thread so press/release order is kept and the keyboard
    // thread never waits for the process check.
    private readonly BlockingCollection<Action> _queue = new();
    private Thread? _worker;

    private System.Threading.Timer? _pollTimer;
    private bool _visible;
    private DiscordProbe? _probe;
    private int _probing;

    private List<ushort>? _pttHeld;
    private System.Threading.Timer? _pttWatchdog;
    private const int PttMaxHoldMs = 120_000;

    private CancellationTokenSource? _teachCts;

    public string Id => "discord";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<DiscordSettings>();
        _settings.Channels ??= new();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Discord keys" };
        _worker.Start();

        context.RegisterAction("discord.mute", _ => Toggle("mute"));
        context.RegisterAction("discord.deafen", _ => Toggle("deafen"));
        context.RegisterAction("discord.disconnect", _ => Toggle("disconnect"));
        context.RegisterAction("discord.ptt", _ => PttPress(), _ => PttRelease());
        context.RegisterAction("discord.channel", OpenChannelAction);

        // One background check so the first macro press already knows whether Discord runs.
        RefreshStatusAsync();
    }

    public void OnPageReady()
    {
        PostState();
        RefreshStatusAsync();
    }

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                RefreshStatusAsync();
                break;
            case "watch":
                SetWatching(ModuleContext.GetBool(payload, "on"));
                break;
            case "setCombo":
                SetCombo(ModuleContext.GetString(payload, "which"), ModuleContext.GetString(payload, "combo"));
                break;
            case "send":
            {
                string which = ModuleContext.GetString(payload, "which");
                string? error = which == "ptt" ? TestPtt() : Toggle(which, fromUi: true);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "teach":
                Teach(ModuleContext.GetString(payload, "which"), Math.Clamp(ModuleContext.GetInt(payload, "delay", 3), 1, 10));
                break;
            case "cancelTeach":
                _teachCts?.Cancel();
                break;
            case "setState":
                lock (_lock)
                {
                    _settings.Muted = ModuleContext.GetBool(payload, "muted");
                    _settings.Deafened = ModuleContext.GetBool(payload, "deafened");
                }
                Save();
                PostState();
                break;
            case "addChannel":
                AddChannel(ModuleContext.GetString(payload, "name"), ModuleContext.GetString(payload, "link"));
                break;
            case "renameChannel":
            {
                var ch = _settings.Channels.FirstOrDefault(c => c.Id == ModuleContext.GetString(payload, "id"));
                string name = ModuleContext.GetString(payload, "name").Trim();
                if (ch != null && name.Length > 0)
                {
                    ch.Name = name.Length > 60 ? name[..60] : name;
                    Save();
                    PostState();
                }
                break;
            }
            case "removeChannel":
                _settings.Channels.RemoveAll(c => c.Id == ModuleContext.GetString(payload, "id"));
                Save();
                PostState();
                break;
            case "openChannel":
            {
                var ch = _settings.Channels.FirstOrDefault(c => c.Id == ModuleContext.GetString(payload, "id"));
                string? error = ch == null ? "Channel not found." : OpenChannel(ch.Link);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "openDiscord":
            {
                string? error = OpenDiscord();
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
            case "openSettings":
                OpenDiscordSettings();
                break;
            case "debugSimulateClosed":
                // Test copies only (MKD_DATA_DIR): exercise the "Discord not running" paths.
                if (!ModuleHost.IsTestInstance) break;
                DiscordStatus.SimulateClosed = ModuleContext.GetBool(payload, "on");
                RefreshStatusAsync();
                break;
        }
    }

    // ---------- Status ----------

    private void SetWatching(bool on)
    {
        _visible = on;
        _pollTimer?.Dispose();
        _pollTimer = null;
        if (on)
        {
            _pollTimer = new System.Threading.Timer(_ => RefreshStatusAsync(), null, 0, 2000);
        }
    }

    private void RefreshStatusAsync()
    {
        if (Interlocked.Exchange(ref _probing, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var probe = DiscordStatus.Probe();
                bool changed = _probe == null || !probe.Equals(_probe);
                _probe = probe;
                if (changed) _ctx.Post("discord.status", StatusPayload());
            }
            catch
            {
                // Never throw from background work.
            }
            finally
            {
                Interlocked.Exchange(ref _probing, 0);
            }
        });
    }

    private object StatusPayload()
    {
        var p = _probe;
        return new
        {
            known = p != null,
            running = p?.Running ?? false,
            flavor = p?.Flavor,
            micInUse = p?.MicInUse,
            micSince = p?.MicSince ?? 0,
            protocolRegistered = ProtocolRegistered()
        };
    }

    private void PostState()
    {
        DiscordSettings s;
        lock (_lock) s = _settings;
        _ctx.Post("discord.state", new
        {
            muteCombo = s.MuteCombo,
            deafenCombo = s.DeafenCombo,
            pttCombo = s.PttCombo,
            disconnectCombo = s.DisconnectCombo,
            muted = s.Muted,
            deafened = s.Deafened,
            pttHeld = _pttHeld != null,
            channels = s.Channels.Select(c => new { c.Id, c.Name, c.Link, valid = DiscordStatus.ToAppLink(c.Link, out _, out _) != null }),
            defaults = new
            {
                mute = DiscordKeys.DefaultMute,
                deafen = DiscordKeys.DefaultDeafen,
                ptt = DiscordKeys.SuggestedPtt,
                disconnect = DiscordKeys.SuggestedDisconnect
            }
        });
        if (_probe != null) _ctx.Post("discord.status", StatusPayload());
    }

    private void Save() => _ctx.OnUi(() => _ctx.SaveSettings(_settings));

    // ---------- Keybinds ----------

    private string ComboFor(string which)
    {
        lock (_lock)
        {
            return which switch
            {
                "mute" => _settings.MuteCombo,
                "deafen" => _settings.DeafenCombo,
                "ptt" => _settings.PttCombo,
                "disconnect" => _settings.DisconnectCombo,
                _ => ""
            };
        }
    }

    private static string Label(string which) => which switch
    {
        "mute" => "Toggle mute",
        "deafen" => "Toggle deafen",
        "ptt" => "Push to talk",
        "disconnect" => "Disconnect",
        _ => which
    };

    private void SetCombo(string which, string combo)
    {
        combo = combo.Trim();
        string normalized = "";
        if (combo.Length > 0)
        {
            string? error = KeySender.TryParse(combo, out _);
            if (error != null)
            {
                _ctx.Toast(error, "error");
                PostState();
                return;
            }
            normalized = KeySender.Normalize(combo) ?? combo;
        }
        else if (which is "mute" or "deafen")
        {
            _ctx.Toast(Label(which) + " needs a key combination.", "error");
            PostState();
            return;
        }

        lock (_lock)
        {
            switch (which)
            {
                case "mute": _settings.MuteCombo = normalized; break;
                case "deafen": _settings.DeafenCombo = normalized; break;
                case "ptt": _settings.PttCombo = normalized; break;
                case "disconnect": _settings.DisconnectCombo = normalized; break;
                default: return;
            }
        }
        Save();
        PostState();
    }

    /// <summary>Returns an error when Discord is known not to be running (checked in the last few seconds).</summary>
    private string? KnownNotRunning()
    {
        if (DiscordStatus.TryCached(4000, out bool running) && !running) return "Discord is not running.";
        return null;
    }

    /// <summary>Sends a toggle keybind (mute, deafen, disconnect). Safe on the keyboard thread.</summary>
    private string? Toggle(string which, bool fromUi = false)
    {
        string combo = ComboFor(which);
        if (string.IsNullOrWhiteSpace(combo)) return $"Set the {Label(which)} key combination in Chat & calls first.";
        string? error = KeySender.TryParse(combo, out var keys);
        if (error != null) return error;
        error = KnownNotRunning();
        if (error != null)
        {
            RefreshStatusAsync();
            return error;
        }

        _queue.Add(() =>
        {
            if (!EnsureRunning()) return;
            KeySender.Tap(keys);
            lock (_lock)
            {
                if (which == "mute")
                {
                    if (_settings.Deafened) { _settings.Deafened = false; _settings.Muted = false; }
                    else _settings.Muted = !_settings.Muted;
                }
                else if (which == "deafen")
                {
                    _settings.Deafened = !_settings.Deafened;
                }
            }
            if (which is "mute" or "deafen") Save();
            PostState();
            if (fromUi) _ctx.Toast($"Sent {Label(which)} ({combo}).", "success");
        });
        return null;
    }

    /// <summary>Worker-thread check; notifies when Discord isn't running so the key isn't sent into another app.</summary>
    private bool EnsureRunning()
    {
        if (DiscordStatus.TryCached(1500, out bool running) && running) return true;
        var probe = DiscordStatus.Probe();
        if (!probe.Equals(_probe))
        {
            _probe = probe;
            _ctx.Post("discord.status", StatusPayload());
        }
        if (probe.Running) return true;
        _ctx.Toast("Discord is not running.", "error");
        if (!_visible) _ctx.Notify("Chat & calls", "Discord is not running, so the keybind was not sent.");
        return false;
    }

    private string? PttPress()
    {
        string combo = ComboFor("ptt");
        if (string.IsNullOrWhiteSpace(combo)) return "Set the Push to talk key combination in Chat & calls first.";
        string? error = KeySender.TryParse(combo, out var keys);
        if (error != null) return error;
        error = KnownNotRunning();
        if (error != null) return error;

        _queue.Add(() =>
        {
            if (_pttHeld != null) return;
            if (!EnsureRunning()) return;
            KeySender.Down(keys);
            _pttHeld = keys;
            // Safety net: never leave keys held down (e.g. a release that never arrives).
            _pttWatchdog?.Dispose();
            _pttWatchdog = new System.Threading.Timer(_ => PttRelease(), null, PttMaxHoldMs, Timeout.Infinite);
            PostState();
        });
        return null;
    }

    private string? PttRelease()
    {
        _queue.Add(() =>
        {
            _pttWatchdog?.Dispose();
            _pttWatchdog = null;
            var held = _pttHeld;
            if (held == null) return;
            _pttHeld = null;
            KeySender.Up(held);
            PostState();
        });
        return null;
    }

    /// <summary>The UI test for push-to-talk: hold for 1.5 s, then let go.</summary>
    private string? TestPtt()
    {
        string? error = PttPress();
        if (error != null) return error;
        _ = Task.Delay(1500).ContinueWith(_ => PttRelease(), TaskScheduler.Default);
        _ctx.Toast("Holding push to talk for 1.5 s.", "info");
        return null;
    }

    /// <summary>
    /// Sends a combination after a countdown, so the user can click "Record keybind" in Discord
    /// first. Useful for keys a keyboard doesn't have (F13-F24).
    /// </summary>
    private void Teach(string which, int seconds)
    {
        string combo = ComboFor(which);
        if (KeySender.TryParse(combo, out var keys) is { } error)
        {
            _ctx.Toast(error, "error");
            return;
        }
        _teachCts?.Cancel();
        var cts = new CancellationTokenSource();
        _teachCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                for (int left = seconds; left > 0; left--)
                {
                    _ctx.Post("discord.teach", new { which, left, combo });
                    await Task.Delay(1000, cts.Token).ConfigureAwait(false);
                }
                _queue.Add(() =>
                {
                    if (which == "ptt")
                    {
                        // Discord's recorder takes the combination on key-down; hold briefly like a person would.
                        KeySender.Down(keys);
                        Thread.Sleep(120);
                        KeySender.Up(keys);
                    }
                    else
                    {
                        KeySender.Tap(keys);
                    }
                });
                _ctx.Post("discord.teach", new { which, left = 0, combo, sent = true });
            }
            catch (OperationCanceledException)
            {
                _ctx.Post("discord.teach", new { which, left = 0, combo, cancelled = true });
            }
        });
    }

    // ---------- Channels and opening Discord ----------

    private void AddChannel(string name, string link)
    {
        link = link.Trim();
        if (DiscordStatus.ToAppLink(link, out string guild, out string channel) == null)
        {
            _ctx.Toast("That isn't a Discord channel link. Right-click a voice channel → Copy Link.", "error");
            return;
        }
        if (_settings.Channels.Any(c => DiscordStatus.ToAppLink(c.Link, out _, out string ch) != null && ch == channel))
        {
            _ctx.Toast("That channel is already saved.", "info");
            return;
        }
        name = name.Trim();
        if (name.Length == 0) name = guild == "@me" ? "Direct message call" : "Voice channel " + channel[^4..];
        if (name.Length > 60) name = name[..60];
        _settings.Channels.Add(new DiscordChannel
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Name = name,
            Link = $"https://discord.com/channels/{guild}/{channel}"
        });
        Save();
        PostState();
        _ctx.Toast("Channel saved.", "success");
    }

    private string? OpenChannelAction(string target)
    {
        // The target is a channel link; a saved channel id also works.
        var saved = _settings.Channels.FirstOrDefault(c => c.Id == target);
        string link = saved?.Link ?? target;
        if (DiscordStatus.ToAppLink(link, out _, out _) == null) return "Not a Discord channel link.";
        _ = Task.Run(() =>
        {
            string? error = OpenChannel(link);
            if (error != null) _ctx.Toast(error, "error");
        });
        return null;
    }

    private static string? OpenChannel(string link)
    {
        string? app = DiscordStatus.ToAppLink(link, out _, out _);
        if (app == null) return "Not a Discord channel link.";
        if (!ProtocolRegistered()) return UserLauncher.Open(link.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? link : "https://" + link);
        return UserLauncher.Open(app);
    }

    private static string? OpenDiscord()
    {
        if (ProtocolRegistered()) return UserLauncher.Open("discord://");
        string? exe = ActionExecutor.ResolveCommonApp("discord");
        return exe != null ? UserLauncher.Open(exe) : "Discord doesn't seem to be installed.";
    }

    /// <summary>
    /// Discord has no link to its settings page, but Ctrl+, opens User Settings. Bring Discord to the
    /// front, then send Ctrl+, only if a Discord window really is in the foreground.
    /// </summary>
    private void OpenDiscordSettings()
    {
        string? error = OpenDiscord();
        if (error != null)
        {
            _ctx.Toast(error, "error");
            return;
        }
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                if (!ForegroundIsDiscord()) continue;
                await Task.Delay(200).ConfigureAwait(false);
                if (KeySender.TryParse("Ctrl+Comma", out var keys) == null) _queue.Add(() => KeySender.Tap(keys));
                return;
            }
            _ctx.Toast("Discord opened. Open User Settings (gear icon) → Keybinds.", "info");
        });
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private static bool ForegroundIsDiscord()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.StartsWith("Discord", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool ProtocolRegistered()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"discord\shell\open\command");
            return key?.GetValue(null) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    // ---------- Worker ----------

    private void WorkerLoop()
    {
        try
        {
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { work(); }
                catch { /* A failed send must not stop the worker. */ }
            }
        }
        catch
        {
            // Disposed.
        }
    }

    public void Dispose()
    {
        _pollTimer?.Dispose();
        _teachCts?.Cancel();
        _pttWatchdog?.Dispose();
        var held = _pttHeld;
        _pttHeld = null;
        if (held != null)
        {
            try { KeySender.Up(held); } catch { }
        }
        _queue.CompleteAdding();
        _worker?.Join(500);
    }
}
