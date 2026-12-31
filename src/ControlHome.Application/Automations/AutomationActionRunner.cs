using System.Text.Json;
using ControlHome.Application.Abstractions;
using ControlHome.Application.Common;
using ControlHome.Application.Devices;
using ControlHome.Application.Homes;
using ControlHome.Application.Notifications;
using ControlHome.Application.Security;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Homes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlHome.Application.Automations;

/// <summary>
/// What the engine's steps do. Every command goes through <see cref="DeviceCommandService"/> as a system principal, so the
/// safety policy and the audit log apply: without the Admin's permission a safety-critical command is refused.
/// </summary>
public sealed class AutomationActionRunner(
    IServiceScopeFactory scopes,
    SceneRunner scenes,
    NotificationSender notifications) : IActionRunner
{
    public async Task<ActionResult> SendCommandAsync(
        Guid endpointId,
        string capabilityId,
        string command,
        JsonElement? arguments,
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Touching(endpointId);
        var approved = await ApprovedAsync(context, cancellationToken).ConfigureAwait(false);
        var code = await SceneRunner.SendAsync(
            scopes,
            endpointId,
            new CommandRequest(capabilityId, command, arguments, null),
            CommandPrincipal.System(context.AutomationName, approved),
            new CommandOrigin(SceneRunner.SystemActor(context.AutomationName), context.AutomationId, context.RunId),
            cancellationToken).ConfigureAwait(false);
        return code switch
        {
            null => ActionResult.Done,
            SceneRunner.ErrorSuperseded => new ActionResult(true, code),
            _ => ActionResult.Failed(Reason(code, context)),
        };
    }

    public async Task<ActionResult> ActivateSceneAsync(Guid sceneId, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = scopes.CreateAsyncScope();
        var scene = await scope.ServiceProvider.GetRequiredService<IControlHomeDb>().Scenes
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == sceneId, cancellationToken)
            .ConfigureAwait(false);
        if (scene is null)
        {
            return ActionResult.Failed(ErrorCodes.ScenesNotFound);
        }

        // Both approvals must hold the command: the automation's and the scene's.
        var approved = await ApprovedAsync(context, cancellationToken).ConfigureAwait(false);
        var inScene = scene.GetApprovedCommands();
        var results = await scenes.RunAsync(
            scene.GetCommands(),
            CommandPrincipal.System(context.AutomationName, [.. approved.Where(a => inScene.Any(a.Covers))]),
            new CommandOrigin(SceneRunner.SystemActor(context.AutomationName), context.AutomationId, context.RunId, sceneId),
            context.Touching,
            cancellationToken).ConfigureAwait(false);
        return results.FirstOrDefault(r => !r.Succeeded) is { } failed ? ActionResult.Failed(Reason(failed.Code ?? ErrorCodes.CommandsFailed, context)) : ActionResult.Done;
    }

    /// <summary>An Admin did allow it, so "not allowed" would send people looking in the wrong place.</summary>
    private static string Reason(string code, ActionContext context) =>
        context.Unproven && code == ErrorCodes.SafetyNotAllowed ? ErrorCodes.AutomationsNotProven : code;

    /// <summary>What the automation may send now: read from the database, because the engine's copy may be older.</summary>
    private async Task<IReadOnlyList<ApprovedCommand>> ApprovedAsync(ActionContext context, CancellationToken cancellationToken)
    {
        if (!context.AllowSafetyCritical)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var rule = await scope.ServiceProvider.GetRequiredService<IControlHomeDb>().Automations
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == context.AutomationId, cancellationToken)
            .ConfigureAwait(false);
        return rule?.GetApprovedCommands() ?? [];
    }

    public Task NotifyAsync(string message, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var draft = new NotificationDraft(context.AutomationName, context.AutomationId, message);
        return context.LookedAt is { } people
            ? notifications.SendAboutAsync(people, draft, cancellationToken)
            : notifications.SendToEverybodyAsync(draft, cancellationToken);
    }

    public async Task SetModeAsync(HomeMode mode, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HomeService>()
            .SetModeAsync(mode, SceneRunner.SystemActor(context.AutomationName), cancellationToken)
            .ConfigureAwait(false);
    }
}
