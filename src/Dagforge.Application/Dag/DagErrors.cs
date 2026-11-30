using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Dag;

/// <summary>Stable error codes produced by DAG validation and planning.</summary>
public static class DagErrors
{
    /// <summary>The caller passed a null definition.</summary>
    public static Error DefinitionRequired() =>
        Error.Validation("dag.definition.required", "A workflow definition is required.");

    /// <summary>Two nodes share the same task key.</summary>
    public static Error DuplicateTaskKey(string taskKey) =>
        Error.Validation("dag.duplicate-task-key", $"Task key '{taskKey}' is used by more than one job.");

    /// <summary>Two nodes share the same identifier (corrupt persisted data).</summary>
    public static Error DuplicateJobId(Guid jobDefinitionId) =>
        Error.Unexpected("dag.duplicate-job-id", $"Job definition id '{jobDefinitionId}' appears more than once.");

    /// <summary>A node declares itself as a parent.</summary>
    public static Error SelfLoop(string taskKey) =>
        Error.Validation("dag.self-loop", $"Job '{taskKey}' depends on itself (direct self-loop).");

    /// <summary>A dependency points at a node that is not part of the graph.</summary>
    public static Error UnknownDependency(string taskKey, Guid missingJobDefinitionId) =>
        Error.Validation(
            "dag.unknown-dependency",
            $"Job '{taskKey}' depends on job '{missingJobDefinitionId}', which is not part of the workflow.");

    /// <summary>The graph contains at least one cycle.</summary>
    public static Error CycleDetected(string formattedCycle) =>
        Error.Validation("dag.cycle", $"Dependency cycle detected: {formattedCycle}.");

    /// <summary>Kahn's algorithm found a cycle but the DFS depth guard prevented path reconstruction.</summary>
    public static Error CycleDetectedWithoutPath(int unprocessedNodes) =>
        Error.Validation(
            "dag.cycle",
            $"Dependency cycle detected among {unprocessedNodes} job(s); the cycle is deeper than the traversal limit, so no path could be rendered.");

    /// <summary>The planner received no run.</summary>
    public static Error RunRequired() =>
        Error.Validation("execution.plan.run-required", "A workflow run is required to evaluate ready jobs.");

    /// <summary>Only a running workflow may advance its jobs.</summary>
    public static Error RunNotRunning(Guid runId, WorkflowRunStatus status) =>
        Error.Conflict(
            "execution.plan.run-not-running",
            $"Workflow run '{runId}' is '{status}'; ready-job evaluation requires a running workflow.");
}
