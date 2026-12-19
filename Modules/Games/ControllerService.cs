using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace MultiKeyDashboard.Modules.Games;

/// <summary>A virtual Xbox 360 controller on the ViGEmBus driver (Nefarius.ViGEm.Client).</summary>
internal sealed class ViGEmPad : IPadSink
{
    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _pad;
    private readonly object _lock = new();
    private bool _disposed;

    /// <summary>Throws VigemBusNotFoundException when the driver is missing.</summary>
    public ViGEmPad()
    {
        _client = new ViGEmClient();
        try
        {
            _pad = _client.CreateXbox360Controller();
            _pad.AutoSubmitReport = false;
            _pad.Connect();
        }
        catch
        {
            _client.Dispose();
            throw;
        }
    }

    public void Submit(PadState s)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _pad.SetButtonsFull(s.Buttons);
            _pad.SetSliderValue(Xbox360Slider.LeftTrigger, s.LeftTrigger);
            _pad.SetSliderValue(Xbox360Slider.RightTrigger, s.RightTrigger);
            _pad.SetAxisValue(Xbox360Axis.LeftThumbX, s.LX);
            _pad.SetAxisValue(Xbox360Axis.LeftThumbY, s.LY);
            _pad.SetAxisValue(Xbox360Axis.RightThumbX, s.RX);
            _pad.SetAxisValue(Xbox360Axis.RightThumbY, s.RY);
            _pad.SubmitReport();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _pad.Disconnect(); } catch { }
            try { _client.Dispose(); } catch { }
        }
    }
}

/// <summary>Records reports instead of sending them (the hook self-test).</summary>
internal sealed class RecordingPad : IPadSink
{
    public readonly List<PadState> States = new();
    public void Submit(PadState state) { lock (States) States.Add(state); }
    public void Dispose() { }
}

/// <summary>
/// Keyboard and mouse to virtual Xbox 360 controller. Needs the ViGEmBus driver (Nefarius; the project is
/// archived and no longer developed, but its last release still works on Windows 10/11). The driver installer
/// is downloaded from the official GitHub release only when the user asks, its Authenticode signature
/// ("Nefarius Software Solutions e.U.") is checked, and it is run only when the app is elevated.
/// </summary>
internal sealed class ControllerService : IDisposable
{
    private const string ReleaseApi = "https://api.github.com/repos/nefarius/ViGEmBus/releases/latest";
    private const string FallbackInstaller = "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe";
    public const string ProjectPage = "https://github.com/nefarius/ViGEmBus";
    private static readonly string[] Signers = { "Nefarius Software Solutions e.U." };
    private static readonly Regex AssetName = new(@"^ViGEmBus_[\d.]+_x64_x86(_arm64)?\.exe$", RegexOptions.IgnoreCase);
    private const long MaxInstallerBytes = 50L * 1024 * 1024;

    private readonly ModuleContext _ctx;
    private readonly GamesHttp _http;
    private readonly Func<GamesSettings> _settings;
    private readonly Action _save;
    private ControllerEngine? _engine;
    private string _activeProfileName = "";
    private string _installState = "idle";   // idle, downloading, verifying, verified, installing, error
    private double _installProgress;
    private string _installMessage = "";
    private bool _watching;
    private System.Threading.Timer? _watchTimer;

    public ControllerService(ModuleContext ctx, GamesHttp http, Func<GamesSettings> settings, Action save)
    {
        _ctx = ctx;
        _http = http;
        _settings = settings;
        _save = save;
        EnsureProfiles();
    }

    private ControllerSettings Settings => _settings().Controller;
    public bool Active => _engine != null;

    private void EnsureProfiles()
    {
        var s = Settings;
        if (s.Profiles.Count == 0) s.Profiles.Add(ControllerMapper.DefaultProfile());
        if (!s.Profiles.Any(p => p.Id == s.ActiveProfile)) s.ActiveProfile = s.Profiles[0].Id;
    }

    // ---------- Driver ----------

