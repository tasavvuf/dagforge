using Dagforge.Application.Execution;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Leasing;

/// <summary>
/// Reclaims leases whose worker stopped heartbeating, then lets the execution
/// planner cascade the consequences through the DAG.
/// </summary>
/// <remarks>
/// <para>
/// For every expired execution the domain decides between retry and terminal
/// failure. <c>AttemptCount</c> is incremented when a lease is granted, so an
/// expired lease has already consumed one attempt; this service deliberately
/// does not increment it again. Incrementing here would silently shorten every
/// retry budget by one.
/// </para>
/// <para>
/// Once a job becomes <c>Failed</c>, <see cref="IWorkflowExecutionPlanner"/>
/// marks all transitive dependents <c>Skipped</c>, and
/// <see cref="WorkflowRun.TryComplete"/> finalizes the run when no work is left.
/// </para>
/// </remarks>
public sealed class ExpiredLeaseReaper(
    ILeaseReaperRepository repository,
    IWorkflowExecutionPlanner executionPlanner,
    TimeProvider timeProvider)
{
    /// <summary>Maximum number of runs processed in a single pass.</summary>
    public const int MaxRunsPerPass = 100;

    /// <summary>
    /// Reclaims every expired lease that is currently visible and advances the
    /// affected runs.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<LeaseReapReport>> ReapAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var runIds = await repository.FindRunsWithExpiredLeasesAsync(
            now,
            MaxRunsPerPass,
            cancellationToken);

        if (runIds.Count == 0)
        {
            return Result.Success(LeaseReapReport.Empty);
        }

        var runsScanned = 0;
        var expiredLeases = 0;
        var requeued = 0;
        var failed = 0;
        var skipped = 0;
        var runsCompleted = 0;

        foreach (var runId in runIds)
        {
            var run = await repository.LoadRunAsync(runId, cancellationToken);
            if (run is null)
            {
                // Deleted between the query and the load; nothing to reap.
                continue;
            }

            if (run.Status != WorkflowRunStatus.Running)
            {
                // Cancelled or otherwise finalized between the scan and the
                // load. Requeueing would hand work back to a dead run.
                continue;
            }

            runsScanned++;
            var changed = false;

            var expired = run.Executions
                .Where(execution =>
                    execution.LeaseExpiresAt is { } expiresAt
                    && expiresAt < now
                    && execution.Status is JobExecutionStatus.Leased or JobExecutionStatus.Running)
                .ToArray();

            foreach (var execution in expired)
            {
                var reapResult = execution.RequeueIfLeaseExpired(now);
                if (reapResult.IsFailure)
                {
                    return Result.Failure<LeaseReapReport>(reapResult.Error!);
                }

                if (!reapResult.Value)
                {
                    continue;
                }

                changed = true;
                expiredLeases++;

                if (execution.Status == JobExecutionStatus.Ready)
                {
                    requeued++;
                }
                else
                {
                    failed++;
                }
            }

            if (!changed)
            {
                continue;
            }

            var evaluation = executionPlanner.EvaluateReadyJobs(run);
            if (evaluation.IsFailure)
            {
                return Result.Failure<LeaseReapReport>(evaluation.Error!);
            }

            skipped += evaluation.Value.Skipped.Count;

            var completion = run.TryComplete(now);
            if (completion.IsFailure)
            {
                return Result.Failure<LeaseReapReport>(completion.Error!);
            }

            if (completion.Value)
            {
                runsCompleted++;
            }

            await repository.SaveRunAsync(run, cancellationToken);
        }

        return Result.Success(new LeaseReapReport(
            RunsScanned: runsScanned,
            ExpiredLeases: expiredLeases,
            Requeued: requeued,
            Failed: failed,
            Skipped: skipped,
            RunsCompleted: runsCompleted));
    }
}
