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

    private static List<string> Check(string command, AutomationTrigger trigger, AutomationCondition? condition = null)
    {
        var definition = CapabilityCatalog.All.Single(c => c.Id == CapabilityIds.Lock);
        var facts = new AutomationChecker.Facts(
            new Dictionary<Guid, AutomationChecker.EndpointFacts>
            {
                [_lock] = new(
                    DeviceClasses.Lock,
                    false,
                    new Dictionary<string, AutomationChecker.CapabilityFacts> { [CapabilityIds.Lock] = new(definition, null) }),
            },
            new Dictionary<Guid, IReadOnlyList<SceneCommand>>(),
            new Dictionary<Guid, bool> { [_person] = true },
            hasLocation: true);
        return
        [
            .. facts.CheckAutomation(new([trigger], condition, [new CommandAction(_lock, CapabilityIds.Lock, command)]), allowSafetyCritical: true)
                .Problems.Select(p => p.Code),
        ];
    }
}
