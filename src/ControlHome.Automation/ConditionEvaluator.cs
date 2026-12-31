using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Automation;

/// <summary>Evaluates condition trees with a third result, "unknown" (<c>null</c>), that never counts as met.</summary>
public static class ConditionEvaluator
{
    /// <param name="onlyLive">
    /// A value, or where somebody is, counts only when the device confirmed it and can be reached now; otherwise it is unknown. For safety-critical
    /// commands: "the door is closed" from last week must not open anything.
    /// </param>
    public static ConditionTrace Evaluate(
        AutomationCondition condition,
        IStateReader states,
        DateTimeOffset now,
        TimeZoneInfo zone,
        bool onlyLive = false)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(states);
        switch (condition)
        {
            case AllCondition all:
            {
                var children = all.Conditions.Select(c => Evaluate(c, states, now, zone, onlyLive)).ToList();
                bool? result = children.Any(c => c.Result == false) ? false : children.Any(c => c.Result is null) ? null : true;
                return new ConditionTrace(AllCondition.Type, result, Children: children);
            }

            case AnyCondition any:
            {
                var children = any.Conditions.Select(c => Evaluate(c, states, now, zone, onlyLive)).ToList();
                bool? result = children.Any(c => c.Result == true) ? true : children.Any(c => c.Result is null) ? null : false;
                return new ConditionTrace(AnyCondition.Type, result, Children: children);
            }

            case NotCondition not:
            {
                var child = Evaluate(not.Condition, states, now, zone, onlyLive);
                return new ConditionTrace(NotCondition.Type, !child.Result, Children: [child]);
            }

            case StateCondition state:
            {
                var value = Known(states.Find(state.Ref), onlyLive);
                return new ConditionTrace(
                    StateCondition.Type,
                    value is null ? null : value.Equals(state.Is),
                    state.EndpointId,
                    state.CapabilityId,
                    state.Attribute,
                    value);
            }

            case ThresholdCondition threshold:
            {
                var value = Known(states.Find(threshold.Ref), onlyLive);
                return new ConditionTrace(
                    ThresholdCondition.Type,
                    value?.N is { } number ? Ranges.Contains(number, threshold.Above, threshold.Below) : null,
                    threshold.EndpointId,
                    threshold.CapabilityId,
                    threshold.Attribute,
                    value);
            }

            case TimeCondition time:
                return new ConditionTrace(TimeCondition.Type, InWindow(time, LocalTime.FromUtc(now, zone)));
            case ModeCondition mode:
            {
                var actual = states.Home.Mode;
                return new ConditionTrace(ModeCondition.Type, actual == mode.Is, Mode: actual);
            }

            case PresenceCondition presence:
            {
                var home = onlyLive ? states.Home.Confirmed() : states.Home;
                var actual = home.StateOf(presence.PersonId);
                return new ConditionTrace(
                    PresenceCondition.Type,
                    actual == PresenceState.Unknown ? null : actual == presence.Is,
                    Presence: actual,
                    PersonId: presence.PersonId,
                    People: home.Counted(presence.PersonId));
            }

            default:
                return new ConditionTrace("unknown", null);
        }
    }

    /// <summary>Whether a local time is inside the window (see <see cref="TimeCondition"/>).</summary>
    public static bool InWindow(TimeCondition window, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(window);
        var time = TimeOnly.FromDateTime(local);
        var date = DateOnly.FromDateTime(local);
        var after = LocalTime.TryParse(window.After, out var from) ? from : TimeOnly.MinValue;
        TimeOnly? before = LocalTime.TryParse(window.Before, out var to) ? to : null;

        if (before is { } end && end <= after)
        {
            // Past midnight: the early part belongs to the day before.
            if (time >= after)
            {
                return Schedule.Includes(window.Weekdays, date);
            }

            return time < end && Schedule.Includes(window.Weekdays, date.AddDays(-1));
        }

        return time >= after && (before is null || time < before) && Schedule.Includes(window.Weekdays, date);
    }

    private static StateValue? Known(StateReading? reading, bool onlyLive) =>
        reading is null || reading.Value.Kind == StateValueKind.Null || (onlyLive && !reading.IsLive) ? null : reading.Value;
}

internal static class Ranges
{
    /// <summary>Strictly above and below the given bounds.</summary>
    public static bool Contains(double value, double? above, double? below) =>
        (above is null || value > above) && (below is null || value < below);
}
