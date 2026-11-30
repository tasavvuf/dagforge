namespace Dagforge.Application.Dag;

/// <summary>
/// Result of a successful DAG validation.
/// </summary>
/// <param name="NodeCount">Number of jobs in the graph.</param>
/// <param name="EdgeCount">Number of dependency edges.</param>
/// <param name="TopologicalOrder">Topologically sorted job identifiers.</param>
/// <param name="TopologicalTaskKeys">Same order, projected to task keys for logs and diagnostics.</param>
public sealed record DagValidationReport(
    int NodeCount,
    int EdgeCount,
    IReadOnlyList<Guid> TopologicalOrder,
    IReadOnlyList<string> TopologicalTaskKeys);
