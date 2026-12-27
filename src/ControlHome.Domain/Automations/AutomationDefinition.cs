using System.Text.Json;
using System.Text.Json.Serialization;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Domain.Automations;

/// <summary>What an automation does: any of its triggers starts it, its condition may stop it, then its actions run in order.</summary>
/// <param name="Triggers">At least one; any of them starts a run.</param>
/// <param name="Condition">Checked when a trigger fires; <c>null</c> always runs.</param>
/// <param name="Actions">At least one, run one after the other.</param>
/// <param name="Mode">What happens when a trigger fires while a run is active.</param>
public sealed record AutomationDefinition(
    IReadOnlyList<AutomationTrigger> Triggers,
    AutomationCondition? Condition,
    IReadOnlyList<AutomationAction> Actions,
    RunMode Mode = RunMode.Single);

/// <summary>What happens when a trigger fires while a run of the same automation is active.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RunMode>))]
public enum RunMode
{
    /// <summary>The new trigger is ignored.</summary>
    [JsonStringEnumMemberName("single")]
    Single,

    /// <summary>The active run is stopped and a new one starts.</summary>
    [JsonStringEnumMemberName("restart")]
    Restart,
}

/// <summary>A day of the week (the numbers match <see cref="DayOfWeek"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Weekday>))]
public enum Weekday
{
    [JsonStringEnumMemberName("sunday")]
    Sunday = 0,
    [JsonStringEnumMemberName("monday")]
    Monday = 1,
    [JsonStringEnumMemberName("tuesday")]
    Tuesday = 2,
    [JsonStringEnumMemberName("wednesday")]
    Wednesday = 3,
    [JsonStringEnumMemberName("thursday")]
    Thursday = 4,
    [JsonStringEnumMemberName("friday")]
    Friday = 5,
    [JsonStringEnumMemberName("saturday")]
    Saturday = 6,
}

[JsonConverter(typeof(JsonStringEnumConverter<SunEvent>))]
public enum SunEvent
{
    [JsonStringEnumMemberName("sunrise")]
    Sunrise,
    [JsonStringEnumMemberName("sunset")]
    Sunset,
}

/// <summary>One attribute of an endpoint, by names that survive a backup and restore (attribute ids do not).</summary>
public sealed record AttributeRef(Guid EndpointId, string CapabilityId, string Attribute);

/// <summary>What starts an automation (JSON discriminator <c>type</c>).</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TimeTrigger), TimeTrigger.Type)]
[JsonDerivedType(typeof(SunTrigger), SunTrigger.Type)]
[JsonDerivedType(typeof(StateTrigger), StateTrigger.Type)]
[JsonDerivedType(typeof(ThresholdTrigger), ThresholdTrigger.Type)]
[JsonDerivedType(typeof(ModeTrigger), ModeTrigger.Type)]
[JsonDerivedType(typeof(PresenceTrigger), PresenceTrigger.Type)]
public abstract record AutomationTrigger
{
    private protected AutomationTrigger()
    {
    }
}

/// <summary>A time of day in the home's time zone.</summary>
/// <param name="At"><c>HH:mm</c>.</param>
/// <param name="Weekdays">Only on these days; empty or <c>null</c> means every day.</param>
public sealed record TimeTrigger(string At, IReadOnlyList<Weekday>? Weekdays = null) : AutomationTrigger
{
    public const string Type = "time";
}

/// <summary>Sunrise or sunset at the home's location.</summary>
/// <param name="OffsetMinutes">Minutes after the event (negative: before).</param>
public sealed record SunTrigger(SunEvent Event, int OffsetMinutes = 0, IReadOnlyList<Weekday>? Weekdays = null) : AutomationTrigger
{
    public const string Type = "sun";
}

/// <summary>An attribute changes to a value. Values that become known (after a start) never count as a change.</summary>
/// <param name="From">Only when it had this value before; <c>null</c> means any.</param>
/// <param name="To">Only when it gets this value (for a button, the event name); <c>null</c> means any change.</param>
/// <param name="ForSeconds">The value must stay for this long first.</param>
public sealed record StateTrigger(
    Guid EndpointId,
    string CapabilityId,
    string Attribute,
    StateValue? From = null,
    StateValue? To = null,
    int ForSeconds = 0) : AutomationTrigger
{
    public const string Type = "state";

    [JsonIgnore]
    public AttributeRef Ref => new(EndpointId, CapabilityId, Attribute);
}

/// <summary>A number crosses into a range (above, below, or between both).</summary>
/// <param name="ForSeconds">The number must stay in the range for this long first.</param>
public sealed record ThresholdTrigger(
    Guid EndpointId,
    string CapabilityId,
    string Attribute,
    double? Above = null,
    double? Below = null,
    int ForSeconds = 0) : AutomationTrigger
{
    public const string Type = "threshold";

    [JsonIgnore]
    public AttributeRef Ref => new(EndpointId, CapabilityId, Attribute);
}

/// <summary>
/// The home mode changes. Every Member may set the mode, so a run started this way never sends a safety-critical command.
/// </summary>
/// <param name="To">Only to this mode; <c>null</c> means any change.</param>
public sealed record ModeTrigger(HomeMode? To = null) : AutomationTrigger
{
    public const string Type = "mode";
}

