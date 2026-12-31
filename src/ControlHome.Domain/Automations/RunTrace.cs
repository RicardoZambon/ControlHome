using System.Text.Json.Serialization;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Domain.Automations;

/// <summary>The values of <see cref="AutomationRun.Status"/>.</summary>
public static class AutomationRunStatuses
{
    public const string Running = "running";
    public const string Completed = "completed";

    /// <summary>It reached the end, but a step failed (and was allowed to).</summary>
    public const string Partial = "partial";
    public const string Failed = "failed";

    /// <summary>A trigger fired, but the condition was not met: nothing ran.</summary>
    public const string ConditionsNotMet = "conditions_not_met";

    /// <summary>Stopped before the end: a restart, an edit, or a new trigger in restart mode.</summary>
    public const string Interrupted = "interrupted";

    /// <summary>Loop protection refused it.</summary>
    public const string Refused = "refused";
}

/// <summary>What happened in a run. It names devices itself, so it stays readable after the automation is edited.</summary>
/// <param name="Depth">0: started by a person, the clock or a device; n: caused by n runs in a row.</param>
public sealed record RunTrace(TriggerTrace Trigger, ConditionTrace? Condition, IReadOnlyList<StepTrace> Steps, int Depth = 0)
{
    /// <summary>Everybody the run looked at. Only somebody who may see all of them may see the run.</summary>
    [JsonIgnore]
    public IReadOnlyList<Guid> LookedAt => [.. (Trigger.People ?? []).Concat(Of(Condition)).Distinct()];

    /// <summary>It used presence, even if there was nobody to look at.</summary>
    [JsonIgnore]
    public bool UsesPresence => Trigger.People is not null || Uses(Condition);

    /// <summary>The endpoints whose values it shows.</summary>
    [JsonIgnore]
    public IReadOnlyList<Guid> Shows =>
        [.. (Trigger is { EndpointId: { } id, Value: not null } ? [id] : Enumerable.Empty<Guid>()).Concat(ShownBy(Condition)).Distinct()];

    private static IEnumerable<Guid> ShownBy(ConditionTrace? condition) =>
        condition is null
            ? []
            : (condition is { EndpointId: { } id, Actual: not null } ? [id] : Enumerable.Empty<Guid>())
                .Concat((condition.Children ?? []).SelectMany(ShownBy));

    private static IEnumerable<Guid> Of(ConditionTrace? condition) =>
        condition is null ? [] : (condition.People ?? []).Concat((condition.Children ?? []).SelectMany(Of));

    private static bool Uses(ConditionTrace? condition) =>
        condition is not null && (condition.People is not null || (condition.Children ?? []).Any(Uses));
}

/// <summary>What started the run.</summary>
/// <param name="Type">A trigger type, or <c>manual</c>.</param>
/// <param name="Index">The trigger's position in the definition (<c>null</c> for manual).</param>
/// <param name="By">The user name, for a manual run.</param>
/// <param name="Mode">The new mode, for a mode trigger.</param>
/// <param name="Event">What happened, for a presence trigger.</param>
/// <param name="PersonId">Who, or <c>null</c> for the household.</param>
/// <param name="ByHand">Somebody chose the state on a page, so the run may not send safety-critical commands.</param>
/// <param name="People">Everybody whose state counted, for a presence trigger.</param>
public sealed record TriggerTrace(
    string Type,
    int? Index = null,
    Guid? EndpointId = null,
    string? CapabilityId = null,
    string? Attribute = null,
    StateValue? Value = null,
    string? By = null,
    HomeMode? Mode = null,
    PresenceEvent? Event = null,
    Guid? PersonId = null,
    bool ByHand = false,
    IReadOnlyList<Guid>? People = null)
{
    public const string Manual = "manual";
}

/// <summary>The outcome of a condition.</summary>
/// <param name="Result"><c>true</c> met, <c>false</c> not met, <c>null</c> unknown (counts as not met).</param>
/// <param name="Actual">The value it was checked against, for state and threshold conditions.</param>
/// <param name="Mode">The mode it was checked against, for mode conditions.</param>
/// <param name="Presence">The state it was checked against, for presence conditions.</param>
/// <param name="PersonId">Who, or <c>null</c> for the household.</param>
/// <param name="People">Everybody whose state counted, for a presence condition.</param>
public sealed record ConditionTrace(
    string Type,
    bool? Result,
    Guid? EndpointId = null,
    string? CapabilityId = null,
    string? Attribute = null,
    StateValue? Actual = null,
    IReadOnlyList<ConditionTrace>? Children = null,
    HomeMode? Mode = null,
    PresenceState? Presence = null,
    Guid? PersonId = null,
    IReadOnlyList<Guid>? People = null);

/// <summary>The outcome of one step.</summary>
/// <param name="Type">The action's type.</param>
/// <param name="Status">A <see cref="StepStatuses"/> value.</param>
/// <param name="Code">Why it failed (an error code).</param>
public sealed record StepTrace(
    int Index,
    string Type,
    string Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc = null,
    string? Code = null,
    Guid? EndpointId = null,
    string? CapabilityId = null,
    string? Command = null,
    Guid? SceneId = null,
    int? Seconds = null,
    string? Message = null,
    HomeMode? Mode = null);

/// <summary>The values of <see cref="StepTrace.Status"/>.</summary>
public static class StepStatuses
{
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Interrupted = "interrupted";
}
