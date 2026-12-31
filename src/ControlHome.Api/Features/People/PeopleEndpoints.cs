using System.Security.Claims;
using ControlHome.Api.Hosting;
using ControlHome.Api.Http;
using ControlHome.Application.People;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ControlHome.Api.Features.People;

/// <summary>The people of the home. Each reader gets only what they may see.</summary>
public static class PeopleEndpoints
{
    private const string DevicesDescription =
        "400 validation.failed with people.* codes. When an automation with an approved safety-critical command uses presence, " +
        "other devices need the Admin's step-up: 403 safety.step_up_required, 423 safety.locked. Only the person takes a device " +
        "away from somebody with an account: 403 people.only_the_person.";

    public static IEndpointRouteBuilder MapPeopleEndpoints(this IEndpointRouteBuilder app)
    {
        var people = app.MapGroup("/api/people")
            .WithTags("People")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        people.MapGet("", ListAsync)
            .WithName("listPeople")
            .WithSummary("The people the reader may see, by name.")
            .WithDescription("Admins get everybody (without the state of a private person), Members who shares it and themselves, Viewers themselves.")
            .RequireAuthorization(AuthorizationPolicies.Viewer);

        people.MapPost("", CreateAsync)
            .WithName("createPerson")
            .WithSummary("Adds a person. They are not tracked and not shared.")
            .WithDescription(DevicesDescription)
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<CreatePersonRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        people.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updatePerson")
            .WithSummary("Changes a person's name, devices and waiting time.")
            .WithDescription(DevicesDescription)
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<UpdatePersonRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        people.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deletePerson")
            .WithSummary("Removes a person. Their account stays.")
            .WithDescription("Somebody with an account gives their devices free first: 403 people.only_the_person.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        people.MapPut("/{id:guid}/sharing", SetSharingAsync)
            .WithName("setPersonSharing")
            .WithSummary("Whether the person's devices count, and whether the household sees where they are.")
            .WithDescription("The person decides. An Admin may switch both off, never on: 403 people.only_the_person.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        people.MapDelete("/{id:guid}/devices", ReleaseDevicesAsync)
            .WithName("releasePersonDevices")
            .WithSummary("Gives the person's devices free: they show their values again.")
            .WithDescription("Only the person, or an Admin for somebody without an account: 403 people.only_the_person.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        people.MapPut("/{id:guid}/state", SetStateAsync)
            .WithName("setPersonState")
            .WithSummary("Says by hand whether the person is at home.")
            .WithDescription("Only the person, or an Admin for somebody without an account: 403 people.only_the_person.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .WithValidation<SetPersonStateRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<PersonDto>>> ListAsync(ClaimsPrincipal user, PeopleService people, CancellationToken cancellationToken) =>
        TypedResults.Ok(await people.ListAsync(CommandPrincipals.FromUser(user), cancellationToken));

    private static async Task<Results<Created<PersonDto>, ProblemHttpResult>> CreateAsync(
        CreatePersonRequest request,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken)
    {
        var result = await people.CreateAsync(request, CommandPrincipals.FromUser(user), cancellationToken);
        return result.IsFailure ? Problems.From(result.Error) : TypedResults.Created("/api/people", result.Value);
    }

    private static async Task<Results<Ok<PersonDto>, ProblemHttpResult>> UpdateAsync(
        Guid id,
        UpdatePersonRequest request,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken) =>
        (await people.UpdateAsync(id, request, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken) =>
        (await people.DeleteAsync(id, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<Ok<PersonDto>, ProblemHttpResult>> SetSharingAsync(
        Guid id,
        SetPersonSharingRequest request,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken) =>
        (await people.SetSharingAsync(id, request, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<Ok<PersonDto>, ProblemHttpResult>> ReleaseDevicesAsync(
        Guid id,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken) =>
        (await people.ReleaseDevicesAsync(id, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<Ok<PersonDto>, ProblemHttpResult>> SetStateAsync(
        Guid id,
        SetPersonStateRequest request,
        ClaimsPrincipal user,
        PeopleService people,
        CancellationToken cancellationToken) =>
        (await people.SetStateAsync(id, request.State, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();
}
