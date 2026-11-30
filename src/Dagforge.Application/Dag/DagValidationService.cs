using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Dag;

/// <summary>
/// Pure, dependency-free DAG analysis built directly on the domain model.
/// </summary>
/// <remarks>
/// <para>
/// Two independent algorithms are implemented on purpose:
/// </para>
/// <list type="bullet">
///   <item>
///     <description>
///       <b>Kahn's algorithm</b> (BFS over in-degrees) is used as the fast
///       acyclicity test and to produce the topological execution order in
///       <c>O(V + E)</c> time and <c>O(V + E)</c> space.
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Three-colour DFS</b> is used only when Kahn detects a cycle, because
///       it can reconstruct the exact path (grey edge back to a node on the
///       current recursion stack) and therefore produce an actionable error
///       message.
///     </description>
///   </item>
/// </list>
/// <para>
/// No third-party graph library is referenced; the algorithms operate on
/// adjacency lists derived from <see cref="JobDefinition.DependencyIds"/>.
/// </para>
/// </remarks>
public sealed class DagValidationService : IDagValidationService
{
    // Guards the recursion stack for pathological graphs (a chain longer than
    // this would overflow the stack). Kahn already proved acyclicity at that
    // point, so falling back to a path-less error is safe.
    private const int MaxCycleSearchDepth = 10_000;

    /// <inheritdoc />
    public Result<DagValidationReport> Validate(WorkflowDefinition? definition)
    {
        if (definition is null)
        {
            return Result.Failure<DagValidationReport>(DagErrors.DefinitionRequired());
        }

        if (definition.Jobs.Count == 0)
        {
            return Result.Failure<DagValidationReport>(
                DomainErrors.Definition.EmptyWorkflow(definition.Name));
        }

        var duplicateKey = definition.Jobs
            .GroupBy(job => job.TaskKey, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicateKey is not null)
        {
            return Result.Failure<DagValidationReport>(DagErrors.DuplicateTaskKey(duplicateKey.Key));
        }

        var graphResult = BuildGraph(definition);
        if (graphResult.IsFailure)
        {
            return Result.Failure<DagValidationReport>(graphResult.Error!);
        }

        var graph = graphResult.Value;
        var order = KahnSort(graph);

        if (order.Count != graph.Jobs.Count)
        {
            return Result.Failure<DagValidationReport>(BuildCycleError(definition, graph, order.Count));
        }

        var report = new DagValidationReport(
            NodeCount: graph.Jobs.Count,
            EdgeCount: graph.EdgeCount,
            TopologicalOrder: order,
            TopologicalTaskKeys: order.Select(id => graph.Jobs[id].TaskKey).ToArray());

        return Result.Success(report);
    }

    /// <inheritdoc />
    public Result<IReadOnlyList<Guid>> TopologicalSort(WorkflowDefinition? definition)
    {
        if (definition is null)
        {
            return Result.Failure<IReadOnlyList<Guid>>(DagErrors.DefinitionRequired());
        }

        var graphResult = BuildGraph(definition);
        if (graphResult.IsFailure)
        {
            return Result.Failure<IReadOnlyList<Guid>>(graphResult.Error!);
        }

        var graph = graphResult.Value;
        var order = KahnSort(graph);

        if (order.Count != graph.Jobs.Count)
        {
            return Result.Failure<IReadOnlyList<Guid>>(BuildCycleError(definition, graph, order.Count));
        }

        return Result.Success<IReadOnlyList<Guid>>(order);
    }

    /// <inheritdoc />
    public bool TryFindCycle(WorkflowDefinition? definition, out IReadOnlyList<Guid> cyclePath)
    {
        cyclePath = Array.Empty<Guid>();

        if (definition is null)
        {
            return false;
        }

        var graphResult = BuildGraph(definition);
        if (graphResult.IsFailure)
        {
            return false;
        }

        if (!TryFindCycleCore(graphResult.Value, out var cycle))
        {
            return false;
        }

        cyclePath = cycle;
        return true;
    }

    /// <inheritdoc />
    public string FormatCycle(WorkflowDefinition? definition, IReadOnlyList<Guid>? cyclePath)
    {
        if (cyclePath is null || cyclePath.Count == 0)
        {
            return "(unknown cycle)";
        }

        var jobsById = definition is null
            ? new Dictionary<Guid, JobDefinition>()
            : definition.Jobs.ToDictionary(job => job.Id);
        string KeyOf(Guid id) => jobsById.TryGetValue(id, out var job) ? job.TaskKey : id.ToString();

        // Append the entry node again to make the closing edge explicit:
        // a -> b -> c -> a
        return string.Join(" -> ", cyclePath.Select(KeyOf).Append(KeyOf(cyclePath[0])));
    }

    private Error BuildCycleError(WorkflowDefinition definition, DagGraph graph, int processedNodeCount)
    {
        if (TryFindCycleCore(graph, out var cycle) && cycle.Length > 0)
        {
            return DagErrors.CycleDetected(FormatCycle(definition, cycle));
        }

        return DagErrors.CycleDetectedWithoutPath(graph.Jobs.Count - processedNodeCount);
    }

