using Dagforge.Application.Workers;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core persistence for worker callbacks (heartbeat, logs, completion).
/// </summary>
/// <remarks>
/// Runs are loaded as split queries so a wide DAG (many jobs) and its
/// executions do not produce a cartesian join. Callbacks for one execution are
/// serialized by a PostgreSQL transaction-scoped advisory lock; the lock
/// releases automatically when the transaction commits or rolls back.
/// </remarks>
public sealed class JobExecutionRepository(DagforgeDbContext dbContext) : IJobExecutionRepository
{
    /// <inheritdoc />
    public async Task<WorkflowRun?> LoadRunByExecutionAsync(
        Guid jobExecutionId,
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowRuns
            .Include(run => run.Definition)
            .ThenInclude(definition => definition.Jobs)
            .Include(run => run.Executions)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                run => run.Executions.Any(execution => execution.Id == jobExecutionId),
                cancellationToken);

    /// <inheritdoc />
    public async Task SaveRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        // LoadRunByExecutionAsync already tracks the graph; Update would mark
        // unchanged rows as modified and defeat the xmin token.
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Result<T>> ExecuteWithExecutionLockAsync<T>(
        Guid jobExecutionId,
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // hashtextextended turns the UUID into a stable 64-bit advisory-lock
        // key. The xact lock is held until this transaction ends, so a second
        // callback for the same execution waits and then observes the first
        // one's committed state.
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({jobExecutionId.ToString()}, 0))",
            cancellationToken);

        // The DbContext is scoped to the gRPC call, so a log stream reuses it
        // for every chunk. Any entity tracked by an earlier callback may have
        // been changed by a heartbeat on another connection since then; keeping
        // it would fail the xmin check. Once the advisory lock is held, drop
        // the tracker and reload the committed state.
        dbContext.ChangeTracker.Clear();

        var result = await operation(cancellationToken);
        if (result.IsFailure)
        {
            // The callback may have mutated tracked entities before rejecting
            // the request; nothing must reach the database in that case.
            await transaction.RollbackAsync(cancellationToken);
            return result;
        }

        await transaction.CommitAsync(cancellationToken);
        return result;
    }
}
