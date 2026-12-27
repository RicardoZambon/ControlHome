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

/// <summary>What a person's devices agree on.</summary>
/// <param name="Witnessed">
/// A device was seen changing to it. Otherwise it may have happened long ago, while the app or the device was off, so nothing
/// may start because of it.
/// </param>
public sealed record PresenceVerdict(PresenceState State, bool Witnessed);

/// <summary>
/// Follows one person's devices. Home counts at once. Away counts only when all of them said so without a break for the
/// waiting time: a phone often loses its connection for a while.
/// </summary>
public sealed class PresenceWatch
{
    private readonly Dictionary<Guid, bool> _last = [];
    private long? _awaySince;
    private bool _left;

    /// <summary>The device was silent since the last look: what it says next may be old news, and the wait starts again.</summary>
    public void Interrupt(Guid device)
    {
        _last.Remove(device);
        _awaySince = null;
    }

    /// <summary>The state the devices agree on now, or <c>null</c> while nobody can tell.</summary>
    /// <param name="devices">Each device: present, not present, or <c>null</c> when it is silent or offline.</param>
    public PresenceVerdict? Next(IReadOnlyDictionary<Guid, bool?> devices, TimeProvider time, TimeSpan awayAfter)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(time);
        var arrived = false;
        foreach (var (device, reading) in devices)
        {
            if (reading is not { } present)
            {
                _last.Remove(device); // Whatever it says next may be old news.
                continue;
            }

            if (_last.TryGetValue(device, out var before) && before != present)
            {
                arrived |= present;
                _left |= !present;
            }

            _last[device] = present;
        }

        var observed = PresenceRules.Observe([.. devices.Values]);
        if (observed != PresenceState.Away)
        {
            _awaySince = null;
            if (observed != PresenceState.Home)
            {
                return null;
            }

            _left = false;
            return new PresenceVerdict(PresenceState.Home, arrived);
        }

        // Elapsed time, not the time of day: a corrected clock must not end the wait.
        _awaySince ??= time.GetTimestamp();
        return time.GetElapsedTime(_awaySince.Value) >= awayAfter ? new PresenceVerdict(PresenceState.Away, _left) : null;
    }
}
