using System.Text.Json.Serialization;

namespace ControlHome.Domain.Homes;

/// <summary>Whether somebody is at home.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PresenceState>))]
public enum PresenceState
{
    [JsonStringEnumMemberName("unknown")]
    Unknown,
    [JsonStringEnumMemberName("home")]
    Home,
    [JsonStringEnumMemberName("away")]
    Away,
}

/// <summary>Somebody who lives here. Where they are is private until they share it.</summary>
public sealed class Person
{
    public const int NameMaxLength = 100;
    public const int DefaultAwayAfterMinutes = 10;
    public const int MinAwayAfterMinutes = 1;
    public const int MaxAwayAfterMinutes = 60;
    public const int MaxTrackers = 5;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Their account, chosen once. Without one (a child) the Admins manage them.</summary>
    public Guid? UserId { get; set; }

    /// <summary>Their devices count. Only the person switches this on.</summary>
    public bool Tracked { get; set; }

    /// <summary>Admins, Members and automations see where they are. Only the person switches this on.</summary>
    public bool Shared { get; set; }

    /// <summary>How long every device must report "not present" before they are away.</summary>
    public int AwayAfterMinutes { get; set; } = DefaultAwayAfterMinutes;

    public PresenceState State { get; set; }

    /// <summary>The state was chosen on a page, not reported by a device: it never opens anything.</summary>
    public bool SetByHand { get; set; }

    /// <summary>What the devices said last. A choice by hand holds until they say something new.</summary>
    public PresenceState DeviceState { get; set; }

    public DateTimeOffset? StateSinceUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public List<PersonTracker> Trackers { get; set; } = [];

    /// <summary>What the devices said no longer counts. A state chosen by hand stays.</summary>
    public void ForgetDevices()
    {
        DeviceState = PresenceState.Unknown;
        if (!SetByHand)
        {
            State = PresenceState.Unknown;
            StateSinceUtc = null;
        }
    }
}

/// <summary>A device (one endpoint with the presence capability) that shows whether a person is at home.</summary>
public sealed class PersonTracker
{
    public Guid PersonId { get; set; }

    public Guid EndpointId { get; set; }
}
