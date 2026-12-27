using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;

namespace ControlHome.Automation;

/// <summary>Whether a value change fires a state or threshold trigger, or lets a "for" wait go on.</summary>
public static class TriggerMatcher
{
    public static AttributeRef? AttributeOf(AutomationTrigger trigger) => trigger switch
    {
        StateTrigger state => state.Ref,
        ThresholdTrigger threshold => threshold.Ref,
        _ => null,
    };

    public static TimeSpan WaitOf(AutomationTrigger trigger) => trigger switch
    {
        StateTrigger state => TimeSpan.FromSeconds(state.ForSeconds),
        ThresholdTrigger threshold => TimeSpan.FromSeconds(threshold.ForSeconds),
        _ => TimeSpan.Zero,
    };

    /// <summary>The change fires the trigger (or starts its "for" wait).</summary>
    public static bool Fires(AutomationTrigger trigger, AttributeChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Value.Kind == StateValueKind.Null)
        {
            return false;
        }

        if (change.IsEvent)
        {
            // A button press has no previous state: only the event counts.
            return trigger is StateTrigger state && (state.To is null || state.To.Equals(change.Value));
        }

        if (change.Previous is null || change.Previous.Kind == StateValueKind.Null || change.Previous.Equals(change.Value))
        {
            return false;
        }

        if (change.PreviousRestored)
        {
            // The change may have happened while the app was down. It fires nothing, but "open for 10 minutes" can start counting.
            return CanResume(trigger) && Holds(trigger, change.Value);
        }

        return trigger switch
        {
            StateTrigger state => (state.From is null || state.From.Equals(change.Previous)) && Holds(state, change.Value),
            ThresholdTrigger threshold => Holds(threshold, change.Value) && !Holds(threshold, change.Previous),
            _ => false,
        };
    }

    /// <summary>
    /// The mode change or movement fires the trigger. A state that becomes known is not a movement: only home to away and back
    /// count.
    /// </summary>
    public static bool Fires(AutomationTrigger trigger, HomeChange change)
    {
        switch (trigger, change)
        {
            case (ModeTrigger mode, ModeChange changed):
                return mode.To is null || mode.To == changed.To;
            case (PresenceTrigger presence, PresenceChange moved) when presence.PersonId is null || presence.PersonId == moved.PersonId:
                var (from, to) = presence.Event == PresenceEvent.Arrives
                    ? (PresenceState.Away, PresenceState.Home)
                    : (PresenceState.Home, PresenceState.Away);
                return moved.Before.StateOf(presence.PersonId) == from && moved.After.StateOf(presence.PersonId) == to;
            default:
                return false;
        }
    }

    /// <summary>The value is one the trigger waits on.</summary>
    public static bool Holds(AutomationTrigger trigger, StateValue value) => trigger switch
    {
        StateTrigger state => state.To is null || state.To.Equals(value),
        ThresholdTrigger threshold => value?.N is { } number && Ranges.Contains(number, threshold.Above, threshold.Below),
        _ => false,
    };

    /// <summary>
    /// A "for" wait that can continue after a restart from when the value last changed: only for a fixed state. A number
    /// keeps changing inside its range, so nobody knows when it entered.
    /// </summary>
    public static bool CanResume(AutomationTrigger trigger) => trigger is StateTrigger { To: not null, From: null, ForSeconds: > 0 };
}
