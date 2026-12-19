namespace MultiKeyDashboard.Modules.Automations;

/// <summary>
/// Copy of the Displays module's calculation, so this module has no dependency on it. Sunrise and sunset with the NOAA solar calculator algorithm (Meeus-based; accurate to about a minute
/// between ±72° latitude). Longitude is positive east. Uses the official zenith of 90.833° (refraction + disc).
/// </summary>
internal static class AutoSunCalc
{
    public enum DayKind { Normal, PolarDay, PolarNight }

    public sealed record SunTimes(DateTime? SunriseUtc, DateTime? SunsetUtc, DayKind Kind);

    public static SunTimes Compute(DateOnly date, double latitude, double longitude)
    {
        double jd = JulianDay(date.Year, date.Month, date.Day);
        double? rise = SunriseSetUtcMinutes(true, jd, latitude, longitude);
        double? set = SunriseSetUtcMinutes(false, jd, latitude, longitude);

        if (rise == null || set == null)
        {
            // The sun doesn't cross the horizon today: midnight sun if it is up at solar noon, else polar night.
            bool polarDay = SolarNoonElevation(jd, latitude, longitude) > -0.833;
            return new SunTimes(null, null, polarDay ? DayKind.PolarDay : DayKind.PolarNight);
        }

        var midnight = new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Utc);
        return new SunTimes(midnight.AddMinutes(rise.Value), midnight.AddMinutes(set.Value), DayKind.Normal);
    }

    // ---------- NOAA functions ----------

    private static double Deg(double rad) => 180.0 * rad / Math.PI;
    private static double Rad(double deg) => Math.PI * deg / 180.0;

    public static double JulianDay(int year, int month, int day)
    {
        if (month <= 2)
        {
            year -= 1;
            month += 12;
        }
        double a = Math.Floor(year / 100.0);
        double b = 2 - a + Math.Floor(a / 4);
        return Math.Floor(365.25 * (year + 4716)) + Math.Floor(30.6001 * (month + 1)) + day + b - 1524.5;
    }

    private static double JulianCentury(double jd) => (jd - 2451545.0) / 36525.0;

    private static double GeomMeanLongSun(double t)
    {
        double l0 = 280.46646 + t * (36000.76983 + t * 0.0003032);
        l0 %= 360.0;
        if (l0 < 0) l0 += 360.0;
        return l0;
    }

    private static double GeomMeanAnomalySun(double t) => 357.52911 + t * (35999.05029 - 0.0001537 * t);

    private static double EccentricityEarthOrbit(double t) => 0.016708634 - t * (0.000042037 + 0.0000001267 * t);

    private static double SunEqOfCenter(double t)
    {
        double m = Rad(GeomMeanAnomalySun(t));
        return Math.Sin(m) * (1.914602 - t * (0.004817 + 0.000014 * t))
               + Math.Sin(2 * m) * (0.019993 - 0.000101 * t)
               + Math.Sin(3 * m) * 0.000289;
    }

    private static double SunApparentLong(double t)
    {
        double trueLong = GeomMeanLongSun(t) + SunEqOfCenter(t);
        double omega = 125.04 - 1934.136 * t;
        return trueLong - 0.00569 - 0.00478 * Math.Sin(Rad(omega));
    }

    private static double MeanObliquityOfEcliptic(double t)
    {
        double seconds = 21.448 - t * (46.8150 + t * (0.00059 - t * 0.001813));
        return 23.0 + (26.0 + seconds / 60.0) / 60.0;
    }

    private static double ObliquityCorrection(double t)
    {
        double omega = 125.04 - 1934.136 * t;
        return MeanObliquityOfEcliptic(t) + 0.00256 * Math.Cos(Rad(omega));
    }

    private static double SunDeclination(double t)
    {
        double e = ObliquityCorrection(t);
        double lambda = SunApparentLong(t);
        return Deg(Math.Asin(Math.Sin(Rad(e)) * Math.Sin(Rad(lambda))));
    }

    /// <summary>Equation of time in minutes.</summary>
    private static double EquationOfTime(double t)
    {
        double epsilon = ObliquityCorrection(t);
        double l0 = GeomMeanLongSun(t);
        double e = EccentricityEarthOrbit(t);
        double m = GeomMeanAnomalySun(t);
        double y = Math.Tan(Rad(epsilon) / 2.0);
        y *= y;
        double sin2l0 = Math.Sin(2.0 * Rad(l0));
        double sinm = Math.Sin(Rad(m));
        double cos2l0 = Math.Cos(2.0 * Rad(l0));
        double sin4l0 = Math.Sin(4.0 * Rad(l0));
        double sin2m = Math.Sin(2.0 * Rad(m));
        double etime = y * sin2l0 - 2.0 * e * sinm + 4.0 * e * y * sinm * cos2l0 - 0.5 * y * y * sin4l0 - 1.25 * e * e * sin2m;
        return Deg(etime) * 4.0;
    }

    /// <summary>Hour angle of sunrise in radians, or NaN when the sun doesn't cross the horizon.</summary>
    private static double HourAngleSunrise(double latitude, double declination)
    {
        double latRad = Rad(latitude);
        double sdRad = Rad(declination);
        double arg = Math.Cos(Rad(90.833)) / (Math.Cos(latRad) * Math.Cos(sdRad)) - Math.Tan(latRad) * Math.Tan(sdRad);
        return arg is < -1 or > 1 ? double.NaN : Math.Acos(arg);
    }

    private static double? SunriseSetUtcMinutesOnce(bool rise, double jd, double latitude, double longitude)
    {
        double t = JulianCentury(jd);
        double eqTime = EquationOfTime(t);
        double declination = SunDeclination(t);
        double hourAngle = HourAngleSunrise(latitude, declination);
        if (double.IsNaN(hourAngle)) return null;
        if (!rise) hourAngle = -hourAngle;
        double delta = longitude + Deg(hourAngle);
        return 720 - 4.0 * delta - eqTime;
    }

    /// <summary>Minutes after 0:00 UTC of the given Julian day; refined with a second pass at the event time.</summary>
    private static double? SunriseSetUtcMinutes(bool rise, double jd, double latitude, double longitude)
    {
        double? first = SunriseSetUtcMinutesOnce(rise, jd, latitude, longitude);
        if (first == null) return null;
        return SunriseSetUtcMinutesOnce(rise, jd + first.Value / 1440.0, latitude, longitude) ?? first;
    }

    private static double SolarNoonElevation(double jd, double latitude, double longitude)
    {
        double t = JulianCentury(jd + 0.5 - longitude / 360.0);
        double declination = SunDeclination(t);
        return 90.0 - Math.Abs(latitude - declination);
    }
}
