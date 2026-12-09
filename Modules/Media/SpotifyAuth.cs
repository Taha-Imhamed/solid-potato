using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Media;

/// <summary>
/// Spotify sign-in pieces: PKCE values, the authorize URL, the one-shot loopback callback listener
/// and the DPAPI-encrypted refresh token file. No client secret is involved (Authorization Code with PKCE).
/// </summary>
public static class SpotifyAuth
{
    public const int CallbackPort = 8899;
    /// <summary>Must be registered exactly like this in the Spotify app (Spotify does not allow "localhost").</summary>
    public const string RedirectUri = "http://127.0.0.1:8899/callback";
    public const string AuthorizeUrl = "https://accounts.spotify.com/authorize";
    public const string TokenUrl = "https://accounts.spotify.com/api/token";

    public const string Scopes =
        "user-read-playback-state user-modify-playback-state user-read-currently-playing " +
        "playlist-read-private playlist-read-collaborative user-library-read user-library-modify user-read-recently-played";

    /// <summary>A PKCE code verifier (43-128 chars of [A-Za-z0-9-._~]) and its S256 challenge.</summary>
    public static (string Verifier, string Challenge) CreatePkce()
    {
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(64)); // 86 chars
        return (verifier, ChallengeOf(verifier));
    }

    /// <summary>BASE64URL(SHA256(ASCII(verifier))) without padding (RFC 7636 S256).</summary>
    public static string ChallengeOf(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string CreateState() => Base64Url(RandomNumberGenerator.GetBytes(18));

    public static string BuildAuthorizeUrl(string clientId, string challenge, string state) =>
        AuthorizeUrl +
        "?client_id=" + Uri.EscapeDataString(clientId) +
        "&response_type=code" +
        "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
        "&code_challenge_method=S256" +
        "&code_challenge=" + Uri.EscapeDataString(challenge) +
        "&scope=" + Uri.EscapeDataString(Scopes) +
        "&state=" + Uri.EscapeDataString(state);

    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Client IDs are 32 hex characters.</summary>
    public static bool LooksLikeClientId(string id) =>
        id.Length == 32 && id.All(Uri.IsHexDigit);

    // ---------- Refresh token storage (DPAPI, current user) ----------

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Media.Spotify.v1");

    public sealed class StoredToken
    {
        public string ClientId { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public string Scope { get; set; } = "";
        public DateTime SavedUtc { get; set; }
    }

    public static string TokenFile(string dataDirectory) => Path.Combine(MediaHttp.DataFolder(dataDirectory), "spotify-token.bin");

    public static void SaveToken(string dataDirectory, StoredToken token)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(token);
        try
        {
            byte[] encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            MediaHttp.WriteAtomic(TokenFile(dataDirectory), encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static StoredToken? LoadToken(string dataDirectory)
    {
        try
        {
            string file = TokenFile(dataDirectory);
            if (!File.Exists(file)) return null;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var token = JsonSerializer.Deserialize<StoredToken>(plain);
                return token != null && token.RefreshToken.Length > 0 ? token : null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch
        {
            // Another Windows user's file, or damaged: treat as signed out.
            return null;
        }
    }

    public static void DeleteToken(string dataDirectory)
    {
        try { File.Delete(TokenFile(dataDirectory)); } catch { }
    }
}

/// <summary>Result of the browser redirect to the loopback callback.</summary>
public sealed record SpotifyCallback(string? Code, string? Error);

/// <summary>
/// A short-lived HTTP listener on 127.0.0.1:<see cref="SpotifyAuth.CallbackPort"/> that waits for
/// GET /callback?code=...&amp;state=... and answers with a small "you can close this tab" page.
/// Bound to the loopback address only; requests with a wrong state are answered and ignored.
/// A TcpListener is used because HttpListener needs a URL ACL for 127.0.0.1 without admin rights.
/// </summary>
public sealed class SpotifyCallbackListener : IDisposable
{
    private readonly TcpListener _listener;
    private readonly string _expectedState;
    private readonly TaskCompletionSource<SpotifyCallback> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    private SpotifyCallbackListener(string expectedState)
    {
        _expectedState = expectedState;
        _listener = new TcpListener(IPAddress.Loopback, SpotifyAuth.CallbackPort);
    }

    /// <summary>Starts listening. Throws SocketException when the port is taken.</summary>
    public static SpotifyCallbackListener Start(string expectedState)
    {
        var listener = new SpotifyCallbackListener(expectedState);
        listener._listener.Server.ExclusiveAddressUse = true;
        listener._listener.Start();
        _ = Task.Run(listener.AcceptLoopAsync);
        return listener;
    }

    /// <summary>Completes with the code, an error from Spotify ("access_denied"), or is cancelled.</summary>
    public Task<SpotifyCallback> Result => _result.Task;

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleAsync(client));
        }
        _result.TrySetCanceled();
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                var stream = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(5000);

                string? target = await ReadRequestTargetAsync(stream, timeout.Token).ConfigureAwait(false);
                if (target == null)
                {
                    await RespondAsync(stream, 400, false, "Bad request", "The request could not be read.").ConfigureAwait(false);
                    return;
                }

                int q = target.IndexOf('?');
                string path = q >= 0 ? target[..q] : target;
                var query = ParseQuery(q >= 0 ? target[(q + 1)..] : "");

                if (!string.Equals(path, "/callback", StringComparison.Ordinal))
                {
                    await RespondAsync(stream, 404, false, "Not found", "This address is only used to finish the Spotify sign-in.").ConfigureAwait(false);
                    return;
                }

                query.TryGetValue("state", out string? state);
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state ?? ""), Encoding.UTF8.GetBytes(_expectedState)))
                {
                    await RespondAsync(stream, 400, false, "Sign-in link expired",
                        "This sign-in link does not match the one MultiKey Dashboard started. Press Connect again in the dashboard.").ConfigureAwait(false);
                    return;
                }

                if (query.TryGetValue("error", out string? error) && error.Length > 0)
                {
                    await RespondAsync(stream, 200, false, "Spotify was not connected",
                        error == "access_denied" ? "You declined the request. You can close this tab." : "Spotify reported: " + error).ConfigureAwait(false);
                    _result.TrySetResult(new SpotifyCallback(null, error));
                    return;
                }

                if (!query.TryGetValue("code", out string? code) || code.Length == 0)
                {
                    await RespondAsync(stream, 400, false, "Missing code", "Spotify did not send an authorization code.").ConfigureAwait(false);
                    return;
                }

                await RespondAsync(stream, 200, true, "Sign-in received",
                    "You can close this tab. MultiKey Dashboard finishes connecting to Spotify and shows the result.").ConfigureAwait(false);
                _result.TrySetResult(new SpotifyCallback(code, null));
            }
            catch
            {
                // A broken connection; keep waiting for the real one.
            }
        }
    }

    /// <summary>Reads the request line and headers (max 16 KB) and returns the request target of a GET.</summary>
    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }
        string text = Encoding.ASCII.GetString(buffer, 0, length);
        int end = text.IndexOf("\r\n", StringComparison.Ordinal);
        if (end <= 0) return null;
        string[] parts = text[..end].Split(' ');
        if (parts.Length < 3 || parts[0] != "GET" || !parts[1].StartsWith('/')) return null;
        return parts[1];
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq >= 0 ? pair[..eq] : pair).Replace('+', ' '));
            string value = eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')) : "";
            result.TryAdd(key, value);
        }
        return result;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, bool ok, string title, string message)
    {
        string reason = status switch { 200 => "OK", 404 => "Not Found", _ => "Bad Request" };
        string html = $$"""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}} - MultiKey Dashboard</title>
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <style>
            body{margin:0;min-height:100vh;display:grid;place-items:center;background:#0b0d12;color:#e9ecf3;font:15px/1.6 "Segoe UI",system-ui,sans-serif}
            .card{max-width:440px;padding:36px 40px;border-radius:18px;background:#13161e;border:1px solid #262c3a;text-align:center;box-shadow:0 24px 60px rgba(0,0,0,.45)}
            .dot{width:56px;height:56px;margin:0 auto 18px;border-radius:50%;display:grid;place-items:center;background:{{(ok ? "rgba(61,220,151,.14)" : "rgba(242,107,107,.14)")}};color:{{(ok ? "#3ddc97" : "#f26b6b")}}}
            h1{margin:0 0 6px;font-size:20px}p{margin:0;color:#9aa2b4}
            </style></head><body><div class="card"><div class="dot"><svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round">{{(ok ? "<path d=\"M20 6 9 17l-5-5\"/>" : "<path d=\"M18 6 6 18\"/><path d=\"m6 6 12 12\"/>")}}</svg></div>
            <h1>{{WebUtility.HtmlEncode(title)}}</h1><p>{{WebUtility.HtmlEncode(message)}}</p></div></body></html>
            """;
        byte[] body = Encoding.UTF8.GetBytes(html);
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                      "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        _result.TrySetCanceled();
    }
}
