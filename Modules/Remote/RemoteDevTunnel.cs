using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// "Access from anywhere" through Microsoft Dev Tunnels (devtunnel CLI), which works over port 443 only.
/// <list type="bullet">
/// <item>devtunnel.exe is downloaded from Microsoft (aka.ms/TunnelsCliDownload/win-x64) only when the user
/// asks for it, and its Authenticode signature (WinVerifyTrust + "Microsoft Corporation" signer) is checked
/// before every run while the file is held open against changes.</item>
/// <item>One-time sign-in with a device code (GitHub or Microsoft account); the CLI keeps the token in the
/// user's own token cache (the app runs elevated, but as the same user).</item>
/// <item>A persistent, anonymous-access tunnel with a stored id and one HTTP port (the remote's
/// loopback-only tunnel listener), so the link stays the same. Reused on later starts, recreated if deleted.</item>
/// <item>"devtunnel host" runs hidden in a kill-on-close Job Object and is restarted with backoff.</item>
/// </list>
/// Verified CLI forms (devtunnel 1.0.2214): user show -j; user login [-g] -d; user logout -j;
/// show ID -j; create ID -a -j; port create ID -p N --protocol http -j; port delete ID -p N -j;
/// access create ID -a -j; host ID; delete ID -f -j.
/// </summary>
internal sealed class RemoteDevTunnel : IRemoteTunnel
{
    public const string DownloadUrl = "https://aka.ms/TunnelsCliDownload/win-x64";
    /// <summary>aka.ms redirects straight to the signed exe (no zip) on this host.</summary>
    private static readonly string[] DownloadHosts = { "tunnelsassetsprod.blob.core.windows.net" };
    private const long MaxDownloadBytes = 150L * 1024 * 1024;
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(60);
    private static readonly int[] BackoffSeconds = { 2, 5, 15, 30, 60 };
    private static readonly Regex AnsiPattern = new(@"\x1B\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);
    // "Browse to https://github.com/login/device and enter the code: ABCD-1234"
    // "To sign in, use a web browser to open the page https://login.microsoft.com/device and enter the code ABCDEFGHI to authenticate."
    private static readonly Regex DeviceUrlPattern = new(@"https://[^\s""'<>]+", RegexOptions.Compiled);
    private static readonly Regex DeviceCodePattern = new(@"\bcode:?\s+([A-Z0-9][A-Z0-9-]{3,22}[A-Z0-9])\b", RegexOptions.Compiled);
    private static readonly string[] LoginHosts = { "github.com", "login.microsoft.com", "microsoft.com", "www.microsoft.com", "login.microsoftonline.com", "aka.ms" };
    private static readonly Regex LoginRequiredPattern = new(@"login required|not logged in|log ?in again|unauthorized|token (has )?expired", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex TakenPattern = new(@"exist|conflict|already|in use|taken|not available|unavailable|forbidden", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NotFoundPattern = new(@"not found|does not exist|doesn't exist|404", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HostErrorPattern = new(@"\b(error|failed|failure|exception|unable|cannot|can't)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] Adjectives = { "amber", "brave", "bright", "calm", "clever", "cosmic", "crisp", "eager", "gentle", "golden", "happy", "lucky", "mellow", "nimble", "quiet", "rapid", "silver", "sunny", "swift", "tidy", "vivid", "witty", "bold", "cool" };
    private static readonly string[] Nouns = { "otter", "falcon", "maple", "comet", "harbor", "lynx", "meadow", "pixel", "river", "summit", "tiger", "willow", "beacon", "cedar", "dolphin", "ember", "fjord", "glacier", "heron", "koala", "lagoon", "nebula", "orchid", "panda" };

    private readonly string _toolsDir;
    private readonly TunnelLog _log;
    private readonly TunnelJob _job = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _toolGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private Process? _process;
    private CancellationTokenSource? _loginCts;
    private TaskCompletionSource _loginSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _accountRefreshing;
    private int _failures;
    private bool _hostLoginRequired;
    private bool _disposed;

    public RemoteDevTunnel(string dataDirectory, TunnelLog log, string tunnelId)
    {
        _toolsDir = Path.Combine(dataDirectory, "tools");
        _log = log;
        TunnelId = tunnelId ?? "";
    }

    public string ExePath => Path.Combine(_toolsDir, "devtunnel.exe");
    public bool Downloaded => File.Exists(ExePath);

    public string State { get; private set; } = "off";
    public double Progress { get; private set; }
    public string Url { get; private set; } = "";
    public string Error { get; private set; } = "";
    public string Signer { get; private set; } = "";
    public string Version { get; private set; } = "";
    public DateTime? UrlSince { get; private set; }
    public bool Active => _cts != null;

    /// <summary>The persistent tunnel's id ("" = none yet). Changes are reported through <see cref="TunnelIdChanged"/>.</summary>
    public string TunnelId { get; private set; }

    /// <summary>Download outside a tunnel start (the sign-in buttons): "", downloading or verifying.</summary>
    public string ToolState { get; private set; } = "";
    /// <summary>Why the last download failed ("" = fine).</summary>
    public string ToolError { get; private set; } = "";

    // Account (from "devtunnel user show -j")
    public bool AccountChecked { get; private set; }
    public bool LoggedIn { get; private set; }
    public string AccountName { get; private set; } = "";
    public string AccountProvider { get; private set; } = "";
    public bool AccountChecking => _accountRefreshing != 0;
    private DateTime _accountCheckedAt = DateTime.MinValue;

    // Device code sign-in
    /// <summary>"" (idle), starting, waiting (code shown), finishing, error.</summary>
    public string LoginState { get; private set; } = "";
    public string LoginKind { get; private set; } = "";
    public string LoginUrl { get; private set; } = "";
    public string LoginCode { get; private set; } = "";
    public string LoginError { get; private set; } = "";
    private string _loginLastLine = "";

    /// <summary>A one-off operation in progress ("deleting", "signingout") or "".</summary>
    public string Operation { get; private set; } = "";

    /// <summary>Raised (any thread) on any state change.</summary>
    public event Action? Changed;

    /// <summary>The tunnel id changed (new, replaced or deleted): store it. Any thread.</summary>
    public event Action<string>? TunnelIdChanged;

    /// <summary>A message for a toast: (text, kind). Any thread.</summary>
    public event Action<string, string>? Notice;

    // ---------- Hosting ----------

    /// <summary>Starts (downloading first if allowed) hosting the persistent tunnel for http://127.0.0.1:<paramref name="port"/>.</summary>
    public void Start(int port, bool allowDownload)
    {
        lock (_lock)
        {
            if (_disposed) return;
            StopLocked();
            _cts = new CancellationTokenSource();
            _failures = 0;
            var ct = _cts.Token;
            _ = Task.Run(() => RunAsync(port, allowDownload, ct));
        }
    }

    public void Stop()
    {
        lock (_lock) StopLocked();
        Set("off", error: "");
    }

    private void StopLocked()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        var p = _process;
        _process = null;
        if (p != null)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            try { p.Dispose(); } catch { }
        }
        Url = "";
        UrlSince = null;
    }

    private void Set(string state, string? error = null, double? progress = null)
    {
        State = state;
        if (error != null) Error = error;
        if (progress != null) Progress = progress.Value;
        Changed?.Invoke();
    }

    private void Raise() => Changed?.Invoke();

    private async Task RunAsync(int port, bool allowDownload, CancellationToken ct)
    {
        try
        {
            if (!Downloaded && !allowDownload)
            {
                // Never downloaded without a click: the PC view offers the download.
                Set("notdownloaded", "");
                return;
            }
            await EnsureToolAsync(allowDownload, ct, showInState: true);

            while (!ct.IsCancellationRequested)
            {
                // 1. Signed in? (otherwise wait for the device code sign-in in the PC view)
                Set("checking", "");
                await RefreshAccountCoreAsync(ct);
                while (!LoggedIn)
                {
                    Set("signedout", "");
                    var signal = _loginSignal;
                    if (LoggedIn) break;
                    await signal.Task.WaitAsync(ct);
                }

                // 2. The persistent tunnel with our port and anonymous access.
                Set("preparing", "");
                var started = DateTime.UtcNow;
                bool loginLost;
                try
                {
                    loginLost = !await PrepareTunnelAsync(port, ct);
                    if (!loginLost) loginLost = !await HostOnceAsync(port, ct);
                }
                catch (InvalidOperationException ex) when (!ct.IsCancellationRequested)
                {
                    loginLost = false;
                    Error = ex.Message;
                    _log.Write(ex.Message);
                }
                if (ct.IsCancellationRequested) break;
                if (loginLost)
                {
                    Url = "";
                    UrlSince = null;
                    await RefreshAccountCoreAsync(ct);
                    if (!LoggedIn)
                    {
                        _log.Write("Dev Tunnels says the sign-in is no longer valid. Sign in again in the app.");
                        continue;
                    }
                    // Still signed in, but the service refused: an error with backoff, not a tight loop.
                    Error = "Dev Tunnels refused access to the tunnel. Try signing out and in again, or delete the tunnel to make a new one.";
                }

                if (DateTime.UtcNow - started > TimeSpan.FromMinutes(2)) _failures = 0;
                int wait = BackoffSeconds[Math.Min(_failures, BackoffSeconds.Length - 1)];
                _failures++;
                Url = "";
                UrlSince = null;
                Set("restarting", progress: 0);
                _log.Write($"Dev Tunnels stopped; restarting in {wait} s.");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (TunnelSignatureException ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Signer = "";
                _log.Write("devtunnel failed the signature check and was not started: " + ex.Message);
                Set("error", "devtunnel failed the signature check and was not started: " + ex.Message);
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                _log.Write(ex.Message);
                Set("error", ex.Message);
            }
        }
    }

    /// <summary>
    /// Makes sure the stored tunnel exists (recreating it if it was deleted or expired), allows anonymous
    /// access and has exactly our port. False = the sign-in is no longer valid.
    /// </summary>
    private async Task<bool> PrepareTunnelAsync(int port, CancellationToken ct)
    {
        string portText = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (int attempt = 0; ; attempt++)
        {
            string id = TunnelId;
            if (id.Length == 0)
            {
                id = NewTunnelId();
                SetTunnelId(id);
            }

            HashSet<int>? ports = null;
            bool anonymous = false;
            bool created = false;
            var show = await RunCliAsync(new[] { "show", id, "-j" }, CliTimeout, ct);
            if (show.LoginRequired) return false;
            if (show.ExitCode == 0)
            {
                (ports, anonymous) = ParseTunnel(show.Json);
            }
            else
            {
                _log.Write($"Tunnel {id} was not found ({show.Message}); creating it.");
                var create = await RunCliAsync(new[] { "create", id, "--allow-anonymous", "-j" }, CliTimeout, ct);
                if (create.LoginRequired) return false;
                if (create.ExitCode != 0)
                {
                    // Only a tunnel that is gone (or someone else's) gets a new id: a passing network error
                    // must not change the link.
                    if (attempt < 2 && TakenPattern.IsMatch(create.Message) && (NotFoundPattern.IsMatch(show.Message) || TakenPattern.IsMatch(show.Message)))
                    {
                        _log.Write($"The tunnel id {id} is not available; choosing another one.");
                        SetTunnelId("");
                        continue;
                    }
                    throw new InvalidOperationException("Dev Tunnels could not create the tunnel: " + create.Message);
                }
                created = true;
                anonymous = true;
                ports = new HashSet<int>();
            }

            if (ports == null || !ports.Contains(port))
            {
                var add = await RunCliAsync(new[] { "port", "create", id, "-p", portText, "--protocol", "http", "-j" }, CliTimeout, ct);
                if (add.LoginRequired) return false;
                if (add.ExitCode != 0 && !(ports == null && TakenPattern.IsMatch(add.Message)))
                {
                    throw new InvalidOperationException("Dev Tunnels could not add the port to the tunnel: " + add.Message);
                }
            }
            // The local port moved (it was in use): drop the old one so the tunnel has exactly one port.
            foreach (int old in ports?.Where(p => p != port).ToList() ?? new List<int>())
            {
                var del = await RunCliAsync(new[] { "port", "delete", id, "-p", old.ToString(System.Globalization.CultureInfo.InvariantCulture), "-j" }, CliTimeout, ct);
                if (del.LoginRequired) return false;
            }
            if (!created && !anonymous)
            {
                var access = await RunCliAsync(new[] { "access", "create", id, "--anonymous", "-j" }, CliTimeout, ct);
                if (access.LoginRequired) return false;
                if (access.ExitCode != 0) _log.Write("Could not allow anonymous access: " + access.Message);
            }
            return true;
        }
    }

    /// <summary>Runs "devtunnel host ID" until it exits. False = the sign-in is no longer valid.</summary>
    private async Task<bool> HostOnceAsync(int port, CancellationToken ct)
    {
        string id = TunnelId;
        Set("starting", "");
        _hostLoginRequired = false;
        var urlPattern = new Regex(@"https://[a-z0-9-]+-" + port + @"\.[a-z0-9-]+\.devtunnels\.ms(?![a-z0-9.-])", RegexOptions.IgnoreCase);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _log.Begin($"Hosting dev tunnel {id} for http://127.0.0.1:{port}");

        Process? process = null;
        void OnLine(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return;
            string line = AnsiPattern.Replace(raw, "").Trim();
            if (line.Length == 0) return;
            _log.Write(line);
            if (LoginRequiredPattern.IsMatch(line))
            {
                _hostLoginRequired = true;
                Error = "Dev Tunnels needs you to sign in again.";
                try { process?.Kill(true); } catch { }
                return;
            }
            if (Url.Length == 0 && urlPattern.Match(line) is { Success: true } m)
            {
                Url = m.Value.ToLowerInvariant();
                UrlSince = DateTime.UtcNow;
                Set("connecting", "");
                // Older/newer CLIs word the "ready" line differently: the URL plus a live process is enough after a moment.
                _ = Task.Delay(TimeSpan.FromSeconds(8), ct).ContinueWith(_ =>
                {
                    if (!ct.IsCancellationRequested && State == "connecting" && _process == process && Url.Length > 0) Set("running", "");
                }, TaskScheduler.Default);
                return;
            }
            if (line.Contains("Ready to accept connections", StringComparison.OrdinalIgnoreCase))
            {
                _failures = 0;
                if (Url.Length > 0) Set("running", "");
                return;
            }
            if (State != "running" && HostErrorPattern.IsMatch(line))
            {
                Error = line.Length > 300 ? line[..300] : line;
                Raise();
            }
        }

        process = TunnelTools.StartVerified(ExePath, TunnelPublisher.Microsoft, new[] { "host", id }, OnLine, out string signer, out string version);
        Signer = signer;
        Version = version;
        process.Exited += (_, _) => exited.TrySetResult();
        if (process.HasExited) exited.TrySetResult();
        if (_job.Add(process) is { } jobError) _log.Write("Could not add devtunnel to the job object: " + jobError);
        lock (_lock)
        {
            if (ct.IsCancellationRequested)
            {
                try { process.Kill(true); } catch { }
                process.Dispose();
                return true;
            }
            _process = process;
        }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        Set("connecting");

        _ = Task.Delay(TimeSpan.FromSeconds(45), ct).ContinueWith(_ =>
        {
            if (ct.IsCancellationRequested || Url.Length > 0 || _process != process) return;
            if (Error.Length == 0) Error = "Dev Tunnels hasn't connected yet. Check the internet connection; a proxy or firewall may block *.devtunnels.ms.";
            Raise();
        }, TaskScheduler.Default);

        using (ct.Register(() => exited.TrySetResult()))
        {
            await exited.Task;
        }
        lock (_lock)
        {
            if (_process == process) _process = null;
        }
        try { if (!process.HasExited) process.Kill(true); } catch { }
        if (!ct.IsCancellationRequested && !_hostLoginRequired)
        {
            int code = -1;
            try { code = process.ExitCode; } catch { }
            if (Error.Length == 0 || State == "running") Error = $"devtunnel exited (code {code}).";
        }
        process.Dispose();
        return !_hostLoginRequired;
    }

    // ---------- Tool ----------

    /// <summary>The user picked Dev Tunnels: download and verify the tool now, then check the sign-in.</summary>
    public void DownloadTool()
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await EnsureToolAsync(allowDownload: true, CancellationToken.None, showInState: false);
                await RefreshAccountCoreAsync(CancellationToken.None);
            }
            catch (TunnelSignatureException ex)
            {
                Notice?.Invoke("devtunnel failed the signature check: " + ex.Message, "error");
            }
            catch (Exception ex)
            {
                Notice?.Invoke("Dev Tunnels: " + ex.Message, "error");
            }
        });
    }

