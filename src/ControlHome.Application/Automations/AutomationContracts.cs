using ControlHome.Domain.Automations;
using FluentValidation;

namespace ControlHome.Application.Automations;

/// <summary>A scene: commands sent together.</summary>
/// <param name="AllowSafetyCritical">An Admin allowed its safety-critical commands, with their PIN.</param>
/// <param name="SafetyCritical">It holds a safety-critical command, so whoever activates it needs their PIN.</param>
/// <param name="Problems">What does not work right now, e.g. a device that was removed.</param>
/// <param name="Version">Send it back when saving: 409 <c>automations.concurrency</c> when somebody saved in between.</param>
public sealed record SceneDto(
    Guid Id,
    string Name,
    IReadOnlyList<SceneCommand> Commands,
    bool AllowSafetyCritical,
    bool SafetyCritical,
    IReadOnlyList<AutomationProblemDto> Problems,
    int Version,
    DateTimeOffset UpdatedAtUtc);

/// <param name="AllowSafetyCritical">Needs the Admin's step-up (PIN) when the scene holds a safety-critical command.</param>
/// <param name="Version">The version the change is based on (not used when creating).</param>
public sealed record SaveSceneRequest(string Name, IReadOnlyList<SceneCommand> Commands, bool AllowSafetyCritical, int? Version);

/// <summary>What became of a scene's commands, in the scene's order.</summary>
public sealed record SceneActivationDto(IReadOnlyList<SceneCommandResultDto> Results);

/// <param name="Index">The command's position in the scene.</param>
/// <param name="Code">Why it failed (an error code).</param>
public sealed record SceneCommandResultDto(int Index, Guid EndpointId, bool Succeeded, string? Code);

/// <summary>An automation.</summary>
/// <param name="DisabledReason">Why the app switched it off (an error code), or <c>null</c>.</param>
/// <param name="AllowSafetyCritical">An Admin allowed its safety-critical commands, with their PIN.</param>
/// <param name="SafetyCritical">It holds a safety-critical command (its scenes included), so running it by hand needs a PIN.</param>
/// <param name="Problems">What does not work right now, e.g. a device that was removed.</param>
/// <param name="NextRunAtUtc">When its next time or sun trigger is due; <c>null</c> when off or without such a trigger.</param>
/// <param name="Version">Send it back when saving: 409 <c>automations.concurrency</c> when somebody saved in between.</param>
public sealed record AutomationDto(
    Guid Id,
    string Name,
    bool Enabled,
    string? DisabledReason,
    AutomationDefinition Definition,
    bool AllowSafetyCritical,
    bool SafetyCritical,
    IReadOnlyList<AutomationProblemDto> Problems,
    DateTimeOffset? NextRunAtUtc,
    AutomationRunSummaryDto? LastRun,
    int Version,
    DateTimeOffset UpdatedAtUtc);

/// <summary>Something in a scene or automation that does not work.</summary>
/// <param name="Path">Where, like a field error: <c>definition.actions[1]</c>.</param>
/// <param name="Code">An error code.</param>
public sealed record AutomationProblemDto(string Path, string Code);

/// <param name="Status">An <see cref="AutomationRunStatuses"/> value.</param>
public sealed record AutomationRunSummaryDto(Guid Id, string Status, string? Code, DateTimeOffset StartedAtUtc, DateTimeOffset? FinishedAtUtc);

/// <summary>A run with what happened in it.</summary>
/// <param name="Status">
/// <c>running</c>, <c>completed</c>, <c>partial</c>, <c>failed</c>, <c>conditions_not_met</c>, <c>interrupted</c> or
/// <c>refused</c>.
/// </param>
public sealed record AutomationRunDto(
    Guid Id,
    string Status,
    string? Code,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    RunTrace Trace);

/// <param name="AllowSafetyCritical">Needs the Admin's step-up (PIN) when the automation holds a safety-critical command.</param>
/// <param name="Version">The version the change is based on (not used when creating).</param>
public sealed record SaveAutomationRequest(string Name, bool Enabled, AutomationDefinition Definition, bool AllowSafetyCritical, int? Version);

public sealed record SetAutomationEnabledRequest(bool Enabled);

/// <summary>The run started; follow it with <c>GET /api/automations/{id}/runs</c>.</summary>
public sealed record AutomationRunAcceptedDto(Guid RunId);

/// <summary>A message from an automation, shown on every open page (hub <c>AutomationNotified</c>).</summary>
/// <param name="Message">What the automation says; <c>null</c> for a message of the app itself (<paramref name="Code"/>).</param>
/// <param name="Code">An error code, e.g. when loop protection switched the automation off.</param>
public sealed record AutomationNotificationDto(
    Guid AutomationId,
    string AutomationName,
    string? Message,
    string? Code,
    DateTimeOffset SentAtUtc);

public sealed class SaveSceneRequestValidator : AbstractValidator<SaveSceneRequest>
{
    public SaveSceneRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(AutomationLimits.NameMaxLength);
        RuleFor(x => x.Commands).NotNull();
    }
}

public sealed class SaveAutomationRequestValidator : AbstractValidator<SaveAutomationRequest>
{
    public SaveAutomationRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(AutomationLimits.NameMaxLength);
        RuleFor(x => x.Definition).NotNull();
    }
}
