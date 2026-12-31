using ControlHome.Domain.Notifications;

namespace ControlHome.Application.Notifications;

/// <summary>A message for the reader.</summary>
/// <param name="AutomationId">The automation that sent it, if any (it may be gone).</param>
/// <param name="Title">The automation's or the person's name.</param>
/// <param name="Message">What an automation says; <c>null</c> for a message of the app itself (<paramref name="Code"/>).</param>
/// <param name="Code">Why the app wrote it: an error code or a <see cref="NotificationCodes"/> value.</param>
/// <param name="LastAtUtc">When it came last.</param>
/// <param name="Count">How often it came while it was unread.</param>
public sealed record NotificationDto(
    Guid Id,
    Guid? AutomationId,
    string Title,
    string? Message,
    string? Code,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastAtUtc,
    int Count,
    DateTimeOffset? ReadAtUtc)
{
    public static NotificationDto From(Notification row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new NotificationDto(row.Id, row.AutomationId, row.Title, row.Message, row.Code, row.CreatedAtUtc, row.LastAtUtc, row.Count, row.ReadAtUtc);
    }
}

/// <summary>A notification that just came (hub <c>NotificationReceived</c>, only for its recipient).</summary>
/// <param name="Quiet">The same one came a moment ago: do not pop it up again.</param>
public sealed record NotificationReceivedDto(NotificationDto Notification, bool Quiet);

/// <param name="Ids">The ones the page showed.</param>
public sealed record ReadNotificationsRequest(IReadOnlyList<Guid> Ids);

/// <param name="Ids">The ones the page showed as read.</param>
public sealed record DeleteNotificationsRequest(IReadOnlyList<Guid> Ids);

/// <summary>Messages the app itself writes, next to the error codes of loop protection.</summary>
public static class NotificationCodes
{
    /// <summary>An Admin added the reader to the people of the home.</summary>
    public const string PersonAdded = "people.added";

    public const string PersonDevicesChanged = "people.devices_changed";

    public const string PersonRemoved = "people.removed";
}