    /// <summary>Downloads (if allowed and needed) and verifies devtunnel.exe. One download at a time.</summary>
    private async Task EnsureToolAsync(bool allowDownload, CancellationToken ct, bool showInState)
    {
        await _toolGate.WaitAsync(ct);
        try
        {
            if (Downloaded) return;
            if (!allowDownload) throw new InvalidOperationException("The Dev Tunnels tool is not downloaded.");
            ToolState = "downloading";
            Progress = 0;
            if (showInState) Set("downloading", "", 0); else Raise();
            _log.Begin("Downloading devtunnel.exe from " + DownloadUrl);
            Signer = await TunnelTools.DownloadAsync(DownloadUrl,
                host => DownloadHosts.Contains(host, StringComparer.OrdinalIgnoreCase),
                ExePath, MaxDownloadBytes, TunnelPublisher.Microsoft, "devtunnel",
                p =>
                {
                    Progress = p;
                    if (showInState && Active) State = "downloading";
                    Raise();
                },
                () =>
                {
                    ToolState = "verifying";
                    Progress = 1;
                    if (showInState && Active) State = "verifying";
                    Raise();
                }, ct);
            _log.Write("devtunnel.exe downloaded; signature verified: " + Signer);
            ToolError = "";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ToolError = "Download failed: " + ex.Message;
            _log.Write(ToolError);
            throw;
        }
        finally
        {
            ToolState = "";
            _toolGate.Release();
            Raise();
        }
    }

