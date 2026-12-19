using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiKeyDashboard.Modules.Clipboard;

internal sealed class ClipboardSettings
{
    /// <summary>History size; pinned entries don't count towards it.</summary>
    public int MaxEntries { get; set; } = 200;
    public bool Paused { get; set; }
    public bool CaptureImages { get; set; } = true;
    public bool CaptureFiles { get; set; } = true;
    /// <summary>Largest stored full image (PNG), in MB. Bigger images are scaled down until they fit.</summary>
    public int MaxImageMB { get; set; } = 8;
    /// <summary>Process names (without .exe) whose copies are never recorded.</summary>
    public List<string> IgnoreApps { get; set; } = new()
    {
        "KeePass", "KeePassXC", "1Password", "Bitwarden", "Dashlane", "LastPass", "Enpass", "NordPass", "RoboForm", "Keeper"
    };
    public bool HotkeyEnabled { get; set; } = true;
    public string Hotkey { get; set; } = "Ctrl+Shift+V";
    /// <summary>Put the previous clipboard back about 500 ms after pasting a snippet or popup entry.</summary>
    public bool RestoreAfterPaste { get; set; } = true;
}

internal sealed class ClipEntry
{
    public string Id { get; set; } = "";
    /// <summary>text, link, image or files.</summary>
    public string Kind { get; set; } = "text";
    public string? Text { get; set; }
    public List<string>? Files { get; set; }
    /// <summary>PNG thumbnail (base64) for images.</summary>
    public string? Thumb { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public DateTime Time { get; set; }
    public string? SourceApp { get; set; }
    public string? SourcePath { get; set; }
    public string? IconUrl { get; set; }
    public bool Pinned { get; set; }
    /// <summary>SHA-256 of the content, to move repeated copies to the top instead of duplicating them.</summary>
    public string Hash { get; set; } = "";

    public ClipboardItem ToItem() =>
        new(Id, Kind, Kind is "text" or "link" ? Text : null, DateTime.SpecifyKind(Time, DateTimeKind.Utc), SourceApp);
}

internal sealed class ClipSnippet
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Created { get; set; }
}

internal sealed class ClipData
{
    public int Version { get; set; } = 1;
    public List<ClipEntry> Entries { get; set; } = new();
    public List<ClipSnippet> Snippets { get; set; } = new();
}

