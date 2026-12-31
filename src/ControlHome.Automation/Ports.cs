using System.Text.Json;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Automation;

/// <summary>An automation as the engine runs it.</summary>
public sealed record AutomationSnapshot(
    Guid Id,
    string Name,
    bool Enabled,
    int Version,
    bool AllowSafetyCritical,
    AutomationDefinition Definition);

/// <summary>Everything the engine needs from the database.</summary>
public sealed record EngineSnapshot(HomeSettings Home, IReadOnlyList<AutomationSnapshot> Automations);

/// <summary>The current value of an attribute.</summary>
/// <param name="Restored">Loaded from the database and not confirmed by the device yet.</param>
/// <param name="Online">The device can be reached now, so the value is not an old one.</param>
public sealed record StateReading(StateValue Value, DateTimeOffset LastChangedAtUtc, bool Restored, bool Online = true)
{
    /// <summary>The device says so now.</summary>
    public bool IsLive => Online && !Restored;
}

/// <summary>A value change as the engine sees it.</summary>
/// <param name="PreviousRestored">The previous value came from the database, so the change may have happened long ago.</param>
public sealed record AttributeChange(
    AttributeRef Attribute,
    StateValue? Previous,
    StateValue Value,
    DateTimeOffset ObservedAtUtc,
    bool IsEvent = false,
    bool PreviousRestored = false);

/// <summary>Where somebody is who shares it.</summary>
/// <param name="ByHand">Chosen on a page, not reported by a device.</param>
/// <param name="Unconfirmed">Reported by devices that are silent now, so it may be old.</param>
public sealed record PersonReading(Guid Id, PresenceState State, bool ByHand, bool Unconfirmed = false);

/// <summary>The home's mode and everybody who shares where they are.</summary>
public sealed record HomeReading(HomeMode Mode, IReadOnlyList<PersonReading> People)
{
    public static HomeReading Empty { get; } = new(HomeMode.Home, []);

    /// <summary>The state of a person, or of the household; unknown for somebody who does not share it.</summary>
    public PresenceState StateOf(Guid? personId) => personId is { } id
        ? People.FirstOrDefault(p => p.Id == id)?.State ?? PresenceState.Unknown
        : PresenceRules.Household([.. People.Select(p => p.State)]);

    /// <summary>Whose states <see cref="StateOf"/> uses.</summary>
    public IReadOnlyList<Guid> Counted(Guid? personId) => personId is { } id ? [id] : [.. People.Select(p => p.Id)];

    /// <summary>One of those states was chosen on a page.</summary>
    public bool IsByHand(Guid? personId) => People.Any(p => p.ByHand && (personId is null || p.Id == personId));

    /// <summary>A device that can be heard now reports each of those states.</summary>
    public bool IsProven(Guid? personId) => !People.Any(p => (p.ByHand || p.Unconfirmed) && (personId is null || p.Id == personId));

    /// <summary>The same home, where a state is unknown when the devices that reported it are silent now.</summary>
    public HomeReading Confirmed() =>
        this with { People = [.. People.Select(p => p is { Unconfirmed: true, ByHand: false } ? p with { State = PresenceState.Unknown } : p)] };
}

/// <summary>Something that happened to the home itself.</summary>
public abstract record HomeChange;

public sealed record ModeChange(HomeMode To) : HomeChange;

/// <summary>Somebody who shares it moved. Switching sharing on or off is not a movement.</summary>
public sealed record PresenceChange(Guid PersonId, HomeReading Before, HomeReading After) : HomeChange;

/// <summary>Current values (in memory: called on the engine's loop).</summary>
public interface IStateReader
{
    /// <summary>The value, or <c>null</c> when the attribute does not exist or has none.</summary>
    StateReading? Find(AttributeRef attribute);

    HomeReading Home { get; }
}

/// <summary>Who sends a command, for the safety policy and the audit log.</summary>
/// <param name="AllowSafetyCritical">An Admin allowed it (and, for a manual run, the person gave their PIN).</param>
/// <param name="Touching">Call with an endpoint right before it gets a command, so its next change counts as caused by the run.</param>
/// <param name="Unproven">An Admin allowed it, but the home's mode or presence that no device proves had a part in it.</param>
/// <param name="LookedAt">The people the run looked at; <c>null</c> when it did not use presence. Only who may see them gets its messages.</param>
public sealed record ActionContext(
    Guid AutomationId,
    string AutomationName,
    Guid RunId,
    bool AllowSafetyCritical,
    Action<Guid> Touching,
    IReadOnlyList<Guid>? LookedAt = null,
    bool Unproven = false);

/// <summary>How a step ended.</summary>
/// <param name="Code">An error code when it failed.</param>
public sealed record ActionResult(bool Succeeded, string? Code = null)
{
    public static ActionResult Done { get; } = new(true);

    public static ActionResult Failed(string code) => new(false, code);
}

/// <summary>What steps do to the outside world. The engine has no other way to reach a device.</summary>
public interface IActionRunner
{
    /// <summary>Sends the command and waits until it is confirmed or fails.</summary>
    Task<ActionResult> SendCommandAsync(
        Guid endpointId,
        string capabilityId,
        string command,
        JsonElement? arguments,
        ActionContext context,
        CancellationToken cancellationToken);

    Task<ActionResult> ActivateSceneAsync(Guid sceneId, ActionContext context, CancellationToken cancellationToken);

    Task SetModeAsync(HomeMode mode, ActionContext context, CancellationToken cancellationToken);

    Task NotifyAsync(string message, ActionContext context, CancellationToken cancellationToken);
}

/// <summary>Where automations come from and runs go.</summary>
public interface IAutomationStore
{
    Task<EngineSnapshot> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Saves a run, new or changed. Returns at once: the database never holds up a run.</summary>
    void SaveRun(AutomationRun run);

    /// <summary>Loop protection switched the automation off: save it, audit it and tell the people. Returns at once.</summary>
    void Disable(AutomationSnapshot automation, string reason);
}
