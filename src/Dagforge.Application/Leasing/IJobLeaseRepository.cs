using Dagforge.Domain.Primitives;

namespace Dagforge.Application.Leasing;

/// <summary>
/// Work-claiming port for worker nodes.
/// </summary>
public interface IJobLeaseRepository
{
    /// <summary>
    /// Atomically claims the oldest <c>Ready</c> execution and transitions it to
    /// <c>Leased</c>.
    /// </summary>
    /// <param name="workerId">Identity of the claiming worker.</param>
    /// <param name="leaseDuration">Lease length; the worker must finish or renew before it expires.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// A successful result containing the lease, or a successful result with
    /// <see langword="null"/> when no job is currently ready.
    /// </returns>
    /// <remarks>
    /// Implementations must guarantee that two concurrent callers never receive
    /// the same execution. The PostgreSQL implementation uses
    /// <c>FOR UPDATE SKIP LOCKED</c> so workers skip rows already being claimed
    /// instead of blocking or double-executing them.
    /// </remarks>
    Task<Result<JobLease?>> TryAcquireNextReadyJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);
}
