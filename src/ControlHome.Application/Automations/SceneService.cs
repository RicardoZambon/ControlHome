using ControlHome.Application.Abstractions;
using ControlHome.Application.Auditing;
using ControlHome.Application.Common;
using ControlHome.Application.Devices;
using ControlHome.Application.Realtime;
using ControlHome.Application.Runtime;
using ControlHome.Application.Security;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using Microsoft.EntityFrameworkCore;

namespace ControlHome.Application.Automations;

/// <summary>Scenes: Admins edit them, Members activate them.</summary>
public sealed class SceneService(
    IControlHomeDb db,
    AutomationChecker checker,
    SceneRunner runner,
    IAutomationRuntime runtime,
    SafetyGrantStore grants,
    IRuntimeStatus runtimeStatus,
    IRealtimePublisher publisher,
    IAuditLog auditLog,
    ICurrentActor actor,
    TimeProvider timeProvider)
{
    public const string SceneTarget = "scene";

    public async Task<IReadOnlyList<SceneDto>> ListAsync(CancellationToken cancellationToken)
    {
        var scenes = await db.Scenes.AsNoTracking().OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(cancellationToken);
        return await ToDtosAsync(scenes, cancellationToken);
    }

    public async Task<Result<SceneDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var scene = await db.Scenes.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        return scene is null ? NotFound() : (await ToDtosAsync([scene], cancellationToken))[0];
    }

    /// <summary>
    /// Errors: 400 <c>validation.failed</c>; 403 <c>safety.step_up_required</c> and 423 <c>safety.locked</c> when it allows a
    /// safety-critical command; 409 <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result<SceneDto>> CreateAsync(SaveSceneRequest request, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();
        var scene = new Scene { Id = Guid.CreateVersion7(), CreatedAtUtc = now };
        if (await ApplyAsync(scene, request, principal, now, cancellationToken) is { } error)
        {
            return error;
        }

        db.Scenes.Add(scene);
        await SaveAsync(AuditActions.SceneCreated, scene, cancellationToken);
        return await GetAsync(scene.Id, cancellationToken);
    }

    /// <summary>Errors as for creating; 404 <c>scenes.not_found</c>; 409 <c>automations.concurrency</c>.</summary>
    public async Task<Result<SceneDto>> UpdateAsync(Guid id, SaveSceneRequest request, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Scenes.SingleOrDefaultAsync(s => s.Id == id, cancellationToken) is not { } scene)
        {
            return NotFound();
        }

        if (scene.Version != request.Version)
        {
            return AutomationService.Outdated();
        }

        var before = scene.GetCommands();
        if (await ApplyAsync(scene, request, principal, timeProvider.GetUtcNow(), cancellationToken) is { } error)
        {
            return error;
        }

        scene.Version++;
        var withdrawn = await WithdrawPermissionsAsync(id, before, request.Commands, cancellationToken);
        try
        {
            await SaveAsync(AuditActions.SceneUpdated, scene, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AutomationService.Outdated();
        }

        if (withdrawn)
        {
            await runtime.ReloadAsync();
        }

        return await GetAsync(id, cancellationToken);
    }

    /// <summary>Errors: 404 <c>scenes.not_found</c>; 409 <c>scenes.in_use</c> while an automation uses it.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        if (await db.Scenes.SingleOrDefaultAsync(s => s.Id == id, cancellationToken) is not { } scene)
        {
            return NotFound();
        }

        var automations = await db.Automations.AsNoTracking().ToListAsync(cancellationToken);
        if (automations.Any(a => a.GetDefinition().Actions.OfType<SceneAction>().Any(s => s.SceneId == id)))
        {
            return AppError.Conflict(ErrorCodes.ScenesInUse, "An automation uses this scene.");
        }

        db.Scenes.Remove(scene);
        try
        {
            await SaveAsync(AuditActions.SceneDeleted, scene, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AutomationService.Outdated();
        }

        return Result.Success();
    }

    /// <summary>
    /// Sends the scene's commands and waits for them. When it holds a safety-critical command, the person needs their own
    /// step-up (one PIN for the whole scene): 403 <c>safety.step_up_required</c>, 423 <c>safety.locked</c>.
    /// </summary>
    public async Task<Result<SceneActivationDto>> ActivateAsync(Guid id, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.CanControl)
        {
            return AppError.Forbidden(ErrorCodes.SafetyNotAllowed, "You are not allowed to activate scenes.");
        }

        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        if (await db.Scenes.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken) is not { } scene)
        {
            return NotFound();
        }

        var commands = scene.GetCommands();
        var facts = await checker.LoadAsync([commands], [], cancellationToken);
        var allowed = facts.CheckScene(commands, scene.AllowSafetyCritical).SafetyCritical && scene.AllowSafetyCritical;
        if (allowed && grants.Use(principal) is { } stepUp)
        {
            return stepUp;
        }

        await auditLog.WriteAsync(
            new AuditEvent(AuditActions.SceneActivated, SceneTarget, SceneRunner.IdOf(id), new { scene.Name, SafetyCritical = allowed }),
            cancellationToken);

        // Not the request's token: a closed page must not leave the scene half done.
        var results = await runner.RunAsync(
            commands,
            CommandPrincipal.System(scene.Name, allowed),
            new CommandOrigin(AuditActorSnapshot.From(actor), SceneId: id),
            null,
            CancellationToken.None);
        return new SceneActivationDto(results);
    }

    /// <summary>
    /// An Admin allowed an automation what its scenes did then. When this scene gets another safety-critical command, the
    /// automations that use it lose their permission until an Admin allows them again.
    /// </summary>
    private async Task<bool> WithdrawPermissionsAsync(
        Guid id,
        IReadOnlyList<SceneCommand> before,
        IReadOnlyList<SceneCommand> after,
        CancellationToken cancellationToken)
    {
        var facts = await checker.LoadAsync([before, after], [], cancellationToken);
        if (facts.CriticalCommands(after).IsSubsetOf(facts.CriticalCommands(before)))
        {
            return false;
        }

        var withdrawn = false;
        foreach (var automation in await db.Automations.Where(a => a.AllowSafetyCritical).ToListAsync(cancellationToken))
        {
            if (automation.GetDefinition().Actions.OfType<SceneAction>().Any(s => s.SceneId == id))
            {
                automation.AllowSafetyCritical = false;
                automation.Version++;
                withdrawn = true;
            }
        }

        return withdrawn;
    }

    private static AppError NotFound() => AppError.NotFound(ErrorCodes.ScenesNotFound, "No such scene.");

    private async Task<AppError?> ApplyAsync(
        Scene scene,
        SaveSceneRequest request,
        CommandPrincipal principal,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        var facts = await checker.LoadAsync([request.Commands], [], cancellationToken);
        var check = facts.CheckScene(request.Commands, request.AllowSafetyCritical);
        if (check.ToError() is { } invalid)
        {
            return invalid;
        }

        if (check.SafetyCritical && grants.Use(principal) is { } stepUp)
        {
            return stepUp;
        }

        scene.Name = request.Name.Trim();
        scene.CommandsJson = CapabilityJson.Serialize(request.Commands);
        scene.AllowSafetyCritical = check.SafetyCritical;
        scene.UpdatedAtUtc = now;
        return null;
    }

    private async Task SaveAsync(string action, Scene scene, CancellationToken cancellationToken)
    {
        // Saves the scene together with the audit entry.
        await auditLog.WriteAsync(
            new AuditEvent(action, SceneTarget, SceneRunner.IdOf(scene.Id), new { scene.Name, scene.AllowSafetyCritical }),
            cancellationToken);
        await publisher.AutomationsChangedAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<SceneDto>> ToDtosAsync(IReadOnlyList<Scene> scenes, CancellationToken cancellationToken)
    {
        var commands = scenes.Select(s => s.GetCommands()).ToList();
        var facts = await checker.LoadAsync(commands, [], cancellationToken);
        return
        [
            .. scenes.Zip(commands, (scene, list) =>
            {
                var check = facts.CheckScene(list, scene.AllowSafetyCritical);
                return new SceneDto(scene.Id, scene.Name, list, scene.AllowSafetyCritical, check.SafetyCritical, check.Problems, scene.Version, scene.UpdatedAtUtc);
            }),
        ];
    }
}
