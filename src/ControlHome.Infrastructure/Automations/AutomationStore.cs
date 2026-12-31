using System.Globalization;
using ControlHome.Application.Abstractions;
using ControlHome.Application.Auditing;
using ControlHome.Application.Automations;
using ControlHome.Application.Notifications;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Automation;
using ControlHome.Domain.Auditing;
using ControlHome.Domain.Automations;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControlHome.Infrastructure.Automations;

/// <summary>
/// The engine's database side. Runs are queued and written by one background loop, so a slow or missing database never holds
/// up an automation; while it is down, up to <see cref="MaxPending"/> runs wait. Keeps the last
/// <see cref="KeptRuns"/> runs and <see cref="KeptUnmet"/> "conditions not met" results of each automation.
/// </summary>
public sealed partial class AutomationStore(
    IServiceScopeFactory scopes,
    IRealtimePublisher publisher,
    NotificationSender notifications,
    TimeProvider time,
    ILogger<AutomationStore> logger) : IAutomationStore
{
    public const int KeptRuns = 50;
    public const int KeptUnmet = 20;
    public const int MaxPending = 1000;

    /// <summary><see cref="SqlException.Number"/> of a command that took too long: worth another try.</summary>
    private const int SqlTimeout = -2;

    /// <summary>Between two writes: a busy automation is written, and announced to the pages, a few times a second at most.</summary>
    private static readonly TimeSpan _spacing = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _stopTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0);

    // The newest state of each run, in the order the runs were first seen.
    private readonly OrderedDictionary<Guid, AutomationRun> _runs = [];
    private readonly List<(AutomationSnapshot Automation, string Reason)> _disables = [];

    private CancellationTokenSource? _stopping;
    private Task _loop = Task.CompletedTask;

    public async Task<EngineSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
        var home = await AutomationService.LoadHomeAsync(db, cancellationToken).ConfigureAwait(false);
        var rules = await db.Automations.AsNoTracking().OrderBy(a => a.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new EngineSnapshot(home, [.. rules.Select(AutomationService.ToSnapshot)]);
    }

    public void SaveRun(AutomationRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_lock)
        {
            _runs[run.Id] = run;
            if (_runs.Count > MaxPending)
            {
                _runs.RemoveAt(0);
            }
        }

        _signal.Release();
    }

    public void Disable(AutomationSnapshot automation, string reason)
    {
        lock (_lock)
        {
            _disables.Add((automation, reason));
        }

        _signal.Release();
    }

    public void Start()
    {
        if (_stopping is not null)
        {
            return;
        }

        _stopping = new CancellationTokenSource();
        var token = _stopping.Token;
        _loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
    }

    /// <summary>Stops the loop and tries once to write what is left.</summary>
    public async Task StopAsync()
    {
        if (_stopping is null)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stopping.Dispose();
        _stopping = null;
        using var timeout = new CancellationTokenSource(_stopTimeout);
        await WriteAsync(timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Drops what is queued and waits for a write in progress.</summary>
    public async Task ClearAsync()
    {
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                _runs.Clear();
                _disables.Clear();
            }
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync(stopping).ConfigureAwait(false);
                while (_signal.Wait(0, CancellationToken.None))
                {
                    // One write covers everything queued so far.
                }

                if (await WriteAsync(stopping).ConfigureAwait(false))
                {
                    await Task.Delay(_spacing, time, stopping).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(_retryDelay, time, stopping).ConfigureAwait(false);
                    _signal.Release();
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // StopAsync writes the rest.
        }
    }

    /// <summary>Writes what is queued; false when the database did not take it (it stays queued).</summary>
    private async Task<bool> WriteAsync(CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        List<AutomationRun> runs;
        List<(AutomationSnapshot Automation, string Reason)> disables;
        IReadOnlyList<RunTrace> hidden;
        try
        {
            lock (_lock)
            {
                runs = [.. _runs.Values];
                disables = [.. _disables];
                _runs.Clear();
                _disables.Clear();
            }

            if (runs.Count == 0 && disables.Count == 0)
            {
                return true;
            }

            // Only runs that show where somebody is: even an empty message would tell the others that somebody moved.
            var traces = runs.Select(r => r.GetTrace()).ToList();
            hidden = disables.Count == 0 && traces.All(t => t is { UsesPresence: true }) ? [.. traces.OfType<RunTrace>()] : [];

            try
            {
                foreach (var (automation, reason) in disables.ToList())
                {
                    await DisableAsync(automation, reason, cancellationToken).ConfigureAwait(false);
                    disables.Remove((automation, reason));
                }

                foreach (var group in runs.GroupBy(r => r.AutomationId).ToList())
                {
                    await WriteAsync(group.Key, [.. group], cancellationToken).ConfigureAwait(false);
                    runs.RemoveAll(r => r.AutomationId == group.Key);
                }
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    LogWriteFailed(ex, runs.Count);
                }

                Requeue(runs, disables);
                return false;
            }
        }
        finally
        {
            _writing.Release();
        }

        try
        {
            if (hidden.Count == 0)
            {
                await publisher.AutomationsChangedAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var scope = scopes.CreateAsyncScope();
                var household = scope.ServiceProvider.GetRequiredService<Household>();
                var readers = new HashSet<Guid>();
                foreach (var trace in hidden)
                {
                    readers.UnionWith(await household.WhoSeesAllAsync(trace.LookedAt, cancellationToken).ConfigureAwait(false));
                }

                await publisher.AutomationsChangedAsync([.. readers], cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            LogPublishFailed(ex);
        }

        return true;
    }

    private void Requeue(List<AutomationRun> runs, List<(AutomationSnapshot Automation, string Reason)> disables)
    {
        lock (_lock)
        {
            // Before what was queued meanwhile; a newer state of the same run wins.
            var newer = _runs.Values.ToList();
            _runs.Clear();
            foreach (var run in runs.Concat(newer).TakeLast(MaxPending))
            {
                _runs[run.Id] = run;
            }

            _disables.InsertRange(0, disables);
        }
    }

    private async Task WriteAsync(Guid automationId, IReadOnlyList<AutomationRun> runs, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
        if (!await db.Automations.AnyAsync(a => a.Id == automationId, cancellationToken).ConfigureAwait(false))
        {
            return; // deleted meanwhile, and its runs with it
        }

        var ids = runs.Select(r => r.Id).ToList();
        var known = await db.AutomationRuns.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, cancellationToken).ConfigureAwait(false);
        foreach (var run in runs)
        {
            if (known.TryGetValue(run.Id, out var row))
            {
                row.Status = run.Status;
                row.Code = run.Code;
                row.FinishedAtUtc = run.FinishedAtUtc;
                row.TraceJson = run.TraceJson;
            }
            else
            {
                // A copy: the context would otherwise track the queued object, which a retry adds again.
                db.AutomationRuns.Add(new AutomationRun
                {
                    Id = run.Id,
                    AutomationId = run.AutomationId,
                    Status = run.Status,
                    Code = run.Code,
                    StartedAtUtc = run.StartedAtUtc,
                    FinishedAtUtc = run.FinishedAtUtc,
                    TraceJson = run.TraceJson,
                });
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is not SqlException { Number: SqlTimeout })
        {
            if (await db.Automations.AsNoTracking().AnyAsync(a => a.Id == automationId, cancellationToken).ConfigureAwait(false))
            {
                // The database answers but refuses these rows: trying again would block every other run.
                LogRunsRefused(ex, runs.Count, automationId);
            }

            return;
        }

        await PruneAsync(db.AutomationRuns.Where(r => r.AutomationId == automationId && r.Status != AutomationRunStatuses.ConditionsNotMet), KeptRuns)
            .ConfigureAwait(false);
        await PruneAsync(db.AutomationRuns.Where(r => r.AutomationId == automationId && r.Status == AutomationRunStatuses.ConditionsNotMet), KeptUnmet)
            .ConfigureAwait(false);

        async Task PruneAsync(IQueryable<AutomationRun> of, int keep)
        {
            var old = await of.OrderByDescending(r => r.StartedAtUtc).ThenByDescending(r => r.Id).Skip(keep).Select(r => r.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (old.Count > 0)
            {
                await db.AutomationRuns.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DisableAsync(AutomationSnapshot automation, string reason, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
        var rule = await db.Automations.SingleOrDefaultAsync(a => a.Id == automation.Id, cancellationToken).ConfigureAwait(false);
        if (rule is null || rule.Version != automation.Version || !rule.Enabled)
        {
            return; // changed meanwhile: the engine already runs (or will load) the new version
        }

        rule.Enabled = false;
        rule.DisabledReason = reason;
        rule.Version++;
        rule.UpdatedAtUtc = time.GetUtcNow();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IAuditLog>().WriteAsync(
                new AuditEvent(
                    AuditActions.AutomationDisabled,
                    AutomationService.AutomationTarget,
                    rule.Id.ToString("D", CultureInfo.InvariantCulture),
                    new { rule.Name, Reason = reason })
                {
                    Actor = new AuditActorSnapshot(AuditActorType.System, null, rule.Name, null),
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return; // an Admin saved it at the same moment
        }

        try
        {
            await notifications.SendToEverybodyAsync(new NotificationDraft(rule.Name, rule.Id, Code: reason), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogPublishFailed(ex); // It is off already, and the page shows why.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save {Runs} automation runs; trying again")]
    private partial void LogWriteFailed(Exception exception, int runs);

    [LoggerMessage(Level = LogLevel.Error, Message = "The database refused {Runs} runs of automation {AutomationId}")]
    private partial void LogRunsRefused(Exception exception, int runs, Guid automationId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not announce automation runs")]
    private partial void LogPublishFailed(Exception exception);
}
