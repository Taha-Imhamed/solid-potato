using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfClipboard = System.Windows.Clipboard;
using WpfDataObject = System.Windows.DataObject;
using WpfDataFormats = System.Windows.DataFormats;
using WpfIDataObject = System.Windows.IDataObject;

namespace MultiKeyDashboard.Modules.Clipboard;

/// <summary>
/// Clipboard history: text, links, images and file lists, recorded with AddClipboardFormatListener, kept encrypted
/// with DPAPI, searchable in the dashboard, with pinned entries, named snippets (bindable to macro keys) and a quick
/// popup on a global hotkey. Content marked sensitive by password managers, apps on the ignore list and copies made
/// while history is paused are never recorded. <see cref="ClipboardHub"/> exposes the history to other modules.
///
/// Cost: the listener is event driven (no polling). Images are encoded on a background thread. The list is pushed to
/// the page only while the view is visible.
/// </summary>
public sealed class ClipboardModule : IAppModule
{
    private const int MaxTextChars = 2_000_000;
    private const int PreviewChars = 3000;
    private const int ThumbSize = 240;
    private const int MaxImageSide = 4096;

    private ModuleContext _ctx = null!;
    private ClipboardSettings _settings = new();
    private ClipboardStore _store = null!;
    private ClipboardListener? _listener;
    private ClipHotkey? _hotkey;
    private string? _hotkeyError;
    private DispatcherTimer? _debounce;
    private DispatcherTimer? _pushTimer;
    private ClipPopup? _popup;
    private uint _ownSeq;
    private bool _viewVisible;
    private bool _light = WindowsPrefersLight();
    private volatile bool _disposed;
    private readonly int _selfPid = Environment.ProcessId;

    public string Id => "clipboard";

    public void Start(ModuleContext context)
    {
        _ctx = context;
        _settings = Sanitize(context.GetSettings<ClipboardSettings>());
        _store = new ClipboardStore(context.DataDirectory);

        _listener = new ClipboardListener();
        _listener.Changed += OnClipboardChanged;
        _listener.Start();
        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Capture(); };
        _pushTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
        _pushTimer.Tick += (_, _) => { _pushTimer.Stop(); PostItems(); };

        _hotkey = new ClipHotkey();
        _hotkey.Pressed += () => ShowPopup(fromHotkey: true);
        ApplyHotkey();

        RegisterActions();
        ClipboardHub.Attach(this);

