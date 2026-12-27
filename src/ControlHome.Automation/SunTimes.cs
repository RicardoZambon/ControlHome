using ControlHome.Domain.Automations;

namespace ControlHome.Automation;

/// <summary>
/// Sunrise and sunset from the NOAA solar equations (accurate to about a minute away from the poles). The sun counts as
/// risen when its centre is 0.833° below the horizon: half its disc plus the usual refraction.
/// </summary>
public static class SunTimes
{
    private const double Altitude = -0.833;

    /// <summary>
    /// When the event happens on <paramref name="date"/> in <paramref name="zone"/>, or <c>null</c> when the sun does not
    /// rise or set that day (near the poles).
    /// </summary>
    public static DateTimeOffset? Find(SunEvent sunEvent, DateOnly date, double latitude, double longitude, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        // The solar noon nearest to the local noon of the date, so the result belongs to the local day in every zone.
        var localNoon = LocalTime.ToUtc(date, new TimeOnly(12, 0), zone);
        var noon = SolarNoon(localNoon, longitude);
        var estimate = noon;

        // The sun moves while it goes from noon to the horizon: a few rounds settle to well under a second.
        for (var round = 0; round < 5; round++)
        {
            var (declination, _) = Position(estimate);
            var phi = Radians(latitude);
            var cosine = (Math.Sin(Radians(Altitude)) - (Math.Sin(phi) * Math.Sin(declination))) / (Math.Cos(phi) * Math.Cos(declination));
            if (cosine is < -1 or > 1 || double.IsNaN(cosine))
            {
                return null;
            }

            var hourAngleMinutes = Degrees(Math.Acos(cosine)) * 4;
            noon = SolarNoon(estimate, longitude, noon);
            estimate = noon.AddMinutes(sunEvent == SunEvent.Sunset ? hourAngleMinutes : -hourAngleMinutes);
        }

        // Whole seconds: the model is not more exact than that.
        return new DateTimeOffset(estimate.Ticks - (estimate.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }

    /// <summary>The solar noon nearest to <paramref name="near"/>, with the equation of time taken at <paramref name="at"/>.</summary>
    private static DateTimeOffset SolarNoon(DateTimeOffset at, double longitude, DateTimeOffset? near = null)
    {
        var target = near ?? at;
        var (_, equationOfTime) = Position(at);
        var midnight = new DateTimeOffset(target.UtcDateTime.Date, TimeSpan.Zero);
        var noon = midnight.AddMinutes(720 - (4 * longitude) - equationOfTime);
        while (noon - target > TimeSpan.FromHours(12))
        {
            noon = noon.AddDays(-1);
        }

        while (target - noon > TimeSpan.FromHours(12))
        {
            noon = noon.AddDays(1);
        }

        return noon;
    }

    /// <summary>The sun's declination (radians) and the equation of time (minutes).</summary>
    private static (double Declination, double EquationOfTime) Position(DateTimeOffset at)
    {
        var julianDay = (at.UtcDateTime - DateTime.UnixEpoch).TotalDays + 2440587.5;
        var t = (julianDay - 2451545.0) / 36525.0;

        var meanLongitude = (280.46646 + (t * (36000.76983 + (0.0003032 * t)))) % 360;
        var meanAnomaly = Radians(357.52911 + (t * (35999.05029 - (0.0001537 * t))));
        var eccentricity = 0.016708634 - (t * (0.000042037 + (0.0000001267 * t)));
        var center = (Math.Sin(meanAnomaly) * (1.914602 - (t * (0.004817 + (0.000014 * t)))))
            + (Math.Sin(2 * meanAnomaly) * (0.019993 - (0.000101 * t)))
            + (Math.Sin(3 * meanAnomaly) * 0.000289);
        var omega = Radians(125.04 - (1934.136 * t));
        var apparentLongitude = Radians(meanLongitude + center - 0.00569 - (0.00478 * Math.Sin(omega)));
        var obliquity = Radians(23 + ((26 + ((21.448 - (t * (46.815 + (t * (0.00059 - (0.001813 * t)))))) / 60)) / 60) + (0.00256 * Math.Cos(omega)));
        var declination = Math.Asin(Math.Sin(obliquity) * Math.Sin(apparentLongitude));

        var y = Math.Pow(Math.Tan(obliquity / 2), 2);
        var l = Radians(meanLongitude);
        var equation = (y * Math.Sin(2 * l))
            - (2 * eccentricity * Math.Sin(meanAnomaly))
            + (4 * eccentricity * y * Math.Sin(meanAnomaly) * Math.Cos(2 * l))
            - (0.5 * y * y * Math.Sin(4 * l))
            - (1.25 * eccentricity * eccentricity * Math.Sin(2 * meanAnomaly));
        return (declination, 4 * Degrees(equation));
    }

    private static double Radians(double degrees) => degrees * Math.PI / 180;

    private static double Degrees(double radians) => radians * 180 / Math.PI;
}
