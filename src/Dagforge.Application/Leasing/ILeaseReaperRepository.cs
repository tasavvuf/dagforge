using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Leasing;

/// <summary>
/// Persistence port used by <see cref="ExpiredLeaseReaper"/>.
/// </summary>
/// <remarks>
/// Implementing this port keeps the reaping rules unit-testable without a
/// database while the production implementation owns EF tracking and eager
/// loading of the definition graph.
/// </remarks>
public interface ILeaseReaperRepository
{
    /// <summary>
    /// Finds runs that currently contain a leased or running execution whose
    /// lease expired before <paramref name="now"/>.
    /// </summary>
    /// <param name="now">Current UTC instant.</param>
    /// <param name="maxRuns">Upper bound for one reaper pass.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<Guid>> FindRunsWithExpiredLeasesAsync(
        DateTimeOffset now,
        int maxRuns,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a run with its definition jobs and executions so the planner can
    /// cascade downstream skips in the same unit of work.
    /// </summary>
    /// <param name="workflowRunId">Run to load.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<WorkflowRun?> LoadRunAsync(Guid workflowRunId, CancellationToken cancellationToken = default);

    /// <summary>Persists all changes tracked for the run.</summary>
    /// <param name="run">Run to persist.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SaveRunAsync(WorkflowRun run, CancellationToken cancellationToken = default);
}
