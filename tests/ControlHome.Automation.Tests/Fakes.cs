using System.Collections.Concurrent;
using System.Text.Json;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Automation.Tests;

internal sealed class FakeStates : IStateReader
{
    private readonly ConcurrentDictionary<AttributeRef, StateReading> _values = new();

    public void Set(AttributeRef attribute, StateValue value, DateTimeOffset changedAt = default, bool restored = false, bool online = true) =>
        _values[attribute] = new StateReading(value, changedAt, restored, online);

    public HomeReading Home { get; set; } = HomeReading.Empty;

    public StateReading? Find(AttributeRef attribute) => _values.GetValueOrDefault(attribute);
}

internal sealed class FakeStore : IAutomationStore
{
    private readonly Lock _lock = new();
    private readonly List<AutomationRun> _saves = [];

    public EngineSnapshot Snapshot { get; set; } = new(HomeSettings.Utc, []);

    public Func<EngineSnapshot>? OnLoad { get; set; }

    public int Loads { get; private set; }

    public ConcurrentQueue<(Guid Id, string Reason)> Disabled { get; } = new();

    /// <summary>The last save of each run, oldest first.</summary>
    public IReadOnlyList<AutomationRun> Runs
    {
        get
        {
            lock (_lock)
            {
                return [.. _saves.GroupBy(r => r.Id).Select(g => g.Last())];
            }
        }
    }

    public Task<EngineSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        Loads++;
        return Task.FromResult(OnLoad?.Invoke() ?? Snapshot);
    }

    public void SaveRun(AutomationRun run)
    {
        lock (_lock)
        {
            _saves.Add(run);
        }
    }

    public void Disable(AutomationSnapshot automation, string reason) => Disabled.Enqueue((automation.Id, reason));
}

internal sealed class FakeActions : IActionRunner
{
    public ConcurrentQueue<(string What, ActionContext Context)> Calls { get; } = new();

    public Func<string, ActionContext, CancellationToken, Task<ActionResult>> OnCall { get; set; } =
        (_, _, _) => Task.FromResult(ActionResult.Done);

    public IEnumerable<string> Names => Calls.Select(c => c.What);

    public Task<ActionResult> SendCommandAsync(
        Guid endpointId,
        string capabilityId,
        string command,
        JsonElement? arguments,
        ActionContext context,
        CancellationToken cancellationToken)
    {
        context.Touching(endpointId);
        return Call(command, context, cancellationToken);
    }

    public Task<ActionResult> ActivateSceneAsync(Guid sceneId, ActionContext context, CancellationToken cancellationToken) =>
        Call("scene", context, cancellationToken);

    public Task SetModeAsync(HomeMode mode, ActionContext context, CancellationToken cancellationToken) =>
        Call($"mode:{mode}", context, cancellationToken);

    public Task NotifyAsync(string message, ActionContext context, CancellationToken cancellationToken) =>
        Call(message, context, cancellationToken);

    private Task<ActionResult> Call(string what, ActionContext context, CancellationToken cancellationToken)
    {
        Calls.Enqueue((what, context));
        return OnCall(what, context, cancellationToken);
    }
}