    /// <summary>
    /// Builds immutable adjacency lists. Validates that every edge points at a
    /// known node and that no node depends on itself.
    /// </summary>
    private static Result<DagGraph> BuildGraph(WorkflowDefinition definition)
    {
        var jobs = new Dictionary<Guid, JobDefinition>(definition.Jobs.Count);

        foreach (var job in definition.Jobs)
        {
            if (!jobs.TryAdd(job.Id, job))
            {
                return Result.Failure<DagGraph>(DagErrors.DuplicateJobId(job.Id));
            }
        }

        var children = jobs.Keys.ToDictionary(id => id, _ => new List<Guid>());
        var parents = jobs.Keys.ToDictionary(id => id, _ => new List<Guid>());
        var inDegrees = jobs.Keys.ToDictionary(id => id, _ => 0);
        var seenEdges = new HashSet<(Guid Parent, Guid Child)>();
        var edgeCount = 0;

        foreach (var job in jobs.Values)
        {
            foreach (var parentId in job.DependencyIds)
            {
                if (parentId == job.Id)
                {
                    return Result.Failure<DagGraph>(DagErrors.SelfLoop(job.TaskKey));
                }

                if (!jobs.ContainsKey(parentId))
                {
                    return Result.Failure<DagGraph>(DagErrors.UnknownDependency(job.TaskKey, parentId));
                }

                // Corrupt persisted data may contain duplicate edges; collapse
                // them instead of double-counting in-degrees.
                if (!seenEdges.Add((parentId, job.Id)))
                {
                    continue;
                }

                children[parentId].Add(job.Id);
                parents[job.Id].Add(parentId);
                inDegrees[job.Id]++;
                edgeCount++;
            }
        }

        return Result.Success(new DagGraph(
            jobs,
            children.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Guid>)pair.Value),
            parents.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<Guid>)pair.Value),
            inDegrees,
            edgeCount));
    }

    /// <summary>
    /// Kahn's algorithm. Repeatedly removes nodes with in-degree zero.
    /// </summary>
    /// <remarks>
    /// A node that never reaches in-degree zero participates in (or is
    /// downstream of) a cycle. If the returned order is shorter than the graph,
    /// the graph is cyclic.
    /// </remarks>
    private static IReadOnlyList<Guid> KahnSort(DagGraph graph)
    {
        var inDegrees = new Dictionary<Guid, int>(graph.InDegrees);
        var ready = new PriorityQueue<Guid, string>(StringComparer.Ordinal);

        foreach (var (jobId, degree) in inDegrees)
        {
            if (degree == 0)
            {
                ready.Enqueue(jobId, graph.Jobs[jobId].TaskKey);
            }
        }

        var order = new List<Guid>(graph.Jobs.Count);

        while (ready.TryDequeue(out var jobId, out _))
        {
            order.Add(jobId);

            foreach (var childId in graph.Children[jobId])
            {
                if (--inDegrees[childId] == 0)
                {
                    ready.Enqueue(childId, graph.Jobs[childId].TaskKey);
                }
            }
        }

        return order;
    }

    /// <summary>
    /// Recursive three-colour DFS. Grey nodes form the current recursion stack;
    /// a grey edge is a back edge and therefore a cycle.
    /// </summary>
    private static bool TryFindCycleCore(DagGraph graph, out Guid[] cyclePath)
    {
        cyclePath = [];

        var colors = graph.Jobs.Keys.ToDictionary(id => id, _ => Color.Unvisited);
        var stack = new List<Guid>();
        var stackPositions = new Dictionary<Guid, int>();
        Guid[]? found = null;

        foreach (var root in OrderedIds(graph, graph.Jobs.Keys))
        {
            if (colors[root] == Color.Unvisited && Visit(root))
            {
                cyclePath = found!;
                return true;
            }
        }

        return false;

        bool Visit(Guid node)
        {
            colors[node] = Color.Visiting;
            stackPositions[node] = stack.Count;
            stack.Add(node);

            foreach (var child in OrderedIds(graph, graph.Children[node]))
            {
                switch (colors[child])
                {
                    case Color.Unvisited:
                        if (stack.Count < MaxCycleSearchDepth && Visit(child))
                        {
                            return true;
                        }

                        break;

                    case Color.Visiting:
                        // Back edge: everything from the child's position in
                        // the current stack up to the current node is a cycle.
                        found = stack.Skip(stackPositions[child]).ToArray();
                        return true;
                }
            }

            colors[node] = Color.Visited;
            stackPositions.Remove(node);
            stack.RemoveAt(stack.Count - 1);
            return false;
        }
    }

    private static IEnumerable<Guid> OrderedIds(DagGraph graph, IEnumerable<Guid> ids) =>
        ids.OrderBy(id => graph.Jobs[id].TaskKey, StringComparer.Ordinal);

    private enum Color
    {
        Unvisited = 0,
        Visiting = 1,
        Visited = 2,
    }

    private sealed record DagGraph(
        IReadOnlyDictionary<Guid, JobDefinition> Jobs,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> Children,
        IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> Parents,
        IReadOnlyDictionary<Guid, int> InDegrees,
        int EdgeCount);
}