[JsonConverter(typeof(JsonStringEnumConverter<PresenceEvent>))]
public enum PresenceEvent
{
    [JsonStringEnumMemberName("arrives")]
    Arrives,
    [JsonStringEnumMemberName("leaves")]
    Leaves,
}

/// <summary>
/// Somebody comes home or goes. Without a person it means the household: the first one who arrives, or the last one who
/// leaves. Only people who share where they are count.
/// </summary>
public sealed record PresenceTrigger(PresenceEvent Event, Guid? PersonId = null) : AutomationTrigger
{
    public const string Type = "presence";
}

/// <summary>A condition tree (JSON discriminator <c>type</c>).</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AllCondition), AllCondition.Type)]
[JsonDerivedType(typeof(AnyCondition), AnyCondition.Type)]
[JsonDerivedType(typeof(NotCondition), NotCondition.Type)]
[JsonDerivedType(typeof(StateCondition), StateCondition.Type)]
[JsonDerivedType(typeof(ThresholdCondition), ThresholdCondition.Type)]
[JsonDerivedType(typeof(TimeCondition), TimeCondition.Type)]
[JsonDerivedType(typeof(ModeCondition), ModeCondition.Type)]
[JsonDerivedType(typeof(PresenceCondition), PresenceCondition.Type)]
public abstract record AutomationCondition
{
    private protected AutomationCondition()
    {
    }
}

/// <summary>Every condition is met.</summary>
public sealed record AllCondition(IReadOnlyList<AutomationCondition> Conditions) : AutomationCondition
{
    public const string Type = "all";
}

/// <summary>At least one condition is met.</summary>
public sealed record AnyCondition(IReadOnlyList<AutomationCondition> Conditions) : AutomationCondition
{
    public const string Type = "any";
}

/// <summary>The condition is not met (an unknown value stays unknown, so it does not count).</summary>
public sealed record NotCondition(AutomationCondition Condition) : AutomationCondition
{
    public const string Type = "not";
}

/// <summary>An attribute has a value.</summary>
public sealed record StateCondition(Guid EndpointId, string CapabilityId, string Attribute, StateValue Is) : AutomationCondition
{
    public const string Type = "state";

    [JsonIgnore]
    public AttributeRef Ref => new(EndpointId, CapabilityId, Attribute);
}

/// <summary>A number is above, below, or between both.</summary>
public sealed record ThresholdCondition(
    Guid EndpointId,
    string CapabilityId,
    string Attribute,
    double? Above = null,
    double? Below = null) : AutomationCondition
{
    public const string Type = "threshold";

    [JsonIgnore]
    public AttributeRef Ref => new(EndpointId, CapabilityId, Attribute);
}

/// <summary>
/// The time of day in the home's time zone: from <paramref name="After"/> (included) to <paramref name="Before"/> (not
/// included). A window that ends earlier than it starts goes past midnight and belongs to the day it started.
/// </summary>
public sealed record TimeCondition(string? After = null, string? Before = null, IReadOnlyList<Weekday>? Weekdays = null) : AutomationCondition
{
    public const string Type = "time";
}

/// <summary>The home is in this mode.</summary>
public sealed record ModeCondition(HomeMode Is) : AutomationCondition
{
    public const string Type = "mode";
}

/// <summary>
/// A person is at home or away. Without a person: anybody is at home, or everybody is away. Only people who share where they
/// are count; an unknown state stays unknown.
/// </summary>
public sealed record PresenceCondition(PresenceState Is, Guid? PersonId = null) : AutomationCondition
{
    public const string Type = "presence";
}

/// <summary>A step of an automation (JSON discriminator <c>type</c>).</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(CommandAction), CommandAction.Type)]
[JsonDerivedType(typeof(SceneAction), SceneAction.Type)]
[JsonDerivedType(typeof(DelayAction), DelayAction.Type)]
[JsonDerivedType(typeof(NotifyAction), NotifyAction.Type)]
[JsonDerivedType(typeof(ModeAction), ModeAction.Type)]
public abstract record AutomationAction
{
    private protected AutomationAction()
    {
    }

    /// <summary>Go on with the next step when this one fails (otherwise the run ends as failed).</summary>
    public bool ContinueOnError { get; init; }
}

/// <summary>Sends a command to an endpoint.</summary>
public sealed record CommandAction(Guid EndpointId, string CapabilityId, string Command, JsonElement? Arguments = null) : AutomationAction
{
    public const string Type = "command";
}

/// <summary>Activates a scene.</summary>
public sealed record SceneAction(Guid SceneId) : AutomationAction
{
    public const string Type = "scene";
}

/// <summary>Waits.</summary>
public sealed record DelayAction(int Seconds) : AutomationAction
{
    public const string Type = "delay";
}

/// <summary>
/// Puts a message into the notification center of everybody. When the run looked at people, only of those who may see where
/// all of them are.
/// </summary>
public sealed record NotifyAction(string Message) : AutomationAction
{
    public const string Type = "notify";
}

/// <summary>Sets the home mode.</summary>
public sealed record ModeAction(HomeMode Mode) : AutomationAction
{
    public const string Type = "mode";
}

/// <summary>One command of a scene.</summary>
public sealed record SceneCommand(Guid EndpointId, string CapabilityId, string Command, JsonElement? Arguments = null);
