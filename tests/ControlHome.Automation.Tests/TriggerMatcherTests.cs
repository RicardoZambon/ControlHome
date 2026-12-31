using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;

namespace ControlHome.Automation.Tests;

public class TriggerMatcherTests
{
    private static readonly AttributeRef _ref = new(Guid.NewGuid(), "c", "a");

    [Fact]
    public void State_needs_a_real_change_to_the_value()
    {
        var turnsOn = new StateTrigger(_ref.EndpointId, "c", "a", To: StateValue.True);
        Fires(turnsOn, StateValue.False, StateValue.True).ShouldBeTrue();
        Fires(turnsOn, StateValue.True, StateValue.False).ShouldBeFalse();
        Fires(turnsOn, StateValue.True, StateValue.True).ShouldBeFalse();
        Fires(turnsOn, null, StateValue.True).ShouldBeFalse();
        Fires(turnsOn, StateValue.Null, StateValue.True).ShouldBeFalse();
    }

    [Fact]
    public void State_checks_where_it_comes_from()
    {
        var done = new StateTrigger(_ref.EndpointId, "c", "a", StateValue.String("running"), StateValue.String("done"));
        Fires(done, StateValue.String("running"), StateValue.String("done")).ShouldBeTrue();
        Fires(done, StateValue.String("idle"), StateValue.String("done")).ShouldBeFalse();
    }

    [Fact]
    public void Any_change_fires_a_state_trigger_without_values()
    {
        var any = new StateTrigger(_ref.EndpointId, "c", "a");
        Fires(any, StateValue.Number(1), StateValue.Number(2)).ShouldBeTrue();
        Fires(any, StateValue.Number(1), StateValue.Null).ShouldBeFalse();
    }

    [Fact]
    public void An_event_fires_by_its_name()
    {
        var pressed = new StateTrigger(_ref.EndpointId, "c", "a", To: StateValue.String("single"));
        var press = new AttributeChange(_ref, null, StateValue.String("single"), default, IsEvent: true);
        TriggerMatcher.Fires(pressed, press).ShouldBeTrue();
        TriggerMatcher.Fires(pressed, press with { Value = StateValue.String("double") }).ShouldBeFalse();
        TriggerMatcher.Fires(new ThresholdTrigger(_ref.EndpointId, "c", "a", 1), press).ShouldBeFalse();
    }

    [Fact]
    public void A_threshold_fires_only_when_it_is_crossed()
    {
        var hot = new ThresholdTrigger(_ref.EndpointId, "c", "a", Above: 25);
        Fires(hot, StateValue.Number(25), StateValue.Number(25.1)).ShouldBeTrue();
        Fires(hot, StateValue.Number(26), StateValue.Number(27)).ShouldBeFalse();
        Fires(hot, StateValue.Number(24), StateValue.Number(25)).ShouldBeFalse();
        Fires(hot, null, StateValue.Number(30)).ShouldBeFalse();
    }

    [Fact]
    public void A_change_from_a_restored_value_only_starts_a_wait()
    {
        var change = new AttributeChange(_ref, StateValue.False, StateValue.True, default, PreviousRestored: true);
        TriggerMatcher.Fires(new StateTrigger(_ref.EndpointId, "c", "a", To: StateValue.True), change).ShouldBeFalse();
        TriggerMatcher.Fires(new StateTrigger(_ref.EndpointId, "c", "a", To: StateValue.True, ForSeconds: 60), change).ShouldBeTrue();
        TriggerMatcher.Fires(new StateTrigger(_ref.EndpointId, "c", "a", StateValue.False, StateValue.True, 60), change).ShouldBeFalse();
    }

    private static bool Fires(AutomationTrigger trigger, StateValue? previous, StateValue value) =>
        TriggerMatcher.Fires(trigger, new AttributeChange(_ref, previous, value, default));
}
