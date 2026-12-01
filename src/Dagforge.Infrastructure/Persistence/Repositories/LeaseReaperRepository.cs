using Dagforge.Application.Leasing;
using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Infrastructure.Persistence.Repositories;

/// <summary>
/// PostgreSQL-backed persistence for <see cref="ExpiredLeaseReaper"/>.
/// </summary>
/// <remarks>
/// The run is loaded with its definition graph and executions so the
/// application service can cascade skips without issuing a query per node.
/// The <c>xmin</c> concurrency token makes two reaper instances contend
/// safely: the loser of a race gets a concurrency exception, and the next pass
/// observes the winner's committed state.
/// </remarks>
public sealed class LeaseReaperRepository(DagforgeDbContext dbContext) : ILeaseReaperRepository
{
    private static readonly JobExecutionStatus[] ReclaimableStatuses =
    [
        JobExecutionStatus.Leased,
        JobExecutionStatus.Running,
    ];

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> FindRunsWithExpiredLeasesAsync(
        DateTimeOffset now,
        int maxRuns,
        CancellationToken cancellationToken = default)
    {
        if (maxRuns <= 0)
        {
            return [];
        }

        var utcNow = now.ToUniversalTime();

        // The (status, lease_expires_at) composite index serves the inner
        // EXISTS scan; only running runs can be reaped, because the planner
        // rejects any other run state.
        return await dbContext.WorkflowRuns
            .AsNoTracking()
            .Where(run =>
                run.Status == WorkflowRunStatus.Running
                && run.Executions.Any(execution =>
                    ReclaimableStatuses.Contains(execution.Status)
                    && execution.LeaseExpiresAt != null
                    && execution.LeaseExpiresAt < utcNow))
            .OrderBy(run => run.Id)
            .Select(run => run.Id)
            .Take(maxRuns)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowRun?> LoadRunAsync(
        Guid workflowRunId,
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowRuns
            .Include(run => run.Definition)
            .ThenInclude(definition => definition.Jobs)
            .Include(run => run.Executions)
            .SingleOrDefaultAsync(run => run.Id == workflowRunId, cancellationToken);

    /// <inheritdoc />
    public async Task SaveRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        // The run must come from LoadRunAsync so EF is already tracking the
        // whole graph; calling Update would mark unchanged rows as modified.
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
