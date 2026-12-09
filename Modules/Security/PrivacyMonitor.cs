using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Security;

internal sealed class CapabilityUse
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public string? Path { get; init; }
    public bool Packaged { get; init; }
    public string? IconUrl { get; set; }
    public bool InUse { get; init; }
    public DateTime? LastStart { get; init; }
    public DateTime? LastStop { get; init; }
}

/// <summary>
/// Which apps use the camera and microphone, from Windows' capability consent store
/// (HKCU\...\CapabilityAccessManager\ConsentStore\{webcam,microphone}, packaged apps directly under it and
/// desktop apps under NonPackaged). An app is in use when LastUsedTimeStart > 0 and LastUsedTimeStop == 0.
/// Changes are picked up with RegNotifyChangeKeyValue on a dedicated thread, so nothing is polled.
/// </summary>
internal sealed class PrivacyMonitor : IDisposable
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    public static readonly string[] Capabilities = { "webcam", "microphone" };

    private readonly Func<string, string?> _exeIcon;
    private readonly string _iconDir;
    private readonly ConcurrentDictionary<string, (string Name, string? Icon)> _packageInfo = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Name, string? Icon)> _exeInfo = new(StringComparer.OrdinalIgnoreCase);
    private readonly AutoResetEvent _stop = new(false);
    private Thread? _thread;
    private volatile bool _running;

    /// <summary>Raised on the watcher thread after any change: (capability, apps now in use, apps that just started).</summary>
    public event Action<Dictionary<string, List<CapabilityUse>>, List<(string Capability, CapabilityUse App)>>? Changed;

    public PrivacyMonitor(string iconsDirectory, Func<string, string?> exeIcon)
    {
        _iconDir = System.IO.Path.Combine(iconsDirectory, "security");
        _exeIcon = exeIcon;
    }

    public bool IsWatching => _running;

    /// <summary>Reads every app with usage history for one capability, in-use first, then most recent.</summary>
    public List<CapabilityUse> Read(string capability)
    {
        var list = new List<CapabilityUse>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Root + capability);
            if (key == null) return list;
            foreach (string name in key.GetSubKeyNames())
            {
                if (name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
                using var app = key.OpenSubKey(name);
                var use = ReadUse(app, name, packaged: true);
                if (use != null) list.Add(use);
            }
            using var desktop = key.OpenSubKey("NonPackaged");
            if (desktop != null)
            {
                foreach (string name in desktop.GetSubKeyNames())
                {
                    using var app = desktop.OpenSubKey(name);
                    var use = ReadUse(app, name, packaged: false);
                    if (use != null) list.Add(use);
                }
            }
        }
        catch
        {
            // Consent store unreadable: report nothing.
        }
        return list.OrderByDescending(a => a.InUse).ThenByDescending(a => a.LastStart ?? DateTime.MinValue).ToList();
    }

    public Dictionary<string, List<CapabilityUse>> ReadAll() =>
        Capabilities.ToDictionary(c => c, Read, StringComparer.OrdinalIgnoreCase);

    private CapabilityUse? ReadUse(RegistryKey? key, string keyName, bool packaged)
    {
        if (key == null) return null;
        long start = ToLong(key.GetValue("LastUsedTimeStart"));
        long stop = ToLong(key.GetValue("LastUsedTimeStop"));
        if (start <= 0) return null;

        string? path = packaged ? null : keyName.Replace('#', '\\');
        var (name, icon) = packaged ? PackageInfo(keyName) : ExeInfo(path!);
        return new CapabilityUse
        {
            Id = keyName,
            Name = name,
            Path = path,
            Packaged = packaged,
            IconUrl = icon,
            InUse = stop == 0,
            LastStart = FromFileTime(start),
            LastStop = stop > 0 ? FromFileTime(stop) : null
        };
    }

    private static long ToLong(object? value) => value switch
    {
        long l => l,
        int i => i,
        byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
        _ => 0
    };

    private static DateTime? FromFileTime(long ft)
    {
        try { return DateTime.FromFileTimeUtc(ft); }
        catch { return null; }
    }

    private (string Name, string? Icon) ExeInfo(string path) => _exeInfo.GetOrAdd(path, p =>
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(p);
        try
        {
            if (File.Exists(p))
            {
                string? description = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description)) name = description;
            }
        }
        catch { }
        return (name, _exeIcon(p));
    });

    /// <summary>Display name and logo of a packaged app from its family name ("Microsoft.WindowsCamera_8wekyb3d8bbwe").</summary>
    private (string Name, string? Icon) PackageInfo(string family) => _packageInfo.GetOrAdd(family, f =>
    {
        string name = f.Split('_')[0];
        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        string? icon = null;
        try
        {
            var manager = new Windows.Management.Deployment.PackageManager();
            var package = manager.FindPackagesForUser("", f).FirstOrDefault();
            if (package != null)
            {
                string display = package.DisplayName;
                if (!string.IsNullOrWhiteSpace(display) && !display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = display;
                string? logo = package.Logo?.LocalPath;
                if (logo != null && File.Exists(logo) && System.IO.Path.GetExtension(logo).Equals(".png", StringComparison.OrdinalIgnoreCase))
                {
                    string file = "pkg-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(f.ToLowerInvariant())))[..16].ToLowerInvariant() + ".png";
                    string target = System.IO.Path.Combine(_iconDir, file);
                    if (!File.Exists(target))
                    {
                        Directory.CreateDirectory(_iconDir);
                        File.Copy(logo, target, true);
                    }
                    icon = "https://icons.local/security/" + file;
                }
            }
        }
        catch
        {
            // Package gone or unreadable: keep the short name.
        }
        return (name, icon);
    });

    // ================= Watching =================

    public void Start()
    {
        if (_running) return;
        _running = true;
        _stop.Reset();
        _thread = new Thread(WatchLoop) { IsBackground = true, Name = "Security camera/mic watcher", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _stop.Set();
        _thread?.Join(2000);
        _thread = null;
    }

    private void WatchLoop()
    {
        var keys = new List<RegistryKey>();
        var events = new List<AutoResetEvent>();
        try
        {
            foreach (string cap in Capabilities)
            {
                var key = Registry.CurrentUser.OpenSubKey(Root + cap);
                if (key == null) continue;
                keys.Add(key);
                events.Add(new AutoResetEvent(false));
            }
            if (keys.Count == 0) return;

            var previous = InUseIds(ReadAll());
            var handles = events.Cast<WaitHandle>().Append(_stop).ToArray();
            var armed = new bool[keys.Count];
            while (_running)
            {
                // A notification fires once: re-arm only the keys whose notification was used up.
                for (int i = 0; i < keys.Count; i++)
                {
                    if (armed[i]) continue;
                    armed[i] = RegNotifyChangeKeyValue(keys[i].Handle, true,
                        REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, events[i].SafeWaitHandle, true) == 0;
                }
                if (!armed.Any(a => a)) break;

                int which = WaitHandle.WaitAny(handles);
                if (which == handles.Length - 1 || !_running) break;
                armed[which] = false;

                // Apps write start and stop values in bursts: settle before reading.
                Thread.Sleep(300);
                for (int i = 0; i < events.Count; i++)
                {
                    if (events[i].WaitOne(0)) armed[i] = false;
                }

                var now = ReadAll();
                var current = InUseIds(now);
                var started = new List<(string, CapabilityUse)>();
                foreach (var (cap, apps) in now)
                {
                    foreach (var app in apps.Where(a => a.InUse && !previous.Contains(cap + "|" + a.Id))) started.Add((cap, app));
                }
                previous = current;
                try { Changed?.Invoke(now, started); } catch { }
            }
        }
        catch
        {
            // Watcher failed: the page still reads on demand.
        }
        finally
        {
            foreach (var k in keys) k.Dispose();
            foreach (var e in events) e.Dispose();
            _running = false;
        }
    }

    private static HashSet<string> InUseIds(Dictionary<string, List<CapabilityUse>> all) =>
        all.SelectMany(kv => kv.Value.Where(a => a.InUse).Select(a => kv.Key + "|" + a.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    private const int REG_NOTIFY_CHANGE_NAME = 0x1;
    private const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;
    private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree, int filter, SafeWaitHandle evt, bool asynchronous);
}
