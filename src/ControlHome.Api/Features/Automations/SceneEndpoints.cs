using System.Security.Claims;
using ControlHome.Api.Hosting;
using ControlHome.Api.Http;
using ControlHome.Application.Automations;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ControlHome.Api.Features.Automations;

/// <summary>Scenes: anyone signed in reads, Members activate, Admins change.</summary>
public static class SceneEndpoints
{
    public static IEndpointRouteBuilder MapSceneEndpoints(this IEndpointRouteBuilder app)
    {
        var scenes = app.MapGroup("/api/scenes")
            .WithTags("Scenes")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        scenes.MapGet("", ListAsync)
            .WithName("listScenes")
            .WithSummary("All scenes, by name.")
            .RequireAuthorization(AuthorizationPolicies.Viewer);

        scenes.MapGet("/{id:guid}", GetAsync)
            .WithName("getScene")
            .WithSummary("A scene.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status404NotFound);

        scenes.MapPost("", CreateAsync)
            .WithName("createScene")
            .WithSummary("Creates a scene.")
            .WithDescription(SaveDescription)
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<SaveSceneRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        scenes.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updateScene")
            .WithSummary("Replaces a scene.")
            .WithDescription(SaveDescription + " 409 automations.concurrency when version is not the current one.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<SaveSceneRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        scenes.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteScene")
            .WithSummary("Deletes a scene.")
            .WithDescription("409 scenes.in_use while an automation uses it.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        scenes.MapPost("/{id:guid}/activate", ActivateAsync)
            .WithName("activateScene")
            .WithSummary("Sends the scene's commands and waits for the devices.")
            .WithDescription(
                "200 also when some commands failed: see results. A scene with a safety-critical command needs the caller's " +
                "step-up, one for the whole scene: 403 safety.step_up_required, 423 safety.locked.")
            .RequireAuthorization(AuthorizationPolicies.Member)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return app;
    }

    private const string SaveDescription =
        "400 validation.failed with codes by path, e.g. errors['commands[0]'] = automations.reference_missing. A " +
        "safety-critical command needs allowSafetyCritical and the Admin's step-up on every save: 403 " +
        "safety.step_up_required, 423 safety.locked. 409 runtime.standby and 503 runtime.starting like integration changes.";

    private static async Task<Ok<IReadOnlyList<SceneDto>>> ListAsync(SceneService scenes, CancellationToken cancellationToken) =>
        TypedResults.Ok(await scenes.ListAsync(cancellationToken));

    private static async Task<Results<Ok<SceneDto>, ProblemHttpResult>> GetAsync(Guid id, SceneService scenes, CancellationToken cancellationToken) =>
        (await scenes.GetAsync(id, cancellationToken)).ToHttpResult();

    private static async Task<Results<Created<SceneDto>, ProblemHttpResult>> CreateAsync(
        SaveSceneRequest request,
        ClaimsPrincipal user,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        var result = await scenes.CreateAsync(request, CommandPrincipals.FromUser(user), cancellationToken);
        return result.IsFailure ? Problems.From(result.Error) : TypedResults.Created($"/api/scenes/{result.Value.Id:D}", result.Value);
    }

    private static async Task<Results<Ok<SceneDto>, ProblemHttpResult>> UpdateAsync(
        Guid id,
        SaveSceneRequest request,
        ClaimsPrincipal user,
        SceneService scenes,
        CancellationToken cancellationToken) =>
        (await scenes.UpdateAsync(id, request, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(Guid id, SceneService scenes, CancellationToken cancellationToken) =>
        (await scenes.DeleteAsync(id, cancellationToken)).ToHttpResult();

    private static async Task<Results<Ok<SceneActivationDto>, ProblemHttpResult>> ActivateAsync(
        Guid id,
        ClaimsPrincipal user,
        SceneService scenes,
        CancellationToken cancellationToken) =>
        (await scenes.ActivateAsync(id, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();
}
