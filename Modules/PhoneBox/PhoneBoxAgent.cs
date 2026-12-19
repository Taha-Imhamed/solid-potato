using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiKeyDashboard.Modules.PhoneBox;

/// <summary>What the agent's local API says about itself and the phones (GET /api/info and /api/lan).</summary>
internal sealed class PhoneBoxLiveInfo
{
    public string Version { get; set; } = "";
    public bool Connected { get; set; }
    public string Via { get; set; } = "";
    public List<string> Phones { get; set; } = new();
    public int Unauthorized { get; set; }
    public bool AppMissing { get; set; }
    public string UsbProblem { get; set; } = "";
    public bool AdbFound { get; set; }
    public string ConfigPath { get; set; } = "";
    public bool WifiConfigured { get; set; }
    public bool WifiActive { get; set; }
    public int WifiPort { get; set; }
    public bool WifiRestartNeeded { get; set; }
}

/// <summary>
/// Starts, stops and watches the PhoneBox agent, and talks to its local API on 127.0.0.1. Start is hidden, in a
/// kill-on-close job, and unelevated when MultiKey runs elevated. Stop ends only agent processes that run from
/// MultiKey's own PhoneBox folder.
/// </summary>
internal sealed class PhoneBoxAgent : IDisposable
{
    private readonly PhoneBoxJob _job = new();
    private readonly object _lock = new();
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };
    private int _pid;
    private Process? _process;

    public event Action? Exited;

    /// <summary>The port of the agent's settings page and local API.</summary>
    public int Port
    {
        get
        {
            if (ModuleHost.IsTestInstance) return PhoneBoxPaths.TestPort;
            // The port the installed agent runs on (written by PhoneBox at start), then the saved one, then 8765.
            return ReadPortFile(Path.Combine(PhoneBoxPaths.ConfigDir, "running-port"))
                ?? ReadSavedPort(Path.Combine(PhoneBoxPaths.ConfigDir, "config.json"))
                ?? 8765;
        }
    }

    public string SettingsUrl => $"http://127.0.0.1:{Port}/";

    /// <summary>True while a process MultiKey started is alive.</summary>
    public bool OwnRunning
    {
        get
        {
            lock (_lock)
            {
                try { return _process != null && !_process.HasExited; }
                catch { return false; }
            }
        }
    }

    public int Pid => OwnRunning ? _pid : 0;

    /// <summary>
    /// Starts the installed agent. Returns null on success or a message. Waits until its API answers (up to 25 s).
    /// </summary>
    public async Task<string?> StartAsync(PhoneBoxInstallInfo? info, CancellationToken ct = default)
    {
        string exe = PhoneBoxPaths.ExePath;
        if (info == null || !File.Exists(exe)) return "PhoneBox is not installed yet.";
        if (OwnRunning) return null;
        int port = Port;
        if (await GetInfoAsync(port, ct) != null) return null; // Already running (started by MultiKey before, or by PhoneBox itself).
        if (!PortFree(port))
        {
            return $"Port {port} is used by another program, so PhoneBox can't start. Close that program, or pick another port in PhoneBox (System › Local port).";
        }

        string args = "";
        if (PhoneBoxPaths.TestConfigPath is { } testConfig)
        {
            SeedTestConfig(testConfig);
            args = $"--config \"{testConfig}\" --port {PhoneBoxPaths.TestPort}";
        }

        // Hold the exe open (others may read, nobody may write or rename) from the hash check until it has started.
        int pid;
        using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!string.IsNullOrEmpty(info.ExeSha256) && !PhoneBoxInstaller.HashFile(exe).Equals(info.ExeSha256, StringComparison.OrdinalIgnoreCase))
            {
                return "PhoneBoxAgent.exe changed since it was installed, so it was not started. Reinstall PhoneBox from this tab.";
            }
            pid = PhoneBoxNative.StartHidden(exe, args, PhoneBoxPaths.AppDir, _job, unelevated: ModuleHost.Elevated);
        }

        lock (_lock)
        {
            _pid = pid;
            try
            {
                _process?.Dispose();
                _process = Process.GetProcessById(pid);
                _process.EnableRaisingEvents = true;
                _process.Exited += (_, _) => Exited?.Invoke();
            }
            catch
            {
                _process = null;
            }
        }

        var until = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < until)
        {
            ct.ThrowIfCancellationRequested();
            if (!OwnRunning) return "PhoneBox stopped right after it started. Its log is in " + PhoneBoxPaths.LogDir + ".";
            if (await GetInfoAsync(port, ct) != null) return null;
            await Task.Delay(500, ct);
        }
        return "PhoneBox started but its settings page does not answer yet.";
    }

    /// <summary>Ends every agent process that runs from MultiKey's PhoneBox folder and waits until they are gone.</summary>
    public async Task StopAsync()
    {
        var targets = AgentProcesses();
        foreach (var p in targets)
        {
            try { p.Kill(); } catch { }
        }
        foreach (var p in targets)
        {
            try { await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(8)).Token); } catch { }
            p.Dispose();
        }
        lock (_lock)
        {
            _process?.Dispose();
            _process = null;
            _pid = 0;
        }
    }

    /// <summary>True when an agent from MultiKey's folder runs (also one PhoneBox restarted by itself).</summary>
    public bool AnyOwnFolderProcess()
    {
        var list = AgentProcesses();
        foreach (var p in list) p.Dispose();
        return list.Count > 0;
    }

    private static List<Process> AgentProcesses()
    {
        var result = new List<Process>();
        string dir = Path.GetFullPath(PhoneBoxPaths.AppDir).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName("PhoneBoxAgent"))
        {
            bool ours = false;
            try { ours = p.MainModule?.FileName is { } file && file.StartsWith(dir, StringComparison.OrdinalIgnoreCase); }
            catch { }
            if (ours) result.Add(p);
            else p.Dispose();
        }
        return result;
    }

    // ---------- Local API ----------

    public async Task<PhoneBoxLiveInfo?> GetInfoAsync(int? port = null, CancellationToken ct = default)
    {
        int p = port ?? Port;
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{p}/api/info", ct);
            if (!response.IsSuccessStatusCode) return null;
            var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            if (root == null) return null;
            var info = new PhoneBoxLiveInfo
            {
                Version = Str(root["version"]),
                Connected = root["connected"]?.GetValueKind() == JsonValueKind.True,
                Via = Str(root["via"]),
                // 0.11.x: the serials of phones without the app (older agents: a bool)
                AppMissing = root["appMissing"] is JsonArray missing ? missing.Count > 0 : root["appMissing"]?.GetValueKind() == JsonValueKind.True,
                UsbProblem = Str(root["usbProblem"]),
                AdbFound = !string.IsNullOrEmpty(Str(root["adb"])),
                ConfigPath = Str(root["configPath"]),
                Unauthorized = root["unauthorized"] is JsonArray un ? un.Count : (root["unauthorized"]?.GetValueKind() == JsonValueKind.Number ? root["unauthorized"]!.GetValue<int>() : 0)
            };
            if (root["deviceEntries"] is JsonArray entries)
            {
                info.Phones = entries.OfType<JsonObject>().Select(e => Str(e["name"]) is { Length: > 0 } n ? n : Str(e["model"]) is { Length: > 0 } m ? m : Str(e["serial"])).ToList();
            }
            try
            {
                using var lan = await _http.GetAsync($"http://127.0.0.1:{p}/api/lan", ct);
                if (lan.IsSuccessStatusCode && JsonNode.Parse(await lan.Content.ReadAsStringAsync(ct)) is { } l)
                {
                    info.WifiConfigured = l["configured"]?.GetValueKind() == JsonValueKind.True;
                    info.WifiActive = l["active"]?.GetValueKind() == JsonValueKind.True;
                    info.WifiPort = l["port"]?.GetValueKind() == JsonValueKind.Number ? l["port"]!.GetValue<int>() : 0;
                    info.WifiRestartNeeded = l["restartNeeded"]?.GetValueKind() == JsonValueKind.True;
                }
            }
            catch
            {
                // Older agents: no Wi-Fi details.
            }
            return info;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>POST to a local API path; returns the parsed JSON body (or null) and the status.</summary>
    public async Task<(bool Ok, JsonNode? Body, string Error)> PostAsync(string path, HttpContent? content = null, CancellationToken ct = default)
    {
        try
        {
            using var response = await _http.PostAsync($"http://127.0.0.1:{Port}{path}", content ?? new StringContent(""), ct);
            string text = await response.Content.ReadAsStringAsync(ct);
            JsonNode? body = null;
            try { body = text.Length > 0 ? JsonNode.Parse(text) : null; } catch { }
            string error = response.IsSuccessStatusCode ? "" : (Str(body?["error"]) is { Length: > 0 } e ? e : $"PhoneBox answered {(int)response.StatusCode}.");
            return (response.IsSuccessStatusCode, body, error);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    /// <summary>Webhook push API (documented in PhoneBox's GUIDE.md › Webhooks): POST /api/push/&lt;key&gt;?ttl=.</summary>
    public async Task<string?> PushAsync(string key, object value, int ttlSeconds, CancellationToken ct = default)
    {
        string json = JsonSerializer.Serialize(value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var (ok, _, error) = await PostAsync($"/api/push/{Uri.EscapeDataString(key)}?ttl={ttlSeconds}",
            new StringContent(json, Encoding.UTF8, "application/json"), ct);
        return ok ? null : error;
    }

    // ---------- Helpers ----------

    private static string Str(JsonNode? node) => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : "";

    private static bool PortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int? ReadPortFile(string path)
    {
        try { return File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out int p) && p is > 1023 and < 65536 ? p : null; }
        catch { return null; }
    }

    /// <summary>"port" in PhoneBox's config.json, which has // comments.</summary>
    private static int? ReadSavedPort(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("port", out var v) && v.TryGetInt32(out int p) && p is > 1023 and < 65536 ? p : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A test copy's agent gets its own settings: no phone serial that could match (PhoneBox's docs: "an unmatched serial
    /// disables USB attachment") and no automatic updates. PhoneBox fills in every other default itself.
    /// </summary>
    private static void SeedTestConfig(string path)
    {
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\n  \"deviceSerial\": \"multikey-test-no-phone\",\n  \"updates\": { \"auto\": false }\n}\n");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _process?.Dispose();
            _process = null;
        }
        _job.Dispose(); // Kill-on-close: the agent ends with MultiKey.
        _http.Dispose();
    }
}
