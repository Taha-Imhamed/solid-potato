using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Privacy;

/// <summary>
/// Client for a real Pi-hole's v6 REST API (FTL, /api). Signs in with POST /api/auth and sends the
/// session id in the X-FTL-SID header; a 401 triggers one fresh sign-in. HTTPS certificates that do not
/// chain to a trusted root (Pi-hole's default self-signed one) are accepted only when they match the
/// fingerprint pinned on first connect (trust on first use).
/// Written from the public API documentation; no Pi-hole code is used.
/// </summary>
internal sealed class PiholeApi : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string? _pinned;
    private readonly bool _trustOnFirstUse;
    private readonly SemaphoreSlim _authLock = new(1, 1);
    private string _password = "";
    private string? _sid;

    public PiholeApi(string address, string? pinnedThumbprint, bool trustOnFirstUse)
    {
        _base = NormalizeBase(address) ?? throw new ArgumentException("Enter the Pi-hole address, for example 192.168.1.2 or https://pi.hole.");
        _pinned = string.IsNullOrEmpty(pinnedThumbprint) ? null : pinnedThumbprint;
        _trustOnFirstUse = trustOnFirstUse;
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = ValidateCertificate
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiKeyDashboard/2.0");
    }

    public Uri BaseUri => _base;
    /// <summary>SHA-256 fingerprint of the server certificate seen last (to pin it).</summary>
    public string? SeenThumbprint { get; private set; }
    public bool CertificateUntrusted { get; private set; }

    /// <summary>"192.168.1.2", "pi.hole:8080", "https://pi.hole/admin" become "scheme://host:port/". Plain names default to http.</summary>
    public static Uri? NormalizeBase(string address)
    {
        string s = (address ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) return null;
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || u.Host.Length == 0) return null;
        return new UriBuilder(u.Scheme, u.Host, u.Port).Uri;
    }

    private bool ValidateCertificate(HttpRequestMessage request, X509Certificate2? cert, X509Chain? chain, System.Net.Security.SslPolicyErrors errors)
    {
        if (cert == null) return false;
        SeenThumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
        CertificateUntrusted = errors != System.Net.Security.SslPolicyErrors.None;
        if (!CertificateUntrusted) return true;
        if (_pinned != null) return string.Equals(_pinned, SeenThumbprint, StringComparison.OrdinalIgnoreCase);
        return _trustOnFirstUse;
    }

    // ================= Session =================

    public async Task LoginAsync(string password, CancellationToken ct)
    {
        _password = password;
        await _authLock.WaitAsync(ct).ConfigureAwait(false);
        try { await LoginCoreAsync(ct).ConfigureAwait(false); }
        finally { _authLock.Release(); }
    }

    private async Task LoginCoreAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync(new Uri(_base, "api/auth"), new { password = _password }, ct).ConfigureAwait(false);
        var json = await ReadJson(response, ct).ConfigureAwait(false);
        if (json.TryGetProperty("session", out var session))
        {
            bool valid = session.TryGetProperty("valid", out var v) && v.ValueKind == JsonValueKind.True;
            bool totp = session.TryGetProperty("totp", out var t) && t.ValueKind == JsonValueKind.True;
            string? sid = session.TryGetProperty("sid", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (valid)
            {
                _sid = sid;                                  // null when the Pi-hole has no password
                return;
            }
            if (totp) throw new InvalidOperationException("This Pi-hole uses two-factor sign-in. Create an app password in Pi-hole (Settings > Web interface / API) and use it here.");
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new InvalidOperationException("Pi-hole has no free API sessions. Wait a little or raise webserver.api.max_sessions.");
        throw new InvalidOperationException(ErrorText(json) ?? "Wrong password.");
    }

    public async Task LogoutAsync()
    {
        if (_sid == null) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_base, "api/auth"));
            request.Headers.Add("X-FTL-SID", _sid);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            (await _http.SendAsync(request, cts.Token).ConfigureAwait(false)).Dispose();
        }
        catch { }
        _sid = null;
    }

    // ================= Requests =================

    public Task<JsonElement> GetAsync(string path, CancellationToken ct) => SendAsync(HttpMethod.Get, path, null, ct);

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(_base, "api/" + path.TrimStart('/')));
            if (_sid != null) request.Headers.Add("X-FTL-SID", _sid);
            if (body != null) request.Content = JsonContent.Create(body);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                await _authLock.WaitAsync(ct).ConfigureAwait(false);
                try { await LoginCoreAsync(ct).ConfigureAwait(false); }
                finally { _authLock.Release(); }
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NoContent) return default;
            var json = await ReadJson(response, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(ErrorText(json) ?? $"Pi-hole answered HTTP {(int)response.StatusCode}.");
            return json;
        }
    }

    /// <summary>Starts gravity (POST /api/action/gravity) and returns the last lines of its streamed output.</summary>
    public async Task<string> RunGravityAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "api/action/gravity"));
        if (_sid != null) request.Headers.Add("X-FTL-SID", _sid);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(10));
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, ServerCertificateCustomValidationCallback = ValidateCertificate }) { Timeout = Timeout.InfiniteTimeSpan };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Conflict) throw new InvalidOperationException("Gravity is already running on the Pi-hole.");
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Pi-hole answered HTTP {(int)response.StatusCode}.");
        var text = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return string.Join("\n", lines.Skip(Math.Max(0, lines.Count - 4)));
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) return default;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new InvalidDataException(response.IsSuccessStatusCode
                ? "That address did not answer like a Pi-hole v6 API."
                : $"HTTP {(int)response.StatusCode}: not a Pi-hole v6 API (Pi-hole 5 and older are not supported).");
        }
    }

    private static string? ErrorText(JsonElement json)
    {
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            string msg = e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            string hint = e.TryGetProperty("hint", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "";
            return (msg + (hint.Length > 0 ? " (" + hint + ")" : "")).Trim();
        }
        if (json.ValueKind == JsonValueKind.Object && json.TryGetProperty("session", out var s) && s.TryGetProperty("message", out var sm) && sm.ValueKind == JsonValueKind.String)
            return sm.GetString();
        return null;
    }

    public void Dispose()
    {
        _http.Dispose();
        _authLock.Dispose();
    }

    // ================= Password storage =================

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Pihole");

    /// <summary>DPAPI (current user) so the password is unreadable to other accounts and other PCs.</summary>
    public static string Protect(string password) =>
        password.Length == 0 ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string protectedPassword)
    {
        if (string.IsNullOrEmpty(protectedPassword)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedPassword), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    // ================= Mapping to the dashboard shape =================

    public static bool IsBlockedStatus(string status)
    {
        string s = status.ToUpperInvariant();
        return s.Contains("GRAVITY") || s.Contains("REGEX") || s.Contains("DENYLIST") || s.Contains("BLACKLIST")
               || s.StartsWith("EXTERNAL_BLOCKED") || s == "SPECIAL_DOMAIN";
    }

    public static string ResultFor(string status)
    {
        if (IsBlockedStatus(status)) return "blocked";
        string s = status.ToUpperInvariant();
        if (s.StartsWith("CACHE")) return "cached";
        if (s is "FORWARDED" or "RETRIED" or "RETRIED_DNSSEC" or "IN_PROGRESS") return "allowed";
        return s is "DBBUSY" or "UNKNOWN" ? "failed" : "allowed";
    }
}