        Task.Run(() =>
        {
            try
            {
                _store.Load();
                _store.Trim(_settings.MaxEntries);
            }
            catch (Exception ex) { Debug.WriteLine("Clipboard load: " + ex.Message); }
            SchedulePush();
            PostState();
        });
    }

    private static ClipboardSettings Sanitize(ClipboardSettings s)
    {
        s.MaxEntries = Math.Clamp(s.MaxEntries, 10, 5000);
        s.MaxImageMB = Math.Clamp(s.MaxImageMB, 1, 64);
        s.IgnoreApps = (s.IgnoreApps ?? new())
            .Select(a => (a ?? "").Trim())
            .Select(a => a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a)
            .Where(a => a.Length is > 0 and <= 80)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(100)
            .ToList();
        if (string.IsNullOrWhiteSpace(s.Hotkey)) s.Hotkey = "Ctrl+Shift+V";
        return s;
    }

    private void RegisterActions()
    {
        _ctx.RegisterAction("clipboard.paste", target =>
        {
            if (string.IsNullOrWhiteSpace(target)) return "Choose a snippet.";
            if (_store.GetSnippet(target) == null && _store.Get(target) == null) return "That snippet no longer exists.";
            _ctx.OnUi(() => _ = PasteById(target));
            return null;
        });
        _ctx.RegisterAction("clipboard.popup", t =>
        {
            _ctx.OnUi(() => ShowPopup(fromHotkey: false));
            return null;
        });
        _ctx.RegisterAction("clipboard.plain", t =>
        {
            _ctx.OnUi(() => _ = PastePlain());
            return null;
        });
        _ctx.RegisterAction("clipboard.pause", target =>
        {
            _ctx.OnUi(() =>
            {
                _settings.Paused = target switch { "on" => true, "off" => false, _ => !_settings.Paused };
                _ctx.SaveSettings(_settings);
                PostState();
                _ctx.Notify("Clipboard history", _settings.Paused ? "History paused." : "History resumed.");
            });
            return null;
        });
    }

    // ================= Page messages =================

    public void Handle(string type, JsonElement payload)
    {
        switch (type)
        {
            case "get":
                PostState();
                PostItems();
                break;
            case "watch":
                _viewVisible = ModuleContext.GetBool(payload, "on");
                if (_viewVisible) PostItems();
                break;
            case "copy":
                CopyEntry(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "plain"));
                break;
            case "pin":
                _store.SetPinned(ModuleContext.GetString(payload, "id"), ModuleContext.GetBool(payload, "on"), _settings.MaxEntries);
                SchedulePush();
                break;
            case "delete":
                _store.Delete(ModuleContext.GetString(payload, "id"));
                SchedulePush();
                break;
            case "clear":
            {
                int n = _store.ClearUnpinned();
                _ctx.Toast(n == 0 ? "Nothing to clear." : $"Cleared {n} entr{(n == 1 ? "y" : "ies")}. Pinned entries were kept.", "success");
                SchedulePush();
                break;
            }
            case "pause":
                _settings.Paused = ModuleContext.GetBool(payload, "on");
                _ctx.SaveSettings(_settings);
                PostState();
                break;
            case "saveSettings":
                SaveSettings(payload);
                break;
            case "snippetSave":
            {
                string name = ModuleContext.GetString(payload, "name").Trim();
                string text = ModuleContext.GetString(payload, "text");
                if (name.Length == 0 || text.Length == 0)
                {
                    _ctx.Toast("A snippet needs a name and some text.", "error");
                    break;
                }
                if (name.Length > 80) name = name[..80];
                if (text.Length > 100_000) { _ctx.Toast("Snippets are limited to 100,000 characters.", "error"); break; }
                _store.SaveSnippet(ModuleContext.GetString(payload, "id"), name, text);
                SchedulePush();
                break;
            }
            case "snippetDelete":
                _store.DeleteSnippet(ModuleContext.GetString(payload, "id"));
                SchedulePush();
                break;
            case "snippetFromEntry":
            {
                var e = _store.Get(ModuleContext.GetString(payload, "id"));
                if (e?.Text == null) { _ctx.Toast("Only text can be saved as a snippet.", "error"); break; }
                string name = OneLineName(e.Text);
                _store.SaveSnippet(null, name, e.Text.Length > 100_000 ? e.Text[..100_000] : e.Text);
                _ctx.Toast($"Saved \"{name}\" as a snippet.", "success");
                SchedulePush();
                break;
            }
            case "snippetCopy":
            {
                var s = _store.GetSnippet(ModuleContext.GetString(payload, "id"));
                if (s != null && SetClipboardText(s.Text)) _ctx.Toast($"Copied \"{s.Name}\".", "success");
                break;
            }
            case "theme":
                _light = ModuleContext.GetString(payload, "theme") != "dark";
                break;
            case "openPopup":
                ShowPopup(fromHotkey: false);
                break;
            case "hubSelfTest":
                // Test copies only (MKD_DATA_DIR): exercises the public ClipboardHub API end to end.
                if (ModuleHost.IsTestInstance) _ = HubSelfTest(ModuleContext.GetString(payload, "text"));
                break;
        }
    }

    public void OnPageReady()
    {
        PostState();
        PostItems();
    }

    private void SaveSettings(JsonElement payload)
    {
        var incoming = ModuleContext.Read<ClipboardSettings>(payload);
        if (incoming == null) return;
        incoming.Paused = _settings.Paused;
        _settings = Sanitize(incoming);
        _ctx.SaveSettings(_settings);
        ApplyHotkey();
        _store.Trim(_settings.MaxEntries);
        PostState();
        SchedulePush();
        if (_hotkeyError != null) _ctx.Toast(_hotkeyError, "error");
    }

    private void ApplyHotkey()
    {
        if (_hotkey == null) return;
        _hotkeyError = null;
        if (!_settings.HotkeyEnabled)
        {
            _hotkey.Unregister();
            return;
        }
        _hotkeyError = _hotkey.Register(_settings.Hotkey);
        if (_hotkey.Current != null) _settings.Hotkey = _hotkey.Current;
    }

    private void PostState()
    {
        _ctx.Post("clipboard.state", new
        {
            settings = _settings,
            hotkey = new { current = _hotkey?.Current, error = _hotkeyError },
            loaded = _store.Loaded
        });
    }

    private void SchedulePush()
    {
        if (_disposed) return;
        _ctx.OnUi(() =>
        {
            if (!_viewVisible || _pushTimer == null) return;
            _pushTimer.Stop();
            _pushTimer.Start();
        });
    }

    private void PostItems()
    {
        var entries = _store.Entries();
        _ctx.Post("clipboard.items", new
        {
            items = entries.Select(e => new
            {
                e.Id,
                e.Kind,
                text = e.Text == null ? null : e.Text.Length > PreviewChars ? e.Text[..PreviewChars] : e.Text,
                length = e.Text?.Length ?? 0,
                files = e.Files?.Take(20),
                fileCount = e.Files?.Count ?? 0,
                thumb = e.Thumb == null ? null : "data:image/png;base64," + e.Thumb,
                e.Width,
                e.Height,
                e.Bytes,
                time = DateTime.SpecifyKind(e.Time, DateTimeKind.Utc),
                e.SourceApp,
                icon = e.IconUrl,
                e.Pinned
            }),
            snippets = _store.Snippets().Select(s => new { s.Id, s.Name, s.Text }),
            max = _settings.MaxEntries
        });
    }

    // ================= Recording =================

    private void OnClipboardChanged()
    {
        if (_disposed || _debounce == null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void Capture()
    {
        if (_disposed || _settings.Paused || _listener == null) return;
        uint seq = ClipNative.GetClipboardSequenceNumber();
        if (seq == _ownSeq) return; // Our own copy (already recorded or deliberately skipped).
        if (ClipNative.IsMarkedSensitive(_listener.Handle)) return;

        uint pid = ClipNative.ClipboardOwnerProcessId();
        string? path = ClipNative.ProcessPath(pid);
        string? app = ClipNative.ExeName(path);
        if (app != null && _settings.IgnoreApps.Any(a => a.Equals(app, StringComparison.OrdinalIgnoreCase))) return;
        if (pid == _selfPid) { app = "MultiKey Dashboard"; }

        WpfIDataObject? data = GetDataObject();
        if (data == null) return;

        try
        {
            if (_settings.CaptureFiles && data.GetDataPresent(WpfDataFormats.FileDrop) && data.GetData(WpfDataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                var list = files.Take(500).ToList();
                RecordEntry(new ClipEntry
                {
                    Kind = "files",
                    Files = list,
                    Hash = Hash("f:" + string.Join("\n", list)),
                }, null, path, app);
                return;
            }

            if (data.GetDataPresent(WpfDataFormats.UnicodeText, true) && data.GetData(WpfDataFormats.UnicodeText, true) is string text
                && !string.IsNullOrWhiteSpace(text))
            {
                if (text.Length > MaxTextChars) return;
                RecordEntry(TextEntry(text), null, path, app);
                return;
            }

            if (_settings.CaptureImages)
            {
                BitmapSource? image = ReadImage(data);
                if (image != null)
                {
                    int maxBytes = _settings.MaxImageMB * 1024 * 1024;
                    Task.Run(() =>
                    {
                        try
                        {
                            var encoded = EncodeImage(image, maxBytes);
                            if (encoded == null) return;
                            RecordEntry(new ClipEntry
                            {
                                Kind = "image",
                                Thumb = Convert.ToBase64String(encoded.Value.Thumb),
                                Width = image.PixelWidth,
                                Height = image.PixelHeight,
                                Bytes = encoded.Value.Full.Length,
                                Hash = Hash(encoded.Value.Full)
                            }, encoded.Value.Full, path, app);
                        }
                        catch (Exception ex) { Debug.WriteLine("Clipboard image: " + ex.Message); }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            // Apps can put broken data on the clipboard; never let that escape.
            Debug.WriteLine("Clipboard capture: " + ex.Message);
        }
    }

    private static ClipEntry TextEntry(string text)
    {
        string trimmed = text.Trim();
        bool link = trimmed.Length < 4096 && !trimmed.Any(char.IsWhiteSpace)
                    && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        return new ClipEntry
        {
            Kind = link ? "link" : "text",
            Text = text,
            Hash = Hash("t:" + text)
        };
    }

    /// <summary>Stores an entry (any thread), then notifies the hub and the page.</summary>
    private ClipEntry RecordEntry(ClipEntry candidate, byte[]? fullPng, string? sourcePath, string? app)
    {
        candidate.Id = "c" + Guid.NewGuid().ToString("N")[..16];
        candidate.Time = DateTime.UtcNow;
        candidate.SourceApp = app;
        candidate.SourcePath = sourcePath;
        var stored = _store.Record(candidate, fullPng, _settings.MaxEntries);
        ClipboardHub.RaiseAdded(stored.ToItem());
        SchedulePush();

        if (sourcePath != null && stored.IconUrl == null)
        {
            string id = stored.Id;
            Task.Run(() =>
            {
                try
                {
                    string? url = _ctx.Icons.GetAutoIconUrl("launch", sourcePath, false);
                    if (url != null)
                    {
                        _store.SetIcon(id, url);
                        SchedulePush();
                    }
                }
                catch { }
            });
        }
        return stored;
    }

    private static WpfIDataObject? GetDataObject()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { return WpfClipboard.GetDataObject(); }
            catch (COMException) { Thread.Sleep(25); }
            catch (Exception) { return null; }
        }
        return null;
    }

    private static BitmapSource? ReadImage(WpfIDataObject data)
    {
        try
        {
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
            {
                var frame = BitmapDecoder.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                if (frame.CanFreeze) frame.Freeze();
                return frame;
            }
            if (data.GetDataPresent(WpfDataFormats.Bitmap) && data.GetData(WpfDataFormats.Bitmap) is BitmapSource bmp)
            {
                // Copy into a plain frozen bitmap so it can be encoded on a background thread.
                var copy = new WriteableBitmap(bmp);
                copy.Freeze();
                return copy;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Clipboard image read: " + ex.Message);
        }
        return null;
    }

    private static (byte[] Full, byte[] Thumb)? EncodeImage(BitmapSource source, int maxBytes)
    {
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;
        BitmapSource full = ScaleToFit(source, MaxImageSide);
        byte[] png = EncodePng(full);
        while (png.Length > maxBytes && full.PixelWidth > 64)
        {
            full = Scale(full, 0.7);
            png = EncodePng(full);
        }
        if (png.Length > maxBytes) return null;
        byte[] thumb = EncodePng(ScaleToFit(source, ThumbSize));
        return (png, thumb);
    }

    private static BitmapSource ScaleToFit(BitmapSource src, int maxSide)
    {
        int longest = Math.Max(src.PixelWidth, src.PixelHeight);
        return longest <= maxSide ? src : Scale(src, (double)maxSide / longest);
    }

    private static BitmapSource Scale(BitmapSource src, double factor)
    {
        var scaled = new TransformedBitmap(src, new ScaleTransform(factor, factor));
        scaled.Freeze();
        return scaled;
    }

    private static byte[] EncodePng(BitmapSource src)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string Hash(string s) => Hash(Encoding.UTF8.GetBytes(s));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string OneLineName(string text)
    {
        string line = text.Trim().Split('\n')[0].Trim();
        if (line.Length > 40) line = line[..40].TrimEnd() + "...";
        return line.Length == 0 ? "Snippet" : line;
    }

    // ================= Writing the clipboard =================

    /// <summary>Puts data on the clipboard without recording it again. UI thread.</summary>
    private bool SetClipboard(WpfDataObject data)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                WpfClipboard.SetDataObject(data, true);
                _ownSeq = ClipNative.GetClipboardSequenceNumber();
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(40);
            }
            catch (Exception ex)
            {
                _ctx.Toast("Could not set the clipboard: " + ex.Message, "error");
                return false;
            }
        }
        _ctx.Toast("The clipboard is busy (another app has it open). Try again.", "error");
        return false;
    }

    private bool SetClipboardText(string text)
    {
        var data = new WpfDataObject();
        data.SetData(WpfDataFormats.UnicodeText, text);
        return SetClipboard(data);
    }

    /// <summary>The clipboard content of an entry. Plain: text only (file entries give their paths).</summary>
    private WpfDataObject? DataFor(ClipEntry e, bool plain)
    {
        var data = new WpfDataObject();
        switch (e.Kind)
        {
            case "text":
            case "link":
                if (e.Text == null) return null;
                data.SetData(WpfDataFormats.UnicodeText, e.Text);
                return data;
            case "files":
                if (e.Files == null || e.Files.Count == 0) return null;
                if (plain)
                {
                    data.SetData(WpfDataFormats.UnicodeText, string.Join(Environment.NewLine, e.Files));
                    return data;
                }
                var list = new StringCollection();
                list.AddRange(e.Files.ToArray());
                data.SetFileDropList(list);
                return data;
            case "image":
            {
                if (plain) return null;
                byte[]? png = _store.ReadImage(e.Id);
                if (png == null) return null;
                var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                data.SetImage(frame);
                data.SetData("PNG", new MemoryStream(png));
                return data;
            }
        }
        return null;
    }

    private void CopyEntry(string id, bool plain)
    {
        var e = _store.Get(id);
        if (e == null) return;
        var data = DataFor(e, plain);
        if (data == null)
        {
            _ctx.Toast(e.Kind == "image" ? (plain ? "Images have no plain text." : "The image file is missing.") : "Nothing to copy.", "error");
            return;
        }
        if (!SetClipboard(data)) return;
        _store.Record(e, null, _settings.MaxEntries); // Moves it to the top.
        ClipboardHub.RaiseAdded(e.ToItem());
        _ctx.Toast(plain ? "Copied as plain text." : "Copied to the clipboard.", "success");
        SchedulePush();
    }

    /// <summary>ClipboardHub.SetText: any thread.</summary>
    internal void SetTextFromHub(string text, string source)
    {
        if (_disposed || string.IsNullOrEmpty(text)) return;
        if (text.Length > MaxTextChars) text = text[..MaxTextChars];
        _ctx.OnUi(() =>
        {
            if (_disposed || !SetClipboardText(text)) return;
            if (_settings.Paused) return;
            RecordEntry(TextEntry(text), null, null, string.IsNullOrWhiteSpace(source) ? null : source);
        });
    }

    private async Task HubSelfTest(string text)
    {
        var added = new List<ClipboardItem>();
        int addedThread = -1;
        void OnAdded(ClipboardItem item) { lock (added) { added.Add(item); addedThread = Environment.CurrentManagedThreadId; } }
        ClipboardHub.Added += OnAdded;
        try
        {
            bool available = ClipboardHub.IsAvailable;
            // Call from a background thread, as the phone remote would.
            await Task.Run(() => ClipboardHub.SetText(text, "phone"));
            await Task.Delay(1200);
            string? onClipboard = null;
            try { onClipboard = WpfClipboard.GetText(); } catch { }
            var recent = await Task.Run(() => ClipboardHub.Recent(3));
            ClipboardItem? first;
            lock (added) first = added.FirstOrDefault();
            _ctx.Post("clipboard.hubSelfTest", new
            {
                available,
                clipboardMatches = onClipboard == text,
                addedCount = added.Count,
                addedSource = first?.SourceApp,
                addedKind = first?.Kind,
                recentCount = recent.Count,
                recentTop = recent.Count > 0 ? new { recent[0].Kind, recent[0].Text, recent[0].SourceApp, recent[0].Time } : null,
                recentNonTextHaveNullText = recent.Where(r => r.Kind is "image" or "files").All(r => r.Text == null)
            });
        }
        finally
        {
            ClipboardHub.Added -= OnAdded;
        }
    }

    internal IReadOnlyList<ClipboardItem> Recent(int max)
    {
        if (max <= 0) return Array.Empty<ClipboardItem>();
        return _store.Entries().Take(max).Select(e => e.ToItem()).ToList();
    }

    // ================= Pasting =================

    private static readonly string[] SnapshotFormats =
    {
        WpfDataFormats.UnicodeText, WpfDataFormats.Text, WpfDataFormats.Rtf, WpfDataFormats.Html, WpfDataFormats.CommaSeparatedValue,
        WpfDataFormats.FileDrop, "FileNameW", "Preferred DropEffect", "PNG"
    };

    /// <summary>A copy of the common formats on the clipboard, to put back after pasting. Null if empty or sensitive.</summary>
    private WpfDataObject? TakeSnapshot()
    {
        if (_listener == null || ClipNative.IsMarkedSensitive(_listener.Handle)) return null;
        var source = GetDataObject();
        if (source == null) return null;
        var copy = new WpfDataObject();
        long total = 0;
        bool any = false;
        try
        {
            string[] present = source.GetFormats(false);
            foreach (string format in SnapshotFormats)
            {
                if (!present.Contains(format)) continue;
                object? value = source.GetData(format, false);
                switch (value)
                {
                    case string s:
                        total += s.Length * 2L;
                        copy.SetData(format, s);
                        any = true;
                        break;
                    case string[] arr:
                        copy.SetData(format, arr);
                        any = true;
                        break;
                    case MemoryStream ms:
                        total += ms.Length;
                        copy.SetData(format, new MemoryStream(ms.ToArray()));
                        any = true;
                        break;
                }
                if (total > 64L * 1024 * 1024) return null;
            }
            if (present.Contains(WpfDataFormats.Bitmap) && !present.Contains("PNG") && source.GetData(WpfDataFormats.Bitmap) is BitmapSource bmp)
            {
                copy.SetImage(new WriteableBitmap(bmp));
                any = true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Clipboard snapshot: " + ex.Message);
        }
        return any ? copy : null;
    }

    /// <summary>Sets the clipboard, pastes into <paramref name="target"/> (or the focused window) and optionally restores the previous content. UI thread.</summary>
    private async Task PasteAsync(WpfDataObject data, IntPtr target)
    {
        WpfDataObject? previous = _settings.RestoreAfterPaste ? TakeSnapshot() : null;
        if (!SetClipboard(data)) return;
        uint pastedSeq = _ownSeq;
        if (target != IntPtr.Zero) ClipNative.ForceForeground(target);
        await ClipNative.WaitForModifiersReleased(800);
        await Task.Delay(60);
        ClipNative.SendCtrlV();
        if (previous == null) return;
        await Task.Delay(500);
        if (_disposed || ClipNative.GetClipboardSequenceNumber() != pastedSeq) return; // Someone copied something else meanwhile.
        SetClipboard(previous);
    }

    private async Task PasteById(string id)
    {
        try
        {
            WpfDataObject? data = null;
            var snippet = _store.GetSnippet(id);
            if (snippet != null)
            {
                data = new WpfDataObject();
                data.SetData(WpfDataFormats.UnicodeText, snippet.Text);
            }
            else if (_store.Get(id) is { } entry)
            {
                data = DataFor(entry, false);
            }
            if (data == null) return;
            await PasteAsync(data, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Clipboard paste: " + ex.Message);
        }
    }

    /// <summary>"Paste as plain text": strips the clipboard to its text, pastes, then puts the original back.</summary>
    private async Task PastePlain()
    {
        try
        {
            var source = GetDataObject();
            if (source?.GetData(WpfDataFormats.UnicodeText, true) is not string text || text.Length == 0)
            {
                if (source?.GetData(WpfDataFormats.FileDrop) is string[] { Length: > 0 } files) text = string.Join(Environment.NewLine, files);
                else return;
            }
            var data = new WpfDataObject();
            data.SetData(WpfDataFormats.UnicodeText, text);
            await PasteAsync(data, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Clipboard plain paste: " + ex.Message);
        }
    }

    // ================= Quick popup =================

    private void ShowPopup(bool fromHotkey)
    {
        if (_disposed) return;
        if (_popup != null)
        {
            _popup.Activate();
            return;
        }
        IntPtr previous = ClipNative.GetForegroundWindow();
        var entries = _store.Entries();
        var ordered = entries.Where(e => e.Pinned).Concat(entries.Where(e => !e.Pinned)).ToList();
        var popup = new ClipPopup(ordered, entry =>
        {
            var data = DataFor(entry, false);
            if (data == null) return;
            _ = PasteAsync(data, previous);
        }, _light);
        popup.Left = -32000;
        popup.Top = -32000;
        popup.Closed += (_, _) => { if (ReferenceEquals(_popup, popup)) _popup = null; };
        _popup = popup;
        popup.Show();
        popup.Activate();
        if (!fromHotkey) ClipNative.ForceForeground(new WindowInteropHelper(popup).Handle);
    }

    private static bool WindowsPrefersLight()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch { return true; }
    }

    public void Dispose()
    {
        _disposed = true;
        ClipboardHub.Detach(this);
        try { _popup?.Close(); } catch { }
        _debounce?.Stop();
        _pushTimer?.Stop();
        _listener?.Dispose();
        _hotkey?.Dispose();
        _store?.Dispose();
    }
}
