using System.IO;
using System.Text.Json;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Devices;

/// <summary>A named pointer speed (1-20) that a macro key can switch to.</summary>
public sealed class SpeedPreset
{
    public string Name { get; set; } = "";
    public int Speed { get; set; } = 10;
}

/// <summary>
/// Mouse settings and speed presets, webcam settings and snapshots, printers and queues, and safe eject.
/// The page tells the host which tab is open ("devices.tab"); the mouse, printer and drive tabs are polled
/// every 3 s only while visible. Printer and eject changes happen only on a user's click or macro key.
/// </summary>
public sealed partial class DevicesModule
{
    private static readonly JsonSerializerOptions CompareJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private Timer? _toolTimer;
    private volatile string _tab = "";
    private int _toolBusy;
    private string _lastMouse = "";
    private string _lastPrinters = "";
    private string _lastDrives = "";
    private readonly object _camLock = new();
    private readonly Dictionary<string, (string Path, int Index, int Value, bool Auto)> _camPending = new();
    private bool _camWorker;
    private int _ejecting;

    internal static List<SpeedPreset> DefaultPresets() => new()
    {
        new() { Name = "Precision", Speed = 4 },
        new() { Name = "Normal", Speed = 10 },
        new() { Name = "Fast", Speed = 16 }
    };

