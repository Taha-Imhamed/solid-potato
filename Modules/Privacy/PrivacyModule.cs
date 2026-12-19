using System.IO;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Privacy;

public sealed class PrivacySettings
{
    /// <summary>Previous registry values per switch id, for undo.</summary>
    public Dictionary<string, List<SavedRegValue>> SwitchBackups { get; set; } = new();
}

/// <summary>
/// "Ad block &amp; Privacy" view: Windows privacy switches with undo, one-click filtering DNS (AdGuard DNS,
/// Cloudflare for Families) with exact restore, and blocking apps from the internet with firewall rules.
/// The local DNS blocker itself lives in the Pi-hole view (<see cref="PiholeModule"/>).
///
/// Every change can run as a dry run that only reports what it would do (the "Preview changes" switch,
/// or MKD_PRIVACY_DRYRUN=1 for test builds, which forces it). Nothing here polls.
/// </summary>
public sealed class PrivacyModule : IAppModule
{
    internal static readonly bool ForceDryRun = Environment.GetEnvironmentVariable("MKD_PRIVACY_DRYRUN") == "1";

    internal static readonly (string Id, string Name, string Detail, string[] V4, string[] V6)[] QuickProviders =
    {
        ("adguard", "AdGuard DNS", "Blocks ads, trackers and phishing for every app on this PC.",
            new[] { "94.140.14.14", "94.140.15.15" }, new[] { "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff" }),
        ("cloudflare-family", "Cloudflare for Families", "Blocks malware and phishing domains. Fast, no ad blocking.",
            new[] { "1.1.1.2", "1.0.0.2" }, new[] { "2606:4700:4700::1112", "2606:4700:4700::1002" })
    };

    private ModuleContext _ctx = null!;
    private PrivacySettings _settings = new();

    public string Id => "privacy";