/// <summary>
/// The history and snippets, persisted with DPAPI (CurrentUser) in DataDirectory\clipboard:
/// history.dat holds the entries (text, file lists, thumbnails) and images\&lt;id&gt;.dat each full image.
/// Thread-safe; saving is debounced and runs on a background thread.
/// </summary>
internal sealed class ClipboardStore : IDisposable
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MultiKeyDashboard.Clipboard.v1");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _lock = new();
    private readonly string _historyPath;
    private readonly string _imageDir;
    private readonly System.Threading.Timer _saveTimer;
    private ClipData _data = new();
    private bool _dirty;
    private bool _disposed;

    public ClipboardStore(string dataDirectory)
    {
        string dir = Path.Combine(dataDirectory, "clipboard");
        _historyPath = Path.Combine(dir, "history.dat");
        _imageDir = Path.Combine(dir, "images");
        _saveTimer = new System.Threading.Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool Loaded { get; private set; }

    public void Load()
    {
        ClipData data = new();
        try
        {
            if (File.Exists(_historyPath))
            {
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(_historyPath), Entropy, DataProtectionScope.CurrentUser);
                data = JsonSerializer.Deserialize<ClipData>(plain, Json) ?? new ClipData();
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex)
        {
            // Unreadable (another Windows user, corrupt): keep the file aside, start empty.
            System.Diagnostics.Debug.WriteLine("Clipboard history load: " + ex.Message);
            try { File.Move(_historyPath, _historyPath + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
        }
        data.Entries ??= new();
        data.Snippets ??= new();
        data.Entries.RemoveAll(e => string.IsNullOrEmpty(e.Id));
        lock (_lock)
        {
            // Entries recorded before loading finished go first.
            var early = _data.Entries;
            _data = data;
            foreach (var e in early.AsEnumerable().Reverse())
            {
                _data.Entries.RemoveAll(x => x.Hash == e.Hash && !x.Pinned);
                _data.Entries.Insert(0, e);
            }
            Loaded = true;
        }
    }

    public List<ClipEntry> Entries()
    {
        lock (_lock) return _data.Entries.ToList();
    }

    public List<ClipSnippet> Snippets()
    {
        lock (_lock) return _data.Snippets.ToList();
    }

    public ClipEntry? Get(string id)
    {
        lock (_lock) return _data.Entries.FirstOrDefault(e => e.Id == id);
    }

    public ClipSnippet? GetSnippet(string id)
    {
        lock (_lock) return _data.Snippets.FirstOrDefault(s => s.Id == id);
    }

    /// <summary>
    /// Adds an entry, or moves an existing one with the same content to the top (keeping its id and pin).
    /// Returns the stored entry. Old unpinned entries beyond <paramref name="max"/> are dropped.
    /// </summary>
    public ClipEntry Record(ClipEntry candidate, byte[]? fullPng, int max)
    {
        ClipEntry stored;
        List<ClipEntry> dropped;
        lock (_lock)
        {
            var existing = _data.Entries.FirstOrDefault(e => e.Hash == candidate.Hash && e.Kind == candidate.Kind);
            if (existing != null)
            {
                _data.Entries.Remove(existing);
                existing.Time = candidate.Time;
                existing.SourceApp = candidate.SourceApp;
                existing.SourcePath = candidate.SourcePath;
                existing.IconUrl = candidate.IconUrl ?? existing.IconUrl;
                _data.Entries.Insert(0, existing);
                stored = existing;
                fullPng = null; // Same image is already stored.
            }
            else
            {
                _data.Entries.Insert(0, candidate);
                stored = candidate;
            }
            dropped = TrimLocked(max);
        }

        if (fullPng != null) WriteImage(stored.Id, fullPng);
        foreach (var e in dropped) DeleteImage(e);
        ScheduleSave();
        return stored;
    }

    public void SetIcon(string id, string? url)
    {
        lock (_lock)
        {
            var e = _data.Entries.FirstOrDefault(x => x.Id == id);
            if (e != null) e.IconUrl = url;
        }
        ScheduleSave();
    }

    public bool SetPinned(string id, bool pinned, int max)
    {
        List<ClipEntry> dropped;
        lock (_lock)
        {
            var e = _data.Entries.FirstOrDefault(x => x.Id == id);
            if (e == null) return false;
            e.Pinned = pinned;
            dropped = TrimLocked(max);
        }
        foreach (var e in dropped) DeleteImage(e);
        ScheduleSave();
        return true;
    }

    public bool Delete(string id)
    {
        ClipEntry? e;
        lock (_lock)
        {
            e = _data.Entries.FirstOrDefault(x => x.Id == id);
            if (e == null) return false;
            _data.Entries.Remove(e);
        }
        DeleteImage(e);
        ScheduleSave();
        return true;
    }

    /// <summary>Removes every unpinned entry. Returns how many were removed.</summary>
    public int ClearUnpinned()
    {
        List<ClipEntry> removed;
        lock (_lock)
        {
            removed = _data.Entries.Where(e => !e.Pinned).ToList();
            _data.Entries.RemoveAll(e => !e.Pinned);
        }
        foreach (var e in removed) DeleteImage(e);
        ScheduleSave();
        return removed.Count;
    }

    public void Trim(int max)
    {
        List<ClipEntry> dropped;
        lock (_lock) dropped = TrimLocked(max);
        foreach (var e in dropped) DeleteImage(e);
        if (dropped.Count > 0) ScheduleSave();
    }

    private List<ClipEntry> TrimLocked(int max)
    {
        var dropped = new List<ClipEntry>();
        int unpinned = 0;
        for (int i = 0; i < _data.Entries.Count; i++)
        {
            if (_data.Entries[i].Pinned) continue;
            if (++unpinned > max)
            {
                dropped.Add(_data.Entries[i]);
                _data.Entries.RemoveAt(i);
                i--;
            }
        }
        return dropped;
    }

    public ClipSnippet SaveSnippet(string? id, string name, string text)
    {
        lock (_lock)
        {
            var s = string.IsNullOrEmpty(id) ? null : _data.Snippets.FirstOrDefault(x => x.Id == id);
            if (s == null)
            {
                s = new ClipSnippet { Id = "s" + Guid.NewGuid().ToString("N")[..12], Created = DateTime.UtcNow };
                _data.Snippets.Add(s);
            }
            s.Name = name;
            s.Text = text;
            ScheduleSave();
            return s;
        }
    }

    public bool DeleteSnippet(string id)
    {
        bool removed;
        lock (_lock) removed = _data.Snippets.RemoveAll(s => s.Id == id) > 0;
        if (removed) ScheduleSave();
        return removed;
    }

    // ---------- Images ----------

    private string ImagePath(string id) => Path.Combine(_imageDir, id + ".dat");

    private void WriteImage(string id, byte[] png)
    {
        try
        {
            Directory.CreateDirectory(_imageDir);
            byte[] sealedBytes = ProtectedData.Protect(png, Entropy, DataProtectionScope.CurrentUser);
            WriteAtomic(ImagePath(id), sealedBytes);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Clipboard image save: " + ex.Message);
        }
    }

    public byte[]? ReadImage(string id)
    {
        try
        {
            string path = ImagePath(id);
            if (!File.Exists(path)) return null;
            return ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
        }
        catch
        {
            return null;
        }
    }

    private void DeleteImage(ClipEntry e)
    {
        if (e.Kind != "image") return;
        try { File.Delete(ImagePath(e.Id)); } catch { }
    }

    // ---------- Saving ----------

    private void ScheduleSave()
    {
        lock (_lock)
        {
            _dirty = true;
            if (!_disposed) _saveTimer.Change(800, Timeout.Infinite);
        }
    }

    public void SaveNow()
    {
        byte[] plain;
        lock (_lock)
        {
            if (!_dirty || !Loaded) return;
            _dirty = false;
            plain = JsonSerializer.SerializeToUtf8Bytes(_data, Json);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_historyPath)!);
            byte[] sealedBytes = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            WriteAtomic(_historyPath, sealedBytes);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("Clipboard history save: " + ex.Message);
            lock (_lock) _dirty = true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes);
            fs.Flush(true);
        }
        File.Move(tmp, path, true);
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        _saveTimer.Dispose();
        SaveNow();
    }
}
