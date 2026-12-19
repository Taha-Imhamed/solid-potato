using System.IO;
using System.Net;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using MultiKeyDashboard.Modules.Clipboard;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Phone remote, part 6: send files and text both ways, the shared clipboard and Find my PC.
/// Every phone request here passed the token check, and the PIN session when it came through a tunnel.
/// Clipboard text never leaves the PC unless the user turned clipboard sharing on.
/// </summary>
public sealed partial class RemoteModule
{
    /// <summary>Upload size caps offered in the dashboard (MB).</summary>
    private static readonly int[] UploadCaps = { 100, 500, 1024, 2048, 4096, 10240 };
    private const int DefaultUploadCapMb = 2048;

    private RemoteTransfers _transfers = null!;
    private RemoteFindPc _find = null!;
    private System.Threading.Timer? _clipTimer;
    private System.Threading.Timer? _shareTimer;
    private int _shareDirty;
    private CoreWebView2? _web;

    private string ReceiveFolder =>
        string.IsNullOrWhiteSpace(_settings.ReceiveFolder) ? RemoteTransfers.DefaultFolder() : _settings.ReceiveFolder;

    private long MaxUploadBytes => (long)(UploadCaps.Contains(_settings.MaxUploadMB) ? _settings.MaxUploadMB : DefaultUploadCapMb) * 1024 * 1024;

    private void StartShare()
    {
        _transfers = new RemoteTransfers(() => ReceiveFolder, () => MaxUploadBytes);
        _transfers.OutboxChanged += () =>
        {
            _server?.Broadcast("share", PhoneShareFlags());
            QueueSharePost();
        };
        _transfers.UploadsChanged += QueueSharePost;
        _transfers.Received += OnReceived;

        _find = new RemoteFindPc(_ctx.DataDirectory, _ctx.Dispatcher);
        _find.Changed += () =>
        {
            _server?.Broadcast("find", new { ringing = _find.Ringing, message = _find.MessageShown });
            QueueSharePost();
        };

        _clipTimer = new System.Threading.Timer(_ => _server?.Broadcast("clipboard", new { changed = true }), null, Timeout.Infinite, Timeout.Infinite);
        _shareTimer = new System.Threading.Timer(_ =>
        {
            Interlocked.Exchange(ref _shareDirty, 0);
            _ctx.OnUi(PostShare);
        }, null, Timeout.Infinite, Timeout.Infinite);
        ClipboardHub.Added += OnClipboardAdded;
    }

    private void DisposeShare()
    {
        ClipboardHub.Added -= OnClipboardAdded;
        if (_web != null)
        {
            try { _web.WebMessageReceived -= OnWebMessage; } catch { }
            _web = null;
        }
        _clipTimer?.Dispose();
        _shareTimer?.Dispose();
        try { _transfers?.Dispose(); } catch { }
        try { _find?.Dispose(); } catch { }
    }

    /// <summary>What the phone needs to decide which tabs to show.</summary>
    private object PhoneShareFlags() => new
    {
        files = _settings.ShareEnabled,
        clipboard = _settings.ClipboardShare,
        find = _settings.FindEnabled
    };

    private void QueueSharePost()
    {
        if (Interlocked.Exchange(ref _shareDirty, 1) == 0)
        {
            try { _shareTimer?.Change(250, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }
    }

    // ---------- Dashboard ----------

    private bool HandleShare(string type, JsonElement payload)
    {
        switch (type)
        {
            case "shareGet":
                HookWebView();
                PostShare();
                return true;
            case "setShare":
                SetShareOption(ModuleContext.GetString(payload, "key"), payload);
                return true;
            case "sharePick":
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Send files to your phone", Multiselect = true, CheckFileExists = true, Filter = "All files (*.*)|*.*" };
                if (dialog.ShowDialog(_ctx.MainWindow) == true) AddOutboxFiles(dialog.FileNames);
                return true;
            }
            case "outboxDrop":
                // The paths arrive through WebMessageReceived (OnWebMessage), not in this payload.
                return true;
            case "shareText":
            {
                string? error = _transfers.AddText(ModuleContext.GetString(payload, "text"));
                if (error != null) _ctx.Toast(error, "error");
                else _ctx.Toast("Ready on the phone: open the Send tab there.", "success");
                return true;
            }
            case "shareRemove":
                _transfers.Remove(ModuleContext.GetString(payload, "id"));
                return true;
            case "shareClear":
                _transfers.ClearOutbox();
                return true;
            case "receivedFolder":
                OpenReceiveFolder();
                return true;
            case "receivedCopy":
            {
                var item = _transfers.FindReceived(ModuleContext.GetString(payload, "id"));
                if (item != null && item.Text.Length > 0) CopyToClipboard(item.Text, "Copied.", RemoteTransfers.MaxTextLength);
                return true;
            }
            case "receivedOpen":
            {
                var item = _transfers.FindReceived(ModuleContext.GetString(payload, "id"));
                if (item?.Kind == "link" && RemoteTransfers.IsWebLink(item.Text))
                {
                    string? error = UserLauncher.Open(item.Text);
                    if (error != null) _ctx.Toast(error, "error");
                }
                return true;
            }
            case "receivedClear":
                _transfers.ClearReceived();
                PostShare();
                return true;
            case "pickReceiveFolder":
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Save files from the phone in", InitialDirectory = Directory.Exists(ReceiveFolder) ? ReceiveFolder : "" };
                if (dialog.ShowDialog(_ctx.MainWindow) == true)
                {
                    _settings.ReceiveFolder = dialog.FolderName;
                    _ctx.SaveSettings(_settings);
                    PostShare();
                }
                return true;
            }
            case "resetReceiveFolder":
                _settings.ReceiveFolder = "";
                _ctx.SaveSettings(_settings);
                PostShare();
                return true;
            case "findStop":
                _find.StopRing();
                return true;
            case "findDismiss":
                _find.DismissMessage();
                return true;
            default:
                return false;
        }
    }

