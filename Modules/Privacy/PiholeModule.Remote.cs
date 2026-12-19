using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>Remote mode: the same dashboard for a real Pi-hole (v6 REST API).</summary>
public sealed partial class PiholeModule
{
    private PiholeApi? _api;
    private readonly SemaphoreSlim _remoteLock = new(1, 1);
    private bool _remoteConnected;
    private string? _remoteError;
    private bool? _remoteBlocking;
    private int? _remoteTimer;
    private int _remoteBusy;
    private List<JsonElement> _remoteListCache = new();
    private List<JsonElement> _remoteDomainCache = new();

    private object RemoteStatePayload() => new
    {
        address = _settings.RemoteAddress,
        connected = _remoteConnected,
        hasPassword = _settings.RemotePassword.Length > 0,
        error = _remoteError,
        pinned = _settings.RemoteThumbprint.Length > 0,
        pointed = AdapterDns.LoadBackup()?.Mode == "pihole-remote",
        blocking = _remoteBlocking,
        timer = _remoteTimer
    };

    private string? RemoteAdminUrl() =>
        PiholeApi.NormalizeBase(_settings.RemoteAddress) is { } b ? new Uri(b, "admin/").ToString() : null;

    // ================= Session =================

    private async Task RemoteConnect(string address, string password, bool trust)
    {
        await _remoteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PiholeApi.NormalizeBase(address) is not { } baseUri) throw new ArgumentException("Enter the Pi-hole address, for example 192.168.1.2 or https://pi.hole.");
            bool sameHost = PiholeApi.NormalizeBase(_settings.RemoteAddress)?.Equals(baseUri) == true;
            if (password.Length == 0 && sameHost) password = PiholeApi.Unprotect(_settings.RemotePassword);
            string? pin = sameHost ? _settings.RemoteThumbprint : null;

            var api = new PiholeApi(address, pin, trust);
            try
            {
                await api.LoginAsync(password, _cts.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (api.CertificateUntrusted && !trust)
            {
                api.Dispose();
                throw new InvalidOperationException("This Pi-hole uses a self-signed certificate. Tick \"Trust this Pi-hole's certificate\" to pin it. " + ex.Message);
            }
            catch
            {
                api.Dispose();
                throw;
            }

            _api?.Dispose();
            _api = api;
            _remoteConnected = true;
            _remoteError = null;
            _settings.RemoteAddress = baseUri.ToString();
            _settings.RemotePassword = PiholeApi.Protect(password);
            _settings.RemoteThumbprint = api.CertificateUntrusted ? api.SeenThumbprint ?? "" : "";
            _settings.Mode = "remote";
            Save();
            _ctx.Toast("Connected to Pi-hole at " + baseUri.Host + ".", "success");
        }
        catch (Exception ex)
        {
            _remoteConnected = false;
            _remoteError = Friendly(ex);
            _ctx.Toast("Pi-hole: " + _remoteError, "error");
        }
        finally
        {
            _remoteLock.Release();
        }
        PostState();
        if (_remoteConnected) await RemoteRefreshAll().ConfigureAwait(false);
    }

