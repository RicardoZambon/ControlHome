using ControlHome.Application.Automations;
using ControlHome.Application.Common;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Homes;

namespace ControlHome.Infrastructure.Tests.Safety;

/// <summary>What may never lead to a safety-critical command, also when an Admin approves it.</summary>
public sealed class AutomationSafetyRulesTests
{
    private static readonly Guid _lock = Guid.NewGuid();
    private static readonly Guid _person = Guid.NewGuid();
    private static readonly TimeTrigger _time = new("03:00");

    [Fact]
    public void A_named_person_may_open_the_door_when_an_admin_approves_it()
    {
        Check("unlock", new PresenceTrigger(PresenceEvent.Arrives, _person), new PresenceCondition(PresenceState.Home, _person)).ShouldBeEmpty();
    }

    [Fact]
    public void The_mode_and_the_household_open_nothing()
    {
        Check("unlock", new ModeTrigger(HomeMode.Home)).ShouldBe([ErrorCodes.AutomationsModeNotSafetyCritical]);
        Check("unlock", _time, new NotCondition(new ModeCondition(HomeMode.Away))).ShouldBe([ErrorCodes.AutomationsModeNotSafetyCritical]);
        Check("unlock", new PresenceTrigger(PresenceEvent.Arrives)).ShouldBe([ErrorCodes.AutomationsPersonRequired]);
        Check("unlock", _time, new AnyCondition([new PresenceCondition(PresenceState.Home)])).ShouldBe([ErrorCodes.AutomationsPersonRequired]);
    }

    [Fact]
    public void Locking_is_never_restricted()
    {
        Check("lock", new ModeTrigger(HomeMode.Away), new PresenceCondition(PresenceState.Away)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_control_that_asks_for_the_pin_follows_the_rules_of_a_door(bool requiresPin)
    {
        string[] Refused(string code) => requiresPin ? [code] : [];

        Relay(new ModeTrigger(HomeMode.Home)).ShouldBe(Refused(ErrorCodes.AutomationsModeNotSafetyCritical));
        Relay(new PresenceTrigger(PresenceEvent.Arrives)).ShouldBe(Refused(ErrorCodes.AutomationsPersonRequired));
        Relay(_time, allow: false).ShouldBe(Refused(ErrorCodes.AutomationsSafetyPermissionRequired));
        Relay(new PresenceTrigger(PresenceEvent.Arrives, _person)).ShouldBeEmpty();

        List<string> Relay(AutomationTrigger trigger, bool allow = true) =>
            Check("turnOn", trigger, null, CapabilityIds.Switch, DeviceClasses.Switch, requiresPin, allow);
    }

    private static List<string> Check(
        string command,
        AutomationTrigger trigger,
        AutomationCondition? condition = null,
        string capability = CapabilityIds.Lock,
        string deviceClass = DeviceClasses.Lock,
        bool requiresPin = false,
        bool allow = true)
    {
        var definition = CapabilityCatalog.All.Single(c => c.Id == capability);
        var facts = new AutomationChecker.Facts(
            new Dictionary<Guid, AutomationChecker.EndpointFacts>
            {
                [_lock] = new(
                    deviceClass,
                    false,
                    requiresPin,
                    new Dictionary<string, AutomationChecker.CapabilityFacts> { [capability] = new(definition, null) }),
            },
            new Dictionary<Guid, IReadOnlyList<SceneCommand>>(),
            new Dictionary<Guid, bool> { [_person] = true },
            hasLocation: true);
        return
        [
            .. facts.CheckAutomation(new([trigger], condition, [new CommandAction(_lock, capability, command)]), allowSafetyCritical: allow)
                .Problems.Select(p => p.Code),
        ];
    }
}
