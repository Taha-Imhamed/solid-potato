using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// "Access from anywhere" through a Cloudflare quick tunnel (cloudflared) to the remote's loopback listener.
/// cloudflared is downloaded from Cloudflare's GitHub releases only when the user turns this on,
/// its Authenticode signature (WinVerifyTrust + "Cloudflare, Inc." signer) is checked before every
/// start while the file is held open against changes, it runs hidden in a kill-on-close Job Object
/// (it dies with the app), and it is restarted with backoff if it exits.
/// Shared plumbing: RemoteTunnelTools.cs. The other provider: RemoteDevTunnel.cs.
/// </summary>
internal sealed class RemoteTunnel : IRemoteTunnel
{
    public const string DownloadUrl = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";
    private const long MaxDownloadBytes = 200L * 1024 * 1024;
    private static readonly Regex UrlPattern = new(@"https://[a-z0-9-]+\.trycloudflare\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly int[] BackoffSeconds = { 2, 5, 15, 30, 60 };
    private static readonly Regex AnsiPattern = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"\sINF Version (\d+\.\d+\.\d+)", RegexOptions.Compiled);
    private static readonly Regex ErrorPattern = new(@"\s(ERR|FTL)\s|level=(error|fatal)", RegexOptions.Compiled);

    private readonly string _toolsDir;
    private readonly TunnelLog _log;
    private readonly TunnelJob _job = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Process? _process;
    private int _failures;
    private bool _disposed;

    public RemoteTunnel(string dataDirectory, TunnelLog log)
    {
        _toolsDir = Path.Combine(dataDirectory, "tools");
        _log = log;
    }

    public string ExePath => Path.Combine(_toolsDir, "cloudflared.exe");
    public bool Downloaded => File.Exists(ExePath);

    public string State { get; private set; } = "off";
    public double Progress { get; private set; }
    public string Url { get; private set; } = "";
    public string Error { get; private set; } = "";
    public string Signer { get; private set; } = "";
    public string Version { get; private set; } = "";
    public DateTime? UrlSince { get; private set; }
    /// <summary>cloudflared itself reported that outbound port 7844 is blocked.</summary>
    public bool Blocked { get; private set; }

    /// <summary>Raised (any thread) on any state change.</summary>
    public event Action? Changed;

    public bool Active => _cts != null;

    /// <summary>Starts (downloading first if needed) the tunnel to http://127.0.0.1:<paramref name="port"/>.</summary>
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
        Blocked = false;
        Set("off", error: "");
    }

    private void StopLocked()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        KillProcess();
        Url = "";
        UrlSince = null;
    }

    private void KillProcess()
    {
        var p = _process;
        _process = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
        try { p.Dispose(); } catch { }
    }

    private void Set(string state, string? error = null, double? progress = null)
    {
        State = state;
        if (error != null) Error = error;
        if (progress != null) Progress = progress.Value;
        Changed?.Invoke();
    }

    // ---------- Main loop ----------

    private async Task RunAsync(int port, bool allowDownload, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(ExePath))
            {
                if (!allowDownload)
                {
                    Set("error", "cloudflared is not downloaded. Turn the switch off and on again to download it.");
                    return;
                }
                Set("downloading", "", 0);
                Signer = await TunnelTools.DownloadAsync(DownloadUrl,
                    host => host == "github.com" || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase),
                    ExePath, MaxDownloadBytes, TunnelPublisher.Cloudflare, "cloudflared",
                    p => Set("downloading", progress: p), () => Set("verifying", progress: 1), ct);
            }

            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                if (!await RunOnceAsync(port, ct)) break;
                if (ct.IsCancellationRequested) break;

                // Ran for a while: a fresh failure streak. Crashed right away: back off further.
                if (DateTime.UtcNow - started > TimeSpan.FromMinutes(2)) _failures = 0;
                int wait = BackoffSeconds[Math.Min(_failures, BackoffSeconds.Length - 1)];
                _failures++;
                Url = "";
                UrlSince = null;
                Set("restarting", progress: 0);
                _log.Write($"cloudflared stopped; restarting in {wait} s.");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Set("error", ex.Message);
        }
    }

    /// <summary>Runs cloudflared until it exits. False = don't restart (signature failure or stopped).</summary>
    private async Task<bool> RunOnceAsync(int port, CancellationToken ct)
    {
        Set("verifying", "");
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Process process;
        Blocked = false;
        _log.Begin($"Starting cloudflared for http://127.0.0.1:{port}");
        try
        {
            process = TunnelTools.StartVerified(ExePath, TunnelPublisher.Cloudflare,
                new[] { "tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{port}" }, OnLine, out string signer, out string version);
            Signer = signer;
            Version = version;
        }
        catch (TunnelSignatureException ex)
        {
            Signer = "";
            Set("error", "cloudflared failed the signature check and was not started: " + ex.Message);
            return false;
        }
        process.Exited += (_, _) => exited.TrySetResult();
        if (process.HasExited) exited.TrySetResult();

        if (_job.Add(process) is { } jobError) _log.Write("Could not add cloudflared to the job object: " + jobError);
        lock (_lock)
        {
            if (ct.IsCancellationRequested)
            {
                try { process.Kill(true); } catch { }
                process.Dispose();
                return false;
            }
            _process = process;
        }

        Set("starting");
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        Set("connecting");

        // No edge connection after a while: say why it probably fails, but keep trying (cloudflared retries itself).
        _ = Task.Delay(TimeSpan.FromSeconds(45), ct).ContinueWith(_ =>
        {
            if (ct.IsCancellationRequested || State == "running" || _process != process) return;
            if (Error.Length == 0) Error = "cloudflared can't reach Cloudflare yet. A firewall or the network may block outbound port 7844 (TCP and UDP).";
            Changed?.Invoke();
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
        if (!ct.IsCancellationRequested)
        {
            int code = -1;
            try { code = process.ExitCode; } catch { }
            if (!Blocked) Error = $"cloudflared exited (code {code}).";
        }
        process.Dispose();
        return !ct.IsCancellationRequested;
    }

    private void OnLine(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        line = AnsiPattern.Replace(line, "");
        _log.Write(line);
        if (Url.Length == 0)
        {
            var match = UrlPattern.Match(line);
            if (match.Success && !match.Value.StartsWith("https://api.", StringComparison.OrdinalIgnoreCase))
            {
                Url = match.Value.ToLowerInvariant();
                UrlSince = DateTime.UtcNow;
                Set("connecting", "");
                return;
            }
        }
        if (line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase) && Url.Length > 0)
        {
            _failures = 0;
            Blocked = false;
            Set("running", "");
            return;
        }
        if (Version.Length == 0 && VersionPattern.Match(line) is { Success: true } version)
        {
            Version = version.Groups[1].Value;
            return;
        }
        // cloudflared's connectivity pre-check, or edge dials timing out on 7844: name the likely cause.
        if (State != "running" && line.Contains("7844", StringComparison.Ordinal)
            && (line.Contains("outbound", StringComparison.OrdinalIgnoreCase) || line.Contains("i/o timeout", StringComparison.OrdinalIgnoreCase)))
        {
            Blocked = true;
            Error = "This network blocks Cloudflare's tunnel port (outbound TCP/UDP 7844). Use Microsoft Dev Tunnels instead, or allow the port in the firewall or router.";
            Changed?.Invoke();
            return;
        }
        if (State != "running" && !Blocked && ErrorPattern.IsMatch(line))
        {
            Error = line.Length > 300 ? line[..300] : line;
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            StopLocked();
        }
        _job.Dispose();
    }
}