    private void SetShareOption(string key, JsonElement payload)
    {
        bool on = ModuleContext.GetBool(payload, "on");
        switch (key)
        {
            case "files":
                _settings.ShareEnabled = on;
                break;
            case "clipboard":
                _settings.ClipboardShare = on;
                break;
            case "find":
                _settings.FindEnabled = on;
                if (!on) _find.StopRing();
                break;
            case "maxMb":
                int mb = ModuleContext.GetInt(payload, "value");
                if (!UploadCaps.Contains(mb)) return;
                _settings.MaxUploadMB = mb;
                break;
            default:
                return;
        }
        _ctx.SaveSettings(_settings);
        _server?.Broadcast("share", PhoneShareFlags());
        PostShare();
    }

    private void AddOutboxFiles(IEnumerable<string> paths)
    {
        var (added, error) = _transfers.AddFiles(paths);
        if (error != null) _ctx.Toast(error, "error");
        if (added > 0) _ctx.Toast(added == 1 ? "Ready on the phone: open the Send tab there." : $"{added} files are ready on the phone.", "success");
    }

    private void OpenReceiveFolder()
    {
        try
        {
            Directory.CreateDirectory(ReceiveFolder);
            string? error = UserLauncher.Open(ReceiveFolder);
            if (error != null) _ctx.Toast(error, "error");
        }
        catch (Exception ex)
        {
            _ctx.Toast("Could not open the folder: " + ex.Message, "error");
        }
    }

    private void PostShare()
    {
        if (_disposed) return;
        string folder = ReceiveFolder;
        _ctx.Post("remote.share", new
        {
            files = _settings.ShareEnabled,
            folder,
            folderIsDefault = string.IsNullOrWhiteSpace(_settings.ReceiveFolder),
            maxMb = MaxUploadBytes / (1024 * 1024),
            caps = UploadCaps,
            outbox = _transfers.OutboxPayload(_token, withPaths: true),
            received = _transfers.ReceivedList().Select(ReceivedPayload).ToList(),
            uploads = _transfers.UploadsPayload(),
            clipboard = new { enabled = _settings.ClipboardShare, available = ClipboardHub.IsAvailable },
            find = new
            {
                enabled = _settings.FindEnabled,
                ringing = _find.Ringing,
                message = _find.MessageShown,
                dryRun = RemotePower.DryRun,
                ringSeconds = RemoteFindPc.RingSeconds
            },
            lifetimeHours = (int)RemoteTransfers.OutboxLifetime.TotalHours
        });
    }

    private static object ReceivedPayload(RemoteTransfers.ReceivedItem r) => new
    {
        id = r.Id,
        kind = r.Kind,
        name = r.Name,
        size = r.Size,
        text = r.Text.Length > 600 ? r.Text[..600] + "…" : r.Text,
        time = r.Time.ToString("o"),
        device = r.Device
    };

