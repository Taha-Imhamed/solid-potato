using System.Globalization;
using Microsoft.Win32;
using Windows.Devices.Geolocation;
using Timer = System.Threading.Timer;

namespace MultiKeyDashboard.Modules.Displays;

internal sealed class AutoThemeSettings
{
    /// <summary>off, sun (dark from sunset to sunrise) or fixed (LightAt / DarkAt).</summary>
    public string Mode { get; set; } = "off";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    /// <summary>Label shown for the location (city name or "Windows location").</summary>
    public string Place { get; set; } = "";
    public string LightAt { get; set; } = "07:00";
    public string DarkAt { get; set; } = "19:00";
    /// <summary>Shift both sun events by this many minutes (e.g. -30 = switch half an hour before sunset).</summary>
    public int OffsetMinutes { get; set; }
    public bool Apps { get; set; } = true;
    public bool System { get; set; } = true;
    /// <summary>The last switch point already applied (so a manual change in between is kept until the next one).</summary>
    public string LastApplied { get; set; } = "";
}

internal sealed record ThemeEvent(DateTime At, bool Dark, string Kind);

/// <summary>
/// Switches the Windows app/system theme at sunrise and sunset (NOAA) or at fixed times. Acts only at switch
/// points, so a manual theme change sticks until the next one. One timer, armed for the next switch point
/// (re-checked at least every 10 minutes to survive sleep and clock changes).
/// </summary>
internal sealed class AutoTheme : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private const string NightLightKey =
        @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private readonly object _gate = new();
    private readonly Action<AutoThemeSettings> _save;
    private readonly Action _changed;
    private readonly Timer _timer;
    private AutoThemeSettings _settings;
    private bool _disposed;

    public AutoTheme(AutoThemeSettings settings, Action<AutoThemeSettings> save, Action changed)
    {
        _settings = settings;
        _save = save;
        _changed = changed;
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        SystemEvents.TimeChanged += OnTimeChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public AutoThemeSettings Settings
    {
        get { lock (_gate) return _settings; }
    }

    public void Update(AutoThemeSettings settings)
    {
        lock (_gate)
        {
            bool reset = settings.Mode != _settings.Mode || settings.Latitude != _settings.Latitude || settings.Longitude != _settings.Longitude
                         || settings.LightAt != _settings.LightAt || settings.DarkAt != _settings.DarkAt || settings.OffsetMinutes != _settings.OffsetMinutes;
            settings.LastApplied = reset ? "" : _settings.LastApplied;
            _settings = settings;
        }
        _save(settings);
        Start();
    }

    public void Start() => _timer.Change(250, Timeout.Infinite);

    private void OnTimeChanged(object? sender, EventArgs e) => Start();

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Start();
    }

    private void Tick()
    {
        if (_disposed) return;
        try
        {
            AutoThemeSettings s;
            lock (_gate) s = _settings;
            var (current, next) = Evaluate(s, DateTime.Now);
            if (s.Mode != "off" && current != null)
            {
                string key = current.At.ToString("o", CultureInfo.InvariantCulture) + (current.Dark ? "|dark" : "|light");
                if (key != s.LastApplied)
                {
                    SetDarkMode(current.Dark, s.Apps, s.System);
                    lock (_gate) _settings.LastApplied = key;
                    _save(s);
                    _changed();
                }
            }

            if (s.Mode == "off") return;
            var due = next == null ? TimeSpan.FromMinutes(10) : next.At - DateTime.Now + TimeSpan.FromSeconds(1);
            if (due > TimeSpan.FromMinutes(10)) due = TimeSpan.FromMinutes(10);
            if (due < TimeSpan.FromSeconds(1)) due = TimeSpan.FromSeconds(1);
            if (!_disposed) _timer.Change(due, Timeout.InfiniteTimeSpan);
        }
        catch
        {
            // Never throw from a timer; try again later.
            try { if (!_disposed) _timer.Change(TimeSpan.FromMinutes(5), Timeout.InfiniteTimeSpan); } catch { }
        }
    }

    // ---------- Schedule ----------

    /// <summary>The switch point now in effect and the next one (local times).</summary>
    public static (ThemeEvent? Current, ThemeEvent? Next) Evaluate(AutoThemeSettings s, DateTime now)
    {
        var events = new List<ThemeEvent>();
        var today = DateOnly.FromDateTime(now);
        for (int d = -1; d <= 2; d++) events.AddRange(EventsFor(s, today.AddDays(d)));
        events.Sort((a, b) => a.At.CompareTo(b.At));
        var current = events.LastOrDefault(e => e.At <= now);
        var next = events.FirstOrDefault(e => e.At > now);
        return (current, next);
    }

    public static List<ThemeEvent> EventsFor(AutoThemeSettings s, DateOnly day)
    {
        var list = new List<ThemeEvent>();
        if (s.Mode == "fixed")
        {
            if (TryTime(s.LightAt, out var light)) list.Add(new ThemeEvent(day.ToDateTime(light), false, "light"));
            if (TryTime(s.DarkAt, out var dark)) list.Add(new ThemeEvent(day.ToDateTime(dark), true, "dark"));
        }
        else if (s.Mode == "sun" && s.Latitude is double lat && s.Longitude is double lon)
        {
            var sun = SunCalc.Compute(day, lat, lon);
            if (sun.Kind == SunCalc.DayKind.Normal)
            {
                list.Add(new ThemeEvent(sun.SunriseUtc!.Value.ToLocalTime().AddMinutes(-s.OffsetMinutes), false, "sunrise"));
                list.Add(new ThemeEvent(sun.SunsetUtc!.Value.ToLocalTime().AddMinutes(s.OffsetMinutes), true, "sunset"));
            }
            else
            {
                // Midnight sun or polar night: one switch at the start of the day.
                list.Add(new ThemeEvent(day.ToDateTime(TimeOnly.MinValue), sun.Kind == SunCalc.DayKind.PolarNight,
                    sun.Kind == SunCalc.DayKind.PolarNight ? "polar night" : "midnight sun"));
            }
        }
        return list;
    }

    public static bool TryTime(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact((text ?? "").Trim(), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    // ---------- Theme ----------

    public static bool IsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Same approach as the System module: registry values, then the ImmersiveColorSet broadcast.</summary>
    public static string? SetDarkMode(bool dark, bool apps = true, bool system = true)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey, true);
            int light = dark ? 0 : 1;
            if (apps) key.SetValue("AppsUseLightTheme", light, RegistryValueKind.DWord);
            if (system) key.SetValue("SystemUsesLightTheme", light, RegistryValueKind.DWord);
        }
        catch (Exception ex)
        {
            return "Could not change the theme: " + ex.Message;
        }
        DisplayNative.SendMessageTimeout(DisplayNative.HWND_BROADCAST, DisplayNative.WM_SETTINGCHANGE, IntPtr.Zero,
            "ImmersiveColorSet", DisplayNative.SMTO_ABORTIFHUNG, 200, out _);
        return null;
    }

    // ---------- Night light (read only) ----------

    /// <summary>Night light state from its CloudStore blob (undocumented; read only). Null when unknown.</summary>
    public static bool? IsNightLightOn()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightKey);
            if (key?.GetValue("Data") is not byte[] data || data.Length < 24) return null;
            if (data[0] != 0x43 || data[1] != 0x42) return null; // "CB" header
            return data[18] switch { 0x15 => true, 0x13 => false, _ => null };
        }
        catch
        {
            return null;
        }
    }

    // ---------- Location ----------

    /// <summary>Asks the Windows location service once (respects the privacy setting). Coordinates are rounded to ~1 km.</summary>
    public static async Task<(double Lat, double Lon)?> LocateAsync(Action<string> fail)
    {
        try
        {
            var access = await Geolocator.RequestAccessAsync();
            if (access != GeolocationAccessStatus.Allowed)
            {
                fail(access == GeolocationAccessStatus.Denied
                    ? "Location is turned off for desktop apps (Settings > Privacy & security > Location). Pick a city instead."
                    : "Windows location is not available. Pick a city instead.");
                return null;
            }
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10)).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(15));
            var p = position.Coordinate.Point.Position;
            return (Math.Round(p.Latitude, 2), Math.Round(p.Longitude, 2));
        }
        catch (Exception ex)
        {
            fail("Windows location failed: " + ex.Message);
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.TimeChanged -= OnTimeChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer.Dispose();
    }
}