    /// <summary>ViGEmBus service registered and its driver file present; version from the .sys file.</summary>
    public static (bool Installed, string Version) DriverStatus()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ViGEmBus");
            if (key == null) return (false, "");
            string sys = Path.Combine(Environment.SystemDirectory, "drivers", "ViGEmBus.sys");
            string version = File.Exists(sys) ? FileVersionInfo.GetVersionInfo(sys).FileVersion ?? "" : "";
            return (true, version);
        }
        catch
        {
            return (false, "");
        }
    }

    /// <summary>Downloads and verifies the installer; runs it when elevated. Background.</summary>
    public async Task InstallDriverAsync()
    {
        if (_installState is "downloading" or "verifying" or "installing") return;
        string dir = Path.Combine(_ctx.DataDirectory, "tools", "vigembus");
        string exe = Path.Combine(dir, "ViGEmBusSetup.exe");
        try
        {
            SetInstall("downloading", "Finding the latest ViGEmBus release\u2026", 0);
            string url = await FindInstallerUrlAsync().ConfigureAwait(false);
            await DownloadAsync(url, dir, exe).ConfigureAwait(false);

            SetInstall("verifying", "Checking the installer's signature\u2026", 1);
            string signer;
            string? error;
            // Hold the file open (no writers) from the check until the installer has started.
            using (var hold = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                error = GamesSignature.VerifySignature(exe, Signers, "Nefarius Software Solutions", out signer);
                if (error != null)
                {
                    hold.Dispose();
                    try { File.Delete(exe); } catch { }
                    SetInstall("error", "The installer failed the signature check and was deleted: " + error, 0);
                    return;
                }
                if (!_ctx.IsElevated)
                {
                    SetInstall("verified", $"Downloaded and verified (signed by {SimpleName(signer)}). Installing a driver needs administrator rights: run the installed app (it runs as administrator) and click Install again.", 1);
                    return;
                }
                SetInstall("installing", "The ViGEmBus setup is open. Follow its steps, then come back here.", 1);
                // Elevated app: the installer inherits admin rights (it needs them for the driver).
                using var process = Process.Start(new ProcessStartInfo { FileName = exe, WorkingDirectory = dir, UseShellExecute = false });
                hold.Dispose();
                if (process != null) await process.WaitForExitAsync().ConfigureAwait(false);
            }
            var (installed, version) = DriverStatus();
            SetInstall(installed ? "idle" : "error", installed ? $"ViGEmBus {version} is installed." : "The setup finished but ViGEmBus is not installed.", 0);
            if (installed) _ctx.Toast("ViGEmBus driver installed.", "success");
        }
        catch (Exception ex)
        {
            SetInstall("error", "Driver setup failed: " + ex.Message, 0);
        }
    }

    private async Task<string> FindInstallerUrlAsync()
    {
        try
        {
            using var doc = await _http.GetJsonAsync(ReleaseApi, CancellationToken.None).ConfigureAwait(false);
            foreach (var asset in doc.RootElement.Prop("assets").Items())
            {
                string name = asset.Str("name");
                string url = asset.Str("browser_download_url");
                if (AssetName.IsMatch(name) && url.StartsWith("https://github.com/nefarius/ViGEmBus/releases/download/", StringComparison.OrdinalIgnoreCase)) return url;
            }
        }
        catch
        {
            // GitHub API rate limit or offline: the last known release.
        }
        return FallbackInstaller;
    }

    private async Task DownloadAsync(string url, string dir, string destination)
    {
        GamesSignature.PrepareToolsDirectory(dir);
        string temp = destination + ".download";
        try { File.Delete(temp); } catch { }
        using var response = await _http.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var final = response.RequestMessage?.RequestUri;
        if (final?.Scheme != Uri.UriSchemeHttps || !(final.Host == "github.com" || final.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Unexpected download host: " + final?.Host);
        long? total = response.Content.Headers.ContentLength;
        if (total > MaxInstallerBytes) throw new InvalidOperationException("The download is unexpectedly large.");
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                var last = DateTime.MinValue;
                while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    done += read;
                    if (done > MaxInstallerBytes) throw new InvalidOperationException("The download is unexpectedly large.");
                    if (DateTime.UtcNow - last > TimeSpan.FromMilliseconds(250))
                    {
                        last = DateTime.UtcNow;
                        SetInstall("downloading", "Downloading the ViGEmBus installer\u2026", total > 0 ? done / (double)total : 0);
                    }
                }
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private static string SimpleName(string subject)
    {
        var m = Regex.Match(subject, @"CN=""?([^,""]+)");
        return m.Success ? m.Groups[1].Value : subject;
    }

    private void SetInstall(string state, string message, double progress)
    {
        _installState = state;
        _installMessage = message;
        _installProgress = progress;
        Post();
    }

    // ---------- On / off ----------

    /// <summary>UI thread.</summary>
    public void SetActive(bool on)
    {
        if (on == Active) { Post(); return; }
        if (!on)
        {
            Stop();
            _ctx.Toast("Controller mapping off.", "info");
            Post();
            return;
        }
        var s = Settings;
        EnsureProfiles();
        var profile = s.Profiles.First(p => p.Id == s.ActiveProfile);
        if (!DriverStatus().Installed)
        {
            _ctx.Toast("Install the ViGEmBus driver first (Games > Controller).", "error");
            Post();
            return;
        }
        IPadSink pad;
        try
        {
            pad = new ViGEmPad();
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not create the virtual controller: " + (ex is Nefarius.ViGEm.Client.Exceptions.VigemBusNotFoundException ? "the ViGEmBus driver was not found." : ex.Message), "error");
            Post();
            return;
        }
        var engine = new ControllerEngine(profile, pad, s.PanicKey, s.OnlyInGame);
        engine.Panic += () => _ctx.OnUi(() =>
        {
            Stop();
            _ctx.Notify("Controller mapping off", "The panic key turned it off.");
            Post();
        });
        if (!engine.Start())
        {
            _ctx.Toast(engine.Error ?? "Could not start the controller mapping.", "error");
            engine.Dispose();
            pad.Dispose();
            Post();
            return;
        }
        _engine = engine;
        _padSink = pad;
        _activeProfileName = profile.Name;
        string where = s.OnlyInGame && profile.GameExe.Length > 0 ? $" while {profile.GameExe} is in front" : "";
        _ctx.Toast($"Controller mapping on ({profile.Name}){where}. Panic key: {KeyName(s.PanicKey)}.", "success");
        Post();
    }

    private IPadSink? _padSink;

    private void Stop()
    {
        _engine?.Dispose();
        _engine = null;
        _padSink?.Dispose();
        _padSink = null;
    }

    // ---------- Profiles ----------

    public void SaveProfile(JsonElement payload)
    {
        var p = ModuleContext.Read<PadProfile>(payload);
        if (p == null) return;
        p.Name = (p.Name ?? "").Trim();
        if (p.Name.Length == 0) p.Name = "Profile";
        if (p.Name.Length > 40) p.Name = p.Name[..40];
        p.GameExe = Path.GetFileNameWithoutExtension((p.GameExe ?? "").Trim());
        p.Bindings = (p.Bindings ?? new()).Where(b => ControllerMapper.IsInput(b.Input) && ControllerMapper.IsOutput(b.Output))
            .GroupBy(b => b.Input + ">" + b.Output).Select(g => g.First()).Take(80).ToList();
        p.Sensitivity = Math.Clamp(p.Sensitivity, 0.1, 5);
        p.Curve = Math.Clamp(p.Curve, 0.3, 3);
        p.AntiDeadzone = Math.Clamp(p.AntiDeadzone, 0, 0.5);
        var s = Settings;
        if (string.IsNullOrEmpty(p.Id) || !s.Profiles.Any(x => x.Id == p.Id))
        {
            if (s.Profiles.Count >= 30) { _ctx.Toast("You can keep up to 30 profiles.", "error"); return; }
            p.Id = Guid.NewGuid().ToString("N")[..8];
            s.Profiles.Add(p);
        }
        else
        {
            s.Profiles[s.Profiles.FindIndex(x => x.Id == p.Id)] = p;
        }
        s.ActiveProfile = p.Id;
        _save();
        RestartIfActive();
        Post();
    }

    public void DeleteProfile(string id)
    {
        var s = Settings;
        if (s.Profiles.Count <= 1) { _ctx.Toast("Keep at least one profile.", "error"); return; }
        s.Profiles.RemoveAll(p => p.Id == id);
        EnsureProfiles();
        _save();
        RestartIfActive();
        Post();
    }

    public void SelectProfile(string id)
    {
        var s = Settings;
        if (!s.Profiles.Any(p => p.Id == id)) return;
        s.ActiveProfile = id;
        _save();
        RestartIfActive();
        Post();
    }

    public void SaveOptions(JsonElement p)
    {
        var s = Settings;
        if (p.TryGetProperty("panicKey", out _))
        {
            int vk = ModuleContext.GetInt(p, "panicKey", 0x7B);
            // No mouse-button codes and nothing a mapping uses as a modifier-only key.
            if (vk is >= 8 and <= 254 and not (0x10 or 0x11 or 0x12)) s.PanicKey = vk;
        }
        if (p.TryGetProperty("onlyInGame", out _)) s.OnlyInGame = ModuleContext.GetBool(p, "onlyInGame");
        _save();
        RestartIfActive();
        Post();
    }

    private void RestartIfActive()
    {
        if (!Active) return;
        Stop();
        SetActive(true);
    }

    // ---------- Self-test ----------

    /// <summary>
    /// About one second: hooks the keyboard, sends synthetic F24 (mapped to A) and F22 (panic) keys and checks that
    /// the mapping produced A, that F24 was swallowed (GetAsyncKeyState stays up) and that the panic key fired.
    /// No driver needed: reports go to a recorder. Background thread.
    /// </summary>
    public static object SelfTest()
    {
        const ushort F22 = 0x85, F23 = 0x86, F24 = 0x87;
        var profile = new PadProfile
        {
            Id = "selftest", Name = "Self-test", MouseStick = false,
            Bindings = new() { new PadBinding { Input = "key:" + F24, Output = "A" }, new PadBinding { Input = "key:" + F23, Output = "LS_UP" } }
        };
        var sink = new RecordingPad();
        bool panicked = false;
        var steps = new List<string>();
        var sw = Stopwatch.StartNew();
        using (var engine = new ControllerEngine(profile, sink, F22, onlyInGame: false))
        {
            engine.Panic += () => panicked = true;
            if (!engine.Start()) return new { ok = false, steps = new[] { "hook failed: " + engine.Error } };
            Thread.Sleep(100);
            GamesNative.SendKey(F24, true);
            GamesNative.SendKey(F23, true);
            Thread.Sleep(80);
            var held = engine.Last;
            bool swallowed = (GamesNative.GetAsyncKeyState(F24) & 0x8000) == 0;
            steps.Add($"F24 down -> buttons 0x{held.Buttons:X4} (A=0x1000), F23 -> LY {held.LY}");
            steps.Add("F24 swallowed (async state up): " + swallowed);
            GamesNative.SendKey(F24, false);
            GamesNative.SendKey(F23, false);
            Thread.Sleep(80);
            var released = engine.Last;
            steps.Add($"released -> buttons 0x{released.Buttons:X4}, LY {released.LY}");
            GamesNative.SendKey(F22, true);
            GamesNative.SendKey(F22, false);
            Thread.Sleep(80);
            steps.Add("panic key fired: " + panicked);
            bool ok = held.Buttons == 0x1000 && held.LY == 32767 && swallowed && released == PadState.Neutral && panicked;
            sw.Stop();
            steps.Add($"hooked for {sw.ElapsedMilliseconds} ms, {sink.States.Count} reports");
            return new { ok, steps };
        }
    }

    // ---------- Live view ----------

    public void Watch(bool on)
    {
        _watching = on;
        _watchTimer?.Dispose();
        _watchTimer = null;
        if (!on) return;
        _watchTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                if (!_watching || _engine == null || _ctx.ShouldThrottle) return;
                var s = _engine.Last;
                _ctx.Post("games.padState", new { s.Buttons, lt = s.LeftTrigger, rt = s.RightTrigger, lx = s.LX, ly = s.LY, rx = s.RX, ry = s.RY, gate = _engine.GateOpen });
            }
            catch
            {
                // Never throw from a timer.
            }
        }, null, 0, 66);
    }

    public static string KeyName(int vk) => vk switch
    {
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0x13 => "Pause", 0x91 => "Scroll Lock", 0x2D => "Insert", 0x2E => "Delete", 0x24 => "Home", 0x23 => "End",
        0x21 => "Page Up", 0x22 => "Page Down", 0x1B => "Esc",
        _ => "key " + vk
    };

    public void Post()
    {
        var s = Settings;
        var (installed, version) = DriverStatus();
        _ctx.Post("games.controller", new
        {
            driver = new { installed, version, projectPage = ProjectPage, archived = true },
            install = new { state = _installState, progress = _installProgress, message = _installMessage },
            elevated = _ctx.IsElevated,
            active = Active,
            activeProfileName = _activeProfileName,
            profiles = s.Profiles,
            activeProfile = s.ActiveProfile,
            panicKey = s.PanicKey,
            panicName = KeyName(s.PanicKey),
            onlyInGame = s.OnlyInGame,
            error = _engine?.Error
        });
    }

    public void Dispose()
    {
        _watchTimer?.Dispose();
        Stop();
    }
}