    private sealed record CliResult(int ExitCode, string Output, string ErrorText, bool TimedOut)
    {
        public string Text => (Output + "\n" + ErrorText).Trim();
        public bool LoginRequired => ExitCode != 0 && LoginRequiredPattern.IsMatch(Text);

        /// <summary>The JSON object in stdout (the CLI may print a first-run banner before it), or null.</summary>
        public JsonElement? Json
        {
            get
            {
                int a = Output.IndexOf('{');
                int b = Output.LastIndexOf('}');
                if (a < 0 || b <= a) return null;
                try
                {
                    using var doc = JsonDocument.Parse(Output[a..(b + 1)]);
                    return doc.RootElement.Clone();
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>A short human message: stderr, else stdout (JSON "message"/"error"/"status" if present).</summary>
        public string Message
        {
            get
            {
                if (TimedOut) return "devtunnel did not answer in time.";
                string text = ErrorText.Trim();
                if (text.Length == 0 && Json is { } j)
                {
                    foreach (string key in new[] { "message", "error", "status" })
                    {
                        if (FindString(j, key) is { Length: > 0 } s) return s;
                    }
                }
                if (text.Length == 0) text = Output.Trim();
                if (text.Length == 0) text = $"exit code {ExitCode}";
                text = Regex.Replace(text, @"\s+", " ");
                return text.Length > 300 ? text[..300] : text;
            }
        }
    }

    /// <summary>Runs a short devtunnel command (signature checked first) and collects its output.</summary>
    private async Task<CliResult> RunCliAsync(string[] args, TimeSpan timeout, CancellationToken ct)
    {
        var output = new StringBuilder();
        var error = new StringBuilder();
        _log.Write("> devtunnel " + string.Join(' ', args));
        var process = TunnelTools.StartVerified(ExePath, TunnelPublisher.Microsoft, args,
            line => { if (line != null) lock (output) output.AppendLine(AnsiPattern.Replace(line, "")); },
            out string signer, out string version,
            line => { if (line != null) lock (error) error.AppendLine(AnsiPattern.Replace(line, "")); });
        Signer = signer;
        Version = version;
        try
        {
            _job.Add(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            bool timedOut = false;
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                timedOut = true;
            }
            if (!process.HasExited)
            {
                try { process.Kill(true); } catch { }
            }
            ct.ThrowIfCancellationRequested();
            int code = timedOut ? -1 : process.ExitCode;
            string o, e;
            lock (output) o = output.ToString();
            lock (error) e = error.ToString();
            foreach (string line in (o + e).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).Take(40)) _log.Write("  " + line);
            if (code != 0) _log.Write($"  (exit {code})");
            return new CliResult(code, o, e, timedOut);
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            process.Dispose();
        }
    }

    // ---------- Account ----------

    /// <summary>Checks the sign-in ("devtunnel user show -j") in the background, at most once a minute unless forced.</summary>
    public void RefreshAccount(bool force)
    {
        if (!Downloaded || _disposed || LoginState is "starting" or "waiting" or "finishing") return;
        if (!force && DateTime.UtcNow - _accountCheckedAt < TimeSpan.FromSeconds(60)) return;
        _ = Task.Run(async () =>
        {
            try { await RefreshAccountCoreAsync(CancellationToken.None); }
            catch (TunnelSignatureException ex) { Notice?.Invoke("devtunnel failed the signature check: " + ex.Message, "error"); }
            catch { /* Keep the previous state. */ }
        });
    }

    private async Task RefreshAccountCoreAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _accountRefreshing, 1) == 1)
        {
            // Another check is running: wait for it instead of starting a second one.
            for (int i = 0; i < 300 && _accountRefreshing != 0; i++) await Task.Delay(100, ct);
            return;
        }
        Raise();
        try
        {
            var r = await RunCliAsync(new[] { "user", "show", "-j" }, CliTimeout, ct);
            if (r.TimedOut) throw new InvalidOperationException("devtunnel did not answer in time.");
            var (loggedIn, name, provider) = ParseUser(r);
            SetAccount(true, loggedIn, name, provider);
        }
        finally
        {
            Interlocked.Exchange(ref _accountRefreshing, 0);
            _accountCheckedAt = DateTime.UtcNow;
            Raise();
        }
    }

    private void SetAccount(bool isChecked, bool loggedIn, string name, string provider)
    {
        AccountChecked = isChecked;
        LoggedIn = loggedIn;
        AccountName = name;
        AccountProvider = provider;
        if (loggedIn)
        {
            _loginSignal.TrySetResult();
        }
        else if (_loginSignal.Task.IsCompleted)
        {
            _loginSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Raise();
    }

    /// <summary>
    /// "user show -j" prints {"status": "Not logged in"} when signed out (verified). Signed in it reports the
    /// account; the exact shape is not documented, so look for the usual fields and the text form
    /// ("Logged in as NAME using GitHub.").
    /// </summary>
    private static (bool LoggedIn, string Name, string Provider) ParseUser(CliResult r)
    {
        string status = "";
        string name = "";
        string provider = "";
        if (r.Json is { } j)
        {
            status = FindString(j, "status") ?? "";
            foreach (string key in new[] { "username", "userName", "login", "email", "name", "displayName", "account" })
            {
                if (FindString(j, key) is { Length: > 0 } v) { name = v; break; }
            }
            provider = FindString(j, "provider") ?? FindString(j, "loginProvider") ?? "";
        }
        string text = status.Length > 0 ? status : r.Output.Trim();
        if (Regex.Match(text, @"Logged in as (.+?)(?: using (\w+))?\.?$", RegexOptions.IgnoreCase | RegexOptions.Multiline) is { Success: true } m)
        {
            if (name.Length == 0) name = m.Groups[1].Value.Trim();
            if (provider.Length == 0) provider = m.Groups[2].Value;
        }
        bool notLoggedIn = Regex.IsMatch(text, @"not\s+logged\s+in|logged\s+out", RegexOptions.IgnoreCase);
        bool loggedIn = r.ExitCode == 0 && !notLoggedIn && (name.Length > 0 || Regex.IsMatch(text, @"logged\s+in", RegexOptions.IgnoreCase));
        if (!loggedIn) name = provider = "";
        if (provider.Length > 0) provider = provider.Contains("git", StringComparison.OrdinalIgnoreCase) ? "GitHub" : "Microsoft";
        return (loggedIn, name.Length > 120 ? name[..120] : name, provider);
    }

    // ---------- Device code sign-in ----------

    /// <summary>Starts "devtunnel user login [-g] -d" hidden (downloading the tool first if needed).</summary>
    public void BeginLogin(bool github)
    {
        CancellationToken ct;
        lock (_lock)
        {
            if (_disposed || _loginCts != null) return;
            _loginCts = new CancellationTokenSource();
            ct = _loginCts.Token;
        }
        LoginKind = github ? "github" : "microsoft";
        LoginState = "starting";
        LoginUrl = LoginCode = LoginError = _loginLastLine = "";
        Raise();
        _ = Task.Run(() => LoginAsync(github, ct));
    }

    public void CancelLogin()
    {
        lock (_lock)
        {
            try { _loginCts?.Cancel(); } catch { }
        }
    }

    /// <summary>The sign-in page URL, only if it is one of the expected Microsoft/GitHub pages.</summary>
    public string SafeLoginUrl => IsLoginUrl(LoginUrl) ? LoginUrl : "";

    private static bool IsLoginUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && LoginHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    private async Task LoginAsync(bool github, CancellationToken ct)
    {
        Process? process = null;
        try
        {
            await EnsureToolAsync(allowDownload: true, ct, showInState: false);
            var args = github ? new[] { "user", "login", "-g", "-d" } : new[] { "user", "login", "-d" };
            _log.Begin($"Signing in to Dev Tunnels with a {(github ? "GitHub" : "Microsoft")} account (device code)");
            _log.Write("> devtunnel " + string.Join(' ', args));
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            process = TunnelTools.StartVerified(ExePath, TunnelPublisher.Microsoft, args, OnLoginLine, out string signer, out string version);
            Signer = signer;
            Version = version;
            process.Exited += (_, _) => exited.TrySetResult();
            if (process.HasExited) exited.TrySetResult();
            _job.Add(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(LoginTimeout);
            using (limit.Token.Register(() => exited.TrySetResult()))
            {
                await exited.Task;
            }
            if (ct.IsCancellationRequested)
            {
                _log.Write("Sign-in canceled.");
                LoginState = "";
                return;
            }
            if (!process.HasExited)
            {
                _log.Write("Sign-in timed out.");
                LoginState = "error";
                LoginError = "The sign-in code expired before the sign-in finished. Try again.";
                return;
            }
            try { await process.WaitForExitAsync(ct); } catch { } // Flush the rest of the output.
            int code = process.ExitCode;
            _log.Write($"  (exit {code})");
            LoginState = "finishing";
            Raise();
            await RefreshAccountCoreAsync(ct);
            if (LoggedIn)
            {
                LoginState = "";
                LoginUrl = LoginCode = "";
                Notice?.Invoke(AccountName.Length > 0 ? $"Signed in to Dev Tunnels as {AccountName}." : "Signed in to Dev Tunnels.", "success");
            }
            else
            {
                LoginState = "error";
                LoginError = "The sign-in did not finish" + (_loginLastLine.Length > 0 ? ": " + _loginLastLine : ".");
            }
        }
        catch (OperationCanceledException)
        {
            LoginState = "";
        }
        catch (TunnelSignatureException ex)
        {
            Signer = "";
            LoginState = "error";
            LoginError = "devtunnel failed the signature check and was not started: " + ex.Message;
            _log.Write(LoginError);
        }
        catch (Exception ex)
        {
            LoginState = "error";
            LoginError = ex.Message;
            _log.Write("Sign-in failed: " + ex.Message);
        }
        finally
        {
            if (process != null)
            {
                try { if (!process.HasExited) process.Kill(true); } catch { }
                process.Dispose();
            }
            if (LoginState != "error") LoginUrl = LoginCode = "";
            lock (_lock)
            {
                _loginCts?.Dispose();
                _loginCts = null;
            }
            Raise();
        }
    }

    private void OnLoginLine(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return;
        string line = AnsiPattern.Replace(raw, "").Trim();
        if (line.Length == 0) return;
        var codeMatch = DeviceCodePattern.Match(line);
        // The code is only useful for a minute, but keep it out of the log anyway.
        _log.Write(codeMatch.Success ? line.Replace(codeMatch.Groups[1].Value, "****") : line);
        _loginLastLine = line.Length > 200 ? line[..200] : line;
        bool changed = false;
        if (LoginUrl.Length == 0 && DeviceUrlPattern.Match(line) is { Success: true } u)
        {
            string url = u.Value.TrimEnd('.', ',', ';', ')');
            if (IsLoginUrl(url))
            {
                LoginUrl = url;
                changed = true;
            }
        }
        if (LoginCode.Length == 0 && codeMatch.Success)
        {
            LoginCode = codeMatch.Groups[1].Value;
            changed = true;
        }
        if (changed)
        {
            if (LoginUrl.Length > 0 && LoginCode.Length > 0) LoginState = "waiting";
            Raise();
        }
    }

    // ---------- Sign out, delete ----------

    /// <summary>"devtunnel user logout". Returns an error or null.</summary>
    public async Task<string?> LogoutAsync()
    {
        if (!Downloaded) return null;
        Operation = "signingout";
        Raise();
        try
        {
            var r = await RunCliAsync(new[] { "user", "logout", "-j" }, CliTimeout, CancellationToken.None);
            await RefreshAccountCoreAsync(CancellationToken.None);
            return LoggedIn ? "Could not sign out: " + r.Message : null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            Operation = "";
            Raise();
        }
    }

    /// <summary>"devtunnel delete ID -f": removes the persistent tunnel (the next start makes a new link). Returns an error or null.</summary>
    public async Task<string?> DeleteTunnelAsync()
    {
        string id = TunnelId;
        if (id.Length == 0) return null;
        if (Active) return "Turn off access from anywhere first.";
        if (!Downloaded)
        {
            SetTunnelId("");
            return null;
        }
        Operation = "deleting";
        Raise();
        try
        {
            var r = await RunCliAsync(new[] { "delete", id, "-f", "-j" }, CliTimeout, CancellationToken.None);
            if (r.LoginRequired) return "Sign in to Dev Tunnels first: only the account that created the tunnel can delete it.";
            if (r.ExitCode != 0 && !NotFoundPattern.IsMatch(r.Message)) return "Could not delete the tunnel: " + r.Message;
            SetTunnelId("");
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            Operation = "";
            Raise();
        }
    }

    private void SetTunnelId(string id)
    {
        TunnelId = id;
        TunnelIdChanged?.Invoke(id);
    }

    /// <summary>A readable, random tunnel id such as "mk-swift-otter-k3x9" (ids are global: a random tail avoids clashes).</summary>
    public static string NewTunnelId()
    {
        const string tail = "abcdefghijkmnpqrstuvwxyz23456789";
        var sb = new StringBuilder("mk-");
        sb.Append(Adjectives[RandomNumberGenerator.GetInt32(Adjectives.Length)]).Append('-');
        sb.Append(Nouns[RandomNumberGenerator.GetInt32(Nouns.Length)]).Append('-');
        for (int i = 0; i < 4; i++) sb.Append(tail[RandomNumberGenerator.GetInt32(tail.Length)]);
        return sb.ToString();
    }

    // ---------- JSON helpers ----------

    /// <summary>
    /// From "show -j": the tunnel's port numbers (null if the output lists no ports at all) and whether an
    /// allow-anonymous entry is present. The shape isn't documented, so this walks the whole document.
    /// </summary>
    private static (HashSet<int>? Ports, bool Anonymous) ParseTunnel(JsonElement? json)
    {
        if (json is not { } root) return (null, false);
        HashSet<int>? ports = null;
        bool anonymous = false;

        void Walk(JsonElement e, string? key)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    // An access entry object: {"type":"Anonymous","isDeny":false,...}
                    if (e.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                        && string.Equals(type.GetString(), "Anonymous", StringComparison.OrdinalIgnoreCase)
                        && !(e.TryGetProperty("isDeny", out var deny) && deny.ValueKind == JsonValueKind.True))
                    {
                        anonymous = true;
                    }
                    foreach (var p in e.EnumerateObject())
                    {
                        if (p.Name.Equals("ports", StringComparison.OrdinalIgnoreCase)) ports ??= new HashSet<int>();
                        Walk(p.Value, p.Name);
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray()) Walk(item, key);
                    break;
                case JsonValueKind.Number:
                    if (key != null && key.Equals("portNumber", StringComparison.OrdinalIgnoreCase) && e.TryGetInt32(out int n))
                    {
                        (ports ??= new HashSet<int>()).Add(n);
                    }
                    break;
                case JsonValueKind.String:
                    // The text form: "+Anonymous [connect]".
                    if (Regex.IsMatch(e.GetString() ?? "", @"^\s*\+?\s*Anonymous\b", RegexOptions.IgnoreCase)) anonymous = true;
                    break;
            }
        }

        Walk(root, null);
        return (ports, anonymous);
    }

    private static string? FindString(JsonElement e, string name)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String) return p.Value.GetString();
                }
                foreach (var p in e.EnumerateObject())
                {
                    if (FindString(p.Value, name) is { } found) return found;
                }
                return null;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    if (FindString(item, name) is { } found) return found;
                }
                return null;
            default:
                return null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            StopLocked();
            try { _loginCts?.Cancel(); } catch { }
        }
        _job.Dispose();
    }
}
