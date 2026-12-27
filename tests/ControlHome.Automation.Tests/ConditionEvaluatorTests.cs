using System.Globalization;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;

namespace ControlHome.Automation.Tests;

public class ConditionEvaluatorTests
{
    private static readonly Guid _lamp = Guid.NewGuid();
    private static readonly Guid _ghost = Guid.NewGuid();
    private readonly FakeStates _states = new();

    public ConditionEvaluatorTests()
    {
        _states.Set(new AttributeRef(_lamp, "onOff", "on"), StateValue.True);
        _states.Set(new AttributeRef(_lamp, "level", "level"), StateValue.Number(40));
        _states.Set(new AttributeRef(_lamp, "color", "color"), StateValue.Null);
    }

    private static StateCondition Met => new(_lamp, "onOff", "on", StateValue.True);

    private static StateCondition NotMet => new(_lamp, "onOff", "on", StateValue.False);

    private static StateCondition Unknown => new(_ghost, "onOff", "on", StateValue.True);

    [Fact]
    public void Compares_states()
    {
        Result(Met).ShouldBe(true);
        Result(NotMet).ShouldBe(false);
        Result(Unknown).ShouldBeNull();
        Result(new StateCondition(_lamp, "color", "color", StateValue.Null)).ShouldBeNull();
    }

    [Theory]
    [InlineData(39.0, null, true)]
    [InlineData(40.0, null, false)]
    [InlineData(null, 41.0, true)]
    [InlineData(null, 40.0, false)]
    [InlineData(30.0, 50.0, true)]
    public void Compares_numbers(double? above, double? below, bool expected) =>
        Result(new ThresholdCondition(_lamp, "level", "level", above, below)).ShouldBe(expected);

    [Fact]
    public void A_threshold_on_something_that_is_no_number_is_unknown() =>
        Result(new ThresholdCondition(_lamp, "onOff", "on", 1)).ShouldBeNull();

    [Fact]
    public void Combines_unknown_results()
    {
        Result(new AllCondition([Met, Unknown])).ShouldBeNull();
        Result(new AllCondition([NotMet, Unknown])).ShouldBe(false);
        Result(new AnyCondition([Met, Unknown])).ShouldBe(true);
        Result(new AnyCondition([NotMet, Unknown])).ShouldBeNull();
        Result(new NotCondition(Unknown)).ShouldBeNull();
        Result(new NotCondition(NotMet)).ShouldBe(true);
    }

    // 2026-01-09 is a Friday.
    [Theory]
    [InlineData("08:00", "17:00", "2026-01-09T08:00", true)]
    [InlineData("08:00", "17:00", "2026-01-09T16:59", true)]
    [InlineData("08:00", "17:00", "2026-01-09T17:00", false)]
    [InlineData("22:00", "06:00", "2026-01-09T23:00", true)]
    [InlineData("22:00", "06:00", "2026-01-10T05:59", true)]
    [InlineData("22:00", "06:00", "2026-01-10T06:00", false)]
    [InlineData("22:00", "06:00", "2026-01-09T05:00", false)]
    [InlineData("22:00", null, "2026-01-09T23:59", true)]
    [InlineData(null, "06:00", "2026-01-09T05:00", true)]
    [InlineData(null, null, "2026-01-10T12:00", false)]
    public void Checks_a_time_window_on_fridays(string? after, string? before, string local, bool expected) =>
        ConditionEvaluator.InWindow(new TimeCondition(after, before, [Weekday.Friday]), DateTime.Parse(local, CultureInfo.InvariantCulture))
            .ShouldBe(expected);

    private bool? Result(AutomationCondition condition) =>
        ConditionEvaluator.Evaluate(condition, _states, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc).Result;
}
