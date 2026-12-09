using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Security;

internal sealed class SecuritySettings
{
    /// <summary>Tray notification when an app starts using the camera or microphone.</summary>
    public bool CamMicAlerts { get; set; }
    /// <summary>Tray notification on failed sign-ins (needs administrator).</summary>
    public bool SignInAlerts { get; set; }
}

internal sealed class SecurityIssue
{
    public string Id { get; init; } = "";
    /// <summary>bad, warn or info. Only bad and warn lower the overall state.</summary>
    public string Severity { get; init; } = "info";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    /// <summary>A page the "Fix" button opens (see the "open" message), or null.</summary>
    public string? Fix { get; init; }
}

/// <summary>
/// Security view: Defender and other antivirus status, quick scan and definition updates, firewall profiles,
/// apps using the camera or microphone, failed sign-ins, and cheap checks (pending reboot, SmartScreen, UAC,
/// BitLocker), summarised as "Protected" or "Needs attention".
///
/// Cost: status is read only when the page asks (view shown, Refresh, after a scan). Camera/microphone use is
/// watched with registry change notifications and failed sign-ins with an EventLogWatcher, each only while the
/// view is visible or its tray alert is on. Nothing polls.
/// </summary>
public sealed class SecurityModule : IAppModule
{
    private static readonly Dictionary<string, string> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["security"] = "windowsdefender:",
        ["virus"] = "windowsdefender://threat",
        ["firewall"] = "windowsdefender://network",
        ["appbrowser"] = "windowsdefender://appbrowser",
        ["device"] = "windowsdefender://devicesecurity",
        ["update"] = "ms-settings:windowsupdate",
        ["camera"] = "ms-settings:privacy-webcam",
        ["microphone"] = "ms-settings:privacy-microphone",
        ["signin"] = "ms-settings:signinoptions",
        ["encryption"] = "ms-settings:deviceencryption"
    };

    private ModuleContext _ctx = null!;
    private SecuritySettings _settings = new();
    private readonly DefenderService _defender = new();
    private PrivacyMonitor _privacy = null!;
    private readonly SignInMonitor _signIns = new();
    private volatile bool _viewWatch;
    private volatile bool _disposed;
    private int _statusBusy;

    private readonly object _notifyLock = new();
    private DateTime _lastSignInNotify = DateTime.MinValue;
    private int _suppressedSignIns;
    private bool _flushScheduled;

    public string Id => "security";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<SecuritySettings>();
        _privacy = new PrivacyMonitor(context.IconsDirectory, path => _ctx.Icons.GetAutoIconUrl("launch", path));
        _privacy.Changed += OnPrivacyChanged;
        _signIns.Failed += OnSignInFailed;
        RegisterActions();
        // Watchers start in the background so Start never blocks on the registry or the event log.
        Task.Run(UpdateWatchers);
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "watch":
                _viewWatch = ModuleContext.GetBool(payload, "view");
                Task.Run(UpdateWatchers);
                break;

            case "get":
                PostSettings();
                break;

            case "refresh":
                Task.Run(PostStatus);
                Task.Run(PostPrivacy);
                Task.Run(PostSignIns);
                break;

            case "status":
                Task.Run(PostStatus);
                break;

            case "privacy":
                Task.Run(PostPrivacy);
                break;

            case "signins":
                Task.Run(PostSignIns);
                break;

            case "scan":
            {
                string kind = ModuleContext.GetString(payload, "kind") == "update" ? "update" : "quick";
                bool dryRun = ModuleContext.GetBool(payload, "dryRun");
                string? error = StartJob(kind, dryRun, fromKey: false, out string? plan);
                if (dryRun) _ctx.Post("security.dryRun", new { kind, error, plan });
                else if (error != null) _ctx.Toast(error, "error");
                break;
            }

            case "cancelScan":
                Task.Run(() =>
                {
                    string? error = _defender.Cancel(_ctx.IsElevated);
                    if (error != null) _ctx.Toast(error, "error");
                });
                break;

            case "saveSettings":
            {
                var incoming = ModuleContext.Read<SecuritySettings>(payload);
                if (incoming == null) break;
                _settings = incoming;
                _ctx.SaveSettings(_settings);
                PostSettings();
                Task.Run(UpdateWatchers);
                break;
            }

            case "open":
            {
                string page = ModuleContext.GetString(payload, "page");
                string? error = OpenPage(page);
                if (error != null) _ctx.Toast(error, "error");
                break;
            }
        }
    }

    public void OnPageReady() => PostSettings();

    private void PostSettings()
    {
        _ctx.Post("security.settings", new
        {
            settings = _settings,
            elevated = _ctx.IsElevated,
            job = _defender.Job,
            watching = new { privacy = _privacy.IsWatching, signIns = _signIns.IsWatching }
        });
    }

    private string? OpenPage(string page)
    {
        switch (page)
        {
            case "uac":
                return UserLauncher.Open(Path.Combine(Environment.SystemDirectory, "UserAccountControlSettings.exe"));
            case "bitlocker":
                return UserLauncher.Start(Path.Combine(Environment.SystemDirectory, "control.exe"), "/name Microsoft.BitLockerDriveEncryption");
            default:
                return Pages.TryGetValue(page, out string? uri) ? UserLauncher.Open(uri) : $"Unknown page \"{page}\".";
        }
    }

    // ================= Watchers =================

    /// <summary>Starts or stops the camera/mic and sign-in watchers to match the view and alert settings.</summary>
    private void UpdateWatchers()
    {
        if (_disposed) return;
        try
        {
            bool privacy = _viewWatch || _settings.CamMicAlerts;
            if (privacy) _privacy.Start();
            else _privacy.Stop();

            bool signIns = _ctx.IsElevated && (_viewWatch || _settings.SignInAlerts);
            if (signIns) _signIns.Start(true);
            else _signIns.Stop();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Security watchers: " + ex);
        }
    }

    private void OnPrivacyChanged(Dictionary<string, List<CapabilityUse>> all, List<(string Capability, CapabilityUse App)> started)
    {
        if (_viewWatch) _ctx.Post("security.privacy", PrivacyPayload(all));
        if (!_settings.CamMicAlerts) return;
        foreach (var (cap, app) in started)
        {
            string what = cap == "webcam" ? "camera" : "microphone";
            string title = cap == "webcam" ? "Camera in use" : "Microphone in use";
            _ctx.Notify(title, $"{app.Name} started using your {what}.");
            _ctx.Toast($"{app.Name} started using your {what}.", "info");
        }
    }

    private void OnSignInFailed(FailedSignIn item)
    {
        if (_viewWatch) _ctx.Post("security.signInEvent", item);
        if (!_settings.SignInAlerts) return;

        // At most one notification a minute; failures in between are summed up (a brute-force attempt
        // would otherwise flood the notification center).
        lock (_notifyLock)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastSignInNotify).TotalSeconds >= 60)
            {
                _lastSignInNotify = now;
                string from = item.Ip ?? item.Workstation ?? item.LogonType;
                _ctx.Notify("Failed sign-in", $"{item.Reason} for \"{item.User}\" ({from}).");
                return;
            }
            _suppressedSignIns++;
            if (_flushScheduled) return;
            _flushScheduled = true;
            var wait = TimeSpan.FromSeconds(60) - (now - _lastSignInNotify);
            Task.Delay(wait).ContinueWith(_ =>
            {
                int count;
                lock (_notifyLock)
                {
                    count = _suppressedSignIns;
                    _suppressedSignIns = 0;
                    _flushScheduled = false;
                    _lastSignInNotify = DateTime.UtcNow;
                }
                if (count > 0 && !_disposed) _ctx.Notify("Failed sign-ins", $"{count} more failed sign-in{(count == 1 ? "" : "s")} in the last minute.");
            });
        }
    }

    // ================= Status =================

    private void PostStatus()
    {
        if (Interlocked.Exchange(ref _statusBusy, 1) == 1) return;
        try
        {
            var defenderTask = Task.Run(DefenderService.ReadStatus);
            var avTask = Task.Run(DefenderService.ReadAvProducts);
            var threatsTask = Task.Run(() => DefenderService.ReadThreats(30));
            var firewallTask = Task.Run(SecurityChecks.ReadFirewall);
            var checksTask = Task.Run(() => SecurityChecks.ReadChecks(_ctx.IsElevated));
            Task.WaitAll(defenderTask, avTask, threatsTask, firewallTask, checksTask);

            var defender = defenderTask.Result;
            var av = avTask.Result;
            var threats = threatsTask.Result;
            var firewall = firewallTask.Result;
            var checks = checksTask.Result;
            var issues = Assess(defender, av, threats, firewall, checks);
            string level = issues.Any(i => i.Severity == "bad") ? "bad" : issues.Any(i => i.Severity == "warn") ? "warn" : "ok";

            _ctx.Post("security.status", new
            {
                elevated = _ctx.IsElevated,
                checkedAt = DateTime.UtcNow,
                level,
                label = level == "ok" ? "Protected" : "Needs attention",
                issues,
                defender,
                avProducts = av,
                threats,
                firewall = new { profiles = firewall.Profiles, others = firewall.Others, error = firewall.Error },
                checks,
                mpCmdRun = DefenderService.MpCmdRunPath() != null,
                job = _defender.Job
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("security.status", new { elevated = _ctx.IsElevated, error = ex.Message });
        }
        finally
        {
            Interlocked.Exchange(ref _statusBusy, 0);
        }
    }

    private static List<SecurityIssue> Assess(DefenderStatus d, List<AvProduct> av, List<ThreatInfo> threats, FirewallStatus fw, SystemChecks c)
    {
        var issues = new List<SecurityIssue>();
        var otherAv = av.Where(p => !p.IsDefender && p.Enabled).ToList();
        bool defenderActive = d.Available && d.AntivirusEnabled && d.RealTime
                              && !(d.Mode ?? "Normal").Contains("Passive", StringComparison.OrdinalIgnoreCase);

        if (!defenderActive && otherAv.Count == 0)
        {
            issues.Add(new SecurityIssue
            {
                Id = "av", Severity = "bad", Title = "Virus protection is off",
                Detail = d.Available ? "Real-time protection in Microsoft Defender is turned off and no other antivirus is active." : (d.Error ?? "No antivirus is active."),
                Fix = "virus"
            });
        }
        if (defenderActive)
        {
            if (d.SignatureAgeDays >= 14)
                issues.Add(new SecurityIssue { Id = "defs", Severity = "bad", Title = "Virus definitions are out of date", Detail = $"Last updated {d.SignatureAgeDays} days ago.", Fix = "virus" });
            else if (d.SignatureAgeDays >= 3)
                issues.Add(new SecurityIssue { Id = "defs", Severity = "warn", Title = "Virus definitions are getting old", Detail = $"Last updated {d.SignatureAgeDays} days ago.", Fix = "virus" });
            if (d.Tamper == false)
                issues.Add(new SecurityIssue { Id = "tamper", Severity = "warn", Title = "Tamper protection is off", Detail = "Other apps can change Defender's settings.", Fix = "virus" });
            if (d.QuickScanEnd == null || (DateTime.UtcNow - d.QuickScanEnd.Value).TotalDays > 14)
                issues.Add(new SecurityIssue { Id = "scan", Severity = "info", Title = "No recent scan", Detail = "No quick scan in the last 14 days. Real-time protection still checks files as they are used." });
        }
        foreach (var p in otherAv.Where(p => !p.UpToDate))
            issues.Add(new SecurityIssue { Id = "defs-" + p.Name, Severity = "warn", Title = $"{p.Name} is out of date", Detail = "Its definitions need an update." });

        var active = threats.Where(t => !t.Resolved).ToList();
        if (active.Count > 0)
            issues.Add(new SecurityIssue { Id = "threats", Severity = "bad", Title = active.Count == 1 ? "A threat needs action" : $"{active.Count} threats need action", Detail = string.Join(", ", active.Select(t => t.Name).Distinct().Take(3)), Fix = "virus" });

        bool otherFirewall = fw.Others.Count > 0;
        foreach (var p in fw.Profiles.Where(p => p.Enabled == false))
        {
            issues.Add(new SecurityIssue
            {
                Id = "fw-" + p.Id,
                Severity = otherFirewall ? "info" : p.Active ? "bad" : "warn",
                Title = $"Firewall is off for {p.Name} networks",
                Detail = otherFirewall ? $"{string.Join(", ", fw.Others)} is handling the firewall." : p.Active ? "You are on a network that uses this profile." : "Not used by your current network.",
                Fix = "firewall"
            });
        }

        if (c.UacEnabled == false || c.UacLevel == "never")
            issues.Add(new SecurityIssue { Id = "uac", Severity = "warn", Title = "User Account Control is off", Detail = "Apps can make changes to Windows without asking.", Fix = "uac" });
        if (c.SmartScreen == "off")
            issues.Add(new SecurityIssue { Id = "smartscreen", Severity = "warn", Title = "SmartScreen is off", Detail = "Unrecognised apps and files are not checked before they run.", Fix = "appbrowser" });
        if (c.BitLocker == "suspended")
            issues.Add(new SecurityIssue { Id = "bitlocker", Severity = "warn", Title = "BitLocker is suspended", Detail = "Drive C: is encrypted but its protection is paused.", Fix = "bitlocker" });
        else if (c.BitLocker is "off" or "waiting")
            issues.Add(new SecurityIssue { Id = "bitlocker", Severity = "info", Title = "Drive C: is not encrypted", Detail = "Encryption protects your files if the PC is lost or stolen.", Fix = "bitlocker" });
        if (c.RebootPending == true)
            issues.Add(new SecurityIssue { Id = "reboot", Severity = "info", Title = "Restart pending", Detail = "Restart the PC to finish installing updates.", Fix = "update" });

        return issues.OrderBy(i => i.Severity switch { "bad" => 0, "warn" => 1, _ => 2 }).ToList();
    }

    private object PrivacyPayload(Dictionary<string, List<CapabilityUse>> all) => new
    {
        camera = all.TryGetValue("webcam", out var cam) ? cam.Take(15) : Enumerable.Empty<CapabilityUse>(),
        microphone = all.TryGetValue("microphone", out var mic) ? mic.Take(15) : Enumerable.Empty<CapabilityUse>(),
        watching = _privacy.IsWatching
    };

    private void PostPrivacy()
    {
        try { _ctx.Post("security.privacy", PrivacyPayload(_privacy.ReadAll())); }
        catch (Exception ex) { _ctx.Post("security.privacy", new { error = ex.Message }); }
    }

    private void PostSignIns()
    {
        bool elevated = _ctx.IsElevated;
        var recent = _signIns.Recent(elevated);
        _ctx.Post("security.signIns", new
        {
            elevated,
            needsAdmin = !elevated,
            error = elevated ? _signIns.Error : null,
            events = recent,
            last24h = recent.Count(e => (DateTime.UtcNow - e.Time).TotalHours <= 24),
            watching = _signIns.IsWatching
        });
    }

    // ================= Scan / update =================

    private string? StartJob(string kind, bool dryRun, bool fromKey, out string? plan)
    {
        string? error = _defender.Start(kind, _ctx.IsElevated, dryRun, job =>
        {
            _ctx.Post("security.job", job);
            string title = kind == "quick" ? "Quick scan" : "Definition update";
            if (fromKey || !_viewWatch) _ctx.Notify(title, job.Message);
            _ctx.Toast(job.Message, job.Ok ? "success" : "error");
            if (!_disposed) PostStatus();
        }, out plan);
        if (error == null && !dryRun)
        {
            _ctx.Post("security.job", _defender.Job);
            if (fromKey) _ctx.Toast(kind == "quick" ? "Quick scan started." : "Updating virus definitions…", "info");
        }
        return error;
    }

    private void RegisterActions()
    {
        _ctx.RegisterAction("security.quickscan", target =>
        {
            if (!_ctx.IsElevated) return "Quick scan needs administrator.";
            if (_defender.IsRunning) return "A scan or update is already running.";
            Task.Run(() =>
            {
                string? error = StartJob("quick", false, fromKey: true, out _);
                if (error != null) _ctx.Toast(error, "error");
            });
            return null;
        });

        _ctx.RegisterAction("security.updatedefs", target =>
        {
            if (!_ctx.IsElevated) return "Updating definitions needs administrator.";
            if (_defender.IsRunning) return "A scan or update is already running.";
            Task.Run(() =>
            {
                string? error = StartJob("update", false, fromKey: true, out _);
                if (error != null) _ctx.Toast(error, "error");
            });
            return null;
        });

        // Target: security, virus, firewall, appbrowser, update, camera, microphone.
        _ctx.RegisterAction("security.open", target =>
        {
            string page = target.Trim().ToLowerInvariant();
            if (!Pages.ContainsKey(page)) return $"Unknown page \"{target}\".";
            Task.Run(() =>
            {
                string? error = OpenPage(page);
                if (error != null) _ctx.Toast(error, "error");
            });
            return null;
        });
    }

    // ================= Lifetime =================

    public void Dispose()
    {
        _disposed = true;
        try { _privacy?.Dispose(); } catch { }
        try { _signIns.Dispose(); } catch { }
        _defender.Dispose();
    }
}
