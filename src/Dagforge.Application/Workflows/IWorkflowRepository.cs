using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workflows;

/// <summary>
/// Persistence port for workflow definitions and runs.
/// </summary>
/// <remarks>
/// The API only needs a small subset of queries, so this port stays narrow
/// instead of exposing an <c>IQueryable</c>. Infrastructure implementations
/// load the graph eagerly because both the DAG validator and the execution
/// planner need the complete definition.
/// </remarks>
public interface IWorkflowRepository
{
    /// <summary>Stores a newly created definition and its jobs.</summary>
    Task AddDefinitionAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists in-place edits to a definition loaded through
    /// <c>FindDefinitionAsync(Guid, string, CancellationToken)</c>, deleting jobs
    /// the aggregate dropped.
    /// </summary>
    Task UpdateDefinitionAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default);

    /// <summary>Loads a definition with its jobs, or <see langword="null"/> when it does not exist.</summary>
    Task<WorkflowDefinition?> FindDefinitionAsync(Guid definitionId, CancellationToken cancellationToken = default);

    /// <summary>Loads a definition only when it is owned by <paramref name="ownerId"/>.</summary>
    Task<WorkflowDefinition?> FindDefinitionAsync(
        Guid definitionId,
        string ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists definitions newest first, including their jobs.</summary>
    Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists definitions owned by <paramref name="ownerId"/>, newest first.</summary>
    Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
        string ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>Stores a newly created run and its executions.</summary>
    Task AddRunAsync(WorkflowRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a run with its executions and the defining DAG, or
    /// <see langword="null"/> when it does not exist.
    /// </summary>
    Task<WorkflowRun?> FindRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Loads a run only when its definition is owned by <paramref name="ownerId"/>.</summary>
    Task<WorkflowRun?> FindRunAsync(
        Guid runId,
        string ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists recent runs of an owned definition, newest first.</summary>
    Task<IReadOnlyList<WorkflowRun>> ListRunsAsync(
        Guid definitionId,
        string ownerId,
        int limit,
        CancellationToken cancellationToken = default);
}
