using System.Text.Json;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Domain.Tests.Automations;

public class AutomationDefinitionTests
{
    private static readonly Guid _old = Guid.NewGuid();
    private static readonly Guid _new = Guid.NewGuid();
    private static readonly Guid _other = Guid.NewGuid();

    private static AutomationDefinition Everything => new(
        [
            new TimeTrigger("07:30", [Weekday.Monday, Weekday.Friday]),
            new SunTrigger(SunEvent.Sunset, -15),
            new StateTrigger(_old, "contact", "open", StateValue.False, StateValue.True, 60),
            new ThresholdTrigger(_old, "temperature", "value", Above: 25.5),
        ],
        new AllCondition(
        [
            new NotCondition(new StateCondition(_old, "onOff", "on", StateValue.True)),
            new AnyCondition([new ThresholdCondition(_other, "level", "level", Below: 10), new TimeCondition("22:00", "06:00")]),
        ]),
        [
            new CommandAction(_old, "level", "setLevel", JsonSerializer.SerializeToElement(new { level = 40 })) { ContinueOnError = true },
            new SceneAction(_other),
            new DelayAction(5),
            new NotifyAction("Done"),
        ],
        RunMode.Restart);

    [Fact]
    public void Survives_json()
    {
        var json = CapabilityJson.Serialize(Everything);
        var copy = CapabilityJson.Deserialize<AutomationDefinition>(json).ShouldNotBeNull();
        CapabilityJson.Serialize(copy).ShouldBe(json);
        json.ShouldContain("\"type\":\"sun\"");
        json.ShouldContain("\"event\":\"sunset\"");
        json.ShouldContain("\"mode\":\"restart\"");
        json.ShouldNotContain("\"ref\"");
        copy.Actions[0].ContinueOnError.ShouldBeTrue();
    }

    [Fact]
    public void Reads_the_type_from_anywhere_in_the_object()
    {
        var trigger = CapabilityJson.Deserialize<AutomationTrigger>("""{"at":"07:30","type":"time"}""");
        trigger.ShouldBeOfType<TimeTrigger>().At.ShouldBe("07:30");
    }

    [Fact]
    public void Moves_every_reference_to_a_replaced_endpoint()
    {
        var moved = AutomationReferences.Remap(Everything, new Dictionary<Guid, Guid> { [_old] = _new });
        var json = CapabilityJson.Serialize(moved);
        json.ShouldNotContain(_old.ToString());
        json.ShouldBe(CapabilityJson.Serialize(Everything).Replace(_old.ToString(), _new.ToString(), StringComparison.Ordinal));
        AutomationReferences.Flatten(moved.Condition).Count().ShouldBe(6);

        AutomationReferences.Remap([new SceneCommand(_old, "onOff", "on")], new Dictionary<Guid, Guid> { [_old] = _new })
            .Single().EndpointId.ShouldBe(_new);
    }

    [Fact]
    public void Moves_every_reference_to_a_person()
    {
        var definition = new AutomationDefinition(
            [new PresenceTrigger(PresenceEvent.Arrives, _old), new PresenceTrigger(PresenceEvent.Leaves)],
            new AnyCondition([new NotCondition(new PresenceCondition(PresenceState.Home, _old)), new PresenceCondition(PresenceState.Away, _other)]),
            []);
        var moved = AutomationReferences.Remap(definition, new Dictionary<Guid, Guid> { [_old] = _new });
        CapabilityJson.Serialize(moved).ShouldBe(CapabilityJson.Serialize(definition).Replace(_old.ToString(), _new.ToString(), StringComparison.Ordinal));
    }
}
