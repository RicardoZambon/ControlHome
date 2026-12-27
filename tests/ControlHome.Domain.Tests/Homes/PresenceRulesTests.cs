using System.Globalization;
using ControlHome.Domain.Homes;

namespace ControlHome.Domain.Tests.Homes;

public sealed class PresenceRulesTests
{
    private static readonly DateTimeOffset _start = DateTimeOffset.Parse("2026-01-10T12:00:00Z", CultureInfo.InvariantCulture);
    private static readonly TimeSpan _wait = TimeSpan.FromMinutes(10);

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
        watch.Next([true], _start, _wait).ShouldBe(PresenceState.Home);
        watch.Next([false], _start.AddMinutes(1), _wait).ShouldBeNull();
        watch.Next([false], _start.AddMinutes(10), _wait).ShouldBeNull();
        watch.Next([true], _start.AddMinutes(10.5), _wait).ShouldBe(PresenceState.Home);

        // The wait starts again.
        watch.Next([false], _start.AddMinutes(11), _wait).ShouldBeNull();
        watch.Next([false], _start.AddMinutes(20.9), _wait).ShouldBeNull();
        watch.Next([false], _start.AddMinutes(21), _wait).ShouldBe(PresenceState.Away);
    }

    [Fact]
    public void A_silent_device_stops_the_wait_and_never_ends_it()
    {
        var watch = new PresenceWatch();
        watch.Next([false], _start, _wait).ShouldBeNull();
        watch.Next([null], _start.AddMinutes(9), _wait).ShouldBeNull();
        watch.Next([null], _start.AddDays(3), _wait).ShouldBeNull();
        watch.Next([false], _start.AddDays(3).AddMinutes(1), _wait).ShouldBeNull();
        watch.Next([false], _start.AddDays(3).AddMinutes(11), _wait).ShouldBe(PresenceState.Away);
    }

    [Fact]
    public void A_clock_that_goes_back_does_not_shorten_the_wait()
    {
        var watch = new PresenceWatch();
        watch.Next([false], _start, _wait).ShouldBeNull();
        watch.Next([false], _start.AddHours(-1), _wait).ShouldBeNull();
        watch.Next([false], _start.AddHours(-1).AddMinutes(9), _wait).ShouldBeNull();
        watch.Next([false], _start.AddHours(-1).AddMinutes(10), _wait).ShouldBe(PresenceState.Away);
    }

    [Fact]
    public void The_household_is_home_with_anybody_and_away_without_everybody()
    {
        PresenceRules.Household([PresenceState.Away, PresenceState.Home, PresenceState.Unknown]).ShouldBe(PresenceState.Home);
        PresenceRules.Household([PresenceState.Away, PresenceState.Away]).ShouldBe(PresenceState.Away);
        PresenceRules.Household([PresenceState.Away, PresenceState.Unknown]).ShouldBe(PresenceState.Unknown);
        PresenceRules.Household([]).ShouldBe(PresenceState.Unknown);
    }
}
