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

        var buildResult = BuildDefinition(draft, ownerId, timeProvider.GetUtcNow());
        if (buildResult.IsFailure)
        {
            return buildResult;
        }

        await repository.AddDefinitionAsync(buildResult.Value, cancellationToken);
        return buildResult;
    }

    /// <summary>
    /// Replaces the name, schedule, nodes and edges of an owned definition.
    /// </summary>
    /// <remarks>
    /// The incoming graph is built and validated on a throwaway aggregate
    /// first, so a rejected draft never leaves the persisted one half-edited.
    /// Jobs are then matched to the stored rows by identifier (falling back to
    /// task key) which keeps a re-keyed job's execution history intact.
    /// </remarks>
    /// <param name="definitionId">Definition to update.</param>
    /// <param name="draft">Normalized replacement graph.</param>
    /// <param name="ownerId">Authenticated owner; defaults to the system owner.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<Result<WorkflowDefinition>> UpdateDefinitionAsync(
        Guid definitionId,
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

        var definition = await repository.FindDefinitionAsync(
            definitionId,
            WorkflowDefinition.NormalizeOwnerId(ownerId),
            cancellationToken);
        if (definition is null)
        {
            return Result.Failure<WorkflowDefinition>(WorkflowErrors.DefinitionNotFound(definitionId));
        }

        var buildResult = BuildDefinition(draft, definition.OwnerId, timeProvider.GetUtcNow());
        if (buildResult.IsFailure)
        {
            return buildResult;
        }

        var applyResult = ApplyDefinition(definition, draft);
        if (applyResult.IsFailure)
        {
            return Result.Failure<WorkflowDefinition>(applyResult.Error!);
        }

        var validation = dagValidationService.Validate(definition);
        if (validation.IsFailure)
        {
            return Result.Failure<WorkflowDefinition>(validation.Error!);
        }

        await repository.UpdateDefinitionAsync(definition, cancellationToken);
        return Result.Success(definition);
    }

    /// <summary>
    /// Assembles and validates a complete aggregate from an untrusted draft
    /// without touching persistence.
    /// </summary>
    private Result<WorkflowDefinition> BuildDefinition(
        WorkflowDraft draft,
        string? ownerId,
        DateTimeOffset now)
    {
        if (draft.Jobs is null || draft.Jobs.Count == 0)
        {
            return Result.Failure<WorkflowDefinition>(WorkflowErrors.NoJobs());
        }

        var definitionResult = WorkflowDefinition.Create(
            draft.Name,
            draft.CronSchedule,
            now,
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
        return validation.IsFailure
            ? Result.Failure<WorkflowDefinition>(validation.Error!)
            : Result.Success(definition);
    }

    /// <summary>
    /// Reconciles a validated draft onto the stored aggregate in place.
    /// </summary>
    private static Result ApplyDefinition(WorkflowDefinition definition, WorkflowDraft draft)
    {
        var rename = definition.Rename(draft.Name);
        if (rename.IsFailure)
        {
            return rename;
        }

        var schedule = definition.SetCronSchedule(draft.CronSchedule);
        if (schedule.IsFailure)
        {
            return schedule;
        }

        var existingById = definition.Jobs.ToDictionary(job => job.Id);
        var existingByKey = new Dictionary<string, JobDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in definition.Jobs)
        {
            existingByKey[job.TaskKey] = job;
        }

        // Match each incoming node to a stored job: an explicit id wins, then
        // the task key, so callers without ids still behave like a rename-free
        // edit. Unmatched drafts are new jobs.
        var matches = new List<(JobDraft Draft, JobDefinition Job)>();
        var claimed = new HashSet<JobDefinition>();
        var incomingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var jobDraft in draft.Jobs)
        {
            var key = jobDraft.TaskKey?.Trim() ?? string.Empty;
            if (!incomingKeys.Add(key))
            {
                return Result.Failure(DomainErrors.Definition.TaskKeyDuplicate(key));
            }

            JobDefinition? matched = null;
            if (jobDraft.Id is { } id && existingById.TryGetValue(id, out var byId))
            {
                matched = byId;
            }
            else if (existingByKey.TryGetValue(key, out var byKey))
            {
                matched = byKey;
            }

            if (matched is null)
            {
                continue;
            }

            if (!claimed.Add(matched))
            {
                return Result.Failure(DomainErrors.Definition.TaskKeyDuplicate(key));
            }

            matches.Add((jobDraft, matched));
        }

        // Detach every edge first: a rename may swap two task keys, so the
        // rebuild must not depend on the current ordering.
        foreach (var job in definition.Jobs)
        {
            foreach (var parentId in job.DependencyIds.ToArray())
            {
                job.RemoveDependency(parentId);
            }
        }

        // Drop the jobs the draft no longer declares. Nothing depends on them
        // now, which is the precondition RemoveJob enforces.
        foreach (var job in definition.Jobs.ToArray())
        {
            if (claimed.Contains(job))
            {
                continue;
            }

            var remove = definition.RemoveJob(job.Id);
            if (remove.IsFailure)
            {
                return remove;
            }
        }

        foreach (var (jobDraft, job) in matches)
        {
            var key = jobDraft.TaskKey!.Trim();
            if (!string.Equals(job.TaskKey, key, StringComparison.Ordinal))
            {
                var rekey = job.RenameTaskKey(key);
                if (rekey.IsFailure)
                {
                    return rekey;
                }
            }

            var policy = job.UpdateExecutionPolicy(jobDraft.MaxRetries, jobDraft.TimeoutSeconds);
            if (policy.IsFailure)
            {
                return policy;
            }

            var payload = job.UpdateCommandPayload(jobDraft.CommandPayload);
            if (payload.IsFailure)
            {
                return payload;
            }
        }

        foreach (var jobDraft in draft.Jobs)
        {
            if (matches.Any(match => match.Draft == jobDraft))
            {
                continue;
            }

            var added = definition.AddJob(
                jobDraft.TaskKey,
                jobDraft.CommandPayload,
                jobDraft.MaxRetries,
                jobDraft.TimeoutSeconds);
            if (added.IsFailure)
            {
                return added;
            }
        }

        // Every task key is final now, so the edges can be resolved in one pass.
        var byTaskKey = new Dictionary<string, JobDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in definition.Jobs)
        {
            byTaskKey[job.TaskKey] = job;
        }

        foreach (var jobDraft in draft.Jobs)
        {
            var child = byTaskKey[jobDraft.TaskKey!.Trim()];
            foreach (var parentTaskKey in jobDraft.DependsOn ?? [])
            {
                var normalizedParent = parentTaskKey?.Trim();
                if (string.IsNullOrEmpty(normalizedParent)
                    || !byTaskKey.TryGetValue(normalizedParent, out var parent))
                {
                    return Result.Failure(
                        WorkflowErrors.DependencyNotFound(child.TaskKey, normalizedParent));
                }

                var edge = child.AddDependency(parent.Id);
                if (edge.IsFailure)
                {
                    return edge;
                }
            }
        }

        return Result.Success();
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
