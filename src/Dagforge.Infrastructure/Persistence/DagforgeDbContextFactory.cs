using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Dagforge.Infrastructure.Persistence;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> for migrations and model
/// diffing. The connection string is never used to connect during scaffolding,
/// but it can be overridden with <c>DAGFORGE_CONNECTION</c>.
/// </summary>
public sealed class DagforgeDbContextFactory : IDesignTimeDbContextFactory<DagforgeDbContext>
{
    private const string DefaultConnectionString =
        "Host=localhost;Port=5432;Database=dagforge;Username=postgres;Password=postgres";

    /// <inheritdoc />
    public DagforgeDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("DAGFORGE_CONNECTION") ?? DefaultConnectionString;

        var options = new DbContextOptionsBuilder<DagforgeDbContext>()
            .UseNpgsql(
                PostgresConnectionString.Normalize(connectionString),
                npgsql => npgsql.MigrationsAssembly(typeof(DagforgeDbContext).Assembly.FullName))
            .Options;

        return new DagforgeDbContext(options);
    }
}
