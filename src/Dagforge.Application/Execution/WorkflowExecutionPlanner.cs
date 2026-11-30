using Dagforge.Application.Dag;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Execution;

/// <summary>
/// Topological readiness engine for workflow runs.
/// </summary>
/// <remarks>
/// <para>
/// The planner walks the definition in topological order. Because every parent
/// is visited before its children, a single pass is sufficient even for
/// cascading skips: when <c>A</c> fails and <c>B</c> is skipped, <c>B</c> is
/// already <c>Skipped</c> by the time <c>C</c> (child of <c>B</c>) is evaluated.
/// </para>
/// <para>
/// Readiness rule: a <c>Blocked</c> execution becomes <c>Ready</c> only when
/// <b>every</b> declared parent execution is <c>Succeeded</c>. Root jobs (no
/// parents) satisfy the rule vacuously. A failed parent (retries exhausted) or
/// an already skipped parent causes the dependent to be skipped instead.
/// </para>
/// <para>
/// The pass is idempotent: executions that are already <c>Ready</c>,
/// <c>Leased</c>, <c>Running</c> or terminal are never touched.
/// </para>
/// </remarks>
public sealed class WorkflowExecutionPlanner(
    IDagValidationService dagValidationService,
    TimeProvider timeProvider) : IWorkflowExecutionPlanner
{
    /// <inheritdoc />
    public Result<ExecutionEvaluation> EvaluateReadyJobs(WorkflowRun? run)
    {
        if (run is null)
        {
            return Result.Failure<ExecutionEvaluation>(DagErrors.RunRequired());
        }

        if (run.Status != WorkflowRunStatus.Running)
        {
            return Result.Failure<ExecutionEvaluation>(DagErrors.RunNotRunning(run.Id, run.Status));
        }

        var definition = run.Definition;
        if (definition is null)
        {
            return Result.Failure<ExecutionEvaluation>(DagErrors.DefinitionRequired());
        }

        var orderResult = dagValidationService.TopologicalSort(definition);
        if (orderResult.IsFailure)
        {
            return Result.Failure<ExecutionEvaluation>(orderResult.Error!);
        }

        var jobsById = definition.Jobs.ToDictionary(job => job.Id);
        var executionsByJobId = new Dictionary<Guid, JobExecution>(run.Executions.Count);

        foreach (var execution in run.Executions)
        {
            if (!executionsByJobId.TryAdd(execution.JobDefinitionId, execution))
            {
                return Result.Failure<ExecutionEvaluation>(
                    DomainErrors.Run.DuplicateExecution(run.Id, execution.JobDefinitionId));
            }
        }

        foreach (var jobId in jobsById.Keys)
        {
            if (!executionsByJobId.ContainsKey(jobId))
            {
                return Result.Failure<ExecutionEvaluation>(
                    DomainErrors.Run.ExecutionMissing(run.Id, jobId));
            }
        }

        if (executionsByJobId.Count != jobsById.Count)
        {
            var orphan = executionsByJobId.Keys.First(jobId => !jobsById.ContainsKey(jobId));
            return Result.Failure<ExecutionEvaluation>(Error.Unexpected(
                "run.execution.orphaned",
                $"Workflow run '{run.Id}' contains execution '{orphan}', which is not part of definition '{definition.Id}'."));
        }

        var now = timeProvider.GetUtcNow();
        var unlocked = new List<JobExecution>();
        var skipped = new List<JobExecution>();

        foreach (var jobId in orderResult.Value)
        {
            var execution = executionsByJobId[jobId];
            if (execution.Status != JobExecutionStatus.Blocked)
            {
                continue;
            }

            var job = jobsById[jobId];
            var parents = job.DependencyIds.Select(parentId => executionsByJobId[parentId]).ToArray();
            var blockingParent = parents.FirstOrDefault(IsFailedOrSkipped);

            if (blockingParent is not null)
            {
                var parentKey = jobsById[blockingParent.JobDefinitionId].TaskKey;
                var reason = blockingParent.Status == JobExecutionStatus.Failed
                    ? $"Upstream job '{parentKey}' failed; this dependent job was skipped."
                    : $"Upstream job '{parentKey}' was skipped; this dependent job was skipped.";

                var skipResult = execution.Skip(reason, now);
                if (skipResult.IsFailure)
                {
                    return Result.Failure<ExecutionEvaluation>(skipResult.Error!);
                }

                skipped.Add(execution);
                continue;
            }

            if (!parents.All(parent => parent.Status == JobExecutionStatus.Succeeded))
            {
                continue;
            }

            var readyResult = execution.MarkReady();
            if (readyResult.IsFailure)
            {
                return Result.Failure<ExecutionEvaluation>(readyResult.Error!);
            }

            unlocked.Add(execution);
        }

        var evaluation = new ExecutionEvaluation(
            Unlocked: unlocked,
            Skipped: skipped,
            BlockedRemaining: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Blocked),
            ReadyRemaining: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Ready),
            InFlight: run.Executions.Count(execution =>
                execution.Status is JobExecutionStatus.Leased or JobExecutionStatus.Running));

        return Result.Success(evaluation);
    }

    private static bool IsFailedOrSkipped(JobExecution execution) =>
        execution.Status is JobExecutionStatus.Failed or JobExecutionStatus.Skipped;
}
