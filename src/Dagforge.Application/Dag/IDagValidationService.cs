using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Dag;

/// <summary>
/// Validates the structural integrity of a workflow DAG and exposes the
/// algorithms needed by the execution planner.
/// </summary>
public interface IDagValidationService
{
    /// <summary>
    /// Runs every structural check: non-empty graph, unique task keys, known
    /// dependencies, no self-loops and no cycles.
    /// </summary>
    /// <param name="definition">Definition to validate.</param>
    Result<DagValidationReport> Validate(WorkflowDefinition definition);

    /// <summary>
    /// Produces a deterministic topological order using Kahn's algorithm.
    /// </summary>
    /// <param name="definition">Definition to sort.</param>
    /// <remarks>
    /// Nodes that become ready at the same time are dequeued in ascending
    /// <see cref="JobDefinition.TaskKey"/> order, so the output is stable and
    /// reproducible across processes.
    /// </remarks>
    Result<IReadOnlyList<Guid>> TopologicalSort(WorkflowDefinition definition);

    /// <summary>
    /// Finds one concrete cycle using a recursive three-colour DFS.
    /// </summary>
    /// <param name="definition">Definition to inspect.</param>
    /// <param name="cyclePath">
    /// Cycle nodes in traversal order, without repeating the entry node. For
    /// <c>a -&gt; b -&gt; c -&gt; a</c> this returns <c>[a, b, c]</c>.
    /// </param>
    /// <returns><see langword="true"/> when a cycle exists.</returns>
    bool TryFindCycle(WorkflowDefinition definition, out IReadOnlyList<Guid> cyclePath);

    /// <summary>
    /// Renders a cycle path with task keys, including the closing edge,
    /// e.g. <c>build -&gt; test -&gt; deploy -&gt; build</c>.
    /// </summary>
    /// <param name="definition">Definition that owns the nodes.</param>
    /// <param name="cyclePath">Path returned by <see cref="TryFindCycle"/>.</param>
    string FormatCycle(WorkflowDefinition definition, IReadOnlyList<Guid> cyclePath);
}
