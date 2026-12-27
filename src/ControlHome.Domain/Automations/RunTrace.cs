using ControlHome.Domain.Capabilities;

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
public sealed record RunTrace(TriggerTrace Trigger, ConditionTrace? Condition, IReadOnlyList<StepTrace> Steps, int Depth = 0);

/// <summary>What started the run.</summary>
/// <param name="Type">A trigger type, or <c>manual</c>.</param>
/// <param name="Index">The trigger's position in the definition (<c>null</c> for manual).</param>
/// <param name="By">The user name, for a manual run.</param>
public sealed record TriggerTrace(
    string Type,
    int? Index = null,
    Guid? EndpointId = null,
    string? CapabilityId = null,
    string? Attribute = null,
    StateValue? Value = null,
    string? By = null)
{
    public const string Manual = "manual";
}

/// <summary>The outcome of a condition.</summary>
/// <param name="Result"><c>true</c> met, <c>false</c> not met, <c>null</c> unknown (counts as not met).</param>
/// <param name="Actual">The value it was checked against, for state and threshold conditions.</param>
public sealed record ConditionTrace(
    string Type,
    bool? Result,
    Guid? EndpointId = null,
    string? CapabilityId = null,
    string? Attribute = null,
    StateValue? Actual = null,
    IReadOnlyList<ConditionTrace>? Children = null);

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
    string? Message = null);

/// <summary>The values of <see cref="StepTrace.Status"/>.</summary>
public static class StepStatuses
{
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Interrupted = "interrupted";
}