    private void OnReceived(RemoteTransfers.ReceivedItem item)
    {
        _ctx.OnUi(() =>
        {
            _ctx.Post("remote.received", ReceivedPayload(item));
            PostShare();
            if (!_ctx.IsWindowVisible)
            {
                string preview = item.Text.Length > 120 ? item.Text[..120] + "…" : item.Text;
                _ctx.Notify("Phone remote", item.Kind == "file"
                    ? $"Received {item.Name} ({RemoteTransfers.FormatBytes(item.Size)}) in {Path.GetFileName(ReceiveFolder)}."
                    : (item.Kind == "link" ? "Link from your phone: " : "Text from your phone: ") + preview);
            }
        });
    }

    /// <summary>Files dropped on the Send to phone area arrive with postMessageWithAdditionalObjects (real paths).</summary>
    private void HookWebView()
    {
        if (_web != null) return;
        try
        {
            if (_ctx.MainWindow.FindName("WebView") is Microsoft.Web.WebView2.Wpf.WebView2 { CoreWebView2: { } core })
            {
                core.WebMessageReceived += OnWebMessage;
                _web = core;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Remote drop hook: " + ex.Message);
        }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (e.AdditionalObjects == null || e.AdditionalObjects.Count == 0) return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (ModuleContext.GetString(doc.RootElement, "type") != "remote.outboxDrop") return;
            var paths = new List<string>();
            foreach (object obj in e.AdditionalObjects)
            {
                if (obj is CoreWebView2File file && !string.IsNullOrEmpty(file.Path)) paths.Add(file.Path);
            }
            AddOutboxFiles(paths);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Remote drop: " + ex.Message);
        }
    }

    // ---------- Shared clipboard ----------

