using Dagforge.Api.Contracts;
using Dagforge.Api.Mapping;
using Dagforge.Application.Workflows;
using Dagforge.Domain.Primitives;

namespace Dagforge.Api.Endpoints;

/// <summary>
/// Minimal API surface for managing workflow definitions and runs.
/// </summary>
/// <remarks>
/// Domain failures already carry a stable <see cref="ErrorType"/>; this file is
/// the only place that translates them into HTTP status codes, keeping the
/// application layer transport-agnostic. Validation failures (including DAG
/// cycles) become <c>400</c> with the exact cycle path in <c>detail</c>.
/// </remarks>
public static class WorkflowEndpoints
{
    /// <summary>Maps the <c>/api</c> route group.</summary>
    /// <param name="app">Endpoint route builder.</param>
    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").WithTags("Workflows");

        group.MapPost("/workflows", CreateWorkflowAsync)
            .WithName("CreateWorkflow")
            .WithSummary("Validate and store a workflow definition.");

        group.MapGet("/workflows", ListWorkflowsAsync)
            .WithName("ListWorkflows")
            .WithSummary("List stored workflow definitions.");

        group.MapGet("/workflows/{definitionId:guid}", GetWorkflowAsync)
            .WithName("GetWorkflow")
            .WithSummary("Load one workflow definition with its jobs.");

        group.MapPost("/workflows/{definitionId:guid}/trigger", TriggerWorkflowAsync)
            .WithName("TriggerWorkflow")
            .WithSummary("Instantiate a run and unlock its root jobs.");

        group.MapGet("/runs/{runId:guid}", GetRunAsync)
            .WithName("GetRun")
            .WithSummary("Load a run with per-node execution state.");

        return app;
    }

    private static async Task<IResult> CreateWorkflowAsync(
        CreateWorkflowRequest request,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var draft = WorkflowResponseMapper.ToDraft(request);
        var result = await workflows.CreateDefinitionAsync(draft, cancellationToken);

        return result.Match<IResult>(
            definition => Results.Created(
                $"/api/workflows/{definition.Id}",
                WorkflowResponseMapper.ToResponse(definition)),
            ToProblem);
    }

    private static async Task<IResult> ListWorkflowsAsync(
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var definitions = await workflows.ListDefinitionsAsync(cancellationToken);
        return Results.Ok(definitions.Select(WorkflowResponseMapper.ToSummary).ToArray());
    }

    private static async Task<IResult> GetWorkflowAsync(
        Guid definitionId,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.GetDefinitionAsync(definitionId, cancellationToken);

        return result.Match<IResult>(
            definition => Results.Ok(WorkflowResponseMapper.ToResponse(definition)),
            ToProblem);
    }

    private static async Task<IResult> TriggerWorkflowAsync(
        Guid definitionId,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.TriggerRunAsync(definitionId, cancellationToken);

        return result.Match<IResult>(
            run => Results.Created(
                $"/api/runs/{run.Id}",
                WorkflowResponseMapper.ToResponse(run)),
            ToProblem);
    }

    private static async Task<IResult> GetRunAsync(
        Guid runId,
        WorkflowManagementService workflows,
        CancellationToken cancellationToken)
    {
        var result = await workflows.GetRunAsync(runId, cancellationToken);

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
