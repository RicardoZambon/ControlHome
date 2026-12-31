using ControlHome.Application.Abstractions;
using ControlHome.Application.Common;
using ControlHome.Application.Identity;
using ControlHome.Domain.Homes;
using ControlHome.Domain.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ControlHome.Application.People;

/// <summary>
/// The home's mode and people while the app runs (Infrastructure runs it with the device runtime). It follows the devices of
/// each person, tells automations and pages what changed, and keeps the values of those devices to itself.
/// </summary>
public interface IHomeRuntime
{
    /// <summary>
    /// Saves a change of the mode or the people while no device can change them, then works out what it means. Every write to
    /// them goes through here.
    /// </summary>
    Task<Result> ChangeAsync(Func<CancellationToken, Task<Result>> change, CancellationToken cancellationToken);

    /// <summary>Accounts or devices changed: read the people again.</summary>
    Task ReloadAsync();

    /// <summary>The person's devices are silent, so nobody can confirm where they are.</summary>
    bool IsUnconfirmed(Guid personId);
}

/// <summary>Hosts without a device runtime: changes are saved, nobody reacts.</summary>
public sealed class NoHomeRuntime : IHomeRuntime
{
    public static NoHomeRuntime Instance { get; } = new();

    public Task<Result> ChangeAsync(Func<CancellationToken, Task<Result>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change(cancellationToken);
    }

    public Task ReloadAsync() => Task.CompletedTask;

    public bool IsUnconfirmed(Guid personId) => false;
}

/// <summary>An account that can sign in.</summary>
public sealed record Account(Guid Id, string Role)
{
    /// <summary>Viewers are guests or a tablet on the wall: they see nobody but themselves.</summary>
    public bool SeesSharedPeople => Role is Roles.Admin or Roles.Member;
}

/// <summary>Who has an account, and who may see where somebody is.</summary>
public sealed class Household(UserManager<AppUser> users, IControlHomeDb db)
{
    /// <summary>Every account that is not disabled, with its highest role.</summary>
    public async Task<IReadOnlyList<Account>> AccountsAsync()
    {
        var accounts = new Dictionary<Guid, Account>();
        foreach (var role in Roles.All)
        {
            foreach (var user in (await users.GetUsersInRoleAsync(role)).Where(u => !u.IsDisabled))
            {
                accounts.TryAdd(user.Id, new Account(user.Id, role)); // Roles.All is most privileged first.
            }
        }

        return [.. accounts.Values];
    }

    /// <summary>The accounts that may see where this person is.</summary>
    public async Task<IReadOnlyList<Guid>> WhoSeesAsync(Person person)
    {
        ArgumentNullException.ThrowIfNull(person);
        var adminsSee = person.UserId is null;
        return
        [
            .. (await AccountsAsync())
                .Where(a => a.Id == person.UserId || (person.Shared && a.SeesSharedPeople) || (adminsSee && a.Role == Roles.Admin))
                .Select(a => a.Id),
        ];
    }

    /// <summary>The accounts that may see a run that looked at these people: nobody once one of them stopped sharing.</summary>
    public async Task<IReadOnlyList<Guid>> WhoSeesAllAsync(IReadOnlyList<Guid> people, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(people);
        var shared = await SharedAsync(cancellationToken);
        return people.All(shared.Contains) ? [.. (await AccountsAsync()).Where(a => a.SeesSharedPeople).Select(a => a.Id)] : [];
    }

    /// <summary>The people who share where they are now.</summary>
    public async Task<IReadOnlySet<Guid>> SharedAsync(CancellationToken cancellationToken) =>
        (await db.People.AsNoTracking().Where(p => p.Shared).Select(p => p.Id).ToListAsync(cancellationToken)).ToHashSet();
}

/// <summary>
/// The devices that show where a person is. Their values, availability and history are shown to nobody: they would tell what
/// the person keeps private.
/// </summary>
public static class PersonDevices
{
    public static async Task<IReadOnlySet<Guid>> LoadAsync(IControlHomeDb db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return (await db.PersonTrackers.AsNoTracking()
                .Join(db.Endpoints, t => t.EndpointId, e => e.Id, (_, e) => e.DeviceId)
                .Distinct()
                .ToListAsync(cancellationToken))
            .ToHashSet();
    }

    /// <summary>All endpoints of those devices.</summary>
    public static async Task<IReadOnlySet<Guid>> EndpointsAsync(IControlHomeDb db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var devices = await LoadAsync(db, cancellationToken);
        return devices.Count == 0
            ? new HashSet<Guid>()
            : (await db.Endpoints.AsNoTracking().Where(e => devices.Contains(e.DeviceId)).Select(e => e.Id).ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>All attributes of those devices.</summary>
    public static async Task<IReadOnlySet<int>> AttributesAsync(IControlHomeDb db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var devices = await LoadAsync(db, cancellationToken);
        return devices.Count == 0
            ? new HashSet<int>()
            : (await db.Endpoints.AsNoTracking()
                .Where(e => devices.Contains(e.DeviceId))
                .SelectMany(e => e.Capabilities)
                .SelectMany(c => c.Attributes)
                .Select(a => a.Id)
                .ToListAsync(cancellationToken)).ToHashSet();
    }
}
