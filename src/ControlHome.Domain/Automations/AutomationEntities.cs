using ControlHome.Domain.Capabilities;

namespace ControlHome.Domain.Automations;

/// <summary>A set of commands sent together ("Movie night").</summary>
public sealed class Scene
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The <see cref="SceneCommand"/> list as JSON (<see cref="CapabilityJson"/>).</summary>
    public string CommandsJson { get; set; } = "[]";

    /// <summary>The <see cref="ApprovedCommand"/> list as JSON: what an Admin allowed with their PIN.</summary>
    public string ApprovedCommandsJson { get; set; } = "[]";

    /// <summary>An Admin allowed safety-critical commands (these and no others: <see cref="GetApprovedCommands"/>).</summary>
    public bool AllowSafetyCritical => GetApprovedCommands().Count > 0;

    /// <summary>Goes up with every change; a save based on an older version is refused.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public IReadOnlyList<SceneCommand> GetCommands() => CapabilityJson.Deserialize<List<SceneCommand>>(CommandsJson) ?? [];

    public IReadOnlyList<ApprovedCommand> GetApprovedCommands() => CapabilityJson.Deserialize<List<ApprovedCommand>>(ApprovedCommandsJson) ?? [];
}

/// <summary>An automation as stored (called a rule here: "automation" is the feature's namespace).</summary>
public sealed class AutomationRule
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    /// <summary>Why the app switched it off (an error code), or <c>null</c>.</summary>
    public string? DisabledReason { get; set; }

    /// <summary>The <see cref="AutomationDefinition"/> as JSON (<see cref="CapabilityJson"/>).</summary>
    public string DefinitionJson { get; set; } = "{}";

    /// <summary>The <see cref="ApprovedCommand"/> list as JSON: what an Admin allowed with their PIN.</summary>
    public string ApprovedCommandsJson { get; set; } = "[]";

    /// <summary>An Admin allowed safety-critical commands (these and no others: <see cref="GetApprovedCommands"/>).</summary>
    public bool AllowSafetyCritical => GetApprovedCommands().Count > 0;

    /// <summary>Goes up with every change; a save based on an older version is refused.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public AutomationDefinition GetDefinition() =>
        CapabilityJson.Deserialize<AutomationDefinition>(DefinitionJson) ?? new AutomationDefinition([], null, []);

    public IReadOnlyList<ApprovedCommand> GetApprovedCommands() => CapabilityJson.Deserialize<List<ApprovedCommand>>(ApprovedCommandsJson) ?? [];
}

/// <summary>One run of an automation (or a trigger whose conditions were not met), with its trace.</summary>
public sealed class AutomationRun
{
    public Guid Id { get; set; }

    public Guid AutomationId { get; set; }

    /// <summary>An <see cref="AutomationRunStatuses"/> value.</summary>
    public string Status { get; set; } = AutomationRunStatuses.Running;

    /// <summary>An error code explaining a status other than completed, if any.</summary>
    public string? Code { get; set; }

    public DateTimeOffset StartedAtUtc { get; set; }

    public DateTimeOffset? FinishedAtUtc { get; set; }

    /// <summary>The <see cref="RunTrace"/> as JSON.</summary>
    public string TraceJson { get; set; } = "{}";

    public RunTrace? GetTrace() => CapabilityJson.Deserialize<RunTrace>(TraceJson);
}

/// <summary>Limits shared by validators and the EF configuration.</summary>
public static class AutomationLimits
{
    public const int NameMaxLength = 100;
    public const int MessageMaxLength = 500;
    public const int CodeMaxLength = 64;
    public const int StatusMaxLength = 32;
    public const int MaxTriggers = 20;
    public const int MaxConditions = 50;
    public const int MaxConditionDepth = 5;
    public const int MaxActions = 50;
    public const int MaxDelaySeconds = 24 * 60 * 60;
    public const int MaxForSeconds = 24 * 60 * 60;
    public const int MaxSunOffsetMinutes = 12 * 60;
}
