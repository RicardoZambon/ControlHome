using ControlHome.Domain.Homes;
using FluentValidation;

namespace ControlHome.Application.People;

/// <summary>Somebody who lives here, as the reader may see them.</summary>
/// <param name="IsMe">The reader's own card.</param>
/// <param name="CanDecide">The reader may switch tracking and sharing on, and set the state by hand.</param>
/// <param name="Tracked">Their devices count.</param>
/// <param name="Shared">Admins, Members and automations see where they are.</param>
/// <param name="State">Where they are; <c>null</c> when the reader may not see it.</param>
/// <param name="SetByHand">The state was chosen on a page.</param>
/// <param name="Unconfirmed">Their devices are silent, so the state may be old.</param>
/// <param name="EndpointIds">Their devices; <c>null</c> when the reader may not see them.</param>
public sealed record PersonDto(
    Guid Id,
    string Name,
    Guid? UserId,
    bool IsMe,
    bool CanDecide,
    bool Tracked,
    bool Shared,
    PresenceState? State,
    bool SetByHand,
    bool Unconfirmed,
    DateTimeOffset? StateSinceUtc,
    int AwayAfterMinutes,
    IReadOnlyList<Guid>? EndpointIds);

/// <param name="UserId">Their account, chosen once. Without one the Admins manage them.</param>
/// <param name="EndpointIds">Endpoints with the presence capability.</param>
/// <param name="AwayAfterMinutes">How long all devices must report "not present" before they are away.</param>
public sealed record CreatePersonRequest(string Name, Guid? UserId, IReadOnlyList<Guid> EndpointIds, int AwayAfterMinutes);

public sealed record UpdatePersonRequest(string Name, IReadOnlyList<Guid> EndpointIds, int AwayAfterMinutes);

public sealed record SetPersonSharingRequest(bool Tracked, bool Shared);

/// <param name="State"><c>home</c> or <c>away</c>.</param>
public sealed record SetPersonStateRequest(PresenceState State);

public sealed class CreatePersonRequestValidator : AbstractValidator<CreatePersonRequest>
{
    public CreatePersonRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Person.NameMaxLength);
        RuleFor(x => x.EndpointIds).NotNull();
        RuleFor(x => x.AwayAfterMinutes).InclusiveBetween(Person.MinAwayAfterMinutes, Person.MaxAwayAfterMinutes);
    }
}

public sealed class UpdatePersonRequestValidator : AbstractValidator<UpdatePersonRequest>
{
    public UpdatePersonRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Person.NameMaxLength);
        RuleFor(x => x.EndpointIds).NotNull();
        RuleFor(x => x.AwayAfterMinutes).InclusiveBetween(Person.MinAwayAfterMinutes, Person.MaxAwayAfterMinutes);
    }
}

public sealed class SetPersonStateRequestValidator : AbstractValidator<SetPersonStateRequest>
{
    public SetPersonStateRequestValidator()
    {
        RuleFor(x => x.State).Must(s => s is PresenceState.Home or PresenceState.Away).WithMessage("'{PropertyName}' must be home or away.");
    }
}