    private async Task RemoteDisconnect()
    {
        await _remoteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_api != null) await _api.LogoutAsync().ConfigureAwait(false);
            _api?.Dispose();
            _api = null;
            _remoteConnected = false;
            _remoteError = null;
            _settings.RemotePassword = "";
            _settings.RemoteThumbprint = "";
            Save();
        }
        finally
        {
            _remoteLock.Release();
        }
        PostState();
    }

    /// <summary>Signs in with the stored password when needed. Null if not configured.</summary>
    private async Task<PiholeApi?> EnsureApi()
    {
        if (_api != null) return _api;
        if (_settings.RemoteAddress.Length == 0) return null;
        await _remoteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_api != null) return _api;
            var api = new PiholeApi(_settings.RemoteAddress, _settings.RemoteThumbprint, trustOnFirstUse: false);
            try
            {
                await api.LoginAsync(PiholeApi.Unprotect(_settings.RemotePassword), _cts.Token).ConfigureAwait(false);
            }
            catch
            {
                api.Dispose();
                throw;
            }
            _api = api;
            _remoteConnected = true;
            _remoteError = null;
            return api;
        }
        finally
        {
            _remoteLock.Release();
        }
    }

    private static string Friendly(Exception ex) => ex switch
    {
        TaskCanceledException => "The Pi-hole did not answer in time.",
        HttpRequestException { InnerException: SocketException se } => $"Could not reach the Pi-hole ({se.SocketErrorCode}).",
        HttpRequestException h when h.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) =>
            "The Pi-hole's certificate changed or is not trusted. Disconnect and connect again to pin it.",
        _ => ex.Message
    };

    private async Task RemoteCall(string what, Func<PiholeApi, Task> work, bool refreshLists = false)
    {
        try
        {
            var api = await EnsureApi().ConfigureAwait(false) ?? throw new InvalidOperationException("Connect to your Pi-hole first.");
            await work(api).ConfigureAwait(false);
            if (what.Length > 0) _ctx.Toast(what, "success");
        }
        catch (Exception ex)
        {
            _remoteError = Friendly(ex);
            _ctx.Toast("Pi-hole: " + _remoteError, "error");
        }
        if (refreshLists) await RemoteListsAndDomains().ConfigureAwait(false);
        await RemoteRefreshDashboard().ConfigureAwait(false);
    }

    // ================= Reading =================

    private async Task RemoteRefreshAll()
    {
        await RemoteRefreshDashboard().ConfigureAwait(false);
        await RemoteListsAndDomains().ConfigureAwait(false);
    }

    private async Task RemoteRefreshDashboard()
    {
        if (_settings.Mode != "remote" || Interlocked.Exchange(ref _remoteBusy, 1) == 1) return;
        try
        {
            var api = await EnsureApi().ConfigureAwait(false);
            if (api == null) return;
            var ct = _cts.Token;
            var summary = api.GetAsync("stats/summary", ct);
            var history = api.GetAsync("history", ct);
            var topBlocked = api.GetAsync("stats/top_domains?blocked=true&count=10", ct);
            var topPermitted = api.GetAsync("stats/top_domains?count=10", ct);
            var topClients = api.GetAsync("stats/top_clients?count=10", ct);
            var queries = api.GetAsync("queries?length=200", ct);
            var blocking = api.GetAsync("dns/blocking", ct);
            await Task.WhenAll(summary, history, topBlocked, topPermitted, topClients, queries, blocking).ConfigureAwait(false);

            var s = summary.Result;
            var q = Prop(s, "queries");
            int total = Int(q, "total"), blocked = Int(q, "blocked");
            var b = blocking.Result;
            _remoteBlocking = Str(b, "blocking") switch { "enabled" => true, "disabled" => false, _ => null };
            _remoteTimer = Prop(b, "timer").ValueKind == JsonValueKind.Number ? (int)Prop(b, "timer").GetDouble() : null;
            _remoteConnected = true;
            _remoteError = null;

            _ctx.Post("pihole.stats", new
            {
                source = "remote",
                domains = Int(Prop(s, "gravity"), "domains_being_blocked"),
                gravityUpdated = Int(Prop(s, "gravity"), "last_update") is var lu and > 0 ? DateTimeOffset.FromUnixTimeSeconds(lu).UtcDateTime : (DateTime?)null,
                clients = Int(Prop(s, "clients"), "active"),
                blocking = _remoteBlocking,
                timer = _remoteTimer,
                stats = new
                {
                    queries = total,
                    blocked,
                    cached = Int(q, "cached"),
                    forwarded = Int(q, "forwarded"),
                    blockedPercent = Math.Round(Prop(q, "percent_blocked").ValueKind == JsonValueKind.Number ? Prop(q, "percent_blocked").GetDouble() : 0, 1),
                    hours = Arr(history.Result, "history").Select(h => new
                    {
                        start = DateTimeOffset.FromUnixTimeMilliseconds((long)(Num(h, "timestamp") * 1000)).UtcDateTime,
                        total = Int(h, "total"),
                        blocked = Int(h, "blocked")
                    }).ToList(),
                    topBlocked = Arr(topBlocked.Result, "domains").Select(d => new { name = Str(d, "domain"), count = Int(d, "count") }).ToList(),
                    topPermitted = Arr(topPermitted.Result, "domains").Select(d => new { name = Str(d, "domain"), count = Int(d, "count") }).ToList(),
                    topClients = Arr(topClients.Result, "clients").Select(c => new { name = Str(c, "name") is { Length: > 0 } n ? n : Str(c, "ip"), count = Int(c, "count") }).ToList(),
                    recent = Arr(queries.Result, "queries").Select(x => new
                    {
                        time = DateTimeOffset.FromUnixTimeMilliseconds((long)(Num(x, "time") * 1000)).UtcDateTime,
                        name = Str(x, "domain"),
                        type = Str(x, "type"),
                        result = PiholeApi.ResultFor(Str(x, "status")),
                        rule = Str(x, "status").ToLowerInvariant(),
                        client = Str(Prop(x, "client"), "name") is { Length: > 0 } cn ? cn : Str(Prop(x, "client"), "ip"),
                        ms = Math.Round(Num(Prop(x, "reply"), "time") * 1000, 1)
                    }).ToList()
                }
            });
        }
        catch (Exception ex)
        {
            _remoteError = Friendly(ex);
            _remoteConnected = false;
            if (ex is InvalidOperationException) { _api?.Dispose(); _api = null; }
            _ctx.Post("pihole.stats", new { source = "remote", error = _remoteError });
        }
        finally
        {
            Interlocked.Exchange(ref _remoteBusy, 0);
        }
    }

    private async Task RemoteListsAndDomains()
    {
        if (_settings.Mode != "remote") return;
        try
        {
            var api = await EnsureApi().ConfigureAwait(false);
            if (api == null) return;
            var lists = api.GetAsync("lists", _cts.Token);
            var domains = api.GetAsync("domains", _cts.Token);
            await Task.WhenAll(lists, domains).ConfigureAwait(false);
            _remoteListCache = Arr(lists.Result, "lists").ToList();
            _remoteDomainCache = Arr(domains.Result, "domains").ToList();
            _ctx.Post("pihole.remoteLists", new
            {
                adlists = _remoteListCache.Select(l => new
                {
                    id = Str(l, "address"),
                    url = Str(l, "address"),
                    comment = Str(l, "comment"),
                    enabled = Prop(l, "enabled").ValueKind == JsonValueKind.True,
                    count = Int(l, "number"),
                    updated = Int(l, "date_updated") is var du and > 0 ? DateTimeOffset.FromUnixTimeSeconds(du).UtcDateTime : (DateTime?)null,
                    listType = Str(l, "type").Length > 0 ? Str(l, "type") : "block",
                    error = Int(l, "invalid_domains") > 0 ? $"{Int(l, "invalid_domains")} invalid lines" : null
                }),
                rules = _remoteDomainCache.Select(d =>
                {
                    string kind = Str(d, "kind");
                    string value = Str(d, "domain");
                    var wild = Regex.Match(value, @"^\(\\\.\|\^\)(.+)\$$");
                    bool isWild = kind == "regex" && wild.Success && !Regex.IsMatch(Regex.Unescape(wild.Groups[1].Value), @"[\*\+\?\[\]\(\)\|\\\^\$]");
                    return new
                    {
                        id = $"{Str(d, "type")}/{kind}/{value}",
                        type = Str(d, "type"),
                        kind = isWild ? "wildcard" : kind,
                        value = isWild ? Regex.Unescape(wild.Groups[1].Value) : value,
                        comment = Str(d, "comment"),
                        enabled = Prop(d, "enabled").ValueKind == JsonValueKind.True,
                        addedUtc = Int(d, "date_added") is var da and > 0 ? DateTimeOffset.FromUnixTimeSeconds(da).UtcDateTime : (DateTime?)null
                    };
                })
            });
        }
        catch (Exception ex)
        {
            _ctx.Post("pihole.remoteLists", new { error = Friendly(ex) });
        }
    }

    // ================= Changes =================

    private Task RemoteBlocking(bool on, int seconds) => RemoteCall(
        on ? "Pi-hole blocking enabled." : seconds > 0 ? $"Pi-hole blocking paused for {FormatSeconds(seconds)}." : "Pi-hole blocking disabled.",
        api => api.SendAsync(HttpMethod.Post, "dns/blocking", new Dictionary<string, object?> { ["blocking"] = on, ["timer"] = seconds > 0 ? seconds : null }, _cts.Token));

    private Task RemoteListAdd(string url, string comment)
    {
        url = (url ?? "").Trim();
        if (!Blocklists.IsValidUrl(url)) { _ctx.Toast("Enter an http(s) address of a blocklist.", "error"); return Task.CompletedTask; }
        return RemoteCall("Adlist added. Run \"Update gravity\" on the Pi-hole to load it.",
            api => api.SendAsync(HttpMethod.Post, "lists?type=block", new { address = url, comment = comment.Trim(), enabled = true }, _cts.Token), refreshLists: true);
    }

    private Task RemoteListRemove(string address, string listType) => RemoteCall("Adlist removed.",
        api => api.SendAsync(HttpMethod.Delete, $"lists/{Uri.EscapeDataString(address)}?type={(listType == "allow" ? "allow" : "block")}", null, _cts.Token), refreshLists: true);

    private Task RemoteListToggle(string address, string listType, bool on)
    {
        var existing = _remoteListCache.FirstOrDefault(l => Str(l, "address") == address);
        string type = listType == "allow" ? "allow" : "block";
        var groups = existing.ValueKind == JsonValueKind.Object && Prop(existing, "groups").ValueKind == JsonValueKind.Array
            ? Prop(existing, "groups").EnumerateArray().Select(g => g.GetInt32()).ToArray() : new[] { 0 };
        return RemoteCall("", api => api.SendAsync(HttpMethod.Put, $"lists/{Uri.EscapeDataString(address)}?type={type}",
            new { comment = existing.ValueKind == JsonValueKind.Object ? Str(existing, "comment") : "", type, groups, enabled = on }, _cts.Token), refreshLists: true);
    }

    private Task RemoteGravity() => RemoteCall("", async api =>
    {
        _ctx.Toast("Updating gravity on the Pi-hole…", "info");
        string tail = await api.RunGravityAsync(_cts.Token).ConfigureAwait(false);
        _ctx.Toast("Pi-hole gravity updated." + (tail.Length > 0 ? " " + tail.Split('\n')[^1] : ""), "success");
    }, refreshLists: true);

    private Task RemoteDomainAdd(string type, string kind, string value, string comment)
    {
        value = (value ?? "").Trim();
        string apiKind = kind == "exact" ? "exact" : "regex";
        if (kind == "regex")
        {
            if (!FilterSnapshot.TryRegex(value, out _, out string? error)) { _ctx.Toast("Invalid regular expression: " + error, "error"); return Task.CompletedTask; }
        }
        else
        {
            var d = Blocklists.NormalizeUserDomain(value);
            if (d == null) { _ctx.Toast("Enter a domain such as ads.example.com.", "error"); return Task.CompletedTask; }
            // Pi-hole stores wildcards as the regex (\.|^)domain$.
            value = kind == "wildcard" ? @"(\.|^)" + Regex.Escape(d) + "$" : d;
        }
        return RemoteCall($"{(type == "allow" ? "Allowed" : "Blocked")} on the Pi-hole.",
            api => api.SendAsync(HttpMethod.Post, $"domains/{type}/{apiKind}", new { domain = value, comment = comment.Trim(), enabled = true }, _cts.Token), refreshLists: true);
    }

    private Task RemoteDomainRemove(string id)
    {
        var parts = id.Split('/', 3);
        if (parts.Length != 3) return Task.CompletedTask;
        return RemoteCall("Entry removed.", api => api.SendAsync(HttpMethod.Delete, $"domains/{parts[0]}/{parts[1]}/{Uri.EscapeDataString(parts[2])}", null, _cts.Token), refreshLists: true);
    }

    private Task RemoteDomainToggle(string id, bool on)
    {
        var parts = id.Split('/', 3);
        if (parts.Length != 3) return Task.CompletedTask;
        var existing = _remoteDomainCache.FirstOrDefault(d => Str(d, "type") == parts[0] && Str(d, "kind") == parts[1] && Str(d, "domain") == parts[2]);
        var groups = existing.ValueKind == JsonValueKind.Object && Prop(existing, "groups").ValueKind == JsonValueKind.Array
            ? Prop(existing, "groups").EnumerateArray().Select(g => g.GetInt32()).ToArray() : new[] { 0 };
        return RemoteCall("", api => api.SendAsync(HttpMethod.Put, $"domains/{parts[0]}/{parts[1]}/{Uri.EscapeDataString(parts[2])}",
            new { type = parts[0], kind = parts[1], comment = existing.ValueKind == JsonValueKind.Object ? Str(existing, "comment") : "", groups, enabled = on }, _cts.Token), refreshLists: true);
    }

    // ================= Point this PC at the Pi-hole =================

    private void RemotePoint(bool dryRun)
    {
        if (!dryRun && !_ctx.IsElevated)
        {
            _ctx.Toast("Changing DNS servers needs administrator. The installed app runs as administrator.", "error");
            return;
        }
        Task.Run(async () =>
        {
            var plan = new ChangePlan(dryRun);
            try
            {
                if (PiholeApi.NormalizeBase(_settings.RemoteAddress) is not { } baseUri) throw new InvalidOperationException("Connect to your Pi-hole first.");
                var addresses = IPAddress.TryParse(baseUri.Host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(baseUri.Host).ConfigureAwait(false);
                var v4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Select(a => a.ToString()).Distinct().ToArray();
                var v6 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(a) && !a.IsIPv6LinkLocal).Select(a => a.ToString()).Distinct().ToArray();
                if (v4.Length == 0 && addresses.Any(IPAddress.IsLoopback)) throw new InvalidOperationException($"{baseUri.Host} is this PC itself. Use the Pi-hole's network address (for example 192.168.1.2), or use \"This PC\" mode.");
                if (v4.Length == 0) throw new InvalidOperationException($"Could not find an IPv4 address for {baseUri.Host}.");
                // Make sure it really answers DNS before switching.
                plan.Add($"Check that {v4[0]} answers DNS queries");
                if (!plan.DryRun)
                {
                    using var probe = new PlainUpstream("Pi-hole", new[] { IPAddress.Parse(v4[0]) });
                    await Upstreams.ProbeAsync(probe, "www.msftconnecttest.com", _cts.Token).ConfigureAwait(false);
                }
                lock (AdapterDns.ChangeLock)
                {
                    if (AdapterDns.LoadBackup()?.Mode == "proxy") throw new InvalidOperationException("The local engine is using DNS. Turn it off in local mode first.");
                    AdapterDns.Apply(AdapterDns.ReadAdapters().Where(a => a.Switchable), v4, v6, "pihole-remote", plan);
                    if (plan.Errors.Count > 0 && !plan.DryRun) AdapterDns.Restore(new ChangePlan(false));
                }
                if (v6.Length == 0) plan.Add("Note: the Pi-hole has no IPv6 address here, so IPv6 DNS stays automatic");
            }
            catch (Exception ex)
            {
                plan.Errors.Add(Friendly(ex));
            }
            PostPlan("Point this PC at my Pi-hole", plan);
            if (!plan.DryRun) _ctx.Toast(plan.Error ?? "This PC now uses your Pi-hole for DNS.", plan.Error == null ? "success" : "error");
            PostState();
        });
    }

    private void RemoteRestore(bool dryRun)
    {
        if (!dryRun && !_ctx.IsElevated)
        {
            _ctx.Toast("Changing DNS servers needs administrator.", "error");
            return;
        }
        Task.Run(() =>
        {
            var plan = new ChangePlan(dryRun);
            lock (AdapterDns.ChangeLock)
            {
                if (AdapterDns.Restore(plan, "pihole-remote") == 0 && plan.Steps.Count == 0) plan.Add("Nothing to restore.");
            }
            PostPlan("Restore original DNS", plan);
            if (!plan.DryRun) _ctx.Toast(plan.Error ?? "Original DNS restored.", plan.Error == null ? "success" : "error");
            PostState();
        });
    }

    private void DisposeRemote()
    {
        var api = _api;
        _api = null;
        if (api == null) return;
        try { api.LogoutAsync().Wait(1500); } catch { }
        api.Dispose();
    }

    // ================= JSON helpers =================

    private static JsonElement Prop(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    private static int Int(JsonElement e, string name) =>
        Prop(e, name) is { ValueKind: JsonValueKind.Number } v ? (int)Math.Min(int.MaxValue, v.GetDouble()) : 0;

    private static double Num(JsonElement e, string name) =>
        Prop(e, name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : 0;

    private static string Str(JsonElement e, string name) =>
        Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        Prop(e, name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
