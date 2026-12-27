using System.Security.Claims;
using ControlHome.Api.Hosting;
using ControlHome.Api.Http;
using ControlHome.Application.Notifications;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ControlHome.Api.Features.Notifications;

/// <summary>The signed-in person's own notifications.</summary>
public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var notifications = app.MapGroup("/api/notifications")
            .WithTags("Notifications")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        notifications.MapGet("", async Task<Ok<IReadOnlyList<NotificationDto>>> (ClaimsPrincipal user, NotificationService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ListAsync(IdOf(user), cancellationToken)))
            .WithName("listNotifications")
            .WithSummary("The reader's notifications, newest first.");

        notifications.MapPost("/read", async Task<NoContent> (
                ReadNotificationsRequest request,
                ClaimsPrincipal user,
                NotificationService service,
                CancellationToken cancellationToken) =>
            {
                await service.ReadAsync(IdOf(user), request.Ids, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("readNotifications")
            .WithSummary("Marks the given notifications as read.")
            .WithValidation<ReadNotificationsRequest>();

        notifications.MapDelete("/{id:guid}", async Task<Results<NoContent, ProblemHttpResult>> (
                Guid id,
                ClaimsPrincipal user,
                NotificationService service,
                CancellationToken cancellationToken) =>
            (await service.DeleteAsync(IdOf(user), id, cancellationToken)).ToHttpResult())
            .WithName("deleteNotification")
            .WithSummary("Deletes one notification of the reader.")
            .ProducesProblem(StatusCodes.Status404NotFound);

        notifications.MapPost("/delete", async Task<NoContent> (
                DeleteNotificationsRequest request,
                ClaimsPrincipal user,
                NotificationService service,
                CancellationToken cancellationToken) =>
            {
                await service.DeleteReadAsync(IdOf(user), request.Ids, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("deleteReadNotifications")
            .WithSummary("Deletes those of the given notifications that were read.")
            .WithValidation<DeleteNotificationsRequest>();

        return app;
    }

    private static Guid IdOf(ClaimsPrincipal user) =>
        CommandPrincipals.FromUser(user).UserId ?? throw new InvalidOperationException("A signed-in user has an id.");
}
