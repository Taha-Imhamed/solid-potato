using System.Collections.Concurrent;
using System.Windows.Automation;

namespace MultiKeyDashboard.Modules.ScreenTime;

/// <summary>
/// The active tab's domain for Chrome, Edge, Brave and Firefox, read from the address bar with UI
/// Automation. Only the host name is kept (never the path or query). Work happens on its own thread,
/// only while a browser is in the foreground: the address-bar element is found once per window and
/// cached, then its value is read every 1.5 s. When the address bar cannot be read, the site name is
/// guessed from the window title ("Page - Site - Google Chrome" gives "Site").
/// </summary>
internal sealed class BrowserSites : IDisposable
{
    private static readonly Dictionary<string, string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["brave"] = "Brave",
        ["firefox"] = "Mozilla Firefox"
    };

    private sealed class WindowState
    {
        public AutomationElement? AddressBar;
        /// <summary>UI Automation looked for the address bar and did not find it.</summary>
        public bool Failed;
        public DateTime NextFind;
        public string? Domain;
        public DateTime LastUsed;
    }

    private readonly ConcurrentDictionary<IntPtr, WindowState> _windows = new();
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _disposed;
    private IntPtr _hwnd;
    private string _exe = "";

    public BrowserSites()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "ScreenTime browser sites", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public static bool IsBrowser(string exe) => Browsers.ContainsKey(exe);

    /// <summary>Tells the reader which window is in front (called every second by the tracker).</summary>
    public void SetForeground(IntPtr hwnd, string exe)
    {
        bool changed = hwnd != _hwnd;
        _hwnd = hwnd;
        _exe = exe;
        if (changed && IsBrowser(exe)) _wake.Set();
    }

    /// <summary>The cached site of a browser window: (domain or title-based name, fromTitle), or null.</summary>
    public (string Site, bool FromTitle)? Current(IntPtr hwnd, string exe)
    {
        if (!_windows.TryGetValue(hwnd, out var state)) return null; // Not read yet: no guess in the first second.
        if (state.Domain != null) return (state.Domain, false);
        if (!state.Failed) return null;
        string? guess = FromTitle(ScreenTimeNative.WindowTitle(hwnd), exe);
        return guess != null ? (guess, true) : null;
    }

    private void Loop()
    {
        while (!_disposed)
        {
            _wake.WaitOne(1500);
            if (_disposed) return;
            IntPtr hwnd = _hwnd;
            string exe = _exe;
            if (hwnd == IntPtr.Zero || !IsBrowser(exe)) continue;
            try { Read(hwnd, exe); } catch { }
            Prune();
        }
    }

    private void Read(IntPtr hwnd, string exe)
    {
        var state = _windows.GetOrAdd(hwnd, _ => new WindowState());
        state.LastUsed = DateTime.UtcNow;

        if (state.AddressBar == null)
        {
            if (DateTime.UtcNow < state.NextFind) return;
            state.NextFind = DateTime.UtcNow.AddSeconds(10); // Don't search the tree again for a while if it fails.
            state.AddressBar = FindAddressBar(hwnd, exe);
            state.Failed = state.AddressBar == null;
            if (state.AddressBar == null) return;
        }

        string? value = null;
        try
        {
            if (state.AddressBar.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern))
                value = ((ValuePattern)pattern).Current.Value;
        }
        catch (ElementNotAvailableException)
        {
            state.AddressBar = null;
            return;
        }

        string? domain = Domain(value);
        // While the user types in the address bar the value is not a URL: keep the last domain.
        if (domain != null) state.Domain = domain;
        else if (string.IsNullOrWhiteSpace(value)) state.Domain = null;
    }

    private static AutomationElement? FindAddressBar(IntPtr hwnd, string exe)
    {
        var window = AutomationElement.FromHandle(hwnd);
        if (window == null) return null;
        if (exe.Equals("firefox", StringComparison.OrdinalIgnoreCase))
        {
            var bar = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "urlbar-input"));
            if (bar != null) return bar;
        }
        // Chromium: the omnibox is the first edit box in the toolbar, before the page content in tree order.
        return window.FindFirst(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, true)));
    }

    /// <summary>Host name of an address-bar value ("github.com/x", "https://www.example.org/?q"), without "www.".</summary>
    public static string? Domain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.Contains(' ')) return null; // A search being typed.
        if (value.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("edge://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("brave://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            return "Browser pages";
        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return "Local files";
        if (!value.Contains("://")) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
        string host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.Length == 0 || (!host.Contains('.') && host != "localhost")) return null;
        return host;
    }

    /// <summary>"Inbox - Gmail - Google Chrome" gives "Gmail": the site part of a page title.</summary>
    public static string? FromTitle(string title, string exe)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        if (Browsers.TryGetValue(exe, out string? browser))
        {
            foreach (string suffix in new[] { " - " + browser, " — " + browser, " - Personal - Microsoft\u200b Edge", " - Microsoft\u200b Edge", " - Brave", " — Mozilla Firefox" })
            {
                int at = title.LastIndexOf(suffix, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) { title = title[..at]; break; }
            }
        }
        // Edge adds " and N more pages" for tab groups; profiles add " - Work".
        string[] parts = title.Split(new[] { " - ", " | ", " — ", " · " }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        string site = parts.Length > 1 ? parts[^1] : parts[0];
        if (Domain(site) is { } d && site.Contains('.')) return d;
        if (site.Length > 40 || site.Equals(browser, StringComparison.OrdinalIgnoreCase)) return null;
        return site;
    }

    private void Prune()
    {
        if (_windows.Count < 40) return;
        foreach (var (hwnd, state) in _windows)
            if ((DateTime.UtcNow - state.LastUsed).TotalMinutes > 30) _windows.TryRemove(hwnd, out _);
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
    }
}
