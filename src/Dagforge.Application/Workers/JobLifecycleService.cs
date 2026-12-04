using Dagforge.Application.Execution;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workers;

/// <summary>
/// Worker-facing use cases: lease heartbeats, log ingestion and completion
/// reporting.
/// </summary>
/// <remarks>
/// <para>
/// Every callback runs inside
/// <see cref="IJobExecutionRepository.ExecuteWithExecutionLockAsync{T}"/>.
/// That takes a PostgreSQL transaction-scoped advisory lock for the execution,
/// so a heartbeat and a log chunk for the same job cannot race each other or
/// trip the <c>xmin</c> optimistic-concurrency token.
/// </para>
/// <para>
/// Completion is the only place that advances the DAG. After the domain
/// transition, the planner unlocks every downstream job whose parents have now
/// succeeded, cascade-skips dependents of a terminal failure, and
/// <see cref="WorkflowRun.TryComplete"/> finalizes the run when no work is left.
/// </para>
/// </remarks>
public sealed class JobLifecycleService(
    IJobExecutionRepository repository,
    IWorkflowExecutionPlanner executionPlanner,
    TimeProvider timeProvider)
{
    /// <summary>
    /// Extends the lease of a running job. Used by periodic worker heartbeats.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="jobExecutionId">Execution to renew.</param>
    /// <param name="leaseDuration">New lease duration (1-3600 seconds).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <remarks>
    /// The first heartbeat for a leased execution also acknowledges the work
    /// and transitions it to <see cref="JobExecutionStatus.Running"/>. This
    /// keeps the dashboard accurate without adding a dedicated start RPC.
    /// </remarks>
    public Task<Result<LeaseRenewal>> RenewLeaseAsync(
        string workerId,
        Guid jobExecutionId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) =>
        repository.ExecuteWithExecutionLockAsync(
            jobExecutionId,
            async token =>
            {
                var load = await LoadAsync(jobExecutionId, token);
                if (load.IsFailure)
                {
                    return Result.Failure<LeaseRenewal>(load.Error!);
                }

                var (run, execution) = load.Value;
                var now = timeProvider.GetUtcNow();

                // A heartbeat proves the lease owner is alive. Move a leased
                // job into Running on the first renewal so the control plane
                // (and the live dashboard) can distinguish "claimed" from
                // "actually executing" without a separate start RPC.
                if (execution.Status == JobExecutionStatus.Leased)
                {
                    var start = execution.Start(workerId, now);
                    if (start.IsFailure)
                    {
                        return Result.Failure<LeaseRenewal>(start.Error!);
                    }
                }

                var renewal = execution.RenewLease(workerId, now, leaseDuration);
                if (renewal.IsFailure)
                {
                    return Result.Failure<LeaseRenewal>(renewal.Error!);
                }

                await repository.SaveRunAsync(run, token);

                return Result.Success(new LeaseRenewal(
                    jobExecutionId,
                    execution.LeaseExpiresAt!.Value));
            },
            cancellationToken);

    /// <summary>
    /// Appends one stdout/stderr chunk to the execution log.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="jobExecutionId">Execution that produced the chunk.</param>
    /// <param name="chunk">Log text (a newline is added by the domain).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<Result<JobLogAppend>> AppendLogAsync(
        string workerId,
        Guid jobExecutionId,
        string? chunk,
        CancellationToken cancellationToken = default) =>
        repository.ExecuteWithExecutionLockAsync(
            jobExecutionId,
            async token =>
            {
                var load = await LoadAsync(jobExecutionId, token);
                if (load.IsFailure)
                {
                    return Result.Failure<JobLogAppend>(load.Error!);
                }

                var (run, execution) = load.Value;
                var append = execution.AppendLogForWorker(workerId, chunk);
                if (append.IsFailure)
                {
                    return Result.Failure<JobLogAppend>(append.Error!);
                }

                await repository.SaveRunAsync(run, token);
                return Result.Success(new JobLogAppend(jobExecutionId, run.Id));
            },
            cancellationToken);

    /// <summary>
    /// Applies a worker's terminal result and advances the DAG.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="jobExecutionId">Execution that finished.</param>
    /// <param name="succeeded">Whether the task exited successfully.</param>
    /// <param name="exitCode">Process exit code (informational for success).</param>
    /// <param name="errorMessage">Failure reason when <paramref name="succeeded"/> is false.</param>
    /// <param name="finalOutput">Optional last output chunk captured before exit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<Result<JobCompletionReport>> ReportCompletionAsync(
        string workerId,
        Guid jobExecutionId,
        bool succeeded,
        int exitCode,
        string? errorMessage,
        string? finalOutput,
        CancellationToken cancellationToken = default) =>
        repository.ExecuteWithExecutionLockAsync(
            jobExecutionId,
            async token =>
            {
                var load = await LoadAsync(jobExecutionId, token);
                if (load.IsFailure)
                {
                    return Result.Failure<JobCompletionReport>(load.Error!);
                }

                var (run, execution) = load.Value;
                if (run.Status != WorkflowRunStatus.Running)
                {
                    return Result.Failure<JobCompletionReport>(
                        WorkerErrors.RunNotRunning(run.Id, run.Status));
                }

                var now = timeProvider.GetUtcNow();

                if (!string.IsNullOrWhiteSpace(finalOutput))
                {
                    var output = execution.AppendLogForWorker(workerId, finalOutput);
                    if (output.IsFailure)
                    {
                        return Result.Failure<JobCompletionReport>(output.Error!);
                    }
                }

                if (execution.Status == JobExecutionStatus.Leased)
                {
                    var start = execution.Start(workerId, now);
                    if (start.IsFailure)
                    {
                        return Result.Failure<JobCompletionReport>(start.Error!);
                    }
                }

                var transition = succeeded
                    ? execution.Complete(workerId, now)
                    : execution.Fail(workerId, BuildFailureReason(errorMessage, exitCode), now);

                if (transition.IsFailure)
                {
                    return Result.Failure<JobCompletionReport>(transition.Error!);
                }

                var evaluation = executionPlanner.EvaluateReadyJobs(run);
                if (evaluation.IsFailure)
                {
                    return Result.Failure<JobCompletionReport>(evaluation.Error!);
                }

                var completion = run.TryComplete(now);
                if (completion.IsFailure)
                {
                    return Result.Failure<JobCompletionReport>(completion.Error!);
                }

                await repository.SaveRunAsync(run, token);

                var taskKeys = run.Definition.Jobs.ToDictionary(job => job.Id, job => job.TaskKey);

                return Result.Success(new JobCompletionReport(
                    JobExecutionId: jobExecutionId,
                    WorkflowRunId: run.Id,
                    JobStatus: execution.Status,
                    RunStatus: run.Status,
                    UnlockedTaskKeys: evaluation.Value.Unlocked
                        .Select(item => taskKeys[item.JobDefinitionId])
                        .ToArray(),
                    SkippedTaskKeys: evaluation.Value.Skipped
                        .Select(item => taskKeys[item.JobDefinitionId])
                        .ToArray()));
            },
            cancellationToken);

    private async Task<Result<(WorkflowRun Run, JobExecution Execution)>> LoadAsync(
        Guid jobExecutionId,
        CancellationToken cancellationToken)
    {
        var run = await repository.LoadRunByExecutionAsync(jobExecutionId, cancellationToken);
        if (run is null)
        {
            return Result.Failure<(WorkflowRun, JobExecution)>(
                WorkerErrors.JobNotFound(jobExecutionId));
        }

        var execution = run.Executions.SingleOrDefault(item => item.Id == jobExecutionId);
        if (execution is null)
        {
            return Result.Failure<(WorkflowRun, JobExecution)>(
                WorkerErrors.ExecutionMissing(run.Id, jobExecutionId));
        }

        return Result.Success((run, execution));
    }

    private static string BuildFailureReason(string? errorMessage, int exitCode) =>
        string.IsNullOrWhiteSpace(errorMessage)
            ? $"Worker reported a failed task with exit code {exitCode}."
            : errorMessage.Trim();
}
