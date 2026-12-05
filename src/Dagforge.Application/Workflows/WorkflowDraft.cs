using Dagforge.Domain.Primitives;

namespace Dagforge.Application.Workflows;

/// <summary>
/// Untrusted definition input that has already been normalized by the
/// transport layer. The payload is a JSON string because the domain stores the
/// raw JSON object.
/// </summary>
/// <param name="Name">Workflow name.</param>
/// <param name="CronSchedule">Optional cron expression.</param>
/// <param name="Jobs">Nodes in any order; dependencies are task keys.</param>
public sealed record WorkflowDraft(
    string? Name,
    string? CronSchedule,
    IReadOnlyList<JobDraft> Jobs);

/// <summary>One node of a <see cref="WorkflowDraft"/>.</summary>
/// <param name="TaskKey">Unique node key.</param>
/// <param name="CommandPayload">JSON object serialized as text.</param>
/// <param name="MaxRetries">Additional attempts after the first failure.</param>
/// <param name="TimeoutSeconds">Execution timeout in seconds.</param>
/// <param name="DependsOn">Parent task keys.</param>
/// <param name="Id">
/// Identifier of the persisted job this draft edits, when the caller knows it.
/// Updates match on it first so re-keying a job keeps its run history; create
/// requests leave it <see langword="null"/>.
/// </param>
public sealed record JobDraft(
    string? TaskKey,
    string? CommandPayload,
    int MaxRetries,
    int TimeoutSeconds,
    IReadOnlyList<string> DependsOn,
    Guid? Id = null);

/// <summary>Stable errors produced by workflow management use cases.</summary>
public static class WorkflowErrors
{
    /// <summary>The requested definition does not exist.</summary>
    public static Error DefinitionNotFound(Guid definitionId) =>
        Error.NotFound(
            "workflow.not-found",
            $"Workflow definition '{definitionId}' was not found.");

    /// <summary>The requested run does not exist.</summary>
    public static Error RunNotFound(Guid runId) =>
        Error.NotFound(
            "run.not-found",
            $"Workflow run '{runId}' was not found.");

    /// <summary>A draft declares no jobs.</summary>
    public static Error NoJobs() =>
        Error.Validation(
            "workflow.jobs.required",
            "A workflow definition must contain at least one job.");

    /// <summary>A dependency names a task key that is not part of the draft.</summary>
    public static Error DependencyNotFound(string taskKey, string? parentTaskKey) =>
        Error.Validation(
            "job.dependency.unknown",
            $"Job '{taskKey}' depends on unknown task key '{parentTaskKey ?? "<missing>"}'.");

    /// <summary>A job added to the aggregate cannot be found again (programmer error).</summary>
    public static Error JobLookupFailed(string? taskKey) =>
        Error.Unexpected(
            "workflow.job-lookup-failed",
            $"Job '{taskKey}' was added to the definition but could not be found.");
}
