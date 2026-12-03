using Dagforge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Tests.Support;

/// <summary>
/// Migrates a disposable PostgreSQL database once per test class and clears it
/// between tests. Only instantiated for tests guarded by
/// <see cref="DatabaseFactAttribute"/>.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly string? _connectionString =
        Environment.GetEnvironmentVariable(DatabaseFactAttribute.EnvironmentVariable);

    public DbContextOptions<DagforgeDbContext> Options { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            return;
        }

        Options = new DbContextOptionsBuilder<DagforgeDbContext>()
            .UseNpgsql(PostgresConnectionString.Normalize(_connectionString))
            .EnableDetailedErrors()
            .Options;

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public async Task ResetAsync()
    {
        await using var context = CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            """
            TRUNCATE TABLE job_executions, job_definitions, workflow_runs, workflow_definitions CASCADE;
            """);
    }

    public DagforgeDbContext CreateContext() => new(Options);

    public Task DisposeAsync() => Task.CompletedTask;
}
