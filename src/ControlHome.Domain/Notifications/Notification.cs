namespace ControlHome.Domain.Notifications;

/// <summary>A message for one account. Every recipient has their own row, so everybody reads and deletes their own.</summary>
public sealed class Notification
{
    /// <summary>The most an account keeps; the retention job deletes the oldest.</summary>
    public const int MaxPerUser = 200;
    public const int KeptDays = 90;
    public const int TitleMaxLength = 100;
    public const int MessageMaxLength = 500;
    public const int CodeMaxLength = 64;

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>The automation that sent it, if any (it may be gone).</summary>
    public Guid? AutomationId { get; set; }

    /// <summary>The automation's or the person's name.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>What an automation says; <c>null</c> for a message of the app itself (<see cref="Code"/>).</summary>
    public string? Message { get; set; }

    public string? Code { get; set; }

    /// <summary>How often it came while unread.</summary>
    public int Count { get; set; } = 1;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset LastAtUtc { get; set; }

    public DateTimeOffset? ReadAtUtc { get; set; }
}
