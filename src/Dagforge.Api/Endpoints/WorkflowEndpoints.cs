using System.Security.Claims;

using Dagforge.Api.Auth;
using Dagforge.Api.Contracts;
using Dagforge.Api.Mapping;
using Dagforge.Application.Workflows;
using Dagforge.Domain.Primitives;

namespace Dagforge.Api.Endpoints;

/// <summary>
/// Minimal API surface for managing workflow definitions and runs.
/// </summary>
/// <remarks>
/// Every endpoint is scoped to the authenticated Neon Auth user: list, read,
/// trigger and run-history queries only see definitions whose <c>owner_id</c>
/// matches the JWT <c>sub</c> claim. Domain failures already carry a stable
/// <see cref="ErrorType"/>; this file is the only place that translates them
/// into HTTP status codes, keeping the application layer transport-agnostic.
/// </remarks>
public static class WorkflowEndpoints
{
    /// <summary>Maps the authenticated <c>/api</c> route group.</summary>
    /// <param name="app">Endpoint route builder.</param>
    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api")
            .WithTags("Workflows")
            .RequireAuthorization();

        group.MapGet("/me", GetCurrentUser)
            .WithName("GetCurrentUser")
            .WithSummary("Return the signed-in dashboard identity.");

        group.MapPost("/workflows", CreateWorkflowAsync)
            .WithName("CreateWorkflow")
            .WithSummary("Validate and store a workflow definition owned by the caller.");

        group.MapGet("/workflows", ListWorkflowsAsync)
            .WithName("ListWorkflows")
            .WithSummary("List the caller's workflow definitions.");

        group.MapGet("/workflows/{definitionId:guid}", GetWorkflowAsync)
            .WithName("GetWorkflow")
            .WithSummary("Load one workflow definition with its jobs.");

        group.MapPut("/workflows/{definitionId:guid}", UpdateWorkflowAsync)
            .WithName("UpdateWorkflow")
            .WithSummary("Replace the name, schedule, nodes and edges of an owned workflow.");

        group.MapPost("/workflows/{definitionId:guid}/trigger", TriggerWorkflowAsync)
            .WithName("TriggerWorkflow")
            .WithSummary("Instantiate a run and unlock its root jobs.");

        group.MapGet("/workflows/{definitionId:guid}/runs", ListRunsAsync)
            .WithName("ListWorkflowRuns")
            .WithSummary("List recent runs of a workflow.");

        group.MapGet("/runs/{runId:guid}", GetRunAsync)
            .WithName("GetRun")
            .WithSummary("Load a run with per-node execution state.");

        return app;
    }

    private static IResult GetCurrentUser(ClaimsPrincipal user) =>
        Results.Ok(new CurrentUserResponse(
            CurrentUser.OwnerId(user),
            CurrentUser.Email(user),
            CurrentUser.Name(user)));

    private static async Task<IResult> CreateWorkflowAsync(
        CreateWorkflowRequest request,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var draft = WorkflowResponseMapper.ToDraft(request);
        var result = await workflows.CreateDefinitionAsync(
            draft,
            CurrentUser.OwnerId(user),
            cancellationToken);

        return result.Match<IResult>(
            definition => Results.Created(
                $"/api/workflows/{definition.Id}",
                WorkflowResponseMapper.ToResponse(definition)),
            ToProblem);
    }

    private static async Task<IResult> ListWorkflowsAsync(
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var definitions = await workflows.ListDefinitionsAsync(
            CurrentUser.OwnerId(user),
            cancellationToken);

        return Results.Ok(definitions.Select(WorkflowResponseMapper.ToSummary).ToArray());
    }

    private static async Task<IResult> GetWorkflowAsync(
        Guid definitionId,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.GetDefinitionAsync(
            definitionId,
            CurrentUser.OwnerId(user),
            cancellationToken);

        return result.Match<IResult>(
            definition => Results.Ok(WorkflowResponseMapper.ToResponse(definition)),
            ToProblem);
    }

    private static async Task<IResult> TriggerWorkflowAsync(
        Guid definitionId,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.TriggerRunAsync(
            definitionId,
            CurrentUser.OwnerId(user),
            cancellationToken);

        return result.Match<IResult>(
            run => Results.Created(
                $"/api/runs/{run.Id}",
                WorkflowResponseMapper.ToResponse(run)),
            ToProblem);
    }

    private static async Task<IResult> UpdateWorkflowAsync(
        Guid definitionId,
        CreateWorkflowRequest request,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.UpdateDefinitionAsync(
            definitionId,
            WorkflowResponseMapper.ToDraft(request),
            CurrentUser.OwnerId(user),
            cancellationToken);

        return result.Match<IResult>(
            definition => Results.Ok(WorkflowResponseMapper.ToResponse(definition)),
            ToProblem);
    }

    private static async Task<IResult> ListRunsAsync(
        Guid definitionId,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var runs = await workflows.ListRunsAsync(
            definitionId,
            CurrentUser.OwnerId(user),
            limit: 20,
            cancellationToken);

        return Results.Ok(runs.Select(WorkflowResponseMapper.ToSummary).ToArray());
    }

    private static async Task<IResult> GetRunAsync(
        Guid runId,
        ClaimsPrincipal user,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.GetRunAsync(
            runId,
            CurrentUser.OwnerId(user),
            cancellationToken);

        return result.Match<IResult>(
            run => Results.Ok(WorkflowResponseMapper.ToResponse(run)),
            ToProblem);
    }

    private static IResult ToProblem(Error error)
    {
        var statusCode = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status500InternalServerError,
        };

        var title = error.Type switch
        {
            ErrorType.Validation => "Workflow validation failed",
            ErrorType.NotFound => "Resource not found",
            ErrorType.Conflict => "Request conflicts with the current state",
            ErrorType.Forbidden => "Operation forbidden",
            _ => "Unexpected orchestration failure",
        };

        return Results.Problem(
            title: title,
            detail: error.Message,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["code"] = error.Code });
    }
}