    private void OnClipboardAdded(ClipboardItem item)
    {
        // Off by default; text and links only; entries the phone itself sent are not echoed back.
        if (!_settings.ClipboardShare || item.SourceApp == "phone" || item.Kind is not ("text" or "link")) return;
        if (_server == null || _server.EventClientCount == 0) return;
        try { _clipTimer?.Change(400, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    // ---------- IRemoteHost (server threads) ----------

    public object GetShareState()
    {
        if (!_settings.ShareEnabled) return new { enabled = false, clipboard = _settings.ClipboardShare, find = _settings.FindEnabled };
        return new
        {
            enabled = true,
            maxBytes = MaxUploadBytes,
            chunk = RemoteServer.MaxChunkBytes,
            maxText = RemoteTransfers.MaxTextLength,
            lifetimeHours = (int)RemoteTransfers.OutboxLifetime.TotalHours,
            outbox = _transfers.OutboxPayload(_token, withPaths: false),
            clipboard = _settings.ClipboardShare,
            find = _settings.FindEnabled
        };
    }

    private const string FilesOff = "Sending files and text is turned off on the PC.";

    ShareResult IRemoteHost.UploadStart(IPAddress ip, string name, long size, string userAgent) =>
        _settings.ShareEnabled ? _transfers.Start(ip, name, size, DescribeAgent(userAgent)) : ShareResult.Fail(403, FilesOff);

    Task<ShareResult> IRemoteHost.UploadChunkAsync(IPAddress ip, string id, long offset, byte[] data) =>
        _settings.ShareEnabled ? _transfers.ChunkAsync(ip, id, offset, data) : Task.FromResult(ShareResult.Fail(403, FilesOff));

    ShareResult IRemoteHost.UploadCancel(IPAddress ip, string id) => _transfers.Cancel(ip, id);

    ShareResult IRemoteHost.ReceiveText(IPAddress ip, string text, string userAgent) =>
        _settings.ShareEnabled ? _transfers.ReceiveText(ip, text, DescribeAgent(userAgent)) : ShareResult.Fail(403, FilesOff);

    public (string Path, string Name)? GetOutboxFile(string id) => _settings.ShareEnabled ? _transfers.OutboxFile(id) : null;

    public void OutboxDownloaded(string id) => _transfers.MarkDownloaded(id);

    public object GetClipboard()
    {
        if (!_settings.ClipboardShare) return new { enabled = false, available = false, items = Array.Empty<object>() };
        if (!ClipboardHub.IsAvailable) return new { enabled = true, available = false, items = Array.Empty<object>() };
        var items = ClipboardHub.Recent(40)
            .Where(i => i.Kind is "text" or "link" && !string.IsNullOrEmpty(i.Text))
            .Take(20)
            .Select(i => new
            {
                id = i.Id,
                kind = i.Kind,
                text = i.Text!.Length > 5000 ? i.Text[..5000] : i.Text,
                truncated = i.Text!.Length > 5000,
                time = i.Time.ToUniversalTime().ToString("o"),
                fromPhone = i.SourceApp == "phone"
            })
            .ToList();
        return new { enabled = true, available = true, items };
    }

    ShareResult IRemoteHost.ClipboardFromPhone(IPAddress ip, string text)
    {
        if (!_settings.ClipboardShare) return ShareResult.Fail(403, "Clipboard sharing is turned off on the PC.");
        if (!ClipboardHub.IsAvailable) return ShareResult.Fail(409, "Turn on the Clipboard tab on the PC first.");
        if (string.IsNullOrEmpty(text)) return ShareResult.Fail(400, "Your clipboard is empty.");
        if (text.Length > RemoteTransfers.MaxTextLength) return ShareResult.Fail(413, $"Up to {RemoteTransfers.MaxTextLength:N0} characters.");
        if (!_transfers.AllowRate("c|" + ip, 60)) return ShareResult.Fail(429, "Too many in a short time. Try again in a few minutes.");
        ClipboardHub.SetText(text, "phone");
        _ctx.Toast("Your phone's clipboard is now on this PC.", "success");
        return ShareResult.Ok(new { ok = true });
    }

    public async Task<object> GetFindStatusAsync()
    {
        if (!_settings.FindEnabled) return new { enabled = false };
        string network = await Task.Run(FindNetworkName);
        var battery = RemoteFindPc.Battery();
        return new
        {
            enabled = true,
            computer = Environment.MachineName,
            user = Environment.UserName,
            uptimeSeconds = Environment.TickCount64 / 1000,
            locked = RemoteFindPc.SessionLocked(),
            battery = battery.Present ? new { percent = battery.Percent, charging = battery.Charging } : null,
            network,
            ringing = _find.Ringing,
            message = _find.MessageShown,
            ringSeconds = RemoteFindPc.RingSeconds,
            dryRun = RemotePower.DryRun
        };
    }

    /// <summary>The Windows network name of the connection with a gateway (Wi-Fi name or "Network 2").</summary>
    private string FindNetworkName()
    {
        try
        {
            if (_addresses.Count == 0) _addresses = RemoteNetwork.GetAddresses();
            if (DateTime.UtcNow - _profilesAt > TimeSpan.FromMinutes(2))
            {
                _profiles = RemoteNetwork.GetProfiles();
                _profilesAt = DateTime.UtcNow;
            }
            foreach (var address in _addresses.OrderByDescending(a => a.HasGateway).ThenBy(a => a.Virtual))
            {
                if (_profiles.TryGetValue(address.InterfaceIndex, out var profile) && profile.Name.Length > 0) return profile.Name;
            }
            return _addresses.FirstOrDefault(a => a.HasGateway)?.Adapter ?? "";
        }
        catch
        {
            return "";
        }
    }

    Task<ShareResult> IRemoteHost.FindActionAsync(IPAddress ip, string action, string text, bool remote)
    {
        if (!_settings.FindEnabled) return Task.FromResult(ShareResult.Fail(403, "Find my PC is turned off on the PC."));
        if (action is not ("stop" or "dismiss") && !_transfers.AllowRate("f|" + ip, 30))
        {
            return Task.FromResult(ShareResult.Fail(429, "Too many in a short time. Try again in a few minutes."));
        }
        string source = remote ? "Find my PC, from outside" : "Find my PC";
        switch (action)
        {
            case "lock":
                return Task.Run(() =>
                {
                    string? error = _power.Run("lock", 0, source);
                    return error == null ? ShareResult.Ok(new { ok = true }) : ShareResult.Fail(500, error);
                });
            case "message":
            {
                text = (text ?? "").Trim();
                if (text.Length == 0) return Task.FromResult(ShareResult.Fail(400, "Type a message."));
                if (text.Length > RemoteFindPc.MaxMessageLength) return Task.FromResult(ShareResult.Fail(413, $"Up to {RemoteFindPc.MaxMessageLength} characters."));
                _find.ShowMessage(text, remote ? "from outside your home" : "");
                return Task.FromResult(ShareResult.Ok(new { ok = true }));
            }
            case "ring":
            {
                string? error = _find.Ring(RemotePower.DryRun);
                if (error != null) return Task.FromResult(ShareResult.Fail(500, error));
                _ctx.Toast(RemotePower.DryRun ? "Find my PC: ring requested (test copy: silent)." : "Find my PC: your phone is ringing this PC.", "info");
                return Task.FromResult(ShareResult.Ok(new { ok = true, seconds = RemoteFindPc.RingSeconds }));
            }
            case "stop":
                _find.StopRing();
                return Task.FromResult(ShareResult.Ok(new { ok = true }));
            default: // dismiss
                _find.DismissMessage();
                return Task.FromResult(ShareResult.Ok(new { ok = true }));
        }
    }
}
