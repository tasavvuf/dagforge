using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workflows;

/// <summary>
/// REST-facing use cases: create a definition, instantiate a run, and read it
/// back.
/// </summary>
/// <remarks>
/// Creation is deliberately assembled in two passes. The first pass adds every
/// job without edges so that parents can be referenced by task key regardless
/// of the order in which the caller sent them. The second pass resolves the
/// edges and then hands the completed graph to
/// <see cref="IDagValidationService"/>, which is the single authority for
/// duplicate keys, unknown dependencies, self-loops and cycles.
/// </remarks>
public sealed class WorkflowManagementService(
    IWorkflowRepository repository,
    IDagValidationService dagValidationService,
    IWorkflowExecutionPlanner executionPlanner,
    TimeProvider timeProvider)
{
    /// <summary>
    /// Validates a draft, persists every node and edge, and returns the saved
    /// aggregate.
    /// </summary>
    /// <param name="draft">Normalized definition input.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<WorkflowDefinition>> CreateDefinitionAsync(
        WorkflowDraft? draft,
        string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        if (draft is null)
        {
            return Result.Failure<WorkflowDefinition>(DomainErrors.Definition.NameRequired());
        }

        if (draft.Jobs is null || draft.Jobs.Count == 0)
        {
            return Result.Failure<WorkflowDefinition>(WorkflowErrors.NoJobs());
        }

        var definitionResult = WorkflowDefinition.Create(
            draft.Name,
            draft.CronSchedule,
            timeProvider.GetUtcNow(),
            ownerId);

        if (definitionResult.IsFailure)
        {
            return definitionResult;
        }

        var definition = definitionResult.Value;
        var jobsByKey = new Dictionary<string, JobDefinition>(StringComparer.OrdinalIgnoreCase);
        var created = new List<(JobDraft Draft, JobDefinition Job)>(draft.Jobs.Count);

        foreach (var jobDraft in draft.Jobs)
        {
            if (jobDraft is null)
            {
                return Result.Failure<WorkflowDefinition>(DomainErrors.Definition.JobRequired());
            }

            var addResult = definition.AddJob(
                jobDraft.TaskKey,
                jobDraft.CommandPayload,
                jobDraft.MaxRetries,
                jobDraft.TimeoutSeconds);

            if (addResult.IsFailure)
            {
                return Result.Failure<WorkflowDefinition>(addResult.Error!);
            }

            jobsByKey.Add(addResult.Value.TaskKey, addResult.Value);
            created.Add((jobDraft, addResult.Value));
        }

        foreach (var (jobDraft, job) in created)
        {
            foreach (var parentTaskKey in jobDraft.DependsOn ?? [])
            {
                var normalizedParent = parentTaskKey?.Trim();
                if (string.IsNullOrEmpty(normalizedParent)
                    || !jobsByKey.TryGetValue(normalizedParent, out var parent))
                {
                    return Result.Failure<WorkflowDefinition>(
                        WorkflowErrors.DependencyNotFound(job.TaskKey, normalizedParent));
                }

                var dependencyResult = job.AddDependency(parent.Id);
                if (dependencyResult.IsFailure)
                {
                    return Result.Failure<WorkflowDefinition>(dependencyResult.Error!);
                }
            }
        }

        var validation = dagValidationService.Validate(definition);
        if (validation.IsFailure)
        {
            return Result.Failure<WorkflowDefinition>(validation.Error!);
        }

        await repository.AddDefinitionAsync(definition, cancellationToken);
        return Result.Success(definition);
    }

    /// <summary>
    /// Creates a running instance of a definition and unlocks every root job.
    /// </summary>
    /// <param name="definitionId">Definition to instantiate.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<WorkflowRun>> TriggerRunAsync(
        Guid definitionId,
        string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        var definition = await repository.FindDefinitionAsync(
            definitionId,
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            cancellationToken);
        if (definition is null)
        {
            return Result.Failure<WorkflowRun>(WorkflowErrors.DefinitionNotFound(definitionId));
        }

        // Persisted definitions were validated on creation, but a manual SQL
        // edit may have corrupted the graph. Refuse to instantiate it rather
        // than creating a run that can never finish.
        var validation = dagValidationService.Validate(definition);
        if (validation.IsFailure)
        {
            return Result.Failure<WorkflowRun>(validation.Error!);
        }

        var now = timeProvider.GetUtcNow();
        var runResult = WorkflowRun.Create(definition, now);
        if (runResult.IsFailure)
        {
            return runResult;
        }

        var run = runResult.Value;
        var start = run.Start(now);
        if (start.IsFailure)
        {
            return Result.Failure<WorkflowRun>(start.Error!);
        }

        var evaluation = executionPlanner.EvaluateReadyJobs(run);
        if (evaluation.IsFailure)
        {
            return Result.Failure<WorkflowRun>(evaluation.Error!);
        }

        await repository.AddRunAsync(run, cancellationToken);
        return Result.Success(run);
    }

    /// <summary>Loads a run with its execution states and defining graph.</summary>
    /// <param name="runId">Run to load.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<WorkflowRun>> GetRunAsync(
        Guid runId,
        string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        var run = await repository.FindRunAsync(
            runId,
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            cancellationToken);
        return run is null
            ? Result.Failure<WorkflowRun>(WorkflowErrors.RunNotFound(runId))
            : Result.Success(run);
    }

    /// <summary>Loads one definition with its jobs.</summary>
    /// <param name="definitionId">Definition to load.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<WorkflowDefinition>> GetDefinitionAsync(
        Guid definitionId,
        string? ownerId = null,
        CancellationToken cancellationToken = default)
    {
        var definition = await repository.FindDefinitionAsync(
            definitionId,
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            cancellationToken);
        return definition is null
            ? Result.Failure<WorkflowDefinition>(WorkflowErrors.DefinitionNotFound(definitionId))
            : Result.Success(definition);
    }

    /// <summary>Lists definitions owned by the caller, newest first.</summary>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
        string? ownerId = null,
        CancellationToken cancellationToken = default) =>
        repository.ListDefinitionsAsync(
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            cancellationToken);

    /// <summary>Lists recent runs of an owned definition, newest first.</summary>
    /// <param name="definitionId">Definition whose runs are requested.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="limit">Maximum number of runs to return (1-50).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public Task<IReadOnlyList<WorkflowRun>> ListRunsAsync(
        Guid definitionId,
        string? ownerId = null,
        int limit = 20,
        CancellationToken cancellationToken = default) =>
        repository.ListRunsAsync(
            definitionId,
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            limit,
            cancellationToken);
}
