namespace Dagforge.Tests.Support;

/// <summary>
/// xUnit collection for tests that share one physical PostgreSQL database.
/// </summary>
/// <remarks>
/// Every test truncates all tables, so two database test classes must never run
/// concurrently. Grouping them in one collection makes xUnit serialize them
/// without slowing down the dependency-free unit tests.
/// </remarks>
public static class PostgresCollection
{
    /// <summary>Collection name used by <see cref="CollectionAttribute"/>.</summary>
    public const string Name = "postgres";
}