    private void StartTools()
    {
        SanitizePresets(_settings);
        _ctx.RegisterAction("devices.mousespeed", MouseSpeedAction);
        _ctx.RegisterAction("devices.eject", EjectAction);
        _usb.Changed += () =>
        {
            if (_visible && _tab == "drives") _ = Task.Run(() => PostDrives(force: false));
        };
        _toolTimer = new Timer(_ => ToolTick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private void DisposeTools()
    {
        _toolTimer?.Dispose();
    }

    private static void SanitizePresets(Settings s)
    {
        s.SpeedPresets ??= DefaultPresets();
        s.SpeedPresets = s.SpeedPresets
            .Where(p => p != null)
            .Select(p => new SpeedPreset
            {
                Name = (p.Name ?? "").Trim() is { Length: > 0 } n ? (n.Length > 24 ? n[..24] : n) : "Preset",
                Speed = Math.Clamp(p.Speed, MouseSettings.MinSpeed, MouseSettings.MaxSpeed)
            })
            .Take(8)
            .ToList();
    }

    private void HandleTools(string type, JsonElement payload)
    {
        switch (type)
        {
            case "tab":
                _tab = ModuleContext.GetString(payload, "tab");
                UpdateToolTimer();
                if (_visible) _ = Task.Run(() => PostTab(force: true));
                break;

            // ----- mouse -----
            case "mouseGet":
                _ = Task.Run(() => PostMouse(force: true));
                break;
            case "mouseSet":
            {
                string key = ModuleContext.GetString(payload, "key");
                int value = ModuleContext.GetInt(payload, "value");
                bool on = ModuleContext.GetBool(payload, "on");
                _ = Task.Run(() =>
                {
                    string? error = key switch
                    {
                        "speed" => MouseSettings.SetSpeed(value),
                        "precision" => MouseSettings.SetPrecision(on),
                        "scrollLines" => MouseSettings.SetScrollLines(value),
                        "scrollChars" => MouseSettings.SetScrollChars(value),
                        "doubleClick" => MouseSettings.SetDoubleClick(value),
                        "swap" => MouseSettings.SetSwapped(on),
                        _ => "Unknown mouse setting."
                    };
                    if (error != null) _ctx.Toast(error, "error");
                    PostMouse(force: true);
                });
                break;
            }
            case "setPresets":
            {
                var incoming = payload.TryGetProperty("speedPresets", out var list) ? ModuleContext.Read<List<SpeedPreset>>(list) : null;
                if (incoming != null) _settings.SpeedPresets = incoming;
                if (payload.TryGetProperty("presetNotify", out _)) _settings.PresetNotify = ModuleContext.GetBool(payload, "presetNotify");
                SanitizePresets(_settings);
                _ctx.SaveSettings(_settings);
                PostSettings();
                break;
            }

            // ----- webcam -----
            case "camList":
                _ = Task.Run(() =>
                {
                    try
                    {
                        _ctx.Post("devices.cams", new { cameras = WebcamControl.List() });
                    }
                    catch (Exception ex)
                    {
                        _ctx.Post("devices.cams", new { cameras = Array.Empty<object>(), error = "Could not list cameras: " + ex.Message });
                    }
                });
                break;
            case "camGet":
            {
                string path = ModuleContext.GetString(payload, "path");
                int index = ModuleContext.GetInt(payload, "index");
                _ = Task.Run(() => PostCameraProps(path, index));
                break;
            }
            case "camSet":
                QueueCameraSet(ModuleContext.GetString(payload, "path"), ModuleContext.GetInt(payload, "index"),
                    ModuleContext.GetString(payload, "id"), ModuleContext.GetInt(payload, "value"), ModuleContext.GetBool(payload, "auto"),
                    ModuleContext.GetBool(payload, "refresh"));
                break;
            case "snapshot":
            {
                string data = ModuleContext.GetString(payload, "data");
                _ = Task.Run(() => SaveSnapshot(data));
                break;
            }
            case "openSnapshots":
                ReportError(UserLauncher.Open(SnapshotFolder(create: true)));
                break;
            case "openCameraSettings":
                ReportError(UserLauncher.Open("ms-settings:camera"));
                break;

            // ----- printers -----
            case "printersGet":
                _ = Task.Run(() => PostPrinters(force: true));
                break;
            case "printerAction":
                PrinterAction(ModuleContext.GetString(payload, "action"), ModuleContext.GetString(payload, "printer"),
                    (uint)Math.Max(0, ModuleContext.GetDouble(payload, "jobId")));
                break;
            case "openPrinters":
                ReportError(UserLauncher.Open("ms-settings:printers"));
                break;

            // ----- drives -----
            case "drivesGet":
                _ = Task.Run(() => PostDrives(force: true));
                break;
            case "eject":
                StartEject(ModuleContext.GetString(payload, "letter"), fromKey: false);
                break;
            case "openDrive":
            {
                string letter = ModuleContext.GetString(payload, "letter");
                if (letter.Length == 1 && char.IsAsciiLetter(letter[0])) ReportError(UserLauncher.Open(letter.ToUpperInvariant() + ":\\"));
                break;
            }
        }
    }

    // ---------- tab polling ----------

    private void UpdateToolTimer()
    {
        bool poll = _visible && _tab is "mouse" or "printers" or "drives";
        try { _toolTimer?.Change(poll ? 3000 : Timeout.Infinite, poll ? 3000 : Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    /// <summary>Called by the "watch" handler path too: the tab state depends on the view being visible.</summary>
    private void OnVisibilityChangedTools()
    {
        UpdateToolTimer();
        if (_visible && _tab.Length > 0) _ = Task.Run(() => PostTab(force: true));
    }

    private void ToolTick()
    {
        if (_disposed || !_visible) return;
        if (Interlocked.Exchange(ref _toolBusy, 1) == 1) return;
        try
        {
            PostTab(force: false);
        }
        catch
        {
            // Never throw from the timer.
        }
        finally
        {
            Interlocked.Exchange(ref _toolBusy, 0);
        }
    }

    private void PostTab(bool force)
    {
        switch (_tab)
        {
            case "mouse": PostMouse(force); break;
            case "printers": PostPrinters(force); break;
            case "drives": PostDrives(force); break;
        }
    }

    /// <summary>Posts only when something changed (or when forced), so the 3 s poll stays quiet.</summary>
    private bool Changed(ref string last, object payload, bool force)
    {
        string json = JsonSerializer.Serialize(payload, CompareJson);
        if (!force && json == last) return false;
        last = json;
        return true;
    }

    // ---------- mouse ----------

    private void PostMouse(bool force)
    {
        try
        {
            var state = MouseSettings.Read();
            if (Changed(ref _lastMouse, state, force)) _ctx.Post("devices.mouse", state);
        }
        catch (Exception ex)
        {
            _ctx.Post("devices.mouse", new { error = ex.Message });
        }
    }

    /// <summary>
    /// devices.mousespeed: target is a speed 1-20, "cycle" (next preset), "up"/"down" (one step), or a
    /// preset name. Runs on the keyboard thread, so the change itself goes to a worker.
    /// </summary>
    private string? MouseSpeedAction(string target)
    {
        target = (target ?? "").Trim();
        var presets = _settings.SpeedPresets.ToList();
        if (target.Length == 0) return "Choose a pointer speed (1-20) or cycle.";
        bool isNumber = int.TryParse(target, out int number);
        if (isNumber && (number < MouseSettings.MinSpeed || number > MouseSettings.MaxSpeed)) return "Pointer speed must be 1-20.";
        bool known = isNumber || target is "cycle" or "up" or "down"
            || presets.Any(p => p.Name.Equals(target, StringComparison.CurrentCultureIgnoreCase));
        if (!known) return $"Unknown pointer speed preset '{target}'.";
        if (target == "cycle" && presets.Count == 0) return "Add speed presets in Devices > Mouse first.";

        _ = Task.Run(() =>
        {
            try
            {
                int current = MouseSettings.Read().Speed;
                SpeedPreset? preset = null;
                int speed;
                switch (target)
                {
                    case "cycle":
                        preset = NextPreset(presets, current);
                        speed = preset.Speed;
                        break;
                    case "up":
                        speed = Math.Min(MouseSettings.MaxSpeed, current + 1);
                        break;
                    case "down":
                        speed = Math.Max(MouseSettings.MinSpeed, current - 1);
                        break;
                    default:
                        if (isNumber) speed = number;
                        else
                        {
                            preset = presets.First(p => p.Name.Equals(target, StringComparison.CurrentCultureIgnoreCase));
                            speed = preset.Speed;
                        }
                        break;
                }
                preset ??= presets.FirstOrDefault(p => p.Speed == speed);

                string? error = MouseSettings.SetSpeed(speed);
                if (error != null)
                {
                    _ctx.Notify("Pointer speed", error);
                    return;
                }
                string text = preset != null ? $"{preset.Name} · speed {speed} of 20" : $"Speed {speed} of 20";
                if (_settings.PresetNotify) _ctx.Notify("Pointer speed", text);
                _ctx.Toast("Pointer speed: " + text, "info");
                _ctx.Post("devices.speedChanged", new { speed, preset = preset?.Name });
                if (_visible) PostMouse(force: true);
            }
            catch (Exception ex)
            {
                _ctx.Notify("Pointer speed", ex.Message);
            }
        });
        return null;
    }

    /// <summary>The preset after the one matching the current speed; else the next faster one, else the first.</summary>
    internal static SpeedPreset NextPreset(List<SpeedPreset> presets, int current)
    {
        int at = presets.FindIndex(p => p.Speed == current);
        if (at >= 0) return presets[(at + 1) % presets.Count];
        var faster = presets.Where(p => p.Speed > current).OrderBy(p => p.Speed).FirstOrDefault();
        return faster ?? presets[0];
    }

    // ---------- webcam ----------

    private void PostCameraProps(string path, int index)
    {
        try
        {
            var (props, error) = WebcamControl.Read(path, index);
            _ctx.Post("devices.camProps", new { path, index, properties = props, error });
        }
        catch (Exception ex)
        {
            _ctx.Post("devices.camProps", new { path, index, properties = Array.Empty<object>(), error = ex.Message });
        }
    }

    /// <summary>Slider drags send many values: keep only the latest per property and apply them on one worker.</summary>
    private void QueueCameraSet(string path, int index, string id, int value, bool auto, bool refresh)
    {
        if (id.Length == 0) return;
        lock (_camLock)
        {
            _camPending[id] = (path, index, value, auto);
            if (_camWorker) return;
            _camWorker = true;
        }
        _ = Task.Run(() =>
        {
            string lastPath = path;
            int lastIndex = index;
            while (true)
            {
                KeyValuePair<string, (string Path, int Index, int Value, bool Auto)> item;
                lock (_camLock)
                {
                    if (_camPending.Count == 0)
                    {
                        _camWorker = false;
                        break;
                    }
                    item = _camPending.First();
                    _camPending.Remove(item.Key);
                }
                lastPath = item.Value.Path;
                lastIndex = item.Value.Index;
                string? error;
                try { error = WebcamControl.Set(item.Value.Path, item.Value.Index, item.Key, item.Value.Value, item.Value.Auto); }
                catch (Exception ex) { error = ex.Message; }
                if (error != null)
                {
                    _ctx.Toast(error, "error");
                    refresh = true;
                }
            }
            // Auto toggles and errors change other values: send the camera's real state back.
            if (refresh) PostCameraProps(lastPath, lastIndex);
        });
    }

    private static string SnapshotFolder(bool create)
    {
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(pictures))
            pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        string folder = Path.Combine(pictures, "MultiKey Dashboard");
        if (create) Directory.CreateDirectory(folder);
        return folder;
    }

    private void SaveSnapshot(string dataUrl)
    {
        const string prefix = "data:image/png;base64,";
        try
        {
            if (!dataUrl.StartsWith(prefix, StringComparison.Ordinal) || dataUrl.Length > 60_000_000)
                throw new InvalidOperationException("The snapshot was not a PNG image.");
            byte[] bytes = Convert.FromBase64String(dataUrl[prefix.Length..]);
            if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G')
                throw new InvalidOperationException("The snapshot was not a PNG image.");

            string folder = SnapshotFolder(create: true);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            string file = Path.Combine(folder, $"Webcam {stamp}.png");
            for (int n = 2; File.Exists(file); n++) file = Path.Combine(folder, $"Webcam {stamp} ({n}).png");
            File.WriteAllBytes(file, bytes);
            _ctx.Post("devices.snapshotSaved", new { path = file, name = Path.GetFileName(file), folder, size = bytes.Length });
            _ctx.Toast("Snapshot saved to Pictures\\MultiKey Dashboard.", "success");
        }
        catch (Exception ex)
        {
            _ctx.Post("devices.snapshotSaved", new { error = ex.Message });
            _ctx.Toast("Could not save the snapshot: " + ex.Message, "error");
        }
    }

    // ---------- printers ----------

    private void PostPrinters(bool force)
    {
        var (printers, jobs, error) = PrinterService.Read();
        var payload = new { printers, jobs, error, elevated = _ctx.IsElevated };
        if (Changed(ref _lastPrinters, payload, force)) _ctx.Post("devices.printers", payload);
    }

    private void PrinterAction(string action, string printer, uint jobId)
    {
        if (printer.Length == 0) return;
        _ = Task.Run(() =>
        {
            string? error = action switch
            {
                "setDefault" => PrinterService.SetDefault(printer),
                "testPage" => PrinterService.PrintTestPage(printer),
                "pausePrinter" => PrinterService.PausePrinter(printer),
                "resumePrinter" => PrinterService.ResumePrinter(printer),
                "pauseJob" => PrinterService.PauseJob(printer, jobId),
                "resumeJob" => PrinterService.ResumeJob(printer, jobId),
                "cancelJob" => PrinterService.CancelJob(printer, jobId),
                _ => "Unknown printer action."
            };
            if (error != null) _ctx.Toast(error, "error");
            else
            {
                string done = action switch
                {
                    "setDefault" => $"{printer} is now the default printer.",
                    "testPage" => $"Test page sent to {printer}.",
                    "pausePrinter" => $"{printer} is paused.",
                    "resumePrinter" => $"{printer} resumed.",
                    "pauseJob" => "Print job paused.",
                    "resumeJob" => "Print job resumed.",
                    _ => "Print job cancelled."
                };
                _ctx.Toast(done, "success");
            }
            _ctx.Post("devices.printerActionDone", new { action, printer, jobId, error });
            PostPrinters(force: true);
        });
    }

    // ---------- drives ----------

    private void PostDrives(bool force)
    {
        try
        {
            var drives = DriveEject.List();
            var payload = new { drives };
            if (Changed(ref _lastDrives, payload, force)) _ctx.Post("devices.drives", payload);
        }
        catch (Exception ex)
        {
            _ctx.Post("devices.drives", new { drives = Array.Empty<object>(), error = ex.Message });
        }
    }

    /// <summary>devices.eject: target is a drive letter or "all". Returns at once; the result is a notification.</summary>
    private string? EjectAction(string target)
    {
        target = (target ?? "").Trim().TrimEnd(':', '\\');
        if (!target.Equals("all", StringComparison.OrdinalIgnoreCase) && (target.Length != 1 || !char.IsAsciiLetter(target[0])))
            return "Give a drive letter (such as E) or all.";
        return StartEject(target, fromKey: true);
    }

    private string? StartEject(string target, bool fromKey)
    {
        if (Interlocked.Exchange(ref _ejecting, 1) == 1)
        {
            const string busy = "An eject is already in progress.";
            if (!fromKey) _ctx.Toast(busy, "info");
            return busy;
        }
        _ctx.Post("devices.ejecting", new { target });
        _ = Task.Run(() =>
        {
            var messages = new List<string>();
            var ejected = new List<string>();
            try
            {
                var drives = DriveEject.List();
                List<RemovableDrive> targets;
                if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    // One request per disk; partitions on the same disk go together.
                    targets = drives.Where(d => d.CanEject).GroupBy(d => d.DiskNumber).Select(g => g.First()).ToList();
                    if (targets.Count == 0) messages.Add("No removable drives to eject.");
                }
                else
                {
                    var drive = drives.FirstOrDefault(d => d.Letter.Equals(target, StringComparison.OrdinalIgnoreCase));
                    targets = drive != null ? new List<RemovableDrive> { drive } : new List<RemovableDrive>();
                    if (drive == null) messages.Add($"{target.ToUpperInvariant()}: is not a removable drive that is plugged in.");
                }

                foreach (var drive in targets)
                {
                    string letters = string.Join(", ", new[] { drive.Letter }.Concat(drive.Siblings).Select(l => l + ":"));
                    string? error = DriveEject.Eject(drive.Letter);
                    if (error == null)
                    {
                        ejected.Add(letters);
                        string name = drive.Label.Length > 0 ? $"{drive.Label} ({letters})" : letters;
                        messages.Add($"{name} can be removed safely.");
                    }
                    else
                    {
                        messages.Add(error);
                    }
                }
            }
            catch (Exception ex)
            {
                messages.Add("Eject failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _ejecting, 0);
            }

            string text = string.Join("\n", messages);
            bool ok = ejected.Count > 0 && ejected.Count == messages.Count;
            _ctx.Post("devices.ejectDone", new { target, ok, message = text, ejected });
            _ctx.Toast(text.Replace("\n", " "), ok ? "success" : "error");
            if (fromKey || !_visible) _ctx.Notify(ok ? "Safe to remove" : "Eject", text);
            PostDrives(force: true);
        });
        return null;
    }
}
