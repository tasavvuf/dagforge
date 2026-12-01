namespace Dagforge.Tests.Support;

/// <summary>
/// A fact that only runs when <c>DAGFORGE_TEST_DB</c> points at a disposable
/// PostgreSQL database. Discovery marks it skipped otherwise, so the default
/// test run stays dependency-free.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class DatabaseFactAttribute : FactAttribute
{
    public const string EnvironmentVariable = "DAGFORGE_TEST_DB";

    public DatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
        {
            Skip = $"Set {EnvironmentVariable} to a disposable PostgreSQL connection string to run this test.";
        }
    }
}