    /// <summary>
    /// For the uninstaller (command-line flag wired in App): restores any DNS settings this app changed
    /// (local Pi-hole engine, filtering DNS or "point at my Pi-hole") from the saved originals.
    /// Returns 0 when nothing was changed or everything was restored, 1 if an adapter could not be restored.
    /// </summary>
    public static int RestoreDnsForSetup() => AdapterDns.RestoreForSetup();

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = context.GetSettings<PrivacySettings>();
    }

    public void OnPageReady() => Task.Run(PostAll);

    public void Handle(string type, JsonElement payload)
    {
        bool dry = ForceDryRun || ModuleContext.GetBool(payload, "dryRun");
        switch (type)
        {
            case "get":
                Task.Run(PostAll);
                break;
            case "switches":
                Task.Run(PostSwitches);
                break;
            case "adapters":
                Task.Run(PostAdapters);
                break;
            case "switch":
            {
                string id = ModuleContext.GetString(payload, "id");
                bool on = ModuleContext.GetBool(payload, "on");
                RunSwitches(on ? "Turn on" : "Turn off", dry, plan =>
                {
                    var def = PrivacySwitches.Find(id);
                    if (def == null || def == PrivacySwitches.BrowserDoh) { plan.Errors.Add("Unknown switch."); return; }
                    if (on) PrivacySwitches.TurnOn(def, _settings.SwitchBackups, _ctx.IsElevated, plan);
                    else PrivacySwitches.TurnOff(def, _settings.SwitchBackups, _ctx.IsElevated, plan);
                });
                break;
            }
            case "undo":
            {
                string id = ModuleContext.GetString(payload, "id");
                RunSwitches("Undo", dry, plan =>
                {
                    var def = PrivacySwitches.Find(id);
                    if (def != null) PrivacySwitches.Undo(def, _settings.SwitchBackups, _ctx.IsElevated, plan);
                });
                break;
            }
            case "recommended":
                RunSwitches("Recommended settings", dry, plan =>
                {
                    foreach (var def in PrivacySwitches.Windows.Where(d => d.Recommended && d.Available))
                    {
                        if (def.NeedsAdmin && !_ctx.IsElevated && !plan.DryRun) { plan.Add($"Skipped \"{def.Title}\" (needs administrator)"); continue; }
                        if (PrivacySwitches.State(def) != "on") PrivacySwitches.TurnOn(def, _settings.SwitchBackups, _ctx.IsElevated, plan);
                    }
                });
                break;
            case "undoAll":
                RunSwitches("Undo all", dry, plan =>
                {
                    foreach (var def in PrivacySwitches.Windows.Where(d => _settings.SwitchBackups.ContainsKey(d.Id)))
                        PrivacySwitches.Undo(def, _settings.SwitchBackups, _ctx.IsElevated, plan);
                });
                break;
            case "quickDns":
                QuickDns(ModuleContext.GetString(payload, "provider"), dry);
                break;
            case "restoreDns":
                RunDns("Restore original DNS", dry, plan =>
                {
                    var backup = AdapterDns.LoadBackup();
                    if (backup == null) { plan.Add("Nothing to restore: no saved DNS settings."); return; }
                    if (backup.Mode == "proxy") { plan.Errors.Add("The local Pi-hole engine is using DNS: turn it off in the Pi-hole tab."); return; }
                    AdapterDns.Restore(plan);
                });
                break;
            case "resetLoopback":
                RunDns("Reset DNS to automatic", dry, plan =>
                {
                    if (AdapterDns.SomethingListensOn53() && !plan.DryRun) { plan.Errors.Add("A DNS server is running on this PC; not resetting."); return; }
                    AdapterDns.ResetToAutomatic(AdapterDns.ReadAdapters().Where(a => a.PointsToLoopback), plan);
                });
                break;
            case "firewall":
                Task.Run(PostFirewall);
                break;
            case "running":
                Task.Run(PostRunning);
                break;
            case "pickExe":
                PickExe();
                break;
            case "blockApp":
            {
                string path = ModuleContext.GetString(payload, "path");
                RunFirewall("Block " + Path.GetFileName(path), dry, plan => AppFirewall.Block(path, plan));
                break;
            }
            case "unblockApp":
            {
                string rule = ModuleContext.GetString(payload, "rule");
                string program = ModuleContext.GetString(payload, "program");
                RunFirewall("Unblock " + rule.Replace(AppFirewall.Prefix, ""), dry, plan => AppFirewall.Unblock(rule, program, plan));
                break;
            }
            case "usage":
                Task.Run(PostUsage);
                break;
            case "open":
            {
                string page = ModuleContext.GetString(payload, "page");
                string? uri = page switch
                {
                    "privacy" => "ms-settings:privacy",
                    "diagnostics" => "ms-settings:privacy-feedback",
                    "start" => "ms-settings:personalization-start",
                    "notifications" => "ms-settings:notifications",
                    "firewall" => "windowsdefender://network",
                    "datausage" => "ms-settings:datausage",
                    _ => null
                };
                if (uri != null)
                {
                    string? error = UserLauncher.Open(uri);
                    if (error != null) _ctx.Toast(error, "error");
                }
                break;
            }
        }
    }

    // ================= Posting =================

    private void PostAll()
    {
        PostSwitches();
        PostAdapters();
        PostFirewall();
    }

    private void PostSwitches()
    {
        try
        {
            var list = PrivacySwitches.Windows.Where(d => d.Available).Select(d => new
            {
                id = d.Id,
                title = d.Title,
                description = d.Description,
                icon = d.Icon,
                admin = d.NeedsAdmin,
                restart = d.Restart,
                recommended = d.Recommended,
                state = PrivacySwitches.State(d),
                detail = d.Detail?.Invoke(),
                canUndo = _settings.SwitchBackups.ContainsKey(d.Id),
                keys = d.Values.Select(v => v.Display).ToList()
            }).ToList();
            _ctx.Post("privacy.switches", new { elevated = _ctx.IsElevated, dryRunForced = ForceDryRun, switches = list, undoCount = list.Count(s => s.canUndo) });
        }
        catch (Exception ex)
        {
            _ctx.Post("privacy.switches", new { error = ex.Message });
        }
    }

    internal static object AdaptersPayload(bool elevated)
    {
        var adapters = AdapterDns.ReadAdapters();
        var backup = AdapterDns.LoadBackup();
        string mode = backup?.Mode ?? "";
        var provider = QuickProviders.FirstOrDefault(p => mode == "quick:" + p.Id);
        bool loopback = adapters.Any(a => a.Up && a.PointsToLoopback);
        return new
        {
            elevated,
            dryRunForced = ForceDryRun,
            mode,
            quickProvider = provider.Id,
            quickName = provider.Name,
            savedCount = backup?.Adapters.Count ?? 0,
            loopbackOrphan = loopback && mode != "proxy" && !AdapterDns.SomethingListensOn53(),
            providers = QuickProviders.Select(p => new { id = p.Id, name = p.Name, detail = p.Detail, v4 = p.V4, v6 = p.V6 }),
            adapters = adapters.Where(a => a.Up).Select(a => new
            {
                id = a.Id,
                name = a.Name,
                description = a.Description,
                type = a.Type,
                switchable = a.Switchable,
                dns4 = a.Dns4,
                dns6 = a.Dns6,
                source4 = a.Static4.Count > 0 ? "static" : "automatic",
                source6 = a.Static6.Count > 0 ? "static" : "automatic",
                saved = backup?.Adapters.Any(b => b.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase)) == true,
                loopback = a.PointsToLoopback
            })
        };
    }

    private void PostAdapters()
    {
        try { _ctx.Post("privacy.adapters", AdaptersPayload(_ctx.IsElevated)); }
        catch (Exception ex) { _ctx.Post("privacy.adapters", new { error = ex.Message }); }
    }

    private void PostFirewall()
    {
        var rules = AppFirewall.List(out string? error);
        _ctx.Post("privacy.firewall", new
        {
            elevated = _ctx.IsElevated,
            error,
            rules = rules.Select(r => new
            {
                rule = r.Rule,
                program = r.Program,
                name = r.Program.Length > 0 && r.Exists ? AppFirewall.DisplayName(r.Program) : r.Name,
                enabled = r.Enabled,
                exists = r.Exists,
                icon = r.Exists ? _ctx.Icons.GetAutoIconUrl("launch", r.Program) : null
            })
        });
    }

    private void PostRunning()
    {
        try
        {
            var apps = AppFirewall.Running();
            _ctx.Post("privacy.running", new
            {
                apps = apps.Select(a => new { name = a.Name, path = a.Path, count = a.Count, icon = _ctx.Icons.GetAutoIconUrl("launch", a.Path) })
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("privacy.running", new { error = ex.Message, apps = Array.Empty<object>() });
        }
    }

    // ================= Changes =================

    private void PostPlan(string action, ChangePlan plan)
    {
        _ctx.Post("privacy.plan", new { action, dryRun = plan.DryRun, steps = plan.Steps, error = plan.Error });
        if (plan.DryRun) return;
        if (plan.Error != null) _ctx.Toast($"{action}: {plan.Error}", "error");
        else _ctx.Toast($"{action}: done.", "success");
    }

    private void RunSwitches(string action, bool dryRun, Action<ChangePlan> work)
    {
        Task.Run(() =>
        {
            var plan = new ChangePlan(dryRun);
            try { work(plan); }
            catch (Exception ex) { plan.Errors.Add(ex.Message); }
            if (!dryRun) _ctx.OnUi(() => _ctx.SaveSettings(_settings));
            PostPlan(action, plan);
            PostSwitches();
        });
    }

    private void RunDns(string action, bool dryRun, Action<ChangePlan> work)
    {
        if (!dryRun && !_ctx.IsElevated)
        {
            _ctx.Toast("Changing DNS servers needs administrator. The installed app runs as administrator.", "error");
            return;
        }
        Task.Run(() =>
        {
            var plan = new ChangePlan(dryRun);
            lock (AdapterDns.ChangeLock)
            {
                try { work(plan); }
                catch (Exception ex) { plan.Errors.Add(ex.Message); }
            }
            PostPlan(action, plan);
            PostAdapters();
        });
    }

    private void RunFirewall(string action, bool dryRun, Action<ChangePlan> work)
    {
        if (!dryRun && !_ctx.IsElevated)
        {
            _ctx.Toast("Firewall rules need administrator. The installed app runs as administrator.", "error");
            return;
        }
        Task.Run(() =>
        {
            var plan = new ChangePlan(dryRun);
            try { work(plan); }
            catch (Exception ex) { plan.Errors.Add(ex.Message); }
            PostPlan(action, plan);
            PostFirewall();
        });
    }

    private void QuickDns(string providerId, bool dryRun)
    {
        var p = QuickProviders.FirstOrDefault(x => x.Id == providerId);
        if (p.Id == null)
        {
            _ctx.Toast("Unknown DNS provider.", "error");
            return;
        }
        RunDns("Use " + p.Name, dryRun, plan =>
        {
            var backup = AdapterDns.LoadBackup();
            if (backup?.Mode == "proxy") { plan.Errors.Add("The local Pi-hole engine is on. Turn it off in the Pi-hole tab first."); return; }
            var targets = AdapterDns.ReadAdapters().Where(a => a.Switchable).ToList();
            AdapterDns.Apply(targets, p.V4, p.V6, "quick:" + p.Id, plan);
            if (plan.Errors.Count > 0 && !plan.DryRun)
            {
                // Partial change: go back to the original everywhere.
                var undo = new ChangePlan(false);
                AdapterDns.Restore(undo);
                plan.Add("Rolled back to the original DNS after the error");
            }
        });
    }

    private void PickExe()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a program to block from the internet",
            Filter = "Programs (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string path = dialog.FileName;
        _ctx.Post("privacy.picked", new { path, name = AppFirewall.DisplayName(path), icon = _ctx.Icons.GetAutoIconUrl("launch", path) });
    }

    // ================= Data use per app =================

    /// <summary>
    /// Per-app data use for the last 30 days from Windows' network usage records
    /// (ConnectionProfile.GetAttributedNetworkUsageAsync), when Windows allows it for desktop apps.
    /// </summary>
    private async Task PostUsage()
    {
        try
        {
            var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
            if (profile == null) throw new InvalidOperationException("No internet connection.");
            var states = new Windows.Networking.Connectivity.NetworkUsageStates
            {
                Roaming = Windows.Networking.Connectivity.TriStates.DoNotCare,
                Shared = Windows.Networking.Connectivity.TriStates.DoNotCare
            };
            var end = DateTimeOffset.Now;
            var usage = await profile.GetAttributedNetworkUsageAsync(end.AddDays(-30), end, states);
            var apps = usage
                .Select(u => new { name = UsageName(u.AttributionName, u.AttributionId), id = u.AttributionId, sent = (long)u.BytesSent, received = (long)u.BytesReceived })
                // Several versions or copies of one app (for example after updates) show as one row.
                .GroupBy(a => a.name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { name = g.First().name, id = g.OrderByDescending(a => a.sent + a.received).First().id, sent = g.Sum(a => a.sent), received = g.Sum(a => a.received) })
                .Where(a => a.sent + a.received > 0)
                .OrderByDescending(a => a.sent + a.received)
                .Take(25)
                .ToList();
            _ctx.Post("privacy.usage", new { available = true, network = profile.ProfileName, apps });
        }
        catch (Exception ex)
        {
            _ctx.Post("privacy.usage", new { available = false, error = ex.Message });
        }
    }

    /// <summary>Readable name for a usage entry: "\device\harddiskvolume3\...\chrome.exe" becomes "chrome", a package family name loses its publisher hash.</summary>
    private static string UsageName(string? name, string? id)
    {
        string s = string.IsNullOrEmpty(name) ? id ?? "" : name;
        if (s.Length == 0) return "Windows (system)";
        if (s.Contains('\\'))
        {
            string file = s[(s.LastIndexOf('\\') + 1)..];
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
            return file.Length == 0 ? s : char.ToUpperInvariant(file[0]) + file[1..];
        }
        int us = s.LastIndexOf('_');
        if (us > 0 && s.Length - us == 14) s = s[..us];
        int dot = s.LastIndexOf('.');
        return dot > 0 && dot < s.Length - 1 ? s[(dot + 1)..] : s;
    }

    public void Dispose()
    {
        // Nothing runs in the background.
    }
}
