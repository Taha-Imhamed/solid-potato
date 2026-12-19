using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>
/// Files and text between the phone and the PC, for the phone remote.
///
/// Phone to PC: chunked uploads (start, sequential chunks, done) into the receive folder. The phone only
/// sends a display name: it is reduced to a plain file name (no folders, no "..", no reserved device
/// names, no alternate data streams), made unique, and the file gets the "downloaded from the internet"
/// mark so Windows treats it like any other download. Partial files are hidden ".mkpart" files in the
/// same folder, deleted when an upload is canceled, fails or sits idle for 10 minutes.
///
/// PC to phone: files (by path, not copied) and texts the user put up in the dashboard. The phone lists
/// them and downloads files from /dl/&lt;id&gt;. Items expire after 24 hours.
///
/// Limits: a size cap per file (setting, default 2 GB), free disk space, 3 uploads at a time per phone
/// address (8 in all), 40 uploads and 30 texts per 10 minutes per address.
/// </summary>
internal sealed class RemoteTransfers : IDisposable
{
    public static readonly TimeSpan OutboxLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan UploadIdle = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);
    private const int MaxUploadsPerIp = 3;
    private const int MaxUploadsTotal = 8;
    private const int MaxStartsPerWindow = 40;
    private const int MaxTextsPerWindow = 30;
    public const int MaxTextLength = 20000;
    private const int MaxOutbox = 50;
    private const int MaxReceived = 30;
    private const string PartExtension = ".mkpart";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, Upload> _uploads = new();
    /// <summary>Uploads finished in the last 10 minutes, so a repeated last chunk (lost answer) still gets "done".</summary>
    private readonly Dictionary<string, (string Ip, long Size, string Name, DateTime Time)> _completed = new();
    private readonly Dictionary<string, List<DateTime>> _rate = new();
    private readonly List<OutboxItem> _outbox = new();
    private readonly List<ReceivedItem> _received = new();
    private readonly System.Threading.Timer _sweep;
    private readonly Func<string> _folder;
    private readonly Func<long> _maxBytes;
    private bool _disposed;

    /// <summary>The items for the phone changed (added, removed, expired).</summary>
    public event Action? OutboxChanged;

    /// <summary>A file or text arrived from a phone (any thread).</summary>
    public event Action<ReceivedItem>? Received;

    /// <summary>An upload started, progressed a lot, or ended (for the dashboard's list).</summary>
    public event Action? UploadsChanged;

    public RemoteTransfers(Func<string> folder, Func<long> maxBytes)
    {
        _folder = folder;
        _maxBytes = maxBytes;
        _sweep = new System.Threading.Timer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private sealed class Upload
    {
        public required string Id;
        public required string Name;
        public required long Size;
        public required string Folder;
        public required string PartPath;
        public required string Ip;
        public required string Device;
        public long Received;
        public DateTime LastActivity = DateTime.UtcNow;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Closed;
        public int LastReportedPercent;
    }

    public sealed class OutboxItem
    {
        public required string Id;
        public required string Kind; // file | text | link
        public string Name = "";
        public string Path = "";
        public long Size;
        public string Text = "";
        public DateTime Created = DateTime.UtcNow;
        public DateTime Expires = DateTime.UtcNow + OutboxLifetime;
        public int Downloads;
    }

    public sealed record ReceivedItem(string Id, string Kind, string Name, string Path, long Size, string Text, DateTime Time, string Device);

    // ---------- Settings helpers ----------

    /// <summary>Downloads\MultiKey Received (the Downloads folder the user set in Windows).</summary>
    public static string DefaultFolder()
    {
        string downloads;
        try
        {
            downloads = SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero);
        }
        catch
        {
            downloads = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
        return System.IO.Path.Combine(downloads, "MultiKey Received");
    }

    /// <summary>
    /// A safe file name from what the phone sent: the last path segment only, without control characters,
    /// characters Windows forbids, ':' (alternate data streams), leading dots, trailing dots and spaces, or
    /// reserved device names; at most 150 characters with the extension kept.
    /// </summary>
    public static string SanitizeFileName(string raw)
    {
        string name = (raw ?? "").Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c) || invalid.Contains(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\u202E' or '\u202D' or '\u200E' or '\u200F')
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }
        name = sb.ToString().Trim().TrimStart('.').TrimEnd('.', ' ');
        if (name.Replace("_", "").Length == 0) name = "file";

        string ext = System.IO.Path.GetExtension(name);
        string stem = name[..^ext.Length];
        if (ext.Length > 16) { stem = name; ext = ""; }
        // "CON.txt" and "con .tar.gz" are device names too: check the part before the first dot.
        string firstPart = stem.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(firstPart)) stem = "_" + stem;
        if (stem.Length == 0) stem = "file";
        if (stem.Length + ext.Length > 150) stem = stem[..Math.Max(1, 150 - ext.Length)].TrimEnd('.', ' ');
        return stem + ext;
    }

    /// <summary>"name.ext", or "name (2).ext" ... if taken. Creates nothing.</summary>
    private static string UniquePath(string folder, string fileName)
    {
        string ext = System.IO.Path.GetExtension(fileName);
        string stem = fileName[..^ext.Length];
        string path = System.IO.Path.Combine(folder, fileName);
        for (int i = 2; File.Exists(path) || Directory.Exists(path); i++)
        {
            path = System.IO.Path.Combine(folder, $"{stem} ({i}){ext}");
        }
        return path;
    }

    private static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    // ---------- Rate limits ----------

    /// <summary>At most <paramref name="max"/> calls per 10 minutes for <paramref name="key"/>.</summary>
    public bool AllowRate(string key, int max)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (!_rate.TryGetValue(key, out var list)) _rate[key] = list = new List<DateTime>();
            list.RemoveAll(t => now - t > RateWindow);
            if (list.Count >= max) return false;
            list.Add(now);
            if (_rate.Count > 2000) _rate.Clear();
            return true;
        }
    }

    // ---------- Phone to PC ----------

    public ShareResult Start(IPAddress ip, string rawName, long size, string device)
    {
        long max = _maxBytes();
        if (size > max) return ShareResult.Fail(413, $"Files can be up to {FormatBytes(max)} (set on the PC).");
        string ipKey = ip.ToString();
        lock (_lock)
        {
            if (_uploads.Count >= MaxUploadsTotal) return ShareResult.Fail(429, "The PC is receiving too many files at once. Try again in a moment.");
            if (_uploads.Values.Count(u => u.Ip == ipKey) >= MaxUploadsPerIp) return ShareResult.Fail(429, "Up to 3 files at a time. Wait for one to finish.");
        }
        if (!AllowRate("u|" + ipKey, MaxStartsPerWindow)) return ShareResult.Fail(429, "Too many files in a short time. Try again in a few minutes.");

        string folder;
        try
        {
            folder = _folder();
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            return ShareResult.Fail(500, "The receive folder can't be used: " + ex.Message);
        }
        try
        {
            var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!);
            if (drive.IsReady && drive.AvailableFreeSpace < size + 256L * 1024 * 1024) return ShareResult.Fail(507, "Not enough free space on the PC.");
        }
        catch
        {
            // Network folders may not report free space: the write fails later if it is full.
        }

        string id = NewId();
        string part = System.IO.Path.Combine(folder, "." + id + PartExtension);
        try
        {
            using (new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            File.SetAttributes(part, FileAttributes.Hidden);
        }
        catch (Exception ex)
        {
            return ShareResult.Fail(500, "Could not create the file: " + ex.Message);
        }
        var upload = new Upload { Id = id, Name = SanitizeFileName(rawName), Size = size, Folder = folder, PartPath = part, Ip = ipKey, Device = device };
        lock (_lock) _uploads[id] = upload;
        UploadsChanged?.Invoke();
        if (size == 0) return Complete(upload);
        return ShareResult.Ok(new { ok = true, id, chunk = RemoteServer.MaxChunkBytes, name = upload.Name });
    }

    public async Task<ShareResult> ChunkAsync(IPAddress ip, string id, long offset, byte[] data)
    {
        Upload? upload;
        lock (_lock) _uploads.TryGetValue(id, out upload);
        if (upload == null || upload.Ip != ip.ToString())
        {
            lock (_lock)
            {
                if (_completed.TryGetValue(id, out var done) && done.Ip == ip.ToString() && offset + data.Length == done.Size)
                {
                    return ShareResult.Ok(new { ok = true, done = true, received = done.Size, name = done.Name });
                }
            }
            return ShareResult.Fail(404, "This upload is no longer on the PC. Send the file again.");
        }
        await upload.Gate.WaitAsync();
        try
        {
            if (upload.Closed) return ShareResult.Fail(404, "This upload is no longer on the PC. Send the file again.");
            upload.LastActivity = DateTime.UtcNow;
            // A repeated chunk (the answer to the first try got lost): already stored.
            if (offset + data.Length <= upload.Received && offset < upload.Received) return ShareResult.Ok(new { ok = true, received = upload.Received });
            if (offset != upload.Received) return ShareResult.Fail(409, "Out of order.", new { ok = false, error = "Out of order.", received = upload.Received });
            if (upload.Received + data.Length > upload.Size)
            {
                Abort(upload);
                return ShareResult.Fail(400, "The file is bigger than announced.");
            }
            try
            {
                await using var fs = new FileStream(upload.PartPath, FileMode.Open, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
                fs.Seek(offset, SeekOrigin.Begin);
                await fs.WriteAsync(data);
            }
            catch (Exception ex)
            {
                Abort(upload);
                return ShareResult.Fail(500, "Could not write the file: " + ex.Message);
            }
            upload.Received += data.Length;
            int percent = upload.Size > 0 ? (int)(upload.Received * 100 / upload.Size) : 100;
            if (percent - upload.LastReportedPercent >= 10)
            {
                upload.LastReportedPercent = percent;
                UploadsChanged?.Invoke();
            }
            if (upload.Received == upload.Size) return Complete(upload);
            return ShareResult.Ok(new { ok = true, received = upload.Received });
        }
        finally
        {
            upload.Gate.Release();
        }
    }

    private ShareResult Complete(Upload upload)
    {
        string final;
        try
        {
            final = UniquePath(upload.Folder, upload.Name);
            File.SetAttributes(upload.PartPath, FileAttributes.Normal);
            File.Move(upload.PartPath, final);
            MarkFromInternet(final);
        }
        catch (Exception ex)
        {
            Abort(upload);
            return ShareResult.Fail(500, "Could not save the file: " + ex.Message);
        }
        upload.Closed = true;
        lock (_lock)
        {
            _uploads.Remove(upload.Id);
            _completed[upload.Id] = (upload.Ip, upload.Size, System.IO.Path.GetFileName(final), DateTime.UtcNow);
        }
        var item = new ReceivedItem(upload.Id, "file", System.IO.Path.GetFileName(final), final, upload.Size, "", DateTime.UtcNow, upload.Device);
        AddReceived(item);
        UploadsChanged?.Invoke();
        return ShareResult.Ok(new { ok = true, done = true, received = upload.Size, name = item.Name });
    }

    /// <summary>Zone.Identifier with ZoneId=3: SmartScreen and Office treat the file like a browser download.</summary>
    private static void MarkFromInternet(string path)
    {
        try
        {
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=MultiKey phone remote\r\n");
        }
        catch
        {
            // FAT32 and some network drives have no alternate streams.
        }
    }

    public ShareResult Cancel(IPAddress ip, string id)
    {
        Upload? upload;
        lock (_lock) _uploads.TryGetValue(id, out upload);
        if (upload == null || upload.Ip != ip.ToString()) return ShareResult.Ok(new { ok = true });
        Abort(upload);
        return ShareResult.Ok(new { ok = true });
    }

    private void Abort(Upload upload)
    {
        upload.Closed = true;
        lock (_lock) _uploads.Remove(upload.Id);
        try { File.Delete(upload.PartPath); } catch { }
        UploadsChanged?.Invoke();
    }

    public ShareResult ReceiveText(IPAddress ip, string text, string device)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return ShareResult.Fail(400, "Nothing to send.");
        if (text.Length > MaxTextLength) return ShareResult.Fail(413, $"Texts can be up to {MaxTextLength:N0} characters.");
        if (!AllowRate("t|" + ip, MaxTextsPerWindow)) return ShareResult.Fail(429, "Too many texts in a short time. Try again in a few minutes.");
        string kind = IsWebLink(text) ? "link" : "text";
        var item = new ReceivedItem(NewId(), kind, "", "", text.Length, text, DateTime.UtcNow, device);
        AddReceived(item);
        return ShareResult.Ok(new { ok = true });
    }

    private void AddReceived(ReceivedItem item)
    {
        lock (_lock)
        {
            _received.Insert(0, item);
            if (_received.Count > MaxReceived) _received.RemoveRange(MaxReceived, _received.Count - MaxReceived);
        }
        Received?.Invoke(item);
    }

    public List<ReceivedItem> ReceivedList()
    {
        lock (_lock) return _received.ToList();
    }

    public ReceivedItem? FindReceived(string id)
    {
        lock (_lock) return _received.FirstOrDefault(r => r.Id == id);
    }

    public void ClearReceived()
    {
        lock (_lock) _received.Clear();
    }

    public List<object> UploadsPayload()
    {
        lock (_lock)
        {
            return _uploads.Values.Select(u => (object)new
            {
                id = u.Id,
                name = u.Name,
                size = u.Size,
                received = u.Received,
                device = u.Device
            }).ToList();
        }
    }

    /// <summary>One line: http(s) URL only, no spaces.</summary>
    public static bool IsWebLink(string text) =>
        text.Length <= 2048 && !text.Any(char.IsWhiteSpace)
        && Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // ---------- PC to phone ----------

    /// <summary>Adds files (existing, not folders). Returns how many were added and what was skipped.</summary>
    public (int Added, string? Error) AddFiles(IEnumerable<string> paths)
    {
        int added = 0;
        string? error = null;
        foreach (string path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    error = Directory.Exists(path) ? "Folders can't be sent; send the files inside." : "A file was not found.";
                    continue;
                }
                lock (_lock)
                {
                    if (_outbox.Count >= MaxOutbox)
                    {
                        error = $"Up to {MaxOutbox} items can wait for the phone.";
                        break;
                    }
                    _outbox.RemoveAll(o => o.Kind == "file" && string.Equals(o.Path, info.FullName, StringComparison.OrdinalIgnoreCase));
                    _outbox.Insert(0, new OutboxItem { Id = NewId(), Kind = "file", Name = info.Name, Path = info.FullName, Size = info.Length });
                }
                added++;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
        if (added > 0) OutboxChanged?.Invoke();
        return (added, error);
    }

    public string? AddText(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return "Type something to send.";
        if (text.Length > MaxTextLength) return $"Texts can be up to {MaxTextLength:N0} characters.";
        lock (_lock)
        {
            if (_outbox.Count >= MaxOutbox) return $"Up to {MaxOutbox} items can wait for the phone.";
            _outbox.Insert(0, new OutboxItem { Id = NewId(), Kind = IsWebLink(text) ? "link" : "text", Text = text, Size = text.Length });
        }
        OutboxChanged?.Invoke();
        return null;
    }

    public void Remove(string id)
    {
        bool removed;
        lock (_lock) removed = _outbox.RemoveAll(o => o.Id == id) > 0;
        if (removed) OutboxChanged?.Invoke();
    }

    public void ClearOutbox()
    {
        lock (_lock) _outbox.Clear();
        OutboxChanged?.Invoke();
    }

    public (string Path, string Name)? OutboxFile(string id)
    {
        lock (_lock)
        {
            var item = _outbox.FirstOrDefault(o => o.Id == id && o.Kind == "file" && o.Expires > DateTime.UtcNow);
            return item == null ? null : (item.Path, item.Name);
        }
    }

    public void MarkDownloaded(string id)
    {
        lock (_lock)
        {
            var item = _outbox.FirstOrDefault(o => o.Id == id);
            if (item != null) item.Downloads++;
        }
        OutboxChanged?.Invoke();
    }

    /// <summary>The list for the phone (no file paths) or the dashboard (<paramref name="withPaths"/>).</summary>
    public List<object> OutboxPayload(string token, bool withPaths)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            return _outbox.Where(o => o.Expires > now).Select(o => (object)new
            {
                id = o.Id,
                kind = o.Kind,
                name = o.Name,
                size = o.Size,
                text = o.Kind == "file" ? "" : o.Text,
                url = o.Kind == "file" ? $"/dl/{o.Id}?t={Uri.EscapeDataString(token)}" : "",
                path = withPaths ? o.Path : "",
                created = o.Created.ToString("o"),
                expires = o.Expires.ToString("o"),
                downloads = o.Downloads
            }).ToList();
        }
    }

    // ---------- Housekeeping ----------

    private void Sweep()
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        List<Upload> idle;
        bool expired;
        lock (_lock)
        {
            idle = _uploads.Values.Where(u => now - u.LastActivity > UploadIdle).ToList();
            foreach (var key in _completed.Where(c => now - c.Value.Time > UploadIdle).Select(c => c.Key).ToList()) _completed.Remove(key);
            expired = _outbox.RemoveAll(o => o.Expires <= now) > 0;
        }
        foreach (var upload in idle) Abort(upload);
        if (expired) OutboxChanged?.Invoke();
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString(bytes % (1L << 30) == 0 ? "0" : "0.0") + " GB";
        if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0") + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0") + " KB";
        return bytes + " bytes";
    }

    public void Dispose()
    {
        _disposed = true;
        _sweep.Dispose();
        List<Upload> open;
        lock (_lock)
        {
            open = _uploads.Values.ToList();
            _uploads.Clear();
        }
        foreach (var upload in open)
        {
            upload.Closed = true;
            try { File.Delete(upload.PartPath); } catch { }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.LPWStr)]
    private static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken);
}
