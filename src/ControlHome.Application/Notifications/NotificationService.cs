using ControlHome.Application.Abstractions;
using ControlHome.Application.Common;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Application.Runtime;
using ControlHome.Domain.Notifications;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControlHome.Application.Notifications;

public sealed class ReadNotificationsRequestValidator : AbstractValidator<ReadNotificationsRequest>
{
    public ReadNotificationsRequestValidator()
    {
        RuleFor(x => x.Ids).NotNull();
        RuleFor(x => x.Ids.Count).LessThanOrEqualTo(Notification.MaxPerUser).When(x => x.Ids is not null).OverridePropertyName("Ids");
    }
}

public sealed class DeleteNotificationsRequestValidator : AbstractValidator<DeleteNotificationsRequest>
{
    public DeleteNotificationsRequestValidator()
    {
        RuleFor(x => x.Ids).NotNull();
        RuleFor(x => x.Ids.Count).LessThanOrEqualTo(Notification.MaxPerUser).When(x => x.Ids is not null).OverridePropertyName("Ids");
    }
}

/// <summary>The signed-in person's own notifications. Nobody reaches those of somebody else.</summary>
public sealed class NotificationService(IControlHomeDb db, IRealtimePublisher publisher, IRuntimeClock clock)
{
    /// <summary>Newest first.</summary>
    public async Task<IReadOnlyList<NotificationDto>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
    [
        .. (await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId)
            .OrderByDescending(n => n.LastAtUtc)
            .ThenByDescending(n => n.Id)
            .Take(Notification.MaxPerUser)
            .ToListAsync(cancellationToken)).Select(NotificationDto.From),
    ];

    public async Task ReadAsync(Guid userId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        DateTimeOffset? now = clock.Time.GetUtcNow();
        await db.Notifications
            .Where(n => n.UserId == userId && ids.Contains(n.Id) && n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), cancellationToken);
        await publisher.NotificationsChangedAsync(userId, CancellationToken.None);
    }

    /// <summary>Errors: 404 <c>notifications.not_found</c>.</summary>
    public async Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        if (await db.Notifications.Where(n => n.UserId == userId && n.Id == id).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            return AppError.NotFound(ErrorCodes.NotificationsNotFound, "No such notification.");
        }

        await publisher.NotificationsChangedAsync(userId, CancellationToken.None);
        return Result.Success();
    }

    /// <summary>Deletes the given ones that were read; one that came again meanwhile is unread and stays.</summary>
    public async Task DeleteReadAsync(Guid userId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await db.Notifications.Where(n => n.UserId == userId && ids.Contains(n.Id) && n.ReadAtUtc != null).ExecuteDeleteAsync(cancellationToken);
        await publisher.NotificationsChangedAsync(userId, CancellationToken.None);
    }
}

public static class NotificationsServiceCollectionExtensions
{
    /// <summary>The people of the home and the notification center.</summary>
    public static IServiceCollection AddPeopleAndNotifications(this IServiceCollection services)
    {
        services.TryAddSingleton<IHomeRuntime>(NoHomeRuntime.Instance);
        services.TryAddSingleton<NotificationSender>();
        services.TryAddScoped<Household>();
        services.AddScoped<PeopleService>();
        services.AddScoped<NotificationService>();
        return services;
    }
}
