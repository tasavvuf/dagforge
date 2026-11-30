using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Execution;

/// <summary>
/// Evaluates a run's DAG and advances jobs whose preconditions are satisfied.
/// </summary>
public interface IWorkflowExecutionPlanner
{
    /// <summary>
    /// Unlocks every <c>Blocked</c> job whose parents all succeeded, and
    /// cascade-skips jobs with a failed or skipped ancestor.
    /// </summary>
    /// <param name="run">Run whose executions should be advanced in place.</param>
    Result<ExecutionEvaluation> EvaluateReadyJobs(WorkflowRun run);
}
