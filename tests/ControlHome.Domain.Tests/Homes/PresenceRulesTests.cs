using System.Globalization;
using ControlHome.Domain.Homes;

namespace ControlHome.Domain.Tests.Homes;

public sealed class PresenceRulesTests
{
    private static readonly DateTimeOffset _start = DateTimeOffset.Parse("2026-01-10T12:00:00Z", CultureInfo.InvariantCulture);
    private static readonly TimeSpan _wait = TimeSpan.FromMinutes(10);

    private static readonly Guid _phone = Guid.NewGuid();

    [Fact]
    public void Only_a_change_that_was_seen_counts_as_a_movement()
    {
        // The app starts while the phone is away; later it comes home.
        var watch = new PresenceWatch();
        Next(watch, false, _start).ShouldBeNull();
        Next(watch, true, _start.AddMinutes(1)).ShouldBe(new PresenceVerdict(PresenceState.Home, true));
        Next(watch, true, _start.AddMinutes(2)).ShouldBe(new PresenceVerdict(PresenceState.Home, false));

        // It leaves, with a silent moment while waiting.
        Next(watch, false, _start.AddMinutes(3)).ShouldBeNull();
        Next(watch, null, _start.AddMinutes(4)).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(5)).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(15)).ShouldBe(new PresenceVerdict(PresenceState.Away, true));

        // It came home while nobody could hear it.
        Next(watch, null, _start.AddMinutes(20)).ShouldBeNull();
        Next(watch, true, _start.AddMinutes(90)).ShouldBe(new PresenceVerdict(PresenceState.Home, false));
    }

    [Fact]
    public void A_silence_between_two_looks_counts_too()
    {
        var watch = new PresenceWatch();
        Next(watch, false, _start).ShouldBeNull();
        watch.Interrupt(_phone);
        Next(watch, false, _start.AddMinutes(10)).ShouldBeNull("the wait starts again");
        watch.Interrupt(_phone);
        Next(watch, true, _start.AddMinutes(11)).ShouldBe(new PresenceVerdict(PresenceState.Home, false));
    }

    [Fact]
    public void What_the_first_report_says_is_old_news()
    {
        Next(new PresenceWatch(), true, _start).ShouldBe(new PresenceVerdict(PresenceState.Home, false));
        var watch = new PresenceWatch();
        Next(watch, false, _start).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(10)).ShouldBe(new PresenceVerdict(PresenceState.Away, false));
    }

    [Fact]
    public void One_present_device_is_enough_to_be_home()
    {
        PresenceRules.Observe([false, null, true]).ShouldBe(PresenceState.Home);
    }

    [Fact]
    public void Away_needs_every_device_to_say_so()
    {
        PresenceRules.Observe([false, false]).ShouldBe(PresenceState.Away);
        PresenceRules.Observe([false, null]).ShouldBe(PresenceState.Unknown);
        PresenceRules.Observe([]).ShouldBe(PresenceState.Unknown);
    }

    [Fact]
    public void A_short_connection_loss_is_not_a_departure()
    {
        var watch = new PresenceWatch();
        Next(watch, true, _start)!.State.ShouldBe(PresenceState.Home);
        Next(watch, false, _start.AddMinutes(1)).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(10)).ShouldBeNull();
        Next(watch, true, _start.AddMinutes(10.5))!.State.ShouldBe(PresenceState.Home);

        // The wait starts again.
        Next(watch, false, _start.AddMinutes(11)).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(20.9)).ShouldBeNull();
        Next(watch, false, _start.AddMinutes(21))!.State.ShouldBe(PresenceState.Away);
    }

    [Fact]
    public void A_silent_device_stops_the_wait_and_never_ends_it()
    {
        var watch = new PresenceWatch();
        Next(watch, false, _start).ShouldBeNull();
        Next(watch, null, _start.AddMinutes(9)).ShouldBeNull();
        Next(watch, null, _start.AddDays(3)).ShouldBeNull();
        Next(watch, false, _start.AddDays(3).AddMinutes(1)).ShouldBeNull();
        Next(watch, false, _start.AddDays(3).AddMinutes(11))!.State.ShouldBe(PresenceState.Away);
    }

    [Fact]
    public void A_corrected_clock_neither_ends_nor_extends_the_wait()
    {
        foreach (var correction in new[] { TimeSpan.FromHours(1), TimeSpan.FromHours(-1) })
        {
            var watch = new PresenceWatch();
            Next(watch, false, _start).ShouldBeNull();
            Next(watch, false, _start.AddMinutes(1), correction).ShouldBeNull();
            Next(watch, false, _start.AddMinutes(9), correction).ShouldBeNull();
            Next(watch, false, _start.AddMinutes(10), correction)!.State.ShouldBe(PresenceState.Away);
        }
    }

    [Fact]
    public void The_household_is_home_with_anybody_and_away_without_everybody()
    {
        PresenceRules.Household([PresenceState.Away, PresenceState.Home, PresenceState.Unknown]).ShouldBe(PresenceState.Home);
        PresenceRules.Household([PresenceState.Away, PresenceState.Away]).ShouldBe(PresenceState.Away);
        PresenceRules.Household([PresenceState.Away, PresenceState.Unknown]).ShouldBe(PresenceState.Unknown);
        PresenceRules.Household([]).ShouldBe(PresenceState.Unknown);
    }

    private static PresenceVerdict? Next(PresenceWatch watch, bool? present, DateTimeOffset now, TimeSpan correction = default) =>
        watch.Next(new Dictionary<Guid, bool?> { [_phone] = present }, new Clock(now, correction), _wait);

    /// <summary>A moment on a clock that was corrected.</summary>
    private sealed class Clock(DateTimeOffset now, TimeSpan correction) : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => now + correction;

        public override long GetTimestamp() => now.UtcTicks;
    }
}
