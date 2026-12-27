namespace ControlHome.Domain.Homes;

/// <summary>What devices say about a person, and people about the household.</summary>
public static class PresenceRules
{
    /// <param name="present">Each device: present, not present, or <c>null</c> when it is silent or offline.</param>
    public static PresenceState Observe(IReadOnlyCollection<bool?> present)
    {
        ArgumentNullException.ThrowIfNull(present);
        return present.Any(p => p == true) ? PresenceState.Home
            : present.Count > 0 && present.All(p => p == false) ? PresenceState.Away
            : PresenceState.Unknown;
    }

    /// <summary>Home with anybody at home, away when everybody is known to be away.</summary>
    public static PresenceState Household(IReadOnlyCollection<PresenceState> people)
    {
        ArgumentNullException.ThrowIfNull(people);
        return people.Contains(PresenceState.Home) ? PresenceState.Home
            : people.Count > 0 && people.All(p => p == PresenceState.Away) ? PresenceState.Away
            : PresenceState.Unknown;
    }
}

/// <summary>
/// Follows one person's devices. Home counts at once. Away counts only when all of them said so without a break for the
/// waiting time: a phone often loses its connection for a while.
/// </summary>
public sealed class PresenceWatch
{
    private DateTimeOffset? _awaySince;

    /// <summary>The state the devices agree on now, or <c>null</c> while nobody can tell.</summary>
    public PresenceState? Next(IReadOnlyCollection<bool?> present, DateTimeOffset now, TimeSpan awayAfter)
    {
        var observed = PresenceRules.Observe(present);
        if (observed != PresenceState.Away)
        {
            _awaySince = null;
            return observed == PresenceState.Home ? observed : null;
        }

        if (_awaySince is null || _awaySince > now)
        {
            _awaySince = now;
        }

        return now - _awaySince >= awayAfter ? PresenceState.Away : null;
    }
}
