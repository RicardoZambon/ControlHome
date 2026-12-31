using System.Globalization;
using ControlHome.Domain.Automations;

namespace ControlHome.Automation;

/// <summary>Where and when the home is.</summary>
public sealed record HomeSettings(TimeZoneInfo Zone, double? Latitude, double? Longitude)
{
    public static HomeSettings Utc { get; } = new(TimeZoneInfo.Utc, null, null);
}

/// <summary>Local times and clock changes.</summary>
public static class LocalTime
{
    public const string Format = "HH:mm";

    public static bool TryParse(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>
    /// The one instant a local time means on a date. A time skipped by a clock change becomes the end of the gap; a time that
    /// happens twice is the first of the two.
    /// </summary>
    public static DateTimeOffset ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    public static DateTime FromUtc(DateTimeOffset utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(utc, zone).DateTime;
}

/// <summary>When time and sun triggers fire.</summary>
public static class Schedule
{
    /// <summary>A year and a bit: a sunset may be months away near the poles.</summary>
    private const int DaysAhead = 370;

    /// <summary>The trigger's first time strictly after <paramref name="after"/>; <c>null</c> when it has none (or is no clock trigger).</summary>
    public static DateTimeOffset? Next(AutomationTrigger trigger, DateTimeOffset after, HomeSettings home)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(home);

        var weekdays = trigger switch
        {
            TimeTrigger time => time.Weekdays,
            SunTrigger sun => sun.Weekdays,
            _ => null,
        };
        if (trigger is not (TimeTrigger or SunTrigger))
        {
            return null;
        }

        // From the day before: an offset can move a sun event past midnight.
        var today = DateOnly.FromDateTime(LocalTime.FromUtc(after, home.Zone));
        for (var day = -1; day <= DaysAhead; day++)
        {
            var date = today.AddDays(day);
            if (!Includes(weekdays, date))
            {
                continue;
            }

            if (At(trigger, date, home) is { } at && at > after)
            {
                return at;
            }
        }

        return null;
    }

    public static bool Includes(IReadOnlyList<Weekday>? weekdays, DateOnly date) =>
        weekdays is not { Count: > 0 } || weekdays.Contains((Weekday)(int)date.DayOfWeek);

    private static DateTimeOffset? At(AutomationTrigger trigger, DateOnly date, HomeSettings home) => trigger switch
    {
        TimeTrigger time when LocalTime.TryParse(time.At, out var at) => LocalTime.ToUtc(date, at, home.Zone),
        SunTrigger sun when home is { Latitude: { } latitude, Longitude: { } longitude } =>
            SunTimes.Find(sun.Event, date, latitude, longitude, home.Zone)?.AddMinutes(sun.OffsetMinutes),
        _ => null,
    };
}
