using System.Globalization;
using ControlHome.Application.Abstractions;
using ControlHome.Application.Auditing;
using ControlHome.Application.Common;
using ControlHome.Application.Notifications;
using ControlHome.Application.Realtime;
using ControlHome.Application.Runtime;
using ControlHome.Application.Security;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Homes;
using ControlHome.Domain.Security;
using Microsoft.EntityFrameworkCore;

namespace ControlHome.Application.People;

/// <summary>
/// The people of the home. Admins add them and pick their devices; whoever has an account decides alone whether they are
/// tracked and who sees it. The audit log never says where somebody was.
/// </summary>
public sealed class PeopleService(
    IControlHomeDb db,
    Household household,
    IHomeRuntime runtime,
    IRuntimeStatus runtimeStatus,
    IRuntimeClock clock,
    SafetyGrantStore grants,
    NotificationSender notifications,
    IRealtimePublisher publisher,
    IAuditLog auditLog)
{
    public const string PersonTarget = "person";

    /// <summary>Admins see everybody (not where a private person is), Members who shares it and themselves, Viewers themselves.</summary>
    public async Task<IReadOnlyList<PersonDto>> ListAsync(CommandPrincipal reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var people = await db.People.AsNoTracking().Include(p => p.Trackers).OrderBy(p => p.Name).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        return [.. people.Where(p => IsAdmin(reader) || IsMe(p, reader) || (p.Shared && reader.CanControl)).Select(p => ToDto(p, reader))];
    }

    /// <summary>
    /// Errors: 400 <c>validation.failed</c> with <c>people.*</c> codes; 403 <c>safety.step_up_required</c> and 423
    /// <c>safety.locked</c> when an approved automation uses presence; 409 <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result<PersonDto>> CreateAsync(CreatePersonRequest request, CommandPrincipal admin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var person = new Person
        {
            Id = Guid.CreateVersion7(),
            Name = request.Name.Trim(),
            UserId = request.UserId,
            AwayAfterMinutes = request.AwayAfterMinutes,
            CreatedAtUtc = clock.Time.GetUtcNow(),
        };
        return await SaveAsync(person, admin, async token =>
        {
            if (request.UserId is { } userId)
            {
                if ((await household.AccountsAsync()).All(a => a.Id != userId))
                {
                    return FieldError("userId", ErrorCodes.UsersNotFound);
                }

                if (await db.People.AnyAsync(p => p.UserId == userId, token))
                {
                    return FieldError("userId", ErrorCodes.PeopleAccountInUse);
                }
            }

            if (await SetDevicesAsync(person, request.EndpointIds, admin, token) is { } refused)
            {
                return refused;
            }

            db.People.Add(person);
            await AuditAsync(AuditActions.PersonCreated, person, ["name", "userId", "devices"], token);
            return Result.Success();
        }, cancellationToken);
    }

    /// <summary>Errors as for creating; 404 <c>people.not_found</c>.</summary>
    public async Task<Result<PersonDto>> UpdateAsync(Guid id, UpdatePersonRequest request, CommandPrincipal admin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ChangeAsync(id, admin, async (person, token) =>
        {
            var changed = new List<string>();
            if (!person.Trackers.Select(t => t.EndpointId).ToHashSet().SetEquals(request.EndpointIds))
            {
                if (await SetDevicesAsync(person, request.EndpointIds, admin, token) is { } refused)
                {
                    return refused;
                }

                changed.Add("devices");
            }

            if (person.AwayAfterMinutes != request.AwayAfterMinutes)
            {
                person.AwayAfterMinutes = request.AwayAfterMinutes;
                changed.Add("awayAfterMinutes");
            }

            var name = request.Name.Trim();
            if (!string.Equals(person.Name, name, StringComparison.Ordinal))
            {
                person.Name = name;
                changed.Add("name");
            }

            if (changed.Count > 0)
            {
                await AuditAsync(AuditActions.PersonUpdated, person, changed, token);
            }

            return Result.Success();
        }, cancellationToken);
    }

    /// <summary>
    /// Errors: 404 <c>people.not_found</c>; 403 <c>people.only_the_person</c> while devices of somebody with an account are
    /// linked; 409 <c>runtime.standby</c>; 503 <c>runtime.starting</c>.
    /// </summary>
    public async Task<Result> DeleteAsync(Guid id, CommandPrincipal admin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(admin);
        Person? deleted = null;
        var result = await SaveAsync(async token =>
        {
            deleted = await db.People.Include(p => p.Trackers).SingleOrDefaultAsync(p => p.Id == id, token);
            if (deleted is null)
            {
                return NotFound();
            }

            if (deleted.Trackers.Count > 0 && !CanTakeDevices(deleted, admin))
            {
                return OnlyThePerson();
            }

            db.People.Remove(deleted);
            await AuditAsync(AuditActions.PersonDeleted, deleted, [], token);
            return Result.Success();
        }, cancellationToken);
        if (result.IsSuccess)
        {
            await TellAsync(deleted!, admin, NotificationCodes.PersonRemoved);
            await AnnounceAsync(deleted!);
        }

        return result;
    }

    /// <summary>
    /// What the person decides: whether their devices count, and whether the household sees where they are. An Admin may
    /// switch both off for somebody, never on: 403 <c>people.only_the_person</c>.
    /// </summary>
    public Task<Result<PersonDto>> SetSharingAsync(Guid id, SetPersonSharingRequest request, CommandPrincipal by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ChangeAsync(id, by, async (person, token) =>
        {
            var switchesOn = (request.Tracked && !person.Tracked) || (request.Shared && !person.Shared);
            if (!CanDecide(person, by) && (switchesOn || !IsAdmin(by)))
            {
                return OnlyThePerson();
            }

            var changed = new List<string>();
            if (person.Tracked != request.Tracked)
            {
                person.Tracked = request.Tracked;
                person.ForgetDevices();
                changed.Add("tracked");
            }

            if (person.Shared != request.Shared)
            {
                person.Shared = request.Shared;
                changed.Add("shared");
            }

            if (changed.Count > 0)
            {
                await AuditAsync(AuditActions.PersonUpdated, person, changed, token);
            }

            return Result.Success();
        }, cancellationToken);
    }

    /// <summary>
    /// The person gives their devices free: they show their values again and can be linked to somebody else. Only the person:
    /// otherwise an Admin could take a phone from somebody private and follow it. 403 <c>people.only_the_person</c>.
    /// </summary>
    public Task<Result<PersonDto>> ReleaseDevicesAsync(Guid id, CommandPrincipal by, CancellationToken cancellationToken) =>
        ChangeAsync(id, by, async (person, token) =>
        {
            if (!CanDecide(person, by))
            {
                return OnlyThePerson();
            }

            if (person.Trackers.Count > 0)
            {
                person.Trackers.Clear();
                person.ForgetDevices();
                await AuditAsync(AuditActions.PersonUpdated, person, ["devices"], token);
            }

            return Result.Success();
        }, cancellationToken);

    /// <summary>
    /// "I am home" or "I am away" by hand. It holds until the devices say something new, and never lets an automation send a
    /// safety-critical command. 403 <c>people.only_the_person</c>.
    /// </summary>
    public Task<Result<PersonDto>> SetStateAsync(Guid id, PresenceState state, CommandPrincipal by, CancellationToken cancellationToken) =>
        ChangeAsync(id, by, async (person, token) =>
        {
            if (!CanDecide(person, by))
            {
                return OnlyThePerson();
            }

            // The same state again must not replace what a device proved.
            if (person.State != state)
            {
                person.State = state;
                person.SetByHand = true;
                person.StateSinceUtc = clock.Time.GetUtcNow();
                await db.SaveChangesAsync(token);
            }

            return Result.Success();
        }, cancellationToken, moved: true);

    private static bool IsAdmin(CommandPrincipal who) => who.Roles.Contains(Roles.Admin, StringComparer.Ordinal);

    private static bool IsMe(Person person, CommandPrincipal who) => person.UserId is { } id && id == who.UserId;

    /// <summary>The person, or an Admin for somebody without an account.</summary>
    private static bool CanDecide(Person person, CommandPrincipal who) => person.UserId is null ? IsAdmin(who) : IsMe(person, who);

    /// <summary>An Admin links devices to anybody, but takes none from somebody with an account.</summary>
    private static bool CanTakeDevices(Person person, CommandPrincipal who) => person.UserId is null || IsMe(person, who);

    private static AppError NotFound() => AppError.NotFound(ErrorCodes.PeopleNotFound, "No such person.");

    private static AppError OnlyThePerson() => AppError.Forbidden(ErrorCodes.PeopleOnlyThePerson, "Only the person can decide this.");

    private static AppError FieldError(string field, string code) =>
        AppError.FieldErrors(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [code] });

    private async Task<Result<PersonDto>> ChangeAsync(
        Guid id,
        CommandPrincipal by,
        Func<Person, CancellationToken, Task<Result>> change,
        CancellationToken cancellationToken,
        bool moved = false)
    {
        ArgumentNullException.ThrowIfNull(by);
        Person? person = null;
        var devices = new HashSet<Guid>();
        var result = await SaveAsync(async token =>
        {
            person = await db.People.Include(p => p.Trackers).SingleOrDefaultAsync(p => p.Id == id, token);

            // Somebody who cannot even see the person learns nothing about them.
            if (person is null || !(IsAdmin(by) || IsMe(person, by) || (person.Shared && by.CanControl)))
            {
                return NotFound();
            }

            devices = [.. person.Trackers.Select(t => t.EndpointId)];
            return await change(person, token);
        }, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error;
        }

        if (!devices.SetEquals(person!.Trackers.Select(t => t.EndpointId)))
        {
            await TellAsync(person, by, NotificationCodes.PersonDevicesChanged);
        }

        if (moved)
        {
            // Only who may see it: the message alone would tell the others that this person moved.
            await publisher.PeopleChangedAsync(await household.WhoSeesAsync(person), CancellationToken.None);
        }
        else
        {
            await AnnounceAsync(person);
        }

        return ToDto(person, by);
    }

    private async Task<Result<PersonDto>> SaveAsync(
        Person person,
        CommandPrincipal admin,
        Func<CancellationToken, Task<Result>> change,
        CancellationToken cancellationToken)
    {
        var result = await SaveAsync(change, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error;
        }

        await TellAsync(person, admin, NotificationCodes.PersonAdded);
        await AnnounceAsync(person);
        return ToDto(person, admin);
    }

    private async Task<Result> SaveAsync(Func<CancellationToken, Task<Result>> change, CancellationToken cancellationToken) =>
        runtimeStatus.IntegrationChangeRefusal() is { } refused ? refused : await runtime.ChangeAsync(change, cancellationToken);

    /// <summary>
    /// Other devices change who can start an approved automation, so the Admin confirms with their PIN when there is one.
    /// </summary>
    private async Task<AppError?> SetDevicesAsync(Person person, IReadOnlyList<Guid> endpointIds, CommandPrincipal admin, CancellationToken cancellationToken)
    {
        var ids = endpointIds.Distinct().ToList();
        if (ids.Count > Person.MaxTrackers)
        {
            return FieldError("endpointIds", ErrorCodes.PeopleTooManyDevices);
        }

        var usable = await db.Endpoints.AsNoTracking()
            .CountAsync(e => ids.Contains(e.Id) && e.Capabilities.Any(c => c.CapabilityId == CapabilityIds.Presence && !c.Retired), cancellationToken);
        if (usable != ids.Count)
        {
            return FieldError("endpointIds", ErrorCodes.PeopleDeviceNotUsable);
        }

        if (!person.Trackers.All(t => ids.Contains(t.EndpointId)) && !CanTakeDevices(person, admin))
        {
            return OnlyThePerson();
        }

        if (await db.PersonTrackers.AnyAsync(t => ids.Contains(t.EndpointId) && t.PersonId != person.Id, cancellationToken))
        {
            return FieldError("endpointIds", ErrorCodes.PeopleDeviceInUse);
        }

        if (await OpensSomethingAsync(person.Id, cancellationToken) && grants.Use(admin) is { } stepUp)
        {
            return stepUp;
        }

        person.Trackers.RemoveAll(t => !ids.Contains(t.EndpointId));
        person.Trackers.AddRange(ids.Except(person.Trackers.Select(t => t.EndpointId)).Select(e => new PersonTracker { PersonId = person.Id, EndpointId = e }).ToList());
        person.ForgetDevices();
        return null;
    }

    /// <summary>An Admin approved a safety-critical command in an automation that uses this person or the household.</summary>
    private async Task<bool> OpensSomethingAsync(Guid personId, CancellationToken cancellationToken) =>
        (await db.Automations.AsNoTracking().ToListAsync(cancellationToken))
        .Where(a => a.AllowSafetyCritical)
        .Select(a => a.GetDefinition())
        .Any(d => d.Triggers.OfType<PresenceTrigger>().Any(t => t.PersonId is null || t.PersonId == personId)
            || AutomationReferences.Flatten(d.Condition).OfType<PresenceCondition>().Any(c => c.PersonId is null || c.PersonId == personId));

    private Task AuditAsync(string action, Person person, IReadOnlyList<string> fields, CancellationToken cancellationToken) =>
        auditLog.WriteAsync(
            new AuditEvent(action, PersonTarget, person.Id.ToString("D", CultureInfo.InvariantCulture), new { person.Name, Fields = fields }),
            cancellationToken);

    /// <summary>Somebody else changed what concerns the person: they learn about it.</summary>
    private async Task TellAsync(Person person, CommandPrincipal by, string code)
    {
        if (person.UserId is { } userId && userId != by.UserId)
        {
            await notifications.SendToAsync([userId], new NotificationDraft(person.Name, Code: code), CancellationToken.None);
        }
    }

    /// <summary>Devices changed too: a device of a person shows no values, and shows them again when it is free.</summary>
    private async Task AnnounceAsync(Person person)
    {
        var accounts = await household.AccountsAsync();
        await publisher.PeopleChangedAsync(
            [.. accounts.Where(a => a.SeesSharedPeople || a.Id == person.UserId).Select(a => a.Id)],
            CancellationToken.None);
        await publisher.DevicesChangedAsync(CancellationToken.None);
        await publisher.AutomationsChangedAsync(CancellationToken.None);
    }

    private PersonDto ToDto(Person person, CommandPrincipal reader)
    {
        var decides = CanDecide(person, reader);
        var sees = decides || (person.Shared && reader.CanControl);
        return new PersonDto(
            person.Id,
            person.Name,
            person.UserId,
            IsMe(person, reader),
            decides,
            person.Tracked,
            person.Shared,
            sees ? person.State : null,
            sees && person.SetByHand,
            sees && person is { Tracked: true, SetByHand: false } && person.Trackers.Count > 0 && runtime.IsUnconfirmed(person.Id),
            sees ? person.StateSinceUtc : null,
            person.AwayAfterMinutes,
            IsAdmin(reader) || decides ? [.. person.Trackers.Select(t => t.EndpointId)] : null);
    }
}
