using System.Text.Json;

namespace Dagforge.Api.Contracts;

/// <summary>Body of <c>POST /api/workflows</c>.</summary>
/// <param name="Name">Human-readable workflow name.</param>
/// <param name="CronSchedule">Optional cron expression.</param>
/// <param name="Jobs">DAG nodes in any order.</param>
public sealed record CreateWorkflowRequest(
    string? Name,
    string? CronSchedule,
    IReadOnlyList<CreateJobRequest>? Jobs);

/// <summary>One node of a <see cref="CreateWorkflowRequest"/>.</summary>
/// <param name="TaskKey">Unique, lowercase slug.</param>
/// <param name="CommandPayload">JSON object handed to the worker. A pre-serialized JSON string is also accepted.</param>
/// <param name="MaxRetries">Additional attempts after the first failure.</param>
/// <param name="TimeoutSeconds">Execution timeout in seconds.</param>
/// <param name="DependsOn">Parent task keys.</param>
/// <param name="Id">
/// Identifier of the stored job this node edits. Updates send it so re-keying
/// a node keeps its run history; create requests omit it.
/// </param>
public sealed record CreateJobRequest(
    string? TaskKey,
    JsonElement? CommandPayload,
    int MaxRetries,
    int TimeoutSeconds,
    IReadOnlyList<string>? DependsOn,
    Guid? Id = null);

/// <summary>Compact definition row used by the dashboard picker.</summary>
public sealed record WorkflowSummaryResponse(
    Guid Id,
    string Name,
    string? CronSchedule,
    DateTimeOffset CreatedAt,
    int JobCount);

/// <summary>Compact run row used by the workflow history panel.</summary>
public sealed record RunSummaryResponse(
    Guid RunId,
    Guid WorkflowDefinitionId,
    string WorkflowName,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    int Total,
    int Succeeded,
    int Failed,
    int Running);

/// <summary>Identity of the signed-in dashboard user.</summary>
public sealed record CurrentUserResponse(string Id, string? Email, string? Name);

/// <summary>Full definition representation.</summary>
public sealed record WorkflowResponse(
    Guid Id,
    string Name,
    string? CronSchedule,
    DateTimeOffset CreatedAt,
    IReadOnlyList<JobResponse> Jobs);

/// <summary>One persisted DAG node.</summary>
public sealed record JobResponse(
    Guid Id,
    string TaskKey,
    JsonElement CommandPayload,
    int MaxRetries,
    int TimeoutSeconds,
    IReadOnlyList<string> DependsOn);

/// <summary>Full run representation consumed by the live dashboard.</summary>
public sealed record RunResponse(
    Guid RunId,
    Guid WorkflowDefinitionId,
    string WorkflowName,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<RunNodeResponse> Nodes,
    IReadOnlyList<RunEdgeResponse> Edges,
    RunCountsResponse Counts);

/// <summary>Per-node execution state.</summary>
public sealed record RunNodeResponse(
    Guid ExecutionId,
    Guid JobDefinitionId,
    string TaskKey,
    string Status,
    int AttemptCount,
    int MaxRetries,
    string? AssignedWorkerId,
    DateTimeOffset? LeaseExpiresAt,
    string? LastError,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Logs);

/// <summary>Directed dependency edge, expressed with task keys.</summary>
public sealed record RunEdgeResponse(string From, string To);

/// <summary>Aggregate node counts for the dashboard header.</summary>
public sealed record RunCountsResponse(
    int Total,
    int Blocked,
    int Ready,
    int Leased,
    int Running,
    int Succeeded,
    int Failed,
    int Skipped);
