using System.Threading.Channels;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using Microsoft.Extensions.Logging;

namespace ControlHome.Automation;

/// <summary>Codes the engine writes into runs.</summary>
public static class AutomationCodes
{
    /// <summary>The run was caused by too many runs in a row.</summary>
    public const string LoopDetected = "automations.loop_detected";

    /// <summary>The automation started too often in a short time and was switched off.</summary>
    public const string TooManyRuns = "automations.too_many_runs";

    /// <summary>A step ended with an unexpected error.</summary>
    public const string StepFailed = "automations.step_failed";
}

/// <summary>What became of a request to run an automation by hand.</summary>
public enum ManualRunStatus
{
    Started,

    /// <summary>A run is active and the automation runs one at a time.</summary>
    AlreadyRunning,

    /// <summary>The engine is stopped or does not know the automation.</summary>
    Unavailable,
}

public sealed record ManualRunResult(ManualRunStatus Status, Guid RunId);

/// <summary>
/// Runs automations. One loop owns all of its state: value changes, timer ticks, new definitions, manual runs and finished
/// runs arrive as messages and are handled one at a time. The runs themselves are tasks beside the loop, so a slow device
/// holds up nothing else. Due timers are handled before each message, so a value that changes after the clock moved never
/// overtakes a trigger that was due earlier.
/// </summary>
public sealed partial class AutomationEngine : IAsyncDisposable
{
    /// <summary>A time or sun trigger that is later than this is skipped (the computer slept, the clock jumped).</summary>
    public static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(15);

    /// <summary>How long a change on a device counts as caused by the run that sent it a command.</summary>
    public static readonly TimeSpan CauseWindow = TimeSpan.FromSeconds(30);

    /// <summary>A button press that arrives later than this is ignored (the vendor's cloud was unreachable).</summary>
    public static readonly TimeSpan MaxEventAge = TimeSpan.FromMinutes(1);

    /// <summary>The clock may go back this much without a new schedule: a small correction must not repeat a time trigger.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);
    public const int MaxDepth = 5;
    public const int MaxStartsPerWindow = 30;

    /// <summary>The home mode in the list of what runs changed, next to the endpoints.</summary>
    private static readonly Guid _modeCause = Guid.Empty;
    private static readonly HashSet<string> _causedByPeople = [CapabilityIds.Motion, CapabilityIds.Occupancy, CapabilityIds.Presence];
    private static readonly TimeSpan _maxSleep = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _reloadRetry = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _unconfirmedRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _stopTimeout = TimeSpan.FromSeconds(5);

    private readonly IAutomationStore _store;
    private readonly IStateReader _states;
    private readonly IActionRunner _actions;
    private readonly TimeProvider _time;
    private readonly ILogger<AutomationEngine> _logger;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    private readonly Lock _causesLock = new();
    private readonly Dictionary<Guid, Cause> _causes = [];

    // Owned by the loop.
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly HashSet<Run> _runs = [];
    private HomeSettings _home = HomeSettings.Utc;
    private long _appliedLoad;
    private long _failedLoad;
    private DateTimeOffset _lastNow;
    private DateTimeOffset? _reloadAt;

    private Channel<Message>? _messages;
    private Task _loop = Task.CompletedTask;
    private ITimer? _timer;
    private long _lastLoad;
    private int _tickQueued;

    public AutomationEngine(
        IAutomationStore store,
        IStateReader states,
        IActionRunner actions,
        TimeProvider time,
        ILogger<AutomationEngine> logger)
    {
        _store = store;
        _states = states;
        _actions = actions;
        _time = time;
        _logger = logger;
    }

    /// <summary>Starts the loop and loads the automations. A failed load is retried in the background.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_messages is not null)
            {
                return;
            }

