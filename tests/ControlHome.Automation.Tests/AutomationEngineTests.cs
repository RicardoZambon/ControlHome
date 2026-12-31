using System.Diagnostics;
using System.Globalization;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace ControlHome.Automation.Tests;

public sealed partial class AutomationEngineTests : IAsyncDisposable
{
    private static readonly AttributeRef _door = new(Guid.NewGuid(), "contact", "open");
    private static readonly AttributeRef _lamp = new(Guid.NewGuid(), "onOff", "on");
    private static readonly AttributeRef _power = new(Guid.NewGuid(), "power", "watts");

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-01-10T12:00:00Z", CultureInfo.InvariantCulture));
    private readonly FakeStates _states = new();
    private readonly FakeStore _store = new();
    private readonly FakeActions _actions = new();
    private readonly AutomationEngine _engine;

    public AutomationEngineTests()
    {
        _engine = new AutomationEngine(_store, _states, _actions, _time, NullLogger<AutomationEngine>.Instance);
        _states.Set(_door, StateValue.False);
        _states.Set(_lamp, StateValue.False);
        _states.Set(_power, StateValue.Number(0));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StateTrigger DoorOpens => new(_door.EndpointId, "contact", "open", To: StateValue.True);

    private static CommandAction LampOn => new(_lamp.EndpointId, "onOff", "on");

    public ValueTask DisposeAsync() => _engine.DisposeAsync();

    [Fact]
    public async Task Runs_a_time_trigger_once_and_again_the_next_day()
    {
        await StartAsync(Make([new TimeTrigger("18:00")], [LampOn]));

        await AdvanceAsync(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        _store.Runs.ShouldBeEmpty();
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        var run = await RunAsync(0);
        run.Status.ShouldBe(AutomationRunStatuses.Completed);
        run.GetTrace()!.Trigger.Type.ShouldBe(TimeTrigger.Type);
        run.GetTrace()!.Steps.Single().Status.ShouldBe(StepStatuses.Done);

        await AdvanceAsync(TimeSpan.FromHours(23));
        _store.Runs.Count.ShouldBe(1);
        await AdvanceAsync(TimeSpan.FromHours(1));
        await RunAsync(1);
    }

    [Fact]
    public async Task Skips_a_time_trigger_that_is_too_late_but_not_one_a_little_late()
    {
        await StartAsync(Make([new TimeTrigger("13:00")], [LampOn]), Make([new TimeTrigger("14:50")], [new NotifyAction("late")]));
        await AdvanceAsync(TimeSpan.FromHours(3));

        await RunAsync(0);
        _actions.Names.ShouldBe(["late"]);
    }

    [Fact]
    public async Task Triggers_due_together_start_one_run()
    {
        await StartAsync(Make([new TimeTrigger("13:00"), new TimeTrigger("13:00", [Weekday.Saturday])], [LampOn]));
        await AdvanceAsync(TimeSpan.FromHours(1));
        await RunAsync(0);
        await SettleAsync();
        _store.Runs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Does_not_run_again_after_a_reload_or_a_restart_in_the_same_minute()
    {
        var automation = Make([new TimeTrigger("13:00")], [LampOn]);
        await StartAsync(automation);
        await AdvanceAsync(TimeSpan.FromHours(1));
        await RunAsync(0);

        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, [automation with { Version = 2 }]);
        await _engine.ReloadAsync(Token);
        await _engine.StopAsync();
        await _engine.StartAsync(Token);
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        await SettleAsync();
        _store.Runs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_new_time_zone_moves_the_timers()
    {
        await StartAsync(Make([new TimeTrigger("18:00")], [LampOn]));
        _store.Snapshot = _store.Snapshot with { Home = new HomeSettings(TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"), null, null) };
        await _engine.ReloadAsync(Token);

        // 18:00 in Tokyo is 09:00 UTC, tomorrow.
        await AdvanceAsync(TimeSpan.FromHours(6));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
        await AdvanceAsync(TimeSpan.FromHours(15));
        await RunAsync(0);
    }

    [Fact]
    public async Task Runs_on_a_state_change_and_records_unmet_conditions()
    {
        await StartAsync(Make([DoorOpens], [LampOn], new StateCondition(_lamp.EndpointId, "onOff", "on", StateValue.False)));
        Change(_door, StateValue.True);
        (await RunAsync(0)).Status.ShouldBe(AutomationRunStatuses.Completed);

        Change(_door, StateValue.False);
        _states.Set(_lamp, StateValue.True);
        Change(_door, StateValue.True);
        var second = await RunAsync(1);
        second.Status.ShouldBe(AutomationRunStatuses.ConditionsNotMet);
        second.GetTrace()!.Condition!.Actual.ShouldBe(StateValue.True);
        _actions.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Waits_until_the_state_held_long_enough()
    {
        await StartAsync(Make([DoorOpens with { ForSeconds = 600 }], [LampOn]));
        Change(_door, StateValue.True);
        await AdvanceAsync(TimeSpan.FromMinutes(9));
        Change(_door, StateValue.False);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        Change(_door, StateValue.True);
        await AdvanceAsync(TimeSpan.FromMinutes(9));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await RunAsync(0);
    }

    [Fact]
    public async Task A_wait_for_any_value_starts_again_with_each_value()
    {
        await StartAsync(Make([new StateTrigger(_power.EndpointId, "power", "watts", ForSeconds: 60)], [LampOn]));
        Change(_power, StateValue.Number(1));
        await AdvanceAsync(TimeSpan.FromSeconds(50));
        Change(_power, StateValue.Number(2));
        await AdvanceAsync(TimeSpan.FromSeconds(50));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
        await AdvanceAsync(TimeSpan.FromSeconds(10));
        (await RunAsync(0)).GetTrace()!.Trigger.Value.ShouldBe(StateValue.Number(2));
    }

    [Fact]
    public async Task A_threshold_wait_survives_other_values_in_the_range()
    {
        await StartAsync(Make([new ThresholdTrigger(_power.EndpointId, "power", "watts", Below: 5, ForSeconds: 60)], [LampOn]));
        Change(_power, StateValue.Number(500));
        Change(_power, StateValue.Number(3));
        await AdvanceAsync(TimeSpan.FromSeconds(40));
        Change(_power, StateValue.Number(2));
        await AdvanceAsync(TimeSpan.FromSeconds(20));
        await RunAsync(0);
    }

    [Fact]
    public async Task A_wait_continues_after_a_restart_once_the_device_confirms()
    {
        _states.Set(_door, StateValue.True, _time.GetUtcNow() - TimeSpan.FromMinutes(4), restored: true);
        await StartAsync(Make([DoorOpens with { ForSeconds = 300 }], [LampOn]));
        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();

        _states.Set(_door, StateValue.True, _time.GetUtcNow() - TimeSpan.FromMinutes(5));
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        await RunAsync(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_wait_from_before_a_restart_opens_nothing(bool restarted)
    {
        // What started it is not known any more: it may have been somebody's "I am home" by hand.
        _states.Set(_door, StateValue.Bool(restarted), _time.GetUtcNow());
        await StartAsync(Make([DoorOpens with { ForSeconds = 60 }], [new NotifyAction("open")]) with { AllowSafetyCritical = true });
        if (!restarted)
        {
            Change(_door, StateValue.True);
        }

        await AdvanceAsync(TimeSpan.FromSeconds(61));
        await RunAsync(0);
        var context = _actions.Calls.ShouldHaveSingleItem().Context;
        (context.AllowSafetyCritical, context.Unproven).ShouldBe((!restarted, restarted));
    }

    [Fact]
    public async Task A_wait_that_ended_while_the_app_was_down_is_not_replayed()
    {
        _states.Set(_door, StateValue.True, _time.GetUtcNow() - TimeSpan.FromMinutes(6));
        await StartAsync(Make([DoorOpens with { ForSeconds = 300 }], [LampOn]));
        await AdvanceAsync(TimeSpan.FromHours(1));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task Steps_run_in_order_and_a_failure_stops_the_run()
    {
        _actions.OnCall = (what, _, _) => Task.FromResult(what == "b" ? ActionResult.Failed("x.y") : ActionResult.Done);
        await StartAsync(Make([DoorOpens], [new NotifyAction("a"), new CommandAction(_lamp.EndpointId, "c", "b"), new NotifyAction("c")]));
        Change(_door, StateValue.True);

        var run = await RunAsync(0);
        run.Status.ShouldBe(AutomationRunStatuses.Failed);
        run.Code.ShouldBe("x.y");
        run.GetTrace()!.Steps.Select(s => s.Status).ShouldBe([StepStatuses.Done, StepStatuses.Failed]);
        _actions.Names.ShouldBe(["a", "b"]);
    }

    [Fact]
    public async Task A_step_may_fail_without_stopping_the_run()
    {
        _actions.OnCall = (what, _, _) => what == "b" ? throw new InvalidOperationException("boom") : Task.FromResult(ActionResult.Done);
        await StartAsync(Make([DoorOpens], [new CommandAction(_lamp.EndpointId, "c", "b") { ContinueOnError = true }, new NotifyAction("c")]));
        Change(_door, StateValue.True);

        var run = await RunAsync(0);
        run.Status.ShouldBe(AutomationRunStatuses.Partial);
        run.Code.ShouldBe(AutomationCodes.StepFailed);
        _actions.Names.ShouldBe(["b", "c"]);
    }

    [Fact]
    public async Task Single_mode_ignores_a_trigger_during_a_run()
    {
        await StartAsync(Make([DoorOpens], [new DelayAction(60), LampOn]));
        await ToggleDoorAsync();
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        await ToggleDoorAsync();
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        await RunAsync(0);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        await SettleAsync();
        _store.Runs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Restart_mode_stops_the_run_and_starts_again()
    {
        await StartAsync(Make([DoorOpens], [new DelayAction(60), LampOn], mode: RunMode.Restart));
        await ToggleDoorAsync();
        await AdvanceAsync(TimeSpan.FromSeconds(30));
        await ToggleDoorAsync();
        (await RunAsync(0)).Status.ShouldBe(AutomationRunStatuses.Interrupted);
        await EventuallyAsync(() => _store.Runs.Count == 2);
        await AdvanceAsync(TimeSpan.FromSeconds(40));
        await SettleAsync();
        _actions.Calls.ShouldBeEmpty();
        await AdvanceAsync(TimeSpan.FromSeconds(20));
        (await RunAsync(1)).Status.ShouldBe(AutomationRunStatuses.Completed);
        _actions.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_edit_stops_the_active_run_but_an_unrelated_reload_does_not()
    {
        var automation = Make([DoorOpens], [new DelayAction(60), LampOn]);
        await StartAsync(automation);
        await ToggleDoorAsync();
        await _engine.ReloadAsync(Token);
        await SettleAsync();
        _store.Runs.Single().Status.ShouldBe(AutomationRunStatuses.Running);

        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, [automation with { Version = 2, Enabled = false }]);
        await _engine.ReloadAsync(Token);
        (await RunAsync(0)).Status.ShouldBe(AutomationRunStatuses.Interrupted);
        await ToggleDoorAsync();
        await SettleAsync();
        _store.Runs.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Stopping_records_the_active_runs_as_interrupted()
    {
        await StartAsync(Make([DoorOpens], [new DelayAction(60)]));
        await ToggleDoorAsync();
        await _engine.StopAsync();
        _store.Runs.Single().Status.ShouldBe(AutomationRunStatuses.Interrupted);
        (await _engine.RunAsync(_store.Snapshot.Automations[0], "ana", Token)).Status.ShouldBe(ManualRunStatus.Unavailable);
    }

    [Fact]
    public async Task Clearing_forgets_everything_and_keeps_running()
    {
        await StartAsync(Make([DoorOpens], [LampOn]));
        await _engine.ClearAsync();
        await ToggleDoorAsync();
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
        await _engine.ReloadAsync(Token);
        await ToggleDoorAsync();
        await RunAsync(0);
    }

    [Fact]
    public async Task Two_automations_that_cause_each_other_are_stopped()
    {
        // Each run changes the endpoint the other one listens to. The device answers after the run: during a run, "single"
        // ignores the answer and the loop ends by itself.
        await StartAsync(
            Make([new StateTrigger(_door.EndpointId, "contact", "open")], [new CommandAction(_lamp.EndpointId, "onOff", "ping")]),
            Make([new StateTrigger(_lamp.EndpointId, "onOff", "on")], [new CommandAction(_door.EndpointId, "contact", "pong")]));
        Change(_door, StateValue.True);

        for (var i = 0; i <= AutomationEngine.MaxDepth; i++)
        {
            (await RunAsync(i)).Status.ShouldBe(AutomationRunStatuses.Completed);
            await SettleAsync();
            Flip(i % 2 == 0 ? _lamp : _door);
        }

        await EventuallyAsync(() => _store.Runs.Any(r => r.Status == AutomationRunStatuses.Refused));
        await SettleAsync();
        _store.Runs.Count(r => r.Status == AutomationRunStatuses.Completed).ShouldBe(AutomationEngine.MaxDepth + 1);
        _store.Runs.Single(r => r.Status == AutomationRunStatuses.Refused).Code.ShouldBe(AutomationCodes.LoopDetected);
        _store.Disabled.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_motion_sensor_next_to_the_light_is_never_a_loop()
    {
        // One device: the light, and the sensor that switches it on.
        var motion = new AttributeRef(_lamp.EndpointId, "motion", "motion");
        _states.Set(motion, StateValue.False);
        await StartAsync(Make([new StateTrigger(motion.EndpointId, "motion", "motion", To: StateValue.True)], [LampOn]));
        for (var i = 0; i < AutomationEngine.MaxDepth + 3; i++)
        {
            Change(motion, StateValue.True);
            (await RunAsync(i)).Status.ShouldBe(AutomationRunStatuses.Completed);
            await SettleAsync();
            Change(motion, StateValue.False);
            await AdvanceAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Before_a_safety_critical_command_only_a_confirmed_value_of_a_connected_device_counts(bool restored, bool online)
    {
        _states.Set(_door, StateValue.False, restored: restored, online: online);
        var closed = new NotCondition(new StateCondition(_door.EndpointId, "contact", "open", StateValue.True));
        await StartAsync(
            Make([new TimeTrigger("13:00")], [LampOn], closed) with { AllowSafetyCritical = true },
            Make([new TimeTrigger("14:00")], [LampOn], closed));

        await AdvanceAsync(TimeSpan.FromHours(1));
        (await RunAsync(0)).Status.ShouldBe(AutomationRunStatuses.ConditionsNotMet);
        await AdvanceAsync(TimeSpan.FromHours(1));
        (await RunAsync(1)).Status.ShouldBe(AutomationRunStatuses.Completed, "a lamp may follow the last known value");

        _states.Set(_door, StateValue.False);
        await AdvanceAsync(TimeSpan.FromHours(23));
        (await RunAsync(2)).Status.ShouldBe(AutomationRunStatuses.Completed);
    }

    [Fact]
    public async Task A_new_name_does_not_stop_a_wait()
    {
        var hot = Make([new ThresholdTrigger(_power.EndpointId, "power", "watts", Above: 100, ForSeconds: 600)], [LampOn]);
        await StartAsync(hot);
        Change(_power, StateValue.Number(150));
        await AdvanceAsync(TimeSpan.FromMinutes(5));

        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, [hot with { Name = "Freezer", Version = 2 }]);
        await _engine.ReloadAsync(Token);
        await AdvanceAsync(TimeSpan.FromMinutes(5));
        await RunAsync(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_wait_ends_when_the_triggers_change_or_the_automation_was_off(bool changed)
    {
        var hot = Make([new ThresholdTrigger(_power.EndpointId, "power", "watts", Above: 100, ForSeconds: 600)], [LampOn]);
        await StartAsync(hot);
        Change(_power, StateValue.Number(150));
        await SettleAsync();
        var other = Make([new ThresholdTrigger(_power.EndpointId, "power", "watts", Above: 120, ForSeconds: 600)], [LampOn]);
        foreach (var next in changed
            ? new[] { other with { Id = hot.Id, Version = 2 } }
            : [hot with { Enabled = false, Version = 2 }, hot with { Version = 3 }])
        {
            _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, [next]);
            await _engine.ReloadAsync(Token);
        }

        await AdvanceAsync(TimeSpan.FromMinutes(11));
        _store.Runs.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_run_by_hand_that_was_waiting_is_recorded_when_the_protection_acts()
    {
        var release = new TaskCompletionSource();
        _actions.OnCall = async (_, _, _) =>
        {
            await release.Task;
            return ActionResult.Done;
        };
        var busy = Make([DoorOpens], [LampOn], mode: RunMode.Restart);
        await StartAsync(busy);
        for (var i = 0; i < AutomationEngine.MaxStartsPerWindow; i++)
        {
            await ToggleDoorAsync();
        }

        var manual = await _engine.RunAsync(busy, "ana", Token);
        manual.Status.ShouldBe(ManualRunStatus.Started);
        await ToggleDoorAsync();
        release.SetResult();
        await EventuallyAsync(() => _store.Runs.Any(r => r.Id == manual.RunId));
        _store.Runs.Single(r => r.Id == manual.RunId).Status.ShouldBe(AutomationRunStatuses.Interrupted);
    }

    [Fact]
    public async Task Button_presses_are_never_a_loop_even_when_the_run_controls_the_same_device()
    {
        var button = new AttributeRef(_lamp.EndpointId, "button", "press");
        await StartAsync(Make([new StateTrigger(button.EndpointId, "button", "press")], [LampOn]));
        for (var i = 0; i < AutomationEngine.MaxDepth + 3; i++)
        {
            Press(button, _time.GetUtcNow());
            (await RunAsync(i)).Status.ShouldBe(AutomationRunStatuses.Completed);
            await AdvanceAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task A_button_press_that_arrives_much_later_is_ignored()
    {
        var button = new AttributeRef(_lamp.EndpointId, "button", "press");
        await StartAsync(Make([new StateTrigger(button.EndpointId, "button", "press")], [LampOn]));
        Press(button, _time.GetUtcNow() - TimeSpan.FromHours(2));
        await SettleAsync();
        _store.Runs.ShouldBeEmpty();
        Press(button, _time.GetUtcNow() - TimeSpan.FromSeconds(30));
        await RunAsync(0);
    }

    [Fact]
    public async Task A_clock_set_back_neither_silences_the_schedule_nor_counts_old_starts()
    {
        var time = new SettableTime(DateTimeOffset.Parse("2026-01-13T17:59:00Z", CultureInfo.InvariantCulture));
        await using var engine = new AutomationEngine(_store, _states, _actions, time, NullLogger<AutomationEngine>.Instance);
        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, [Make([new TimeTrigger("18:00"), DoorOpens], [LampOn])]);
        await engine.StartAsync(Token);
        for (var i = 0; i < AutomationEngine.MaxStartsPerWindow; i++)
        {
            Open();
            await EventuallyAsync(() => _store.Runs.Count(r => r.FinishedAtUtc is not null) == i + 1);
            await engine.WhenHandledAsync();
        }

        // Three days back: one more start is fine, and 18:00 comes on the corrected day.
        time.Now = DateTimeOffset.Parse("2026-01-10T17:59:30Z", CultureInfo.InvariantCulture);
        Open();
        await EventuallyAsync(() => _store.Runs.Count(r => r.FinishedAtUtc is not null) == AutomationEngine.MaxStartsPerWindow + 1);
        _store.Disabled.ShouldBeEmpty();
        await engine.WhenHandledAsync();
        time.Now = DateTimeOffset.Parse("2026-01-10T18:00:01Z", CultureInfo.InvariantCulture);
        await engine.WhenHandledAsync();
        await EventuallyAsync(() => _store.Runs.Count(r => r.GetTrace()!.Trigger.Type == TimeTrigger.Type) == 1);

        void Open() => engine.OnChanges([new AttributeChange(_door, StateValue.False, StateValue.True, time.Now)]);
    }

    [Fact]
    public async Task An_automation_that_starts_too_often_is_switched_off()
    {
        var automation = Make([DoorOpens], [new NotifyAction("open")]);
        await StartAsync(automation);
        for (var i = 1; i <= AutomationEngine.MaxStartsPerWindow; i++)
        {
            await ToggleDoorAsync();
            await RunAsync(i - 1);
            await _engine.WhenHandledAsync();
        }

        _store.Disabled.ShouldBeEmpty();
        await ToggleDoorAsync();
        await EventuallyAsync(() => !_store.Disabled.IsEmpty);
        _store.Disabled.Single().ShouldBe((automation.Id, AutomationCodes.TooManyRuns));
        await ToggleDoorAsync();
        await SettleAsync();
        _actions.Calls.Count.ShouldBe(AutomationEngine.MaxStartsPerWindow);
    }

    [Fact]
    public async Task A_manual_run_skips_the_conditions_and_works_when_disabled()
    {
        var automation = Make([DoorOpens], [LampOn], new StateCondition(_lamp.EndpointId, "onOff", "on", StateValue.True)) with { Enabled = false };
        await StartAsync(automation);
        var result = await _engine.RunAsync(automation with { AllowSafetyCritical = true }, "ana", Token);
        result.Status.ShouldBe(ManualRunStatus.Started);

        var run = await RunAsync(0);
        run.Id.ShouldBe(result.RunId);
        run.GetTrace()!.Trigger.ShouldBe(new TriggerTrace(TriggerTrace.Manual, By: "ana"));
        _actions.Calls.Single().Context.AllowSafetyCritical.ShouldBeTrue();
    }

    [Fact]
    public async Task A_manual_run_is_refused_while_one_is_active()
    {
        var automation = Make([DoorOpens], [new DelayAction(60)]);
        await StartAsync(automation);
        (await _engine.RunAsync(automation, "ana", Token)).Status.ShouldBe(ManualRunStatus.Started);
        (await _engine.RunAsync(automation, "ana", Token)).Status.ShouldBe(ManualRunStatus.AlreadyRunning);
    }

    [Fact]
    public async Task A_failed_load_keeps_the_automations_and_is_retried()
    {
        await StartAsync(Make([DoorOpens], [LampOn]));
        _store.OnLoad = () => throw new InvalidOperationException("database down");
        await _engine.ReloadAsync(Token);
        await ToggleDoorAsync();
        await RunAsync(0);

        _store.OnLoad = null;
        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, []);
        await _engine.WhenHandledAsync();
        await AdvanceAsync(TimeSpan.FromSeconds(10));
        await EventuallyAsync(() => _store.Loads == 3);
        await SettleAsync();
        await ToggleDoorAsync();
        await SettleAsync();
        _store.Runs.Count.ShouldBe(1);
    }

    private static AutomationSnapshot Make(
        IReadOnlyList<AutomationTrigger> triggers,
        IReadOnlyList<AutomationAction> actions,
        AutomationCondition? condition = null,
        RunMode mode = RunMode.Single) =>
        new(Guid.NewGuid(), "test", true, 1, false, new AutomationDefinition(triggers, condition, actions, mode));

    private async Task StartAsync(params AutomationSnapshot[] automations)
    {
        _store.Snapshot = new EngineSnapshot(HomeSettings.Utc, automations);
        await _engine.StartAsync(Token);
    }

    private async Task AdvanceAsync(TimeSpan delta)
    {
        // Let what came before arm its timers first.
        await SettleAsync();
        _time.Advance(delta);
        await SettleAsync();
    }

    private void Press(AttributeRef button, DateTimeOffset at) =>
        _engine.OnChanges([new AttributeChange(button, null, StateValue.String("single"), at, IsEvent: true)]);

    /// <summary>A clock that can go back (<see cref="FakeTimeProvider"/> cannot); its timers are real.</summary>
    private sealed class SettableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private void Change(AttributeRef attribute, StateValue value)
    {
        var previous = _states.Find(attribute)?.Value;
        _states.Set(attribute, value, _time.GetUtcNow());
        _engine.OnChanges([new AttributeChange(attribute, previous, value, _time.GetUtcNow())]);
    }

    private void Flip(AttributeRef attribute) => Change(attribute, StateValue.Bool(_states.Find(attribute)!.Value.B != true));

    private async Task ToggleDoorAsync()
    {
        Change(_door, StateValue.False);
        Change(_door, StateValue.True);
        await SettleAsync();
    }

    private async Task<AutomationRun> RunAsync(int index)
    {
        await EventuallyAsync(() => _store.Runs.Count > index && _store.Runs[index].Status != AutomationRunStatuses.Running);
        return _store.Runs[index];
    }

    /// <summary>Handles everything queued, and gives the runs a moment to go on.</summary>
    private async Task SettleAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            await _engine.WhenHandledAsync();
            await Task.Delay(5, Token);
        }
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "It did not happen in time.");
            await Task.Delay(5, Token);
        }
    }
}
