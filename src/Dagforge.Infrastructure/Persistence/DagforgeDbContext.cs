using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Infrastructure.Persistence;

/// <summary>
/// EF Core unit of work for the Dagforge aggregates.
/// </summary>
/// <remarks>
/// The model is configured entirely with Fluent API in
/// <c>Persistence/Configurations</c>; domain entities stay persistence-ignorant.
/// Table and column names are snake_case so raw SQL (for example the
/// <c>FOR UPDATE SKIP LOCKED</c> lease query) stays readable.
/// </remarks>
public sealed class DagforgeDbContext(DbContextOptions<DagforgeDbContext> options) : DbContext(options)
{
    /// <summary>Workflow definitions (DAG blueprints).</summary>
    public DbSet<WorkflowDefinition> WorkflowDefinitions => Set<WorkflowDefinition>();

    /// <summary>Individual DAG nodes.</summary>
    public DbSet<JobDefinition> JobDefinitions => Set<JobDefinition>();

    /// <summary>Concrete executions of a workflow definition.</summary>
    public DbSet<WorkflowRun> WorkflowRuns => Set<WorkflowRun>();

    /// <summary>Per-job execution state and leases.</summary>
    public DbSet<JobExecution> JobExecutions => Set<JobExecution>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(DagforgeDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
    }
}
