using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace MultiKeyDashboard.Modules.Syncthing;

/// <summary>Where a Syncthing instance's GUI/REST API listens and its API key, read from its config.xml (read-only).</summary>
internal sealed record SyncthingEndpoint(string BaseUrl, string ApiKey, bool Tls, string ConfigPath);

/// <summary>
/// Syncthing's REST API on the loopback address (docs.syncthing.net/dev/rest.html). The API key is sent as X-API-Key. A GUI
/// with TLS on uses Syncthing's self-signed certificate, which is accepted for loopback addresses only.
/// </summary>
internal sealed class SyncthingApi : IDisposable
{
    private readonly HttpClient _http;

    public SyncthingApi()
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None
                || (request.RequestUri is { } u && IPAddress.TryParse(u.Host, out var ip) && IPAddress.IsLoopback(ip))
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
    }

    /// <summary>Reads &lt;gui&gt; from config.xml: address and apikey. Null when the file is missing or has no API key.</summary>
    public static SyncthingEndpoint? ReadEndpoint(string configXml)
    {
        try
        {
            if (!File.Exists(configXml)) return null;
            var gui = XDocument.Load(configXml).Root?.Element("gui");
            if (gui == null) return null;
            string address = (gui.Element("address")?.Value ?? "127.0.0.1:8384").Trim();
            string key = (gui.Element("apikey")?.Value ?? "").Trim();
            bool tls = string.Equals((string?)gui.Attribute("tls"), "true", StringComparison.OrdinalIgnoreCase);
            if (key.Length == 0 || address.StartsWith("/", StringComparison.Ordinal) || address.StartsWith("unix", StringComparison.OrdinalIgnoreCase)) return null;
            // "0.0.0.0:8384", ":8384" or "[::]:8384" listen everywhere: talk to it on loopback.
            int colon = address.LastIndexOf(':');
            if (colon < 0) return null;
            string host = address[..colon].Trim('[', ']');
            string port = address[(colon + 1)..];
            if (!int.TryParse(port, out int p) || p is < 1 or > 65535) return null;
            if (host.Length == 0 || host == "0.0.0.0" || host == "::") host = "127.0.0.1";
            if (!IPAddress.TryParse(host, out var ip) || !IPAddress.IsLoopback(ip))
            {
                if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1"; // Only ever talk to this PC.
            }
            string hostPart = host.Contains(':') ? "[" + host + "]" : host;
            return new SyncthingEndpoint($"{(tls ? "https" : "http")}://{hostPart}:{p}", key, tls, configXml);
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> HealthyAsync(SyncthingEndpoint ep, CancellationToken ct = default)
    {
        try
        {
            using var r = await _http.GetAsync(ep.BaseUrl + "/rest/noauth/health", ct);
            return r.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<JsonNode?> GetAsync(SyncthingEndpoint ep, string path, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ep.BaseUrl + path);
        req.Headers.Add("X-API-Key", ep.ApiKey);
        using var r = await _http.SendAsync(req, ct);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"Syncthing answered {(int)r.StatusCode} for {path}.");
        return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
    }

    public async Task<string?> PostAsync(SyncthingEndpoint ep, string path, JsonNode? body, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ep.BaseUrl + path);
            req.Headers.Add("X-API-Key", ep.ApiKey);
            req.Content = new StringContent(body?.ToJsonString() ?? "", Encoding.UTF8, "application/json");
            using var r = await _http.SendAsync(req, ct);
            if (r.IsSuccessStatusCode) return null;
            string text = (await r.Content.ReadAsStringAsync(ct)).Trim();
            return $"Syncthing answered {(int)r.StatusCode}{(text.Length > 0 ? ": " + (text.Length > 200 ? text[..200] : text) : ".")}";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>One snapshot for the tab: this device, folders with sync state, devices with connection state, totals.</summary>
    public async Task<SyncthingStatus> StatusAsync(SyncthingEndpoint ep, CancellationToken ct = default)
    {
        var status = await GetAsync(ep, "/rest/system/status", ct);
        var version = await GetAsync(ep, "/rest/system/version", ct);
        var connections = await GetAsync(ep, "/rest/system/connections", ct);
        var folders = await GetAsync(ep, "/rest/config/folders", ct) as JsonArray ?? new JsonArray();
        var devices = await GetAsync(ep, "/rest/config/devices", ct) as JsonArray ?? new JsonArray();
        string myId = Str(status?["myID"]);

        var result = new SyncthingStatus
        {
            MyId = myId,
            Version = Str(version?["version"]),
            UptimeSeconds = Num(status?["uptime"]),
            InBytesTotal = Num(connections?["total"]?["inBytesTotal"]),
            OutBytesTotal = Num(connections?["total"]?["outBytesTotal"]),
            At = DateTime.UtcNow
        };
        try
        {
            var completion = await GetAsync(ep, "/rest/db/completion", ct);
            result.Completion = completion?["completion"] is JsonValue c && c.TryGetValue(out double d) ? d : 100;
        }
        catch
        {
            result.Completion = -1;
        }

        foreach (var f in folders.OfType<JsonObject>().Take(30))
        {
            string id = Str(f["id"]);
            var item = new SyncthingFolder { Id = id, Label = Str(f["label"]) is { Length: > 0 } l ? l : id, Path = Str(f["path"]), Paused = f["paused"]?.GetValueKind() == JsonValueKind.True, Type = Str(f["type"]) };
            try
            {
                var s = await GetAsync(ep, "/rest/db/status?folder=" + Uri.EscapeDataString(id), ct);
                item.State = Str(s?["state"]);
                double global = Num(s?["globalBytes"]), need = Num(s?["needBytes"]);
                item.GlobalBytes = global;
                item.NeedBytes = need;
                item.Percent = global > 0 ? Math.Round(100 * (global - need) / global, 1) : 100;
                item.Error = Str(s?["error"]);
            }
            catch
            {
                item.State = "unknown";
            }
            result.Folders.Add(item);
        }

        var conn = connections?["connections"] as JsonObject;
        foreach (var d in devices.OfType<JsonObject>())
        {
            string id = Str(d["deviceID"]);
            if (id == myId) continue;
            var c = conn?[id];
            result.Devices.Add(new SyncthingDevice
            {
                Id = id,
                Name = Str(d["name"]) is { Length: > 0 } n ? n : id[..Math.Min(7, id.Length)],
                Connected = c?["connected"]?.GetValueKind() == JsonValueKind.True,
                Paused = d["paused"]?.GetValueKind() == JsonValueKind.True,
                Address = Str(c?["address"]),
                ClientVersion = Str(c?["clientVersion"])
            });
        }
        return result;
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";

    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : 0;

    public void Dispose() => _http.Dispose();
}

internal sealed class SyncthingStatus
{
    public string MyId { get; set; } = "";
    public string Version { get; set; } = "";
    public double UptimeSeconds { get; set; }
    public double InBytesTotal { get; set; }
    public double OutBytesTotal { get; set; }
    public double Completion { get; set; }
    public DateTime At { get; set; }
    public List<SyncthingFolder> Folders { get; } = new();
    public List<SyncthingDevice> Devices { get; } = new();
}

internal sealed class SyncthingFolder
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Path { get; set; } = "";
    public string Type { get; set; } = "";
    public string State { get; set; } = "";
    public bool Paused { get; set; }
    public double GlobalBytes { get; set; }
    public double NeedBytes { get; set; }
    public double Percent { get; set; }
    public string Error { get; set; } = "";
}

internal sealed class SyncthingDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Connected { get; set; }
    public bool Paused { get; set; }
    public string Address { get; set; } = "";
    public string ClientVersion { get; set; } = "";
}
