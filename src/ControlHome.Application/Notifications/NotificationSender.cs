using ControlHome.Application.Abstractions;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Application.Runtime;
using ControlHome.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlHome.Application.Notifications;

/// <summary>What to tell; who gets it is decided when it is sent.</summary>
public sealed record NotificationDraft(string Title, Guid? AutomationId = null, string? Message = null, string? Code = null);

/// <summary>
/// Stores a notification for each recipient and shows it on their open pages. One that is still unread is counted instead of
/// stored again.
/// </summary>
public sealed class NotificationSender(IServiceScopeFactory scopes, IRealtimePublisher publisher, IRuntimeClock clock)
{
    /// <summary>The same notification pops up again only after this long without it.</summary>
    public static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(5);

    // One at a time, so two of the same become one entry.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Tells every account that can sign in.</summary>
    public Task SendToEverybodyAsync(NotificationDraft draft, CancellationToken cancellationToken) =>
        SendAsync(async household => [.. (await household.AccountsAsync()).Select(a => a.Id)], draft, cancellationToken);

    /// <summary>Tells who may see where all of these people are.</summary>
    public Task SendAboutAsync(IReadOnlyList<Guid> people, NotificationDraft draft, CancellationToken cancellationToken) =>
        SendAsync(household => household.WhoSeesAllAsync(people, cancellationToken), draft, cancellationToken);

    public Task SendToAsync(IReadOnlyList<Guid> userIds, NotificationDraft draft, CancellationToken cancellationToken) =>
        SendAsync(
            async household => [.. (await household.AccountsAsync()).Select(a => a.Id).Intersect(userIds)],
            draft,
            cancellationToken);

    private async Task SendAsync(Func<Household, Task<IReadOnlyList<Guid>>> recipients, NotificationDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        List<(Guid UserId, NotificationReceivedDto Received)> sent = [];
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
            var userIds = await recipients(scope.ServiceProvider.GetRequiredService<Household>()).ConfigureAwait(false);
            if (userIds.Count == 0)
            {
                return;
            }

            var now = clock.Time.GetUtcNow();
            var title = Fit(draft.Title, Notification.TitleMaxLength)!;
            var message = Fit(draft.Message, Notification.MessageMaxLength);
            var unread = (await db.Notifications.AsNoTracking()
                    .Where(n => userIds.Contains(n.UserId)
                        && n.ReadAtUtc == null
                        && n.AutomationId == draft.AutomationId
                        && n.Code == draft.Code
                        && n.Title == title
                        && n.Message == message)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false))
                .GroupBy(n => n.UserId)
                .ToDictionary(g => g.Key, g => g.MaxBy(n => n.LastAtUtc)!);
            foreach (var userId in userIds)
            {
                // Each recipient alone: somebody who reads or deletes theirs right now changes nothing for the others.
                var quiet = false;
                if (unread.TryGetValue(userId, out var row)
                    && await db.Notifications
                        .Where(n => n.Id == row.Id && n.ReadAtUtc == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.Count, n => n.Count + 1).SetProperty(n => n.LastAtUtc, now), cancellationToken)
                        .ConfigureAwait(false) > 0)
                {
                    quiet = now - row.LastAtUtc < QuietFor;
                    row.Count++;
                    row.LastAtUtc = now;
                }
                else
                {
                    row = new Notification
                    {
                        Id = Guid.CreateVersion7(),
                        UserId = userId,
                        AutomationId = draft.AutomationId,
                        Title = title,
                        Message = message,
                        Code = draft.Code,
                        CreatedAtUtc = now,
                        LastAtUtc = now,
                    };
                    db.Notifications.Add(row);
                    try
                    {
                        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (DbUpdateException)
                    {
                        db.Notifications.Remove(row); // Not saved, so this only forgets it.
                        if ((await scope.ServiceProvider.GetRequiredService<Household>().AccountsAsync().ConfigureAwait(false)).Any(a => a.Id == userId))
                        {
                            throw;
                        }

                        continue; // The account was deleted in the meantime.
                    }
                }

                sent.Add((userId, new NotificationReceivedDto(NotificationDto.From(row), quiet)));
            }

        }
        finally
        {
            _gate.Release();
        }

        // Saved: a page that misses this finds it in the list.
        foreach (var (userId, received) in sent)
        {
            await publisher.NotificationReceivedAsync(userId, received, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static string? Fit(string? text, int length) => text is { } some && some.Length > length ? some[..length] : text;
}
