using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workers;

/// <summary>
/// Persistence port for worker-driven job callbacks (heartbeat, logs and
/// completion). Implementations must eagerly load the run's definition graph
/// and executions so the planner can unlock downstream jobs in the same unit of
/// work.
/// </summary>
public interface IJobExecutionRepository
{
    /// <summary>
    /// Loads the run that owns <paramref name="jobExecutionId"/> with its
    /// definition jobs and all executions.
    /// </summary>
    /// <param name="jobExecutionId">Execution to locate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The run, or <see langword="null"/> when the execution does not exist.</returns>
    Task<WorkflowRun?> LoadRunByExecutionAsync(
        Guid jobExecutionId,
        CancellationToken cancellationToken = default);

    /// <summary>Persists changes tracked for the run.</summary>
    /// <param name="run">Run previously loaded by <see cref="LoadRunByExecutionAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SaveRunAsync(WorkflowRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="operation"/> while holding an exclusive,
    /// transaction-scoped lock for the execution.
    /// </summary>
    /// <typeparam name="T">Operation result type.</typeparam>
    /// <param name="jobExecutionId">Execution whose callbacks must serialize.</param>
    /// <param name="operation">Callback executed inside the lock and transaction.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The operation result after a successful commit.</returns>
    /// <remarks>
    /// The PostgreSQL implementation uses <c>pg_advisory_xact_lock</c> keyed by
    /// the execution id. Heartbeats, log chunks and completion reports for the
    /// same job therefore apply in order even when they arrive on different
    /// gRPC connections, while callbacks for different jobs still run in
    /// parallel.
    /// <para>
    /// A failed result rolls the transaction back, so a callback that rejects
    /// the request after touching the aggregate cannot leave partial state
    /// behind. An exception also rolls back.
    /// </para>
    /// </remarks>
    Task<Result<T>> ExecuteWithExecutionLockAsync<T>(
        Guid jobExecutionId,
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default);
}
