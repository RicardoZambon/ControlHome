using System.Globalization;
using ControlHome.Domain.Automations;

namespace ControlHome.Automation.Tests;

public class ScheduleTests
{
    private static readonly TimeZoneInfo _newYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly HomeSettings _home = new(_newYork, 40.71, -74.01);

    [Fact]
    public void Is_strictly_after_the_given_time()
    {
        var trigger = new TimeTrigger("18:00");
        Schedule.Next(trigger, Utc("2026-01-10T22:59:59Z"), _home).ShouldBe(Utc("2026-01-10T23:00:00Z"));
        Schedule.Next(trigger, Utc("2026-01-10T23:00:00Z"), _home).ShouldBe(Utc("2026-01-11T23:00:00Z"));
    }

    [Fact]
    public void Keeps_the_local_time_across_a_clock_change()
    {
        // 8 March 2026: UTC-5 becomes UTC-4.
        Schedule.Next(new TimeTrigger("18:00"), Utc("2026-03-07T23:00:00Z"), _home).ShouldBe(Utc("2026-03-08T22:00:00Z"));
    }

    [Fact]
    public void Runs_a_skipped_time_when_the_gap_ends()
    {
        // 02:30 does not exist on 8 March: the clock goes from 02:00 to 03:00 (07:00 UTC).
        var trigger = new TimeTrigger("02:30");
        Schedule.Next(trigger, Utc("2026-03-08T05:00:00Z"), _home).ShouldBe(Utc("2026-03-08T07:00:00Z"));
        Schedule.Next(trigger, Utc("2026-03-08T07:00:00Z"), _home).ShouldBe(Utc("2026-03-09T06:30:00Z"));
    }

    [Fact]
    public void Runs_a_repeated_time_once_the_first_time()
    {
        // 01:30 happens twice on 1 November: 05:30 and 06:30 UTC.
        var trigger = new TimeTrigger("01:30");
        Schedule.Next(trigger, Utc("2026-11-01T04:00:00Z"), _home).ShouldBe(Utc("2026-11-01T05:30:00Z"));
        Schedule.Next(trigger, Utc("2026-11-01T05:30:00Z"), _home).ShouldBe(Utc("2026-11-02T06:30:00Z"));
    }

    [Fact]
    public void Uses_the_weekday_of_the_local_date()
    {
        // Saturday 23:00 in New York is Sunday in UTC.
        var trigger = new TimeTrigger("23:00", [Weekday.Saturday]);
        Schedule.Next(trigger, Utc("2026-01-05T12:00:00Z"), _home).ShouldBe(Utc("2026-01-11T04:00:00Z"));
    }

    [Fact]
    public void Handles_midnight_and_a_midnight_gap()
    {
        Schedule.Next(new TimeTrigger("00:00"), Utc("2026-01-10T12:00:00Z"), _home).ShouldBe(Utc("2026-01-11T05:00:00Z"));

        // Santiago skips 00:00–01:00 on 6 September 2026.
        var santiago = new HomeSettings(TimeZoneInfo.FindSystemTimeZoneById("America/Santiago"), null, null);
        Schedule.Next(new TimeTrigger("00:00"), Utc("2026-09-05T12:00:00Z"), santiago).ShouldBe(Utc("2026-09-06T04:00:00Z"));
    }

    [Fact]
    public void Moves_sun_events_by_the_offset_even_past_midnight()
    {
        var sunset = Schedule.Next(new SunTrigger(SunEvent.Sunset), Utc("2026-06-21T12:00:00Z"), _home).ShouldNotBeNull();
        Schedule.Next(new SunTrigger(SunEvent.Sunset, -30), Utc("2026-06-21T12:00:00Z"), _home).ShouldBe(sunset.AddMinutes(-30));

        // Sunset (20:31) plus five hours is 01:31 the next day: just after midnight it is still ahead.
        Schedule.Next(new SunTrigger(SunEvent.Sunset, 300), Utc("2026-06-22T04:30:00Z"), _home).ShouldBe(sunset.AddHours(5));
    }

    [Fact]
    public void Waits_for_the_next_sunrise_after_the_polar_night()
    {
        var tromso = new HomeSettings(TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo"), 69.65, 18.96);
        var next = Schedule.Next(new SunTrigger(SunEvent.Sunrise), Utc("2026-12-01T00:00:00Z"), tromso).ShouldNotBeNull();
        next.ShouldBeInRange(Utc("2027-01-10T00:00:00Z"), Utc("2027-01-20T00:00:00Z"));
    }

    [Fact]
    public void Has_no_time_without_a_location_or_a_clock_trigger()
    {
        Schedule.Next(new SunTrigger(SunEvent.Sunset), Utc("2026-06-21T12:00:00Z"), HomeSettings.Utc).ShouldBeNull();
        Schedule.Next(new StateTrigger(Guid.NewGuid(), "onOff", "on"), Utc("2026-06-21T12:00:00Z"), _home).ShouldBeNull();
        Schedule.Next(new TimeTrigger("25:00"), Utc("2026-06-21T12:00:00Z"), _home).ShouldBeNull();
    }

    private static DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
}
