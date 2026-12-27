using System.Collections.Concurrent;
using System.Threading.Channels;
using ControlHome.Application.Abstractions;
using ControlHome.Application.Common;
using ControlHome.Application.Devices;
using ControlHome.Application.Notifications;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Homes;
using ControlHome.Infrastructure.Devices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ControlHome.Infrastructure.Homes;

/// <summary>
/// The home's mode and people in the process that runs the devices. It follows each tracked person's devices, saves where
/// they are and tells the engine about movements of people who share them. The gate makes a choice on a page and a report of a
/// device happen one after the other.
/// </summary>
public sealed partial class HomeRuntime(
    IServiceScopeFactory scopes,
    DeviceRegistry registry,
    StateCache cache,
    IRealtimePublisher publisher,
    NotificationSender notifications,
    RuntimeClock clock,
    Lazy<AutomationEngine> engine,
    ILogger<HomeRuntime> logger) : IHomeRuntime
{
    /// <summary>How often the waiting times are looked at (a report is looked at right away).</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    /// <summary>A movement that could not be saved still starts automations when that works within this time.</summary>
    private static readonly TimeSpan _owedFor = TimeSpan.FromMinutes(2);

    private const string PresentAttribute = "present";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    // Devices that reported "present" since the last look, also when they took it back meanwhile.
    private readonly ConcurrentDictionary<Guid, bool> _cameHome = new();
    private volatile IReadOnlyList<Followed> _people = [];

    // Seen movements that are not saved yet.
    private readonly Dictionary<Guid, (PresenceState State, long SeenAt)> _owed = [];
    private bool _outdated;

    // People may have changed outside this class (an import, a deleted account) and were not read since.
    private bool _reload;

    // The silences of each device that were taken into account.
    private readonly Dictionary<Guid, int> _breaks = [];
    private IReadOnlyDictionary<Guid, (Guid? UserId, string Name, int Devices)> _linked = new Dictionary<Guid, (Guid? UserId, string Name, int Devices)>();
    private volatile HomeReading _reading = HomeReading.Empty;
    private CancellationTokenSource? _stopping;
    private Task _loop = Task.CompletedTask;

    /// <summary>What automations see.</summary>
    public HomeReading Reading
    {
        get
        {
            var reading = _reading;
            return reading with { People = [.. reading.People.Select(p => p with { Unconfirmed = !p.ByHand && !IsConfirmed(p.Id) })] };
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _people = [];
            await LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        _stopping = new CancellationTokenSource();
        var token = _stopping.Token;
        _loop = Task.Run(() => LoopAsync(token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        if (_stopping is null)
        {
            return;
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stopping.Dispose();
        _stopping = null;
        await ClearAsync().ConfigureAwait(false);
    }

    /// <summary>Forgets everybody (stopped, or a test reset).</summary>
    public async Task ClearAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _people = [];
            _reading = HomeReading.Empty;
            _cameHome.Clear();
            _owed.Clear();
            _outdated = _reload = false;
            registry.SetPersonDevices(new HashSet<Guid>());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Result> ChangeAsync(Func<CancellationToken, Task<Result>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await change(cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                // Saved: from here on neither a closed page nor a database error may keep the old state in memory.
                try
                {
                    Announce(_reading, await LoadAsync(CancellationToken.None).ConfigureAwait(false));
                }
                catch (Exception ex)
                {
                    _outdated = true;
                    registry.ForgetPersonDevices();
                    LogLookFailed(ex);
                }
            }

            return result;
        }
        finally
        {
            _gate.Release();
            _signal.Writer.TryWrite(true);
        }
    }

    public async Task ReloadAsync()
    {
        // The change itself is saved: a database error must not stop its caller. The next look tries again.
        try
        {
            IReadOnlyList<(Guid UserId, string Name)>? lost;
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                _reload = true;
                lost = await CatchUpAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                registry.ForgetPersonDevices();
                throw;
            }
            finally
            {
                _gate.Release();
                _signal.Writer.TryWrite(true);
            }

            await TellAsync(lost).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogLookFailed(ex);
        }
    }

    /// <summary>After a reload: who lost a device, and that people changed.</summary>
    private async Task TellAsync(IReadOnlyList<(Guid UserId, string Name)>? lost)
    {
        if (lost is null)
        {
            return;
        }

        foreach (var (userId, name) in lost)
        {
            await notifications.SendToAsync([userId], new NotificationDraft(name, Code: NotificationCodes.PersonDevicesChanged), CancellationToken.None)
                .ConfigureAwait(false);
        }

        await using var scope = scopes.CreateAsyncScope();
        var accounts = await scope.ServiceProvider.GetRequiredService<Household>().AccountsAsync().ConfigureAwait(false);
        await publisher.PeopleChangedAsync([.. accounts.Select(a => a.Id)], CancellationToken.None).ConfigureAwait(false);
    }

    public bool IsUnconfirmed(Guid personId) => _people.Any(p => p.Id == personId) && !IsConfirmed(personId);

    /// <summary>Their devices can be heard now. While a waiting time runs, the state from before still counts.</summary>
    private bool IsConfirmed(Guid personId) =>
        _people.FirstOrDefault(p => p.Id == personId) is { } person
        && PresenceRules.Observe([.. person.Devices.Select(d => Read(d, out _))]) != PresenceState.Unknown;

    /// <summary>A device of a person reported something.</summary>
    internal void OnReport(Guid endpointId, bool present)
    {
        if (present && _people.Any(p => p.Devices.Contains(endpointId)))
        {
            _cameHome[endpointId] = true;
        }

        _signal.Writer.TryWrite(true);
    }

    /// <summary>Looks at every person's devices now.</summary>
    internal async Task LookAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<(Guid UserId, string Name)>? lost = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_outdated || _reload)
            {
                lost = await CatchUpAsync(cancellationToken).ConfigureAwait(false);
            }

            var now = clock.Time.GetUtcNow();
            foreach (var person in _people)
            {
                var readings = new Dictionary<Guid, bool?>();
                foreach (var device in person.Devices)
                {
                    var cameHome = _cameHome.TryRemove(device, out _);
                    var says = Read(device, out var breaks);
                    readings[device] = cameHome ? true : says;
                    if (breaks != _breaks.GetValueOrDefault(device))
                    {
                        // It may have gone and come back between two looks.
                        _breaks[device] = breaks;
                        person.Watch.Interrupt(device);
                    }
                }

                if (person.Watch.Next(readings, clock.Time, person.AwayAfter) is { } verdict && verdict.State != person.DeviceState)
                {
                    var owed = _owed.Remove(person.Id, out var seen) && seen.State == verdict.State && clock.Time.GetElapsedTime(seen.SeenAt) < _owedFor;
                    var move = verdict with { Witnessed = verdict.Witnessed || owed };
                    try
                    {
                        await MoveAsync(person, move, now, cancellationToken).ConfigureAwait(false);
                    }
                    catch when (move.Witnessed)
                    {
                        _owed[person.Id] = (move.State, owed ? seen.SeenAt : clock.Time.GetTimestamp());
                        throw;
                    }
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        await TellAsync(lost).ConfigureAwait(false);
    }

    /// <summary>The devices say something new: it replaces a choice by hand.</summary>
    private async Task MoveAsync(Followed person, PresenceVerdict verdict, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
        if (await db.People.SingleOrDefaultAsync(p => p.Id == person.Id, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return;
        }

        if (row.State != verdict.State)
        {
            row.State = verdict.State;
            row.StateSinceUtc = now;
        }

        row.DeviceState = verdict.State;
        row.SetByHand = false;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var before = _reading;
        var after = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (verdict.Witnessed)
        {
            Announce(before, after);
        }

        var watchers = await scope.ServiceProvider.GetRequiredService<Household>().WhoSeesAsync(row).ConfigureAwait(false);
        await publisher.PeopleChangedAsync(watchers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tells the engine what moved. Somebody who starts or stops sharing did not move.</summary>
    private void Announce(HomeReading before, HomeReading after)
    {
        if (before.Mode != after.Mode)
        {
            engine.Value.OnHomeChange(new ModeChange(after.Mode));
        }

        foreach (var person in after.People)
        {
            if (before.People.FirstOrDefault(p => p.Id == person.Id) is { } known && known.State != person.State)
            {
                engine.Value.OnHomeChange(new PresenceChange(person.Id, before, after));
            }
        }
    }

    /// <summary>Reads the home again. A change that was saved but could not be read back then starts its automations now.</summary>
    /// <returns>Accounts whose person lost a device; <c>null</c> when no reload was asked for.</returns>
    private async Task<IReadOnlyList<(Guid UserId, string Name)>?> CatchUpAsync(CancellationToken cancellationToken)
    {
        var (before, linked, missed, reload) = (_reading, _linked, _outdated, _reload);
        var after = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (missed)
        {
            Announce(before, after);
        }

        return !reload
            ? null
            :
            [
                .. _linked.Where(now => linked.TryGetValue(now.Key, out var had) && had.Devices > now.Value.Devices && now.Value.UserId is not null)
                    .Select(now => (now.Value.UserId!.Value, now.Value.Name)),
            ];
    }

    /// <summary>Reads the mode and the people. Who keeps the same devices keeps their waiting time.</summary>
    private async Task<HomeReading> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IControlHomeDb>();
        var mode = await db.Homes.AsNoTracking().Select(h => (HomeMode?)h.Mode).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        await ForgetLostDevicesAsync(db, cancellationToken).ConfigureAwait(false);
        var people = await db.People.AsNoTracking().Include(p => p.Trackers).OrderBy(p => p.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        registry.SetPersonDevices(await PersonDevices.LoadAsync(db, cancellationToken).ConfigureAwait(false));

        _linked = people.ToDictionary(p => p.Id, p => (p.UserId, p.Name, p.Trackers.Count));
        _outdated = _reload = false;
        var known = _people.ToDictionary(p => p.Id);
        _people =
        [
            .. people.Where(p => p.Tracked && p.Trackers.Count > 0).Select(p =>
            {
                var devices = p.Trackers.Select(t => t.EndpointId).Order().ToList();
                PresenceWatch watch;
                if (known.TryGetValue(p.Id, out var same) && same.Devices.SequenceEqual(devices))
                {
                    watch = same.Watch;
                }
                else
                {
                    // What these devices said before belongs to somebody else, or to a time without tracking.
                    watch = new PresenceWatch();
                    devices.ForEach(d => _cameHome.TryRemove(d, out _));
                    _owed.Remove(p.Id);
                }

                return new Followed(p.Id, devices, TimeSpan.FromMinutes(p.AwayAfterMinutes), p.DeviceState, watch);
            }),
        ];
        return _reading = new HomeReading(
            mode ?? HomeMode.Home,
            [.. people.Where(p => p.Shared).Select(p => new PersonReading(p.Id, p.State, p.SetByHand))]);
    }

    /// <summary>Whose last device was deleted: what it said no longer counts.</summary>
    private static async Task ForgetLostDevicesAsync(IControlHomeDb db, CancellationToken cancellationToken)
    {
        var lost = await db.People
            .Where(p => p.DeviceState != PresenceState.Unknown && p.Trackers.Count == 0)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var person in lost)
        {
            person.ForgetDevices();
        }

        if (lost.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What a device says now; <c>null</c> when it is not reachable or has said nothing since it was last out of reach.</summary>
    /// <param name="breaks">How often it was out of reach, from the same moment as the value.</param>
    private bool? Read(Guid endpointId, out int breaks)
    {
        breaks = 0;
        if (registry.Find(new AttributeRef(endpointId, CapabilityIds.Presence, PresentAttribute)) is not { } attribute
            || !cache.TryGet(attribute.AttributeId, out var state))
        {
            return null;
        }

        breaks = state.Breaks;
        return !state.Restored && registry.FindDevice(attribute.DeviceId) is { Availability: Availability.Online } ? state.Value.B : null;
    }

    private async Task LoopAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var tick = new CancellationTokenSource(Tick, clock.Time);
                using var either = CancellationTokenSource.CreateLinkedTokenSource(stopping, tick.Token);
                try
                {
                    await _signal.Reader.ReadAsync(either.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                {
                    // Time to look again.
                }

                await LookAsync(stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogLookFailed(ex); // The next look tries again.
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not update who is at home; trying again")]
    private partial void LogLookFailed(Exception exception);

    private sealed record Followed(Guid Id, IReadOnlyList<Guid> Devices, TimeSpan AwayAfter, PresenceState DeviceState, PresenceWatch Watch);
}

/// <summary>Hands reports of people's devices to the <see cref="HomeRuntime"/>.</summary>
public sealed class PresenceSubscriber(HomeRuntime home, DeviceRegistry registry) : IStateChangeSubscriber
{
    public ValueTask OnStateChangedAsync(IReadOnlyList<AttributeStateChange> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var change in changes)
        {
            if (registry.TryGet(change.AttributeId, out var attribute)
                && attribute.Address.Capability == CapabilityIds.Presence
                && registry.IsPersonDevice(attribute.DeviceId))
            {
                home.OnReport(attribute.EndpointId, change.Value.B == true);
            }
        }

        return ValueTask.CompletedTask;
    }
}
