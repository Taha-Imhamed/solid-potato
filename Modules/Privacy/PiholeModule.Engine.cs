using System.Net;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>Local engine: start/stop, DNS switching, gravity, rules.</summary>
public sealed partial class PiholeModule
{
    // ================= Startup / crash recovery =================

    private async Task StartupAsync()
    {
        try
        {
            RebuildFilter();
            var backup = AdapterDns.LoadBackup();
            bool leftover = backup?.Mode == "proxy";
            bool canRun = _settings.Enabled && (_ctx.IsElevated || TestPort);

            if (leftover && !canRun)
            {
                // The app ended without restoring (crash, killed, power loss) and the engine won't run now:
                // put the original DNS back so the PC is not left pointing at a dead 127.0.0.1.
                if (_ctx.IsElevated)
                {
                    var plan = RestoreDns("recovery");
                    if (plan.Error == null) _ctx.Notify("DNS restored", "MultiKey Dashboard put your original DNS settings back after an unexpected exit.");
                }
                else
                {
                    _status = "admin";
                    _lastError = "DNS still points at this PC from an earlier session. Start the app as administrator to restore it.";
                }
            }
            if (canRun)
            {
                // Restarts the engine; Apply keeps the saved originals, so a leftover backup stays the true original.
                await EnableAsync(false, leftover ? "Recovery" : "Autostart").ConfigureAwait(false);
                if (leftover && _proxy?.Running != true) RestoreDns("recovery failed");
            }
            else if (_settings.Enabled && !_ctx.IsElevated)
            {
                _status = "admin";
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
        }
        PostState();
    }

    // ================= Enable / disable =================

    private async Task EnableAsync(bool dryRun, string action)
    {
        var plan = new ChangePlan(dryRun && !TestPort);
        await _engineLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_ctx.IsElevated && !TestPort && !plan.DryRun)
            {
                _status = "admin";
                plan.Errors.Add("Needs administrator: changing the DNS servers of your network adapters requires it. The installed app runs as administrator.");
                return;
            }
            var backup = AdapterDns.LoadBackup();
            if (backup != null && backup.Mode != "proxy")
                plan.Add($"DNS is currently set by \"{backup.Mode}\"; the saved original settings are kept and reused");

            _status = "starting";
            _lastError = null;
            PostState();

            // 1. Gravity: download lists on first use or when a week old.
            var enabledLists = (_settings.Adlists ?? new()).Where(a => a.Enabled).ToList();
            if (enabledLists.Any(a => _lists.NeedsRefresh(a)))
            {
                plan.Add("Download adlists: " + string.Join(", ", enabledLists.Where(a => _lists.NeedsRefresh(a)).Select(a => a.Comment.Length > 0 ? a.Comment : a.Url)));
                if (!plan.DryRun) await UpdateGravityCoreAsync(force: false).ConfigureAwait(false);
            }
            if (!plan.DryRun && _filter.Count == 0 && enabledLists.Count > 0 && _settings.Rules.All(r => r.Type != "deny"))
                plan.Add("Warning: no adlist could be loaded; only your deny list is used");

            // 2. Bind the port. If it can't be bound we stop here and never touch DNS.
            plan.Add($"Listen on 127.0.0.1:{_port} and [::1]:{_port} (UDP and TCP)");
            if (plan.DryRun)
            {
                if (AdapterDns.SomethingListensOn53() && _proxy?.Running != true) plan.Errors.Add("Port 53 is already in use by another program, so DNS would not be switched.");
            }
            else if (_proxy?.Running != true)
            {
                var proxy = new DnsProxy(_port, CreateUpstream(), _stats)
                {
                    Filter = _filter,
                    NxDomain = _settings.BlockMode == "nxdomain"
                };
                try
                {
                    proxy.Start();
                }
                catch (Exception ex)
                {
                    proxy.Dispose();
                    plan.Errors.Add(ex.Message + " DNS settings were not changed.");
                    _status = "error";
                    _lastError = ex.Message;
                    return;
                }
                _proxy = proxy;
                ApplyBlockingState();
                ConfigureForwarding();
            }

            // 3. The upstream must answer before anything depends on it.
            plan.Add("Check that the upstream (" + (_proxy?.Upstream.Name ?? UpstreamLabel()) + ") answers");
            if (!plan.DryRun && _proxy != null)
            {
                try
                {
                    double ms = await Upstreams.ProbeAsync(_proxy.Upstream, "www.msftconnecttest.com", _cts.Token).ConfigureAwait(false);
                    _proxy.ReportSuccess();
                    plan.Add($"Upstream answered in {ms:0} ms");
                }
                catch (Exception ex)
                {
                    plan.Errors.Add($"The upstream DNS ({_proxy.Upstream.Name}) did not answer: {ex.Message}. DNS settings were not changed.");
                    _proxy.Dispose();
                    _proxy = null;
                    _status = "error";
                    _lastError = plan.Errors[^1];
                    return;
                }
            }

            // 4. Point the adapters here (never on a test port).
            if (TestPort)
            {
                plan.Add($"Test port {_port}: network adapters are not changed");
            }
            else
            {
                PointAdaptersHere(plan);
                if (plan.Errors.Count > 0)
                {
                    if (!plan.DryRun)
                    {
                        RestoreDns("enable failed");
                        _proxy?.Dispose();
                        _proxy = null;
                        _status = "error";
                        _lastError = plan.Error;
                    }
                    return;
                }
            }

            if (!plan.DryRun)
            {
                _autoPaused = false;
                if (!_settings.Enabled)
                {
                    _settings.Enabled = true;
                    Save();
                }
                UpdateStatus();
            }
        }
        catch (Exception ex)
        {
            plan.Errors.Add(ex.Message);
            _status = "error";
            _lastError = ex.Message;
        }
        finally
        {
            _engineLock.Release();
            PostPlan(action, plan);
            if (!plan.DryRun && action is "Turn on")
                _ctx.Toast(plan.Error == null ? "Pi-hole is on." : "Pi-hole: " + plan.Error, plan.Error == null ? "success" : "error");
            if (plan.Error != null && action is "Autostart" or "Recovery")
                _ctx.Notify("Pi-hole could not start", plan.Error);
            PostState();
        }
    }

    /// <summary>Points every switchable adapter at the proxy (saving originals first).</summary>
    private void PointAdaptersHere(ChangePlan plan)
    {
        var targets = AdapterDns.ReadAdapters().Where(a => a.Switchable).ToList();
        bool v6 = plan.DryRun || _proxy?.IPv6Bound == true;
        lock (AdapterDns.ChangeLock)
        {
            AdapterDns.Apply(targets, new[] { "127.0.0.1" }, v6 ? new[] { "::1" } : Array.Empty<string>(), "proxy", plan);
        }
        if (!plan.DryRun && plan.Errors.Count == 0) _applied = true;
    }

    private async Task DisableAsync(bool dryRun)
    {
        var plan = new ChangePlan(dryRun && !TestPort);
        await _engineLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (plan.DryRun)
            {
                lock (AdapterDns.ChangeLock) AdapterDns.Restore(plan, "proxy");
                plan.Add("Stop the local DNS server");
                return;
            }
            // Restore first, then stop the proxy: no moment where DNS points at nothing.
            if (_applied || AdapterDns.LoadBackup()?.Mode == "proxy")
            {
                var restore = RestoreDns("disable");
                plan.Steps.AddRange(restore.Steps);
                plan.Errors.AddRange(restore.Errors);
            }
            _proxy?.Dispose();
            _proxy = null;
            _autoPaused = false;
            _settings.Enabled = false;
            Save();
            _stats.Save();
            _status = "off";
            plan.Add("Stopped the local DNS server");
        }
        finally
        {
            _engineLock.Release();
            PostPlan("Turn off", plan);
            if (!plan.DryRun) _ctx.Toast(plan.Error == null ? "Pi-hole is off. Your original DNS is back." : "Pi-hole: " + plan.Error, plan.Error == null ? "success" : "error");
            PostState();
        }
    }

    // ================= Blocking on/off/pause =================

    /// <summary>on, or off for <paramref name="seconds"/> (0 = until turned on again).</summary>
    private void SetBlocking(bool on, int seconds)
    {
        _settings.BlockingOff = !on && seconds == 0;
        _settings.PausedUntilUtc = !on && seconds > 0 ? DateTime.UtcNow.AddSeconds(seconds) : null;
        Save();
        ApplyBlockingState();
        // Answers Windows cached while blocking was on (or off) should not linger.
        SysCommand.FlushDnsCache(new ChangePlan(false));
        if (!on) _ctx.Toast(seconds > 0 ? $"Pi-hole: blocking paused for {FormatSeconds(seconds)}." : "Pi-hole: blocking is off.", "info");
        PostState();
    }

    private void ApplyBlockingState()
    {
        var proxy = _proxy;
        if (proxy == null) return;
        bool paused = _settings.BlockingOff || _settings.PausedUntilUtc is { } until && until > DateTime.UtcNow;
        proxy.Blocking = !paused;
        if (!paused) _settings.PausedUntilUtc = null;
    }

    private static string FormatSeconds(int s) => s < 60 ? $"{s} seconds" : s < 3600 ? $"{s / 60} minute{(s / 60 == 1 ? "" : "s")}" : $"{s / 3600.0:0.#} hours";

    // ================= Upstream and LAN forwarding =================

    private string UpstreamLabel() => Upstreams.Choices.FirstOrDefault(c => c.Id == _settings.Upstream).Label ?? "Cloudflare";

    /// <summary>The network's own DNS servers: saved originals (static or DHCP-provided), never loopback.</summary>
    private static List<IPAddress> OriginalServers()
    {
        var adapters = AdapterDns.ReadAdapters().Where(a => a.Up).ToList();
        var backup = AdapterDns.LoadBackup();
        var list = new List<string>();
        foreach (var a in adapters.Where(a => a.Switchable))
        {
            var saved = backup?.Adapters.FirstOrDefault(b => b.Id.Equals(a.Id, StringComparison.OrdinalIgnoreCase));
            if (saved != null && saved.V4Static) list.AddRange(saved.V4Servers);
            else if (saved != null || a.Dns4.Any(AdapterInfo.IsLoopback)) list.AddRange(a.Dhcp4);
            else list.AddRange(a.Dns4);
        }
        return list.Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).Where(ip => ip != null && !IPAddress.IsLoopback(ip)).Distinct().ToList()!;
    }

    private IDnsUpstream CreateUpstream()
    {
        if (_settings.Upstream == "original")
        {
            var servers = OriginalServers();
            if (servers.Count == 0)
            {
                _ctx.Toast("Pi-hole: your network's DNS servers are unknown, using Cloudflare.", "info");
                return Upstreams.Create("cloudflare", servers);
            }
            return Upstreams.Create("original", servers);
        }
        return Upstreams.Create(_settings.Upstream, Array.Empty<IPAddress>());
    }

    private void ApplyUpstream()
    {
        var proxy = _proxy;
        if (proxy != null)
        {
            proxy.SetUpstream(CreateUpstream());
            _ = Task.Run(HealthCheckAsync);
        }
        PostState();
    }

    /// <summary>LAN names (router.lan, printer.home) and private reverse lookups go to the router's DNS.</summary>
    private void ConfigureForwarding()
    {
        var proxy = _proxy;
        if (proxy == null) return;
        var servers = OriginalServers();
        var suffixes = new List<string>(LocalSuffixes);
        for (int i = 16; i <= 31; i++) suffixes.Add($"{i}.172.in-addr.arpa");
        suffixes.AddRange(AdapterDns.ReadAdapters().Select(a => a.DnsSuffix).Where(s => s.Length > 0));
        proxy.SetLocalForwarding(servers.Count > 0 ? new PlainUpstream("LAN", servers) : null, suffixes);
    }

    // ================= Gravity =================

    private async Task UpdateGravityAsync(bool force, bool announce)
    {
        if (_gravityRunning) return;
        await UpdateGravityCoreAsync(force).ConfigureAwait(false);
        if (announce)
        {
            var failed = (_settings.Adlists ?? new()).Where(a => a.Enabled && a.Error != null).ToList();
            _ctx.Toast(failed.Count == 0 ? $"Gravity updated: {_filter.Count:N0} domains." : $"Gravity updated with {failed.Count} failed list(s).", failed.Count == 0 ? "success" : "error");
        }
    }

    private async Task UpdateGravityCoreAsync(bool force)
    {
        if (_gravityRunning) return;
        _gravityRunning = true;
        PostState();
        try
        {
            var lists = (_settings.Adlists ?? new()).Where(a => a.Enabled).ToList();
            await Parallel.ForEachAsync(lists, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = _cts.Token }, async (list, ct) =>
            {
                if (!force && !_lists.NeedsRefresh(list)) return;
                var (error, count) = await _lists.DownloadAsync(list, ct).ConfigureAwait(false);
                list.Error = error;
                if (error == null)
                {
                    list.Count = count;
                    list.UpdatedUtc = DateTime.UtcNow;
                }
            }).ConfigureAwait(false);
            _settings.GravityUpdatedUtc = DateTime.UtcNow;
            RebuildFilter();
            Save();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _lastError = ex.Message;
        }
        finally
        {
            _gravityRunning = false;
            PostState();
        }
    }

    /// <summary>Loads every enabled list from its cache file and swaps in a new filter snapshot.</summary>
    private void RebuildFilter()
    {
        lock (_filterLock) RebuildFilterCore();
    }

    private void RebuildFilterCore()
    {
        var gravity = new HashSet<string>(StringComparer.Ordinal);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var list in (_settings.Adlists ?? new()).Where(a => a.Enabled))
        {
            var (b, a) = _lists.Load(list.Id);
            if (b.Count > 0) list.Count = b.Count;
            gravity.UnionWith(b);
            allowed.UnionWith(a);
        }
        gravity.TrimExcess();
        _filter = new FilterSnapshot(gravity, allowed, _settings.Rules.ToList());
        if (_proxy != null)
        {
            _proxy.Filter = _filter;
            _proxy.ClearCache();
        }
    }

    /// <summary>Rules or lists changed: rebuild the snapshot off the UI thread and drop cached answers.</summary>
    private void RebuildRulesOnly()
    {
        Task.Run(() =>
        {
            RebuildFilter();
            SysCommand.FlushDnsCache(new ChangePlan(false));
            PostState();
        });
    }

    private void AdlistAdd(string url, string comment)
    {
        url = (url ?? "").Trim();
        if (!Blocklists.IsValidUrl(url)) { _ctx.Toast("Enter an http(s) address of a blocklist.", "error"); return; }
        var lists = _settings.Adlists ??= new();
        if (lists.Any(a => string.Equals(a.Url, url, StringComparison.OrdinalIgnoreCase))) { _ctx.Toast("That list is already added.", "error"); return; }
        var list = new Adlist { Id = Blocklists.IdFor(url), Url = url, Comment = comment.Trim(), Enabled = true };
        lists.Add(list);
        Save();
        PostState();
        _ctx.Toast("Adlist added. Run \"Update gravity\" to download it.", "success");
    }

    private void AdlistRemove(string id)
    {
        var lists = _settings.Adlists ??= new();
        if (lists.RemoveAll(a => a.Id == id) == 0) return;
        _lists.Delete(id);
        Save();
        RebuildRulesOnly();
    }

    private void AdlistToggle(string id, bool on)
    {
        var list = _settings.Adlists?.FirstOrDefault(a => a.Id == id);
        if (list == null) return;
        list.Enabled = on;
        Save();
        if (on && _lists.NeedsRefresh(list)) Task.Run(() => UpdateGravityAsync(force: false, announce: true));
        else RebuildRulesOnly();
    }

    // ================= Allow / deny rules =================

    private void RuleAdd(string type, string kind, string value, string comment)
    {
        value = (value ?? "").Trim();
        if (kind == "regex")
        {
            if (!FilterSnapshot.TryRegex(value, out _, out string? error)) { _ctx.Toast("Invalid regular expression: " + error, "error"); return; }
            if (_settings.Rules.Count(r => r.Kind == "regex") >= 200) { _ctx.Toast("At most 200 regex entries.", "error"); return; }
        }
        else
        {
            var normalized = Blocklists.NormalizeUserDomain(value);
            if (normalized == null) { _ctx.Toast("Enter a domain such as ads.example.com.", "error"); return; }
            value = normalized;
        }
        var existing = _settings.Rules.FirstOrDefault(r => r.Kind == kind && r.Value == value);
        if (existing != null)
        {
            if (existing.Type == type) { _ctx.Toast("That entry already exists.", "info"); return; }
            _settings.Rules.Remove(existing);  // moving between allow and deny
        }
        if (_settings.Rules.Count >= 5000) { _ctx.Toast("Too many entries.", "error"); return; }
        _settings.Rules.Add(new DomainRule
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Type = type,
            Kind = kind,
            Value = value,
            Comment = (comment ?? "").Trim(),
            Enabled = true,
            AddedUtc = DateTime.UtcNow
        });
        Save();
        RebuildRulesOnly();
        _ctx.Toast($"{(type == "allow" ? "Allowed" : "Blocked")}: {value}", "success");
    }

    private void RuleRemove(string id)
    {
        if (_settings.Rules.RemoveAll(r => r.Id == id) == 0) return;
        Save();
        RebuildRulesOnly();
    }

    private void RuleToggle(string id, bool on)
    {
        var rule = _settings.Rules.FirstOrDefault(r => r.Id == id);
        if (rule == null) return;
        rule.Enabled = on;
        Save();
        RebuildRulesOnly();
    }

    /// <summary>"Test a domain": what would the filter do, and (if running) what does the engine answer.</summary>
    private async Task TestDomain(string input)
    {
        string? domain = Blocklists.NormalizeUserDomain(input);
        if (domain == null)
        {
            _ctx.Post("pihole.test", new { domain = input, error = "Not a valid domain." });
            return;
        }
        var verdict = _filter.Check(domain);
        string text = verdict switch
        {
            FilterVerdict.Blocked => "Blocked by an adlist (gravity)",
            FilterVerdict.BlockedByRule => "Blocked by your deny list",
            FilterVerdict.AllowedByRule => "Allowed by your allow list",
            FilterVerdict.AllowedByList => "Allowed by an exception in an adlist",
            _ => "Not blocked"
        };
        List<string>? answers = null;
        var proxy = _proxy;
        if (proxy?.Running == true)
        {
            try
            {
                var response = await proxy.HandleAsync(DnsMessage.BuildQuery(domain, DnsMessage.TypeA, 1), tcp: true, client: "test").ConfigureAwait(false);
                if (response != null) answers = DnsMessage.ReadAddresses(response);
            }
            catch { }
        }
        _ctx.Post("pihole.test", new
        {
            domain,
            blocked = verdict is FilterVerdict.Blocked or FilterVerdict.BlockedByRule,
            verdict = text,
            answers
        });
    }

    // ================= Browser Secure DNS policies =================

    private void BrowserPolicy(bool on, bool dryRun)
    {
        Task.Run(() =>
        {
            var plan = new ChangePlan(dryRun);
            try
            {
                if (on) PrivacySwitches.TurnOn(PrivacySwitches.BrowserDoh, _settings.BrowserBackups, _ctx.IsElevated, plan);
                else if (_settings.BrowserBackups.ContainsKey(PrivacySwitches.BrowserDoh.Id))
                    PrivacySwitches.Undo(PrivacySwitches.BrowserDoh, _settings.BrowserBackups, _ctx.IsElevated, plan);
                else PrivacySwitches.TurnOff(PrivacySwitches.BrowserDoh, _settings.BrowserBackups, _ctx.IsElevated, plan);
            }
            catch (Exception ex) { plan.Errors.Add(ex.Message); }
            if (!dryRun)
            {
                Save();
                _ctx.Toast(plan.Error ?? (on ? "Browser Secure DNS turned off by policy. Restart the browsers." : "Browser policies undone."), plan.Error == null ? "success" : "error");
            }
            PostPlan(on ? "Turn off Secure DNS in browsers" : "Undo browser policies", plan);
            PostState();
        });
    }
}
