using ControlHome.Domain.Automations;

namespace ControlHome.Application.Security;

/// <summary>Who sends a command: a signed-in user, or the system (automations and scenes, later).</summary>
public enum CommandPrincipalKind
{
    User,
    System,
}

/// <summary>
/// The sender of a device command, as <c>DeviceCommandService</c> authorizes it (<see cref="SafetyPolicy"/>).
/// </summary>
/// <param name="UserId">The user (for <see cref="CommandPrincipalKind.User"/>).</param>
/// <param name="Name">The user name, or the automation / scene name.</param>
/// <param name="Roles">The user's roles (empty for the system).</param>
/// <param name="ApprovedCommands">
/// System principals only: the safety-critical commands an Admin allowed this automation or scene to send (audited).
/// </param>
public sealed record CommandPrincipal(
    CommandPrincipalKind Kind,
    Guid? UserId,
    string? Name,
    IReadOnlyList<string> Roles,
    IReadOnlyList<ApprovedCommand> ApprovedCommands)
{
    public static CommandPrincipal User(Guid userId, string? userName, IReadOnlyList<string> roles) =>
        new(CommandPrincipalKind.User, userId, userName, roles, []);

    public static CommandPrincipal System(string name, IReadOnlyList<ApprovedCommand>? approvedCommands = null) =>
        new(CommandPrincipalKind.System, null, name, [], approvedCommands ?? []);

    /// <summary>A user who may control devices (Admin or Member).</summary>
    public bool CanControl =>
        Kind == CommandPrincipalKind.System
        || Roles.Contains(Domain.Security.Roles.Admin, StringComparer.Ordinal)
        || Roles.Contains(Domain.Security.Roles.Member, StringComparer.Ordinal);
}
