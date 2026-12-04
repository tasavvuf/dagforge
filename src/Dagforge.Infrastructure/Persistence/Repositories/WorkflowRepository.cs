using Dagforge.Application.Workflows;
using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core persistence for definitions and runs used by the REST control
/// plane.
/// </summary>
/// <remarks>
/// Definitions are loaded with their jobs because both validation and planning
/// need the complete graph. Runs are loaded with a split query: the execution
/// set and the definition job set are independent collections, so a single
/// join would multiply rows for wide DAGs.
/// </remarks>
public sealed class WorkflowRepository(DagforgeDbContext dbContext) : IWorkflowRepository
{
    /// <inheritdoc />
    public async Task AddDefinitionAsync(
        WorkflowDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);

        dbContext.WorkflowDefinitions.Add(definition);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<WorkflowDefinition?> FindDefinitionAsync(
        Guid definitionId,
        CancellationToken cancellationToken = default) =>
        dbContext.WorkflowDefinitions
            .Include(definition => definition.Jobs)
            .SingleOrDefaultAsync(definition => definition.Id == definitionId, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowDefinitions
            .AsNoTracking()
            .Include(definition => definition.Jobs)
            .OrderByDescending(definition => definition.CreatedAt)
            .ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task AddRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);

        dbContext.WorkflowRuns.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<WorkflowRun?> FindRunAsync(
        Guid runId,
        CancellationToken cancellationToken = default) =>
        dbContext.WorkflowRuns
            .Include(run => run.Definition)
            .ThenInclude(definition => definition.Jobs)
            .Include(run => run.Executions)
            .AsSplitQuery()
            .SingleOrDefaultAsync(run => run.Id == runId, cancellationToken);
}
