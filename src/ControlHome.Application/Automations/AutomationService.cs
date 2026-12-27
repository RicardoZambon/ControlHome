using ControlHome.Application.Abstractions;
using ControlHome.Application.Auditing;
using ControlHome.Application.Common;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Application.Runtime;
using ControlHome.Application.Security;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using Microsoft.EntityFrameworkCore;

namespace ControlHome.Application.Automations;

/// <summary>Automations: Admins edit them, Members run them by hand, everybody sees what they did.</summary>
public sealed class AutomationService(
    IControlHomeDb db,
    AutomationChecker checker,
    Household household,
    IAutomationRuntime runtime,
    SafetyGrantStore grants,
    IRuntimeStatus runtimeStatus,
    IRuntimeClock clock,
    IRealtimePublisher publisher,
    IAuditLog auditLog,
    TimeProvider timeProvider)
{
    public const string AutomationTarget = "automation";

    public async Task<IReadOnlyList<AutomationDto>> ListAsync(CommandPrincipal reader, CancellationToken cancellationToken)
    {
        var rules = await db.Automations.AsNoTracking().OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(cancellationToken);
        return await ToDtosAsync(rules, reader, cancellationToken);
    }

    public async Task<Result<AutomationDto>> GetAsync(Guid id, CommandPrincipal reader, CancellationToken cancellationToken)
    {
        var rule = await db.Automations.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        return rule is null ? NotFound() : (await ToDtosAsync([rule], reader, cancellationToken))[0];
    }

    /// <summary>
    /// Errors: 400 <c>validation.failed</c>; 403 <c>safety.step_up_required</c> and 423 <c>safety.locked</c> when it allows a
    /// safety-critical command; 409 <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result<AutomationDto>> CreateAsync(SaveAutomationRequest request, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();
        var rule = new AutomationRule { Id = Guid.CreateVersion7(), CreatedAtUtc = now };
        if (await ApplyAsync(rule, request, principal, now, cancellationToken) is { } error)
        {
            return error;
        }

        db.Automations.Add(rule);
        await SaveAsync(AuditActions.AutomationCreated, rule, cancellationToken);
        return await GetAsync(rule.Id, principal, cancellationToken);
    }

    /// <summary>Errors as for creating; 404 <c>automations.not_found</c>; 409 <c>automations.concurrency</c>.</summary>
    public async Task<Result<AutomationDto>> UpdateAsync(
        Guid id,
        SaveAutomationRequest request,
        CommandPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Automations.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) is not { } rule)
        {
            return NotFound();
        }

        if (rule.Version != request.Version)
        {
            return Outdated();
        }

        if (await ApplyAsync(rule, request, principal, timeProvider.GetUtcNow(), cancellationToken) is { } error)
        {
            return error;
        }

        rule.Version++;
        return await TrySaveAsync(AuditActions.AutomationUpdated, rule, cancellationToken) is { } outdated
            ? outdated
            : await GetAsync(id, principal, cancellationToken);
    }

    /// <summary>
    /// Switches it on or off. Its safety permission stays as the Admin gave it. Errors: 404 <c>automations.not_found</c>; 409
    /// <c>automations.concurrency</c>, <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result<AutomationDto>> SetEnabledAsync(Guid id, bool enabled, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        if (await db.Automations.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) is not { } rule)
        {
            return NotFound();
        }

        if (rule.Enabled != enabled)
        {
            rule.Enabled = enabled;
            rule.DisabledReason = null;
            rule.UpdatedAtUtc = timeProvider.GetUtcNow();
            rule.Version++;
            if (await TrySaveAsync(enabled ? AuditActions.AutomationEnabled : AuditActions.AutomationDisabled, rule, cancellationToken) is { } outdated)
            {
                return outdated;
            }
        }

        return await GetAsync(id, principal, cancellationToken);
    }

    /// <summary>Deletes it with its runs; an active run is stopped. Errors: 404, 409 <c>runtime.standby</c>, 503.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        if (await db.Automations.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) is not { } rule)
        {
            return NotFound();
        }

        db.Automations.Remove(rule);
        return await TrySaveAsync(AuditActions.AutomationDeleted, rule, cancellationToken) is { } outdated ? outdated : Result.Success();
    }

    /// <summary>
    /// Starts a run now, without its conditions, also when it is off. When it holds a safety-critical command, the person needs
    /// their own step-up. Errors: 404 <c>automations.not_found</c>; 403 <c>safety.step_up_required</c>; 423
    /// <c>safety.locked</c>; 409 <c>automations.already_running</c>, <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result<AutomationRunAcceptedDto>> RunAsync(Guid id, CommandPrincipal principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.CanControl)
        {
            return AppError.Forbidden(ErrorCodes.SafetyNotAllowed, "You are not allowed to run automations.");
        }

        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        if (await db.Automations.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken) is not { } rule)
        {
            return NotFound();
        }

        var definition = rule.GetDefinition();
        var facts = await checker.LoadAsync([], [definition], cancellationToken);
        var allowed = facts.CheckAutomation(definition, rule.GetApprovedCommands()).Approved(rule.GetApprovedCommands()).Count > 0;
        if (allowed && grants.Use(principal) is { } stepUp)
        {
            return stepUp;
        }

        var result = await runtime.RunAsync(ToSnapshot(rule) with { AllowSafetyCritical = allowed }, principal.Name ?? "?", cancellationToken);
        switch (result.Status)
        {
            case ManualRunStatus.AlreadyRunning:
                return AppError.Conflict(ErrorCodes.AutomationsAlreadyRunning, "The automation is running already.");
            case ManualRunStatus.Unavailable:
                return AppError.Unavailable(ErrorCodes.RuntimeStarting, "Automations are not running yet; try again in a moment.");
            default:
                await auditLog.WriteAsync(
                    new AuditEvent(
                        AuditActions.AutomationStarted,
                        AutomationTarget,
                        SceneRunner.IdOf(id),
                        new { rule.Name, result.RunId, SafetyCritical = allowed }),
                    cancellationToken);
                return new AutomationRunAcceptedDto(result.RunId);
        }
    }

    /// <summary>Its latest runs that the reader may see, newest first. Errors: 404 <c>automations.not_found</c>.</summary>
    public async Task<Result<IReadOnlyList<AutomationRunDto>>> ListRunsAsync(Guid id, CommandPrincipal reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (!await db.Automations.AnyAsync(a => a.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var runs = await db.AutomationRuns.AsNoTracking()
            .Where(r => r.AutomationId == id)
            .OrderByDescending(r => r.StartedAtUtc)
            .ThenByDescending(r => r.Id)
            .ToListAsync(cancellationToken);
        var shared = await household.SharedAsync(cancellationToken);
        var hidden = await PersonDevices.EndpointsAsync(db, cancellationToken);
        return Result<IReadOnlyList<AutomationRunDto>>.Success(
        [
            .. runs.Where(r => MaySee(r, reader, shared, hidden)).Select(r => new AutomationRunDto(
                r.Id,
                r.Status,
                r.Code,
                r.StartedAtUtc,
                r.FinishedAtUtc,
                r.GetTrace() ?? new RunTrace(new TriggerTrace("unknown"), null, []))),
        ]);
    }

    public static AutomationSnapshot ToSnapshot(AutomationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new AutomationSnapshot(rule.Id, rule.Name, rule.Enabled, rule.Version, rule.AllowSafetyCritical, rule.GetDefinition());
    }

    /// <summary>The home's place and time zone as the engine uses them (UTC without a home).</summary>
    public static async Task<HomeSettings> LoadHomeAsync(IControlHomeDb db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var home = await db.Homes.AsNoTracking()
            .Select(h => new { h.TimeZoneId, h.Latitude, h.Longitude })
            .SingleOrDefaultAsync(cancellationToken);
        return home is null
            ? HomeSettings.Utc
            : new HomeSettings(
                TimeZoneInfo.TryFindSystemTimeZoneById(home.TimeZoneId, out var zone) ? zone : TimeZoneInfo.Utc,
                home.Latitude,
                home.Longitude);
    }

    /// <summary>
    /// A run that looked at people tells where they were: only who may see all of them sees it, and nobody does once one of
    /// them stopped sharing. A run that shows a value of a person's device is hidden like the device's own history: it is from
    /// before the device was linked.
    /// </summary>
    private static bool MaySee(AutomationRun run, CommandPrincipal reader, IReadOnlySet<Guid> shared, IReadOnlySet<Guid> personEndpoints) =>
        run.GetTrace() is not { } trace
        || (!trace.Shows.Any(personEndpoints.Contains)
            && (!trace.UsesPresence || (reader.CanControl && trace.LookedAt.All(shared.Contains))));

    internal static AppError Outdated() =>
        AppError.Conflict(ErrorCodes.AutomationsConcurrency, "Somebody else changed it in the meantime; load it again.");

    private static AppError NotFound() => AppError.NotFound(ErrorCodes.AutomationsNotFound, "No such automation.");

    private async Task<AppError?> ApplyAsync(
        AutomationRule rule,
        SaveAutomationRequest request,
        CommandPrincipal principal,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (runtimeStatus.IntegrationChangeRefusal() is { } refused)
        {
            return refused;
        }

        var facts = await checker.LoadAsync([], [request.Definition], cancellationToken);
        var check = facts.CheckAutomation(request.Definition, request.AllowSafetyCritical);
        if (check.ToError() is { } invalid)
        {
            return invalid;
        }

        // Every save, not only the first: an edit could point the permission at another door.
        if (check.SafetyCritical && grants.Use(principal) is { } stepUp)
        {
            return stepUp;
        }

        rule.Name = request.Name.Trim();
        rule.Enabled = request.Enabled;
        rule.DisabledReason = null;
        rule.DefinitionJson = CapabilityJson.Serialize(request.Definition);
        rule.ApprovedCommandsJson = CapabilityJson.Serialize(check.Critical);
        rule.UpdatedAtUtc = now;
        return null;
    }

    private async Task<AppError?> TrySaveAsync(string action, AutomationRule rule, CancellationToken cancellationToken)
    {
        try
        {
            await SaveAsync(action, rule, cancellationToken);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Outdated();
        }
    }

    private async Task SaveAsync(string action, AutomationRule rule, CancellationToken cancellationToken)
    {
        // Saves the automation together with the audit entry.
        await auditLog.WriteAsync(
            new AuditEvent(action, AutomationTarget, SceneRunner.IdOf(rule.Id), new { rule.Name, rule.Enabled, rule.AllowSafetyCritical }),
            cancellationToken);

        // Saved: from here on a closed page must not keep the engine on the old version.
        await runtime.ReloadAsync();
        await publisher.AutomationsChangedAsync(CancellationToken.None);
    }

    /// <summary>The latest run of each automation that the reader may see.</summary>
    private async Task<Dictionary<Guid, AutomationRunSummaryDto>> LastRunsAsync(
        List<Guid> automationIds,
        CommandPrincipal reader,
        CancellationToken cancellationToken)
    {
        var shared = await household.SharedAsync(cancellationToken);
        var personEndpoints = await PersonDevices.EndpointsAsync(db, cancellationToken);
        var newest = await db.AutomationRuns.AsNoTracking()
            .Where(r => automationIds.Contains(r.AutomationId))
            .GroupBy(r => r.AutomationId)
            .Select(g => g.OrderByDescending(r => r.StartedAtUtc).ThenByDescending(r => r.Id).First())
            .ToListAsync(cancellationToken);
        var hidden = newest.Where(r => !MaySee(r, reader, shared, personEndpoints)).Select(r => r.AutomationId).ToList();
        if (hidden.Count > 0)
        {
            // There may be an older one that shows nobody.
            var older = await db.AutomationRuns.AsNoTracking().Where(r => hidden.Contains(r.AutomationId)).ToListAsync(cancellationToken);
            newest =
            [
                .. newest.Where(r => !hidden.Contains(r.AutomationId)),
                .. older.Where(r => MaySee(r, reader, shared, personEndpoints))
                    .GroupBy(r => r.AutomationId)
                    .Select(g => g.OrderByDescending(r => r.StartedAtUtc).ThenByDescending(r => r.Id).First()),
            ];
        }

        return newest.ToDictionary(r => r.AutomationId, r => new AutomationRunSummaryDto(r.Id, r.Status, r.Code, r.StartedAtUtc, r.FinishedAtUtc));
    }

    private async Task<IReadOnlyList<AutomationDto>> ToDtosAsync(
        IReadOnlyList<AutomationRule> rules,
        CommandPrincipal reader,
        CancellationToken cancellationToken)
    {
        var definitions = rules.Select(r => r.GetDefinition()).ToList();
        var facts = await checker.LoadAsync([], definitions, cancellationToken);
        var home = await LoadHomeAsync(db, cancellationToken);
        var ids = rules.Select(r => r.Id).ToList();
        var lastRuns = await LastRunsAsync(ids, reader, cancellationToken);
        var now = clock.Time.GetUtcNow();
        return
        [
            .. rules.Zip(definitions, (rule, definition) =>
            {
                var check = facts.CheckAutomation(definition, rule.GetApprovedCommands());
                return new AutomationDto(
                    rule.Id,
                    rule.Name,
                    rule.Enabled,
                    rule.DisabledReason,
                    definition,
                    rule.AllowSafetyCritical && check.Allowed,
                    check.SafetyCritical,
                    check.Problems,
                    rule.Enabled ? definition.Triggers.Min(t => Schedule.Next(t, now, home)) : null,
                    lastRuns.GetValueOrDefault(rule.Id),
                    rule.Version,
                    rule.UpdatedAtUtc);
            }),
        ];
    }
}
