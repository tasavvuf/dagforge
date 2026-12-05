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
    public async Task UpdateDefinitionAsync(
        WorkflowDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);

        // FindDefinitionAsync loads the jobs tracked, and the aggregate only
        // ever shrinks its private list. Jobs dropped from the list would stay
        // tracked and untouched, so delete them explicitly; new jobs and edited
        // columns are picked up by EF's normal change detection.
        var kept = definition.Jobs.ToHashSet();
        foreach (var entry in dbContext.ChangeTracker.Entries<JobDefinition>().ToList())
        {
            if (entry.Entity.WorkflowDefinitionId == definition.Id && !kept.Contains(entry.Entity))
            {
                dbContext.Remove(entry.Entity);
            }
        }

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
    public Task<WorkflowDefinition?> FindDefinitionAsync(
        Guid definitionId,
        string ownerId,
        CancellationToken cancellationToken = default) =>
        dbContext.WorkflowDefinitions
            .Include(definition => definition.Jobs)
            .SingleOrDefaultAsync(
                definition => definition.Id == definitionId && definition.OwnerId == ownerId,
                cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowDefinitions
            .AsNoTracking()
            .Include(definition => definition.Jobs)
            .OrderByDescending(definition => definition.CreatedAt)
            .ToListAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
        string ownerId,
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowDefinitions
            .AsNoTracking()
            .Where(definition => definition.OwnerId == ownerId)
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

    /// <inheritdoc />
    public Task<WorkflowRun?> FindRunAsync(
        Guid runId,
        string ownerId,
        CancellationToken cancellationToken = default) =>
        dbContext.WorkflowRuns
            .Where(run => run.Definition.OwnerId == ownerId)
            .Include(run => run.Definition)
            .ThenInclude(definition => definition.Jobs)
            .Include(run => run.Executions)
            .AsSplitQuery()
            .SingleOrDefaultAsync(run => run.Id == runId, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowRun>> ListRunsAsync(
        Guid definitionId,
        string ownerId,
        int limit,
        CancellationToken cancellationToken = default) =>
        await dbContext.WorkflowRuns
            .AsNoTracking()
            .Where(run => run.WorkflowDefinitionId == definitionId && run.Definition.OwnerId == ownerId)
            .Include(run => run.Definition)
            .Include(run => run.Executions)
            .OrderByDescending(run => run.CreatedAt)
            .Take(Math.Clamp(limit, 1, 50))
            .ToListAsync(cancellationToken);
}
