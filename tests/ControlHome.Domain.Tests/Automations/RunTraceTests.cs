using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;

namespace ControlHome.Domain.Tests.Automations;

public sealed class RunTraceTests
{
    [Fact]
    public void Tells_whose_values_it_shows()
    {
        var (trigger, condition, silent, commanded) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var trace = new RunTrace(
            new TriggerTrace(StateTrigger.Type, 0, trigger, CapabilityIds.Presence, "present", StateValue.True),
            new ConditionTrace(AllCondition.Type, null, Children:
            [
                new ConditionTrace(NotCondition.Type, false, Children: [new ConditionTrace(StateCondition.Type, true, condition, Actual: StateValue.True)]),
                new ConditionTrace(StateCondition.Type, null, silent),
            ]),
            [new StepTrace(0, CommandAction.Type, StepStatuses.Done, DateTimeOffset.UnixEpoch, EndpointId: commanded)]);

        // Nothing is known about the silent one, and a command is no value.
        trace.Shows.ShouldBe([trigger, condition]);
        new RunTrace(new TriggerTrace(TriggerTrace.Manual), null, []).Shows.ShouldBeEmpty();
    }
}
