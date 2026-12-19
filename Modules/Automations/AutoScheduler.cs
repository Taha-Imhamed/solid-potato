using System.Globalization;

namespace MultiKeyDashboard.Modules.Automations;

/// <summary>Works out when a time trigger is next due. Pure: the caller passes the clock.</summary>
internal static class AutoScheduler
{
    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int m)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    private static bool DayAllowed(AutoTrigger t, DateTime day) =>
        t.Days.Count == 0 || t.Days.Contains((int)day.DayOfWeek);

    /// <summary>
    /// The first moment after <paramref name="after"/> (local time) at which the trigger is due, or null
    /// when it can never be (bad time, no location for sun triggers, polar day or night all year).
    /// </summary>
    public static DateTime? Next(AutoTrigger t, DateTime after, (double Lat, double Lon)? location,
        Func<DateTime, DateTime>? utcToLocal = null)
    {
        utcToLocal ??= utc => utc.ToLocalTime();
        switch (t.Type)
        {
            case "time.at":
            {
                if (!TryParseTime(t.Time, out var time)) return null;
                for (int d = 0; d <= 7; d++)
                {
                    DateTime candidate = after.Date.AddDays(d) + time;
                    if (candidate > after && DayAllowed(t, candidate)) return candidate;
                }
                return null;
            }

            case "time.every":
            {
                int minutes = Math.Clamp(t.Minutes, 1, 1440);
                DateTime candidate = after.AddMinutes(minutes);
                for (int d = 0; d <= 7 && !DayAllowed(t, candidate); d++)
                {
                    // Not today: the first moment of the next day, then check that day.
                    candidate = candidate.Date.AddDays(1);
                }
                return DayAllowed(t, candidate) ? candidate : null;
            }

            case "time.sunrise":
            case "time.sunset":
            {
                if (location is not { } where) return null;
                bool rise = t.Type == "time.sunrise";
                // Start a day early: with an offset or a far time zone, "today's" event can belong to yesterday's date.
                for (int d = -1; d <= 370; d++)
                {
                    DateTime day = after.Date.AddDays(d);
                    var sun = AutoSunCalc.Compute(DateOnly.FromDateTime(day), where.Lat, where.Lon);
                    DateTime? utc = rise ? sun.SunriseUtc : sun.SunsetUtc;
                    if (utc == null) continue;
                    DateTime candidate = utcToLocal(utc.Value).AddMinutes(Math.Clamp(t.Offset, -720, 720));
                    if (candidate > after && DayAllowed(t, candidate)) return candidate;
                }
                return null;
            }

            default:
                return null;
        }
    }
}