            var messages = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions { SingleReader = true });

            // Neither the loop nor the runs may keep the caller's context (a request, its user) alive.
            using (ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow())
            {
                _timer = _time.CreateTimer(_ => QueueTick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _loop = Task.Run(() => LoopAsync(messages.Reader), CancellationToken.None);
            }

            Volatile.Write(ref _messages, messages);
        }
        finally
        {
            _lifecycle.Release();
        }

        await ReloadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops every run (recorded as interrupted) and the loop.</summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_messages is not { } messages)
            {
                return;
            }

            messages.Writer.TryWrite(new Clear(NewSource()));
            Volatile.Write(ref _messages, null);
            messages.Writer.TryComplete();
            await _loop.ConfigureAwait(false);
            _timer?.Dispose();
            _timer = null;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Stops every run and forgets all automations; the loop goes on (test reset).</summary>
    public async Task ClearAsync()
    {
        var done = NewSource();
        if (Post(new Clear(done)))
        {
            await done.Task.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Loads the automations again (one was saved, or the home's place or time zone changed) and waits until the new ones are
    /// active. When the load fails, the old ones stay active and it is retried in the background.
    /// </summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _messages) is null)
        {
            return;
        }

        // Loads can overtake each other: only the one that started last counts.
        var number = Interlocked.Increment(ref _lastLoad);
        EngineSnapshot snapshot;
        try
        {
            snapshot = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                LogLoadFailed(ex);
            }

            Post(new LoadFailed(number));
            return;
        }

        var applied = NewSource();
        if (Post(new Loaded(number, snapshot, applied)))
        {
            await applied.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Hands over value changes (never blocks).</summary>
    public void OnChanges(IReadOnlyList<AttributeChange> changes) => Post(new Changes(changes));

    /// <summary>Hands over a new mode or a movement of a person (never blocks).</summary>
    public void OnHomeChange(HomeChange change) => Post(new HomeChanged(change));

    /// <summary>
    /// Runs an automation by hand, enabled or not: its conditions are skipped. It runs exactly <paramref name="automation"/>,
    /// the version the caller checked, with that version's <see cref="AutomationSnapshot.AllowSafetyCritical"/>.
    /// </summary>
    public async Task<ManualRunResult> RunAsync(AutomationSnapshot automation, string by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(automation);
        var result = new TaskCompletionSource<ManualRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        return Post(new Manual(automation, by, result))
            ? await result.Task.WaitAsync(cancellationToken).ConfigureAwait(false)
            : new ManualRunResult(ManualRunStatus.Unavailable, Guid.Empty);
    }

    /// <summary>Completes when everything posted before was handled (tests).</summary>
    public async Task WhenHandledAsync()
    {
        var done = NewSource();
        if (Post(new Sync(done)))
        {
            await done.Task.ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool Post(Message message) => Volatile.Read(ref _messages)?.Writer.TryWrite(message) == true;

    private void QueueTick()
    {
        if (Interlocked.Exchange(ref _tickQueued, 1) == 0 && !Post(new Tick()))
        {
            Volatile.Write(ref _tickQueued, 0);
        }
    }

    private async Task LoopAsync(ChannelReader<Message> messages)
    {
        await foreach (var message in messages.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (message is Tick)
                {
                    Volatile.Write(ref _tickQueued, 0);
                }

                CheckClock();
                FireDue();
                await HandleAsync(message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogMessageFailed(ex, message.GetType().Name);
                message.Fail(ex);
            }

            SetTimer();
        }
    }

    private async Task HandleAsync(Message message)
    {
        switch (message)
        {
            case Changes changes:
                foreach (var change in changes.Items)
                {
                    Apply(change);
                }

                break;
            case HomeChanged changed:
                Apply(changed.Change);
                break;
            case Loaded loaded:
                Apply(loaded);
                loaded.Done.TrySetResult();
                break;
            case LoadFailed failed:
                _failedLoad = Math.Max(_failedLoad, failed.Number);
                _reloadAt = _time.GetUtcNow() + _reloadRetry;
                break;
            case Manual manual:
                manual.Result.TrySetResult(StartManual(manual));
                break;
            case RunFinished finished:
                Finish(finished.Run);
                break;
            case Clear clear:
                await ClearAllAsync().ConfigureAwait(false);
                clear.Done.TrySetResult();
                break;
            case Sync sync:
                sync.Done.TrySetResult();
                break;
        }
    }

    private void Apply(Loaded loaded)
    {
        if (loaded.Number <= _appliedLoad)
        {
            return;
        }

        _appliedLoad = loaded.Number;
        if (loaded.Number > _failedLoad)
        {
            _reloadAt = null;
        }

        var now = _time.GetUtcNow();
        var sameHome = _home.Equals(loaded.Snapshot.Home);
        _home = loaded.Snapshot.Home;

        var ids = loaded.Snapshot.Automations.Select(a => a.Id).ToHashSet();
        foreach (var (id, gone) in _entries.Where(e => !ids.Contains(e.Key)).ToList())
        {
            gone.Active?.Stop();
            _entries.Remove(id);
        }

        foreach (var automation in loaded.Snapshot.Automations)
        {
            if (_entries.TryGetValue(automation.Id, out var known))
            {
                if (IsSame(known.Automation, automation))
                {
                    if (!sameHome)
                    {
                        Schedule(known, now);
                    }

                    continue;
                }

                known.Active?.Stop();
            }

            var entry = new Entry(automation);
            _entries[automation.Id] = entry;
            Schedule(entry, now);
            if (known is { Listening: true } && entry.Listening && SameTriggers(known, entry))
            {
                // Only the name, a condition or an action changed: what is being waited for goes on.
                known.Waits.CopyTo(entry.Waits, 0);
            }
            else
            {
                ResumeWaits(entry, now);
            }
        }
    }

    /// <summary>Nothing changed that a running automation would notice, so its timers and its active run go on.</summary>
    private static bool IsSame(AutomationSnapshot a, AutomationSnapshot b) =>
        a.Version == b.Version
        && a.Enabled == b.Enabled
        && a.AllowSafetyCritical == b.AllowSafetyCritical
        && string.Equals(a.Name, b.Name, StringComparison.Ordinal)
        && string.Equals(CapabilityJson.Serialize(a.Definition), CapabilityJson.Serialize(b.Definition), StringComparison.Ordinal);

    private static bool SameTriggers(Entry a, Entry b) =>
        string.Equals(CapabilityJson.Serialize(a.Triggers), CapabilityJson.Serialize(b.Triggers), StringComparison.Ordinal);

    private void Schedule(Entry entry, DateTimeOffset after)
    {
        for (var i = 0; i < entry.Next.Length; i++)
        {
            entry.Next[i] = entry.Listening ? Automation.Schedule.Next(entry.Triggers[i], after, _home) : null;
        }
    }

    private void ResumeWaits(Entry entry, DateTimeOffset now)
    {
        if (!entry.Listening)
        {
            return;
        }

        for (var i = 0; i < entry.Triggers.Count; i++)
        {
            var trigger = entry.Triggers[i];
            if (!TriggerMatcher.CanResume(trigger)
                || _states.Find(TriggerMatcher.AttributeOf(trigger)!) is not { } reading
                || !TriggerMatcher.Holds(trigger, reading.Value))
            {
                continue;
            }

            var due = reading.LastChangedAtUtc + TriggerMatcher.WaitOf(trigger);
            if (due > now)
            {
                // Who or what started it is not known any more, so it proves nothing.
                entry.Waits[i] = new Wait(due, reading.Value, Origin.Forgotten);
            }
        }
    }

    /// <summary>The clock was set back: times kept from before would block or delay automations until it catches up.</summary>
    private void CheckClock()
    {
        var now = _time.GetUtcNow();
        var back = _lastNow - now;
        _lastNow = now;
        if (back <= ClockTolerance)
        {
            return;
        }

        LogClockSetBack(back);
        foreach (var entry in _entries.Values)
        {
            entry.Starts.Clear();
            Schedule(entry, now);
            for (var i = 0; i < entry.Waits.Length; i++)
            {
                if (entry.Waits[i] is { } wait)
                {
                    entry.Waits[i] = wait with { Due = wait.Due - back };
                }
            }
        }

        lock (_causesLock)
        {
            foreach (var (endpoint, cause) in _causes.ToList())
            {
                _causes[endpoint] = cause with { At = cause.At - back, UnprovenAt = cause.UnprovenAt - back };
            }
        }
    }

    private void Apply(AttributeChange change)
    {
        if (change.IsEvent && _time.GetUtcNow() - change.ObservedAtUtc > MaxEventAge)
        {
            LogOldEvent(change.Attribute.EndpointId);
            return;
        }

        // A command changes values; it never presses a button, and it moves nobody.
        var origin = change.IsEvent || _causedByPeople.Contains(change.Attribute.CapabilityId) ? Origin.Outside : OriginOf(change.Attribute.EndpointId);
        foreach (var entry in _entries.Values.Where(e => e.Listening).ToList())
        {
            int? fired = null;
            for (var i = 0; i < entry.Triggers.Count; i++)
            {
                var trigger = entry.Triggers[i];
                if (TriggerMatcher.AttributeOf(trigger) != change.Attribute)
                {
                    continue;
                }

                var fires = TriggerMatcher.Fires(trigger, change);
                var wait = TriggerMatcher.WaitOf(trigger);
                if (wait == TimeSpan.Zero)
                {
                    fired ??= fires ? i : null;
                }
                else if (fires)
                {
                    entry.Waits[i] = new Wait(_time.GetUtcNow() + wait, change.Value, origin);
                }
                else if (entry.Waits[i] is not null && !StillHolds(trigger, entry.Waits[i]!, change.Value))
                {
                    entry.Waits[i] = null;
                }
            }

            if (fired is { } index)
            {
                Trigger(entry, index, change.Value, origin);
            }
        }
    }

    private void Apply(HomeChange change)
    {
        var origin = change is ModeChange ? OriginOf(_modeCause) : Origin.Outside;
        foreach (var entry in _entries.Values.Where(e => e.Listening).ToList())
        {
            for (var i = 0; i < entry.Triggers.Count; i++)
            {
                if (TriggerMatcher.Fires(entry.Triggers[i], change))
                {
                    Trigger(entry, i, null, origin, change);
                    break;
                }
            }
        }
    }

    /// <summary>A wait for any value is a wait for the value it started with.</summary>
    private static bool StillHolds(AutomationTrigger trigger, Wait wait, StateValue value) =>
        value.Kind != StateValueKind.Null
        && TriggerMatcher.Holds(trigger, value)
        && (trigger is not StateTrigger || value.Equals(wait.Value));

    private void FireDue()
    {
        var now = _time.GetUtcNow();
        if (_reloadAt is { } reloadAt && reloadAt <= now)
        {
            _reloadAt = null;
            _ = Task.Run(() => ReloadAsync(CancellationToken.None));
        }

        foreach (var entry in _entries.Values.Where(e => e.Listening).ToList())
        {
            // Several triggers due together are one reason to run, not several.
            (int Index, StateValue? Value, Origin Origin)? fired = null;
            for (var i = 0; i < entry.Triggers.Count; i++)
            {
                if (entry.Next[i] is { } due && due <= now)
                {
                    entry.Next[i] = Automation.Schedule.Next(entry.Triggers[i], now, _home);
                    if (now - due <= LateLimit)
                    {
                        fired ??= (i, null, Origin.Outside);
                    }
                    else
                    {
                        LogSkipped(entry.Automation.Id, now - due);
                    }
                }

                if (entry.Waits[i] is { } wait && wait.Due <= now)
                {
                    var trigger = entry.Triggers[i];
                    var reading = _states.Find(TriggerMatcher.AttributeOf(trigger)!);
                    if (reading is not null
                        && (reading.Restored || (entry.Automation.AllowSafetyCritical && !reading.IsLive))
                        && StillHolds(trigger, wait, reading.Value))
                    {
                        // The device has not confirmed the value since the app started, or cannot be reached: ask again later.
                        entry.Waits[i] = wait with { Due = now + _unconfirmedRetry };
                        continue;
                    }

                    entry.Waits[i] = null;
                    if (reading is not null && StillHolds(trigger, wait, reading.Value))
                    {
                        fired ??= (i, reading.Value, wait.Origin);
                    }
                }
            }

            if (fired is { } reason)
            {
                Trigger(entry, reason.Index, reason.Value, reason.Origin);
            }
        }
    }

    private void Trigger(Entry entry, int index, StateValue? value, Origin origin, HomeChange? change = null)
    {
        var depth = origin.Depth;
        var automation = entry.Automation;
        if (entry.Active is not null && automation.Definition.Mode == RunMode.Single)
        {
            LogBusy(automation.Id);
            return;
        }

        var now = _time.GetUtcNow();
        var trigger = entry.Triggers[index];
        var attribute = TriggerMatcher.AttributeOf(trigger);
        var trace = new TriggerTrace(TypeOf(trigger), index, attribute?.EndpointId, attribute?.CapabilityId, attribute?.Attribute, value);
        if (change is ModeChange mode)
        {
            trace = trace with { Mode = mode.To };
        }
        else if (change is PresenceChange moved && trigger is PresenceTrigger presence)
        {
            trace = trace with
            {
                Event = presence.Event,
                PersonId = presence.PersonId,
                ByHand = moved.After.IsByHand(presence.PersonId),
                People = moved.After.Counted(presence.PersonId),
            };
        }

        var condition = automation.Definition.Condition is { } tree
            ? ConditionEvaluator.Evaluate(tree, _states, now, _home.Zone, onlyLive: automation.AllowSafetyCritical)
            : null;
        if (condition is { Result: not true })
        {
            SaveUnstarted(automation.Id, AutomationRunStatuses.ConditionsNotMet, null, new RunTrace(trace, condition, [], depth), now);
            return;
        }

        if (depth > MaxDepth)
        {
            LogLoop(automation.Id, depth);
            SaveUnstarted(automation.Id, AutomationRunStatuses.Refused, AutomationCodes.LoopDetected, new RunTrace(trace, condition, [], depth), now);
            return;
        }

        while (entry.Starts.TryPeek(out var oldest) && now - oldest >= RateWindow)
        {
            entry.Starts.Dequeue();
        }

        if (entry.Starts.Count >= MaxStartsPerWindow)
        {
            LogTooManyRuns(automation.Id);
            entry.Listening = false;
            entry.Active?.Stop();
            if (entry.Pending is { } pending)
            {
                SaveInterrupted(pending);
                entry.Pending = null;
            }

            SaveUnstarted(automation.Id, AutomationRunStatuses.Refused, AutomationCodes.TooManyRuns, new RunTrace(trace, condition, [], depth), now);
            _store.Disable(automation, AutomationCodes.TooManyRuns);
            return;
        }

        entry.Starts.Enqueue(now);
        var home = _states.Home;
        var proven = origin.Proven
            && change is not ModeChange
            && !trace.ByHand
            && AutomationReferences.Flatten(automation.Definition.Condition)
                .All(c => c is not ModeCondition && (c is not PresenceCondition presenceCondition || home.IsProven(presenceCondition.PersonId)));
        Launch(entry, new Run(Guid.CreateVersion7(now), entry, automation, trace, condition, depth) { Proven = proven });
    }

    private ManualRunResult StartManual(Manual request)
    {
        if (!_entries.TryGetValue(request.Automation.Id, out var entry))
        {
            return new ManualRunResult(ManualRunStatus.Unavailable, Guid.Empty);
        }

        if (entry.Active is not null && request.Automation.Definition.Mode == RunMode.Single)
        {
            return new ManualRunResult(ManualRunStatus.AlreadyRunning, Guid.Empty);
        }

        var trace = new TriggerTrace(TriggerTrace.Manual, By: request.By);
        var run = new Run(Guid.CreateVersion7(_time.GetUtcNow()), entry, request.Automation, trace, null, 0);
        Launch(entry, run);
        return new ManualRunResult(ManualRunStatus.Started, run.Id);
    }

    /// <summary>Starts the run, or stops the active one and starts it after that one has ended.</summary>
    private void Launch(Entry entry, Run run)
    {
        if (entry.Active is null)
        {
            Start(entry, run);
            return;
        }

        entry.Active.Stop();
        if (entry.Pending is { } replaced)
        {
            SaveInterrupted(replaced);
        }

        entry.Pending = run;
    }

    private void Start(Entry entry, Run run)
    {
        entry.Active = run;
        _runs.Add(run);
        run.StartedAtUtc = _time.GetUtcNow();
        run.Task = Task.Run(() => ExecuteAsync(run));
    }

    private void Finish(Run run)
    {
        _runs.Remove(run);
        run.Dispose();
        var entry = run.Entry;
        if (!ReferenceEquals(entry.Active, run))
        {
            return;
        }

        entry.Active = null;
        if (entry.Pending is { } next)
        {
            entry.Pending = null;
            if (_entries.TryGetValue(run.Automation.Id, out var current) && ReferenceEquals(current, entry))
            {
                Start(entry, next);
            }
            else
            {
                SaveInterrupted(next);
            }
        }
    }

    private async Task ClearAllAsync()
    {
        // Loads that already started belong to the time before.
        _appliedLoad = Interlocked.Read(ref _lastLoad);
        _reloadAt = null;
        foreach (var entry in _entries.Values)
        {
            if (entry.Pending is { } pending)
            {
                SaveInterrupted(pending);
                entry.Pending = null;
            }
        }

        _entries.Clear();
        foreach (var run in _runs)
        {
            run.Stop();
        }

        try
        {
            // Real time: the engine's clock may stand still in tests.
            await Task.WhenAll(_runs.Select(r => r.Task)).WaitAsync(_stopTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            LogStopTimeout(_runs.Count);
        }

        _runs.Clear();
        lock (_causesLock)
        {
            _causes.Clear();
        }
    }

    private async Task ExecuteAsync(Run run)
    {
        var steps = new List<StepTrace>();
        var status = AutomationRunStatuses.Completed;
        string? code = null;
        try
        {
            Save(run, AutomationRunStatuses.Running, null, steps, null);
            var context = new ActionContext(
                run.Automation.Id,
                run.Automation.Name,
                run.Id,
                run.Automation.AllowSafetyCritical && run.Proven,
                endpoint => Touch(endpoint, run),
                new RunTrace(run.Trigger, run.Condition, []) is { UsesPresence: true } used ? used.LookedAt : null,
                Unproven: run.Automation.AllowSafetyCritical && !run.Proven);
            var actions = run.Automation.Definition.Actions;
            for (var i = 0; i < actions.Count; i++)
            {
                var step = Describe(i, actions[i], _time.GetUtcNow());
                ActionResult result;
                try
                {
                    run.Stopping.ThrowIfCancellationRequested();
                    result = await ExecuteAsync(actions[i], context, run.Stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
                {
                    steps.Add(step with { Status = StepStatuses.Interrupted, FinishedAtUtc = _time.GetUtcNow() });
                    status = AutomationRunStatuses.Interrupted;
                    break;
                }
                catch (Exception ex)
                {
                    LogStepFailed(ex, run.Automation.Id, i);
                    result = ActionResult.Failed(AutomationCodes.StepFailed);
                }

                steps.Add(step with
                {
                    Status = result.Succeeded ? StepStatuses.Done : StepStatuses.Failed,
                    Code = result.Code,
                    FinishedAtUtc = _time.GetUtcNow(),
                });
                if (result.Succeeded)
                {
                    continue;
                }

                code ??= result.Code;
                if (!actions[i].ContinueOnError)
                {
                    status = AutomationRunStatuses.Failed;
                    code = result.Code;
                    break;
                }

                status = AutomationRunStatuses.Partial;
            }

            Save(run, status, code, steps, _time.GetUtcNow());
        }
        catch (Exception ex)
        {
            LogRunFailed(ex, run.Id);
        }
        finally
        {
            Post(new RunFinished(run));
        }
    }

    private async Task<ActionResult> ExecuteAsync(AutomationAction action, ActionContext context, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case CommandAction command:
                return await _actions
                    .SendCommandAsync(command.EndpointId, command.CapabilityId, command.Command, command.Arguments, context, cancellationToken)
                    .ConfigureAwait(false);
            case SceneAction scene:
                return await _actions.ActivateSceneAsync(scene.SceneId, context, cancellationToken).ConfigureAwait(false);
            case DelayAction delay:
                await Task.Delay(TimeSpan.FromSeconds(delay.Seconds), _time, cancellationToken).ConfigureAwait(false);
                return ActionResult.Done;
            case ModeAction mode:
                context.Touching(_modeCause);
                await _actions.SetModeAsync(mode.Mode, context, cancellationToken).ConfigureAwait(false);
                return ActionResult.Done;
            case NotifyAction notify:
                await _actions.NotifyAsync(notify.Message, context, cancellationToken).ConfigureAwait(false);
                return ActionResult.Done;
            default:
                return ActionResult.Failed(AutomationCodes.StepFailed);
        }
    }

    private static StepTrace Describe(int index, AutomationAction action, DateTimeOffset now) => action switch
    {
        CommandAction command => new StepTrace(
            index,
            CommandAction.Type,
            StepStatuses.Done,
            now,
            EndpointId: command.EndpointId,
            CapabilityId: command.CapabilityId,
            Command: command.Command),
        SceneAction scene => new StepTrace(index, SceneAction.Type, StepStatuses.Done, now, SceneId: scene.SceneId),
        DelayAction delay => new StepTrace(index, DelayAction.Type, StepStatuses.Done, now, Seconds: delay.Seconds),
        NotifyAction notify => new StepTrace(index, NotifyAction.Type, StepStatuses.Done, now, Message: notify.Message),
        ModeAction mode => new StepTrace(index, ModeAction.Type, StepStatuses.Done, now, Mode: mode.Mode),
        _ => new StepTrace(index, "unknown", StepStatuses.Done, now),
    };

    private static string TypeOf(AutomationTrigger trigger) => trigger switch
    {
        TimeTrigger => TimeTrigger.Type,
        SunTrigger => SunTrigger.Type,
        StateTrigger => StateTrigger.Type,
        ModeTrigger => ModeTrigger.Type,
        PresenceTrigger => PresenceTrigger.Type,
        _ => ThresholdTrigger.Type,
    };

    /// <summary>A run is about to change this endpoint.</summary>
    private void Touch(Guid endpointId, Run run)
    {
        var now = _time.GetUtcNow();
        lock (_causesLock)
        {
            foreach (var old in _causes.Where(c => !Recent(c.Value.At) && !Recent(c.Value.UnprovenAt)).Select(c => c.Key).ToList())
            {
                _causes.Remove(old);
            }

            // Two runs may touch the same endpoint: the deeper one decides, or a loop could hide behind the other. In the
            // same way a proven run does not cover for an unproven one.
            var known = _causes.GetValueOrDefault(endpointId);
            var (depth, at) = Recent(known.At) && known.Depth > run.Depth ? (known.Depth, known.At) : (run.Depth, now);
            _causes[endpointId] = new Cause(depth, at, run.Proven ? known.UnprovenAt : now);
        }

        bool Recent(DateTimeOffset? at) => now - at <= CauseWindow;
    }

    /// <summary>Where a change on this endpoint comes from.</summary>
    private Origin OriginOf(Guid endpointId)
    {
        lock (_causesLock)
        {
            var now = _time.GetUtcNow();
            return _causes.TryGetValue(endpointId, out var cause)
                ? new Origin(now - cause.At <= CauseWindow ? cause.Depth + 1 : 0, !(now - cause.UnprovenAt <= CauseWindow))
                : Origin.Outside;
        }
    }

    private void SaveUnstarted(Guid automationId, string status, string? code, RunTrace trace, DateTimeOffset now) =>
        _store.SaveRun(new AutomationRun
        {
            Id = Guid.CreateVersion7(now),
            AutomationId = automationId,
            Status = status,
            Code = code,
            StartedAtUtc = now,
            FinishedAtUtc = now,
            TraceJson = CapabilityJson.Serialize(trace),
        });

    /// <summary>A run that waited for another one and never started.</summary>
    private void SaveInterrupted(Run run)
    {
        run.StartedAtUtc = _time.GetUtcNow();
        Save(run, AutomationRunStatuses.Interrupted, null, [], run.StartedAtUtc);
        run.Dispose();
    }

    private void Save(Run run, string status, string? code, IReadOnlyList<StepTrace> steps, DateTimeOffset? finishedAt) =>
        _store.SaveRun(new AutomationRun
        {
            Id = run.Id,
            AutomationId = run.Automation.Id,
            Status = status,
            Code = code,
            StartedAtUtc = run.StartedAtUtc,
            FinishedAtUtc = finishedAt,
            TraceJson = CapabilityJson.Serialize(new RunTrace(run.Trigger, run.Condition, steps, run.Depth)),
        });

    private void SetTimer()
    {
        var now = _time.GetUtcNow();
        var due = _reloadAt;
        var busy = due is not null;
        foreach (var entry in _entries.Values.Where(e => e.Listening))
        {
            for (var i = 0; i < entry.Triggers.Count; i++)
            {
                due = Earliest(due, entry.Next[i]);
                due = Earliest(due, entry.Waits[i]?.Due);
            }
        }

        busy |= due is not null;
        if (!busy)
        {
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        // Never sleep long: the system clock may be corrected meanwhile. Rounded up, or a tick could come just too early.
        var wait = due!.Value - now;
        wait = wait > _maxSleep ? _maxSleep : wait;
        _timer?.Change(TimeSpan.FromMilliseconds(Math.Max(0, Math.Ceiling(wait.TotalMilliseconds))), Timeout.InfiniteTimeSpan);
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? a, DateTimeOffset? b) => a is null || b < a ? b ?? a : a;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the automations; the current ones stay active")]
    private partial void LogLoadFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The automation engine could not handle {Message}")]
    private partial void LogMessageFailed(Exception exception, string message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Automation {AutomationId}: skipped a time trigger that was {Late} late")]
    private partial void LogSkipped(Guid automationId, TimeSpan late);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The clock went back by {Back}: automations are scheduled again")]
    private partial void LogClockSetBack(TimeSpan back);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored an event of endpoint {EndpointId} that arrived too late")]
    private partial void LogOldEvent(Guid endpointId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Automation {AutomationId} is running: trigger ignored")]
    private partial void LogBusy(Guid automationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation {AutomationId}: run refused, {Depth} runs caused each other")]
    private partial void LogLoop(Guid automationId, int depth);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation {AutomationId} started too often and was switched off")]
    private partial void LogTooManyRuns(Guid automationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation {AutomationId}: step {Step} failed")]
    private partial void LogStepFailed(Exception exception, Guid automationId, int step);

    [LoggerMessage(Level = LogLevel.Error, Message = "Automation run {RunId} ended unexpectedly")]
    private partial void LogRunFailed(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Runs} automation runs did not stop in time")]
    private partial void LogStopTimeout(int runs);

    /// <summary>A loaded automation and its timers.</summary>
    private sealed class Entry(AutomationSnapshot automation)
    {
        public AutomationSnapshot Automation { get; } = automation;

        public IReadOnlyList<AutomationTrigger> Triggers => Automation.Definition.Triggers;

        /// <summary>Its triggers count (false: disabled, or switched off by loop protection).</summary>
        public bool Listening { get; set; } = automation.Enabled;

        /// <summary>The next time of each time or sun trigger.</summary>
        public DateTimeOffset?[] Next { get; } = new DateTimeOffset?[automation.Definition.Triggers.Count];

        /// <summary>The running "for" wait of each state or threshold trigger.</summary>
        public Wait?[] Waits { get; } = new Wait?[automation.Definition.Triggers.Count];

        public Queue<DateTimeOffset> Starts { get; } = new();

        public Run? Active { get; set; }

        /// <summary>Starts when the active run has stopped (restart mode).</summary>
        public Run? Pending { get; set; }
    }

    private sealed record Wait(DateTimeOffset Due, StateValue Value, Origin Origin);

    /// <summary>Where a change comes from.</summary>
    /// <param name="Depth">0: from a person, the clock or a device; n: from n runs in a row.</param>
    /// <param name="Proven">See <see cref="Run.Proven"/>: a run that is not passes that on to the runs it causes.</param>
    private readonly record struct Origin(int Depth, bool Proven)
    {
        public static Origin Outside { get; } = new(0, true);

        /// <summary>It began before this engine started or before it listened to this trigger.</summary>
        public static Origin Forgotten { get; } = new(0, false);
    }

    /// <summary>What runs did to an endpoint lately.</summary>
    /// <param name="UnprovenAt">When a run that was not proven changed it last.</param>
    private readonly record struct Cause(int Depth, DateTimeOffset At, DateTimeOffset? UnprovenAt);

    private sealed class Run(Guid id, Entry entry, AutomationSnapshot automation, TriggerTrace trigger, ConditionTrace? condition, int depth) : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public Guid Id { get; } = id;

        public Entry Entry { get; } = entry;

        public AutomationSnapshot Automation { get; } = automation;

        public TriggerTrace Trigger { get; } = trigger;

        public ConditionTrace? Condition { get; } = condition;

        public int Depth { get; } = depth;

        /// <summary>
        /// Neither the mode nor a presence that no device proves had a part in its start, or in the start of a run that caused
        /// it. Otherwise it sends no safety-critical command, whatever an Admin approved.
        /// </summary>
        public bool Proven { get; init; } = true;

        public DateTimeOffset StartedAtUtc { get; set; }

        public Task Task { get; set; } = Task.CompletedTask;

        public CancellationToken Stopping => _stop.Token;

        public void Stop() => _stop.Cancel();

        public void Dispose() => _stop.Dispose();
    }

    private abstract record Message
    {
        /// <summary>Handling failed: whoever waits for it must know.</summary>
        public virtual void Fail(Exception exception)
        {
        }
    }

    private sealed record Tick : Message;

    private sealed record Changes(IReadOnlyList<AttributeChange> Items) : Message;

    private sealed record HomeChanged(HomeChange Change) : Message;

    private sealed record LoadFailed(long Number) : Message;

    private sealed record RunFinished(Run Run) : Message;

    private sealed record Loaded(long Number, EngineSnapshot Snapshot, TaskCompletionSource Done) : Message
    {
        public override void Fail(Exception exception) => Done.TrySetException(exception);
    }

    private sealed record Clear(TaskCompletionSource Done) : Message
    {
        public override void Fail(Exception exception) => Done.TrySetException(exception);
    }

    private sealed record Sync(TaskCompletionSource Done) : Message
    {
        public override void Fail(Exception exception) => Done.TrySetException(exception);
    }

    private sealed record Manual(AutomationSnapshot Automation, string By, TaskCompletionSource<ManualRunResult> Result) : Message
    {
        public override void Fail(Exception exception) => Result.TrySetException(exception);
    }
}
