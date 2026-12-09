using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>Phone remote, part 5: Wake-on-LAN (wake other devices; help make this PC wakeable).</summary>
public sealed partial class RemoteModule
{
    private const int MaxWakeTargets = 30;
    private List<WakeAdapter> _wakeAdapters = new();
    private int _wakeQuerying;

    private bool HandleWake(string type, JsonElement payload)
    {
        switch (type)
        {
            case "wakeSave":
                SaveWakeTarget(payload);
                return true;
            case "wakeDelete":
                _settings.WakeTargets.RemoveAll(t => t.Id == ModuleContext.GetString(payload, "id"));
                _ctx.SaveSettings(_settings);
                SendState();
                BroadcastWake();
                return true;
            case "wakeSend":
            {
                var target = _settings.WakeTargets.FirstOrDefault(t => t.Id == ModuleContext.GetString(payload, "id"));
                if (target == null) return true;
                _ = Task.Run(() =>
                {
                    var (sent, error) = WakeOnLan.Send(target, dryRun: false);
                    _ctx.Toast(error ?? $"Wake packet sent to {target.Name} ({sent} network path{(sent == 1 ? "" : "s")}).", error == null ? "success" : "error");
                });
                return true;
            }
            case "wakeArp":
                _ = Task.Run(async () =>
                {
                    var entries = WakeOnLan.ReadArp();
                    var names = await WakeOnLan.ResolveNamesAsync(entries.Select(e => e.Ip));
                    _ctx.Post("remote.arp", entries.Select(e => new
                    {
                        ip = e.Ip,
                        mac = e.Mac,
                        name = names.TryGetValue(e.Ip, out var n) ? n : ""
                    }).ToList());
                });
                return true;
            case "wakeQuery":
                QueryThisPc();
                return true;
            case "wakeEnable":
            {
                string name = ModuleContext.GetString(payload, "name");
                var adapter = _wakeAdapters.FirstOrDefault(a => a.Name == name);
                if (adapter == null) return true;
                _ = Task.Run(() =>
                {
                    string? error = WakeOnLan.EnableWake(adapter);
                    _ctx.Toast(error ?? $"Wake on Magic Packet turned on for {adapter.Name}.", error == null ? "success" : "error");
                    if (error == null) QueryThisPc();
                });
                return true;
            }
            default:
                return false;
        }
    }

    private void SaveWakeTarget(JsonElement payload)
    {
        string id = ModuleContext.GetString(payload, "id");
        string name = ModuleContext.GetString(payload, "name").Trim();
        string? mac = WakeOnLan.NormalizeMac(ModuleContext.GetString(payload, "mac"));
        string broadcast = ModuleContext.GetString(payload, "broadcast").Trim();
        int port = ModuleContext.GetInt(payload, "port", 9);

        if (mac == null)
        {
            _ctx.Toast("Enter a MAC address like AA:BB:CC:DD:EE:FF.", "error");
            return;
        }
        if (broadcast.Length > 0 && (!System.Net.IPAddress.TryParse(broadcast, out var b) || b.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
        {
            _ctx.Toast("The broadcast address must be an IPv4 address like 192.168.1.255 (or empty).", "error");
            return;
        }
        if (port is not (7 or 9)) port = 9;
        name = new string(name.Where(c => !char.IsControl(c)).ToArray());
        if (name.Length == 0) name = mac;
        if (name.Length > 40) name = name[..40];

        var existing = _settings.WakeTargets.FirstOrDefault(t => t.Id == id);
        if (existing == null)
        {
            if (_settings.WakeTargets.Count >= MaxWakeTargets)
            {
                _ctx.Toast($"Up to {MaxWakeTargets} devices.", "error");
                return;
            }
            existing = new WakeTarget();
            _settings.WakeTargets.Add(existing);
        }
        existing.Name = name;
        existing.Mac = mac;
        existing.Broadcast = broadcast;
        existing.Port = port;
        _ctx.SaveSettings(_settings);
        _ctx.Toast($"Saved {name}.", "success");
        SendState();
        BroadcastWake();
    }

    private void QueryThisPc()
    {
        if (Interlocked.Exchange(ref _wakeQuerying, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var adapters = WakeOnLan.LocalAdapters();
                PostThisPc(adapters, checking: true);
                WakeOnLan.QueryWakeSettings(adapters);
                _wakeAdapters = adapters;
                PostThisPc(adapters, checking: false);
            }
            catch
            {
                // Leave the previous answer.
            }
            finally
            {
                Interlocked.Exchange(ref _wakeQuerying, 0);
            }
        });
    }

    private void PostThisPc(List<WakeAdapter> adapters, bool checking)
    {
        var main = adapters.FirstOrDefault(a => a.Wired) ?? adapters.FirstOrDefault();
        string link = main != null ? WakeLink(main) : "";
        _ctx.Post("remote.thisPc", new
        {
            checking,
            elevated = _ctx.IsElevated,
            testInstance = ModuleHost.IsTestInstance,
            fastStartup = WakeOnLan.FastStartupOn(),
            computer = Environment.MachineName,
            wakeLink = link,
            wakeQr = link.Length > 0 ? QrDataUrl(link) : "",
            adapters = adapters.Select(a => new
            {
                name = a.Name,
                description = a.Description,
                mac = a.Mac,
                status = a.Status,
                wired = a.Wired,
                ip = a.Ip,
                broadcast = a.Broadcast,
                magicPacket = a.MagicPacket,
                advancedMagic = a.AdvancedMagic,
                armed = a.Armed,
                advanced = a.Advanced.Select(p => new { name = p.Name, value = p.Value }).ToList()
            }).ToList()
        });
    }

    /// <summary>The "wake link" for phone Wake-on-LAN apps: MAC, broadcast address and port in one URI.</summary>
    private static string WakeLink(WakeAdapter a) =>
        $"wol://{a.Mac}?broadcast={(a.Broadcast.Length > 0 ? a.Broadcast : "255.255.255.255")}&port=9";

    private object WakeListForPhone() =>
        _settings.WakeTargets.Select(t => new { id = t.Id, name = t.Name, mac = t.Mac }).ToList();

    private void BroadcastWake()
    {
        var server = _server;
        if (server == null || server.EventClientCount == 0) return;
        server.Broadcast("wake", WakeListForPhone());
    }

    public async Task<string?> WakeAsync(string id)
    {
        var target = await _ctx.Dispatcher.InvokeAsync(() => _settings.WakeTargets.FirstOrDefault(t => t.Id == id)).Task;
        if (target == null) return "This device is no longer in the list.";
        return await Task.Run(() => WakeOnLan.Send(target, dryRun: false).Error);
    }
}
