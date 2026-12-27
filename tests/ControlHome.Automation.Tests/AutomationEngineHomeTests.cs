using ControlHome.Domain.Automations;
using ControlHome.Domain.Homes;

namespace ControlHome.Automation.Tests;

/// <summary>Home modes and presence.</summary>
public sealed partial class AutomationEngineTests
{
    private static readonly Guid _ana = Guid.NewGuid();
    private static readonly Guid _bia = Guid.NewGuid();

    private static readonly PresenceTrigger _anaArrives = new(PresenceEvent.Arrives, _ana);

    [Fact]
    public async Task Runs_when_the_mode_changes_to_the_chosen_one()
    {
        await StartAsync(Make([new ModeTrigger(HomeMode.Night)], [LampOn]), Make([new ModeTrigger()], [new NotifyAction("any")]));
        SetMode(HomeMode.Away);
        await RunAsync(0);
        SetMode(HomeMode.Night);
        await RunAsync(2);
        _actions.Names.Order().ShouldBe(["any", "any", "on"]);
        _store.Runs.Select(r => r.GetTrace()!.Trigger.Mode).ShouldContain(HomeMode.Night);
    }

    [Fact]
    public async Task Tells_apart_a_person_and_the_household()
    {
        People((_ana, PresenceState.Away), (_bia, PresenceState.Home));
        await StartAsync(
            Make([_anaArrives], [new NotifyAction("ana")]),
            Make([new PresenceTrigger(PresenceEvent.Arrives)], [new NotifyAction("first")]),
            Make([new PresenceTrigger(PresenceEvent.Leaves)], [new NotifyAction("last")]));

        Move(_ana, PresenceState.Home);
        await RunAsync(0);
        Move(_ana, PresenceState.Away);
        Move(_bia, PresenceState.Away);
        await RunAsync(1);
        Move(_bia, PresenceState.Home);
        await RunAsync(2);
        await SettleAsync();

        _actions.Names.ShouldBe(["ana", "last", "first"]);
        _store.Runs[0].GetTrace()!.LookedAt.ShouldBe([_ana]);
        _store.Runs[1].GetTrace()!.LookedAt.ShouldBe([_ana, _bia]);
    }

    [Fact]
    public async Task A_state_that_becomes_known_is_not_a_movement()
    {
        People((_ana, PresenceState.Unknown));
        await StartAsync(Make([_anaArrives, new PresenceTrigger(PresenceEvent.Leaves), new PresenceTrigger(PresenceEvent.Arrives)], [LampOn]));
        Move(_ana, PresenceState.Home);
        Move(_ana, PresenceState.Unknown);
        Move(_ana, PresenceState.Away);
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task Conditions_know_the_mode_and_who_is_home()
    {
        People((_ana, PresenceState.Home), (_bia, PresenceState.Unknown));
        await StartAsync(Make([DoorOpens], [LampOn], new AllCondition([
            new ModeCondition(HomeMode.Home),
            new PresenceCondition(PresenceState.Home),
            new NotCondition(new PresenceCondition(PresenceState.Away, _bia))])));
        await ToggleDoorAsync();

        // Nobody knows where Bia is, so "not away" is unknown too.
        var unknown = await RunAsync(0);
        unknown.Status.ShouldBe(AutomationRunStatuses.ConditionsNotMet);
        unknown.GetTrace()!.Condition!.Result.ShouldBeNull();
        unknown.GetTrace()!.LookedAt.ShouldBe([_ana, _bia]);

        People((_ana, PresenceState.Home), (_bia, PresenceState.Home));
        await ToggleDoorAsync();
        (await RunAsync(1)).Status.ShouldBe(AutomationRunStatuses.Completed);
        _actions.Calls.Single().Context.LookedAt.ShouldBe([_ana, _bia]);
    }

    [Fact]
    public async Task Somebody_who_does_not_share_is_unknown()
    {
        await StartAsync(Make([DoorOpens], [LampOn], new PresenceCondition(PresenceState.Away)));
        await ToggleDoorAsync();
        var run = await RunAsync(0);
        run.Status.ShouldBe(AutomationRunStatuses.ConditionsNotMet);
        run.GetTrace()!.UsesPresence.ShouldBeTrue();
        run.GetTrace()!.Condition!.Presence.ShouldBe(PresenceState.Unknown);
    }

    [Fact]
    public async Task Only_a_device_can_prove_an_arrival_to_an_approved_automation()
    {
        People((_ana, PresenceState.Away));
        await StartAsync(Make([_anaArrives], [LampOn]) with { AllowSafetyCritical = true });

        Move(_ana, PresenceState.Home, byHand: true);
        await RunAsync(0);
        Move(_ana, PresenceState.Away);
        Move(_ana, PresenceState.Home);
        await RunAsync(1);

        _actions.Calls.Select(c => c.Context.AllowSafetyCritical).ShouldBe([false, true]);
        _store.Runs[0].GetTrace()!.Trigger.ByHand.ShouldBeTrue();
    }

    [Fact]
    public async Task Neither_the_mode_nor_a_condition_set_by_hand_carries_an_approval()
    {
        People((_ana, PresenceState.Home));
        await StartAsync(
            Make([new ModeTrigger(HomeMode.Home)], [new NotifyAction("mode")]) with { AllowSafetyCritical = true },
            Make([DoorOpens], [new NotifyAction("door")], new PresenceCondition(PresenceState.Home)) with { AllowSafetyCritical = true });
        SetMode(HomeMode.Home);
        await RunAsync(0);
        await ToggleDoorAsync();
        await RunAsync(1);
        _states.Home = _states.Home with { People = [new PersonReading(_ana, PresenceState.Home, ByHand: true)] };
        await ToggleDoorAsync();
        await RunAsync(2);

        _actions.Calls.Select(c => (c.What, c.Context.AllowSafetyCritical)).ShouldBe([("mode", false), ("door", true), ("door", false)]);
    }

    [Fact]
    public async Task Modes_that_set_each_other_are_stopped()
    {
        // The mode changes after the run: during a run, "single" ignores it and the loop ends by itself.
        await StartAsync(
            Make([new ModeTrigger(HomeMode.Home)], [new ModeAction(HomeMode.Night)]),
            Make([new ModeTrigger(HomeMode.Night)], [new ModeAction(HomeMode.Home)]));
        SetMode(HomeMode.Home);
        for (var i = 0; i <= AutomationEngine.MaxDepth; i++)
        {
            (await RunAsync(i)).Status.ShouldBe(AutomationRunStatuses.Completed);
            await SettleAsync();
            SetMode(i % 2 == 0 ? HomeMode.Night : HomeMode.Home);
        }

        await EventuallyAsync(() => _store.Runs.Any(r => r.Status == AutomationRunStatuses.Refused));
        await SettleAsync();
        _store.Runs.Count.ShouldBe(AutomationEngine.MaxDepth + 2);
        _store.Runs[^1].Code.ShouldBe(AutomationCodes.LoopDetected);
    }

    private void SetMode(HomeMode mode)
    {
        _states.Home = _states.Home with { Mode = mode };
        _engine.OnHomeChange(new ModeChange(mode));
    }

    private void People(params (Guid Id, PresenceState State)[] people) =>
        _states.Home = _states.Home with { People = [.. people.Select(p => new PersonReading(p.Id, p.State, false))] };

    private void Move(Guid person, PresenceState state, bool byHand = false)
    {
        var before = _states.Home;
        var after = before with { People = [.. before.People.Select(p => p.Id == person ? p with { State = state, ByHand = byHand } : p)] };
        _states.Home = after;
        _engine.OnHomeChange(new PresenceChange(person, before, after));
    }
}
