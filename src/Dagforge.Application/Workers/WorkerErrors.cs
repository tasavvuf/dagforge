using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workers;

/// <summary>Stable errors produced by worker callbacks.</summary>
public static class WorkerErrors
{
    /// <summary>No execution exists for the supplied identifier.</summary>
    public static Error JobNotFound(Guid jobExecutionId) =>
        Error.NotFound(
            "worker.job-not-found",
            $"Job execution '{jobExecutionId}' was not found.");

    /// <summary>A loaded run does not contain the requested execution (corrupt data).</summary>
    public static Error ExecutionMissing(Guid workflowRunId, Guid jobExecutionId) =>
        Error.Unexpected(
            "worker.execution-missing",
            $"Workflow run '{workflowRunId}' does not contain job execution '{jobExecutionId}'.");

    /// <summary>The run is not running, so it cannot advance.</summary>
    public static Error RunNotRunning(Guid workflowRunId, WorkflowRunStatus status) =>
        Error.Conflict(
            "worker.run-not-running",
            $"Workflow run '{workflowRunId}' is '{status}'; worker callbacks require a running workflow.");
}
