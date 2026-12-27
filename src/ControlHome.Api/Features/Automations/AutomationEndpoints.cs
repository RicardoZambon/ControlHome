using System.Security.Claims;
using ControlHome.Api.Hosting;
using ControlHome.Api.Http;
using ControlHome.Application.Automations;
using Microsoft.AspNetCore.Http.HttpResults;

namespace ControlHome.Api.Features.Automations;

/// <summary>Automations: anyone signed in reads, Members run them by hand, Admins change them.</summary>
public static class AutomationEndpoints
{
    private const string SaveDescription =
        "400 validation.failed with codes by path, e.g. errors['definition.actions[0]'] = automations.reference_missing. A " +
        "safety-critical command (also inside a scene) needs allowSafetyCritical and the Admin's step-up on every save: 403 " +
        "safety.step_up_required, 423 safety.locked. 409 runtime.standby and 503 runtime.starting like integration changes.";

    public static IEndpointRouteBuilder MapAutomationEndpoints(this IEndpointRouteBuilder app)
    {
        var automations = app.MapGroup("/api/automations")
            .WithTags("Automations")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        automations.MapGet("", ListAsync)
            .WithName("listAutomations")
            .WithSummary("All automations, by name.")
            .RequireAuthorization(AuthorizationPolicies.Viewer);

        automations.MapGet("/{id:guid}", GetAsync)
            .WithName("getAutomation")
            .WithSummary("An automation.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status404NotFound);

        automations.MapPost("", CreateAsync)
            .WithName("createAutomation")
            .WithSummary("Creates an automation.")
            .WithDescription(SaveDescription)
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<SaveAutomationRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        automations.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updateAutomation")
            .WithSummary("Replaces an automation; an active run is stopped.")
            .WithDescription(SaveDescription + " 409 automations.concurrency when version is not the current one.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .WithValidation<SaveAutomationRequest>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        automations.MapPut("/{id:guid}/enabled", SetEnabledAsync)
            .WithName("setAutomationEnabled")
            .WithSummary("Switches an automation on or off.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        automations.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteAutomation")
            .WithSummary("Deletes an automation with its runs; an active run is stopped.")
            .RequireAuthorization(AuthorizationPolicies.Admin)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        automations.MapPost("/{id:guid}/run", RunAsync)
            .WithName("runAutomation")
            .WithSummary("Runs an automation now, without its conditions, also when it is off.")
            .WithDescription(
                "202 with the run's id. One with a safety-critical command needs the caller's step-up: 403 " +
                "safety.step_up_required, 423 safety.locked. 409 automations.already_running.")
            .RequireAuthorization(AuthorizationPolicies.Member)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        automations.MapGet("/{id:guid}/runs", ListRunsAsync)
            .WithName("listAutomationRuns")
            .WithSummary("The latest runs with their traces, newest first.")
            .WithDescription("A run that looked at people is listed only for Admins and Members, and only while all of them share where they are.")
            .RequireAuthorization(AuthorizationPolicies.Viewer)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<Ok<IReadOnlyList<AutomationDto>>> ListAsync(
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await automations.ListAsync(CommandPrincipals.FromUser(user), cancellationToken));

    private static async Task<Results<Ok<AutomationDto>, ProblemHttpResult>> GetAsync(
        Guid id,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        (await automations.GetAsync(id, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<Created<AutomationDto>, ProblemHttpResult>> CreateAsync(
        SaveAutomationRequest request,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken)
    {
        var result = await automations.CreateAsync(request, CommandPrincipals.FromUser(user), cancellationToken);
        return result.IsFailure ? Problems.From(result.Error) : TypedResults.Created($"/api/automations/{result.Value.Id:D}", result.Value);
    }

    private static async Task<Results<Ok<AutomationDto>, ProblemHttpResult>> UpdateAsync(
        Guid id,
        SaveAutomationRequest request,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        (await automations.UpdateAsync(id, request, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<Ok<AutomationDto>, ProblemHttpResult>> SetEnabledAsync(
        Guid id,
        SetAutomationEnabledRequest request,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        (await automations.SetEnabledAsync(id, request.Enabled, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        (await automations.DeleteAsync(id, cancellationToken)).ToHttpResult();

    private static async Task<Results<Accepted<AutomationRunAcceptedDto>, ProblemHttpResult>> RunAsync(
        Guid id,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken)
    {
        var result = await automations.RunAsync(id, CommandPrincipals.FromUser(user), cancellationToken);
        return result.IsFailure ? Problems.From(result.Error) : TypedResults.Accepted((string?)null, result.Value);
    }

    private static async Task<Results<Ok<IReadOnlyList<AutomationRunDto>>, ProblemHttpResult>> ListRunsAsync(
        Guid id,
        ClaimsPrincipal user,
        AutomationService automations,
        CancellationToken cancellationToken) =>
        (await automations.ListRunsAsync(id, CommandPrincipals.FromUser(user), cancellationToken)).ToHttpResult();
}
