using System.Collections.ObjectModel;
using Dagforge.Domain.Primitives;

namespace Dagforge.Domain.Workflows;

/// <summary>
/// Aggregate root describing a reusable DAG of jobs, optionally scheduled by a
/// cron expression. Jobs are only reachable through this aggregate.
/// </summary>
public sealed class WorkflowDefinition
{
    /// <summary>Maximum workflow name length.</summary>
    public const int MaxNameLength = 200;

    /// <summary>Maximum cron expression length.</summary>
    public const int MaxCronLength = 128;

    /// <summary>Maximum owner identifier length.</summary>
    public const int MaxOwnerIdLength = 200;

    /// <summary>
    /// Owner used for definitions created before ownership existed and for
    /// trusted server-side callers that do not have an authenticated user.
    /// </summary>
    public const string SystemOwnerId = "system";

    private readonly List<JobDefinition> _jobs = [];
    private readonly ReadOnlyCollection<JobDefinition> _jobsView;

    /// <summary>Parameterless constructor reserved for EF Core materialization.</summary>
    private WorkflowDefinition() => _jobsView = _jobs.AsReadOnly();

    private WorkflowDefinition(
        Guid id,
        string name,
        string? cronSchedule,
        DateTimeOffset createdAt,
        string ownerId)
        : this()
    {
        Id = id;
        Name = name;
        CronSchedule = cronSchedule;
        CreatedAt = createdAt;
        OwnerId = ownerId;
    }

    /// <summary>Stable identifier (UUID v7).</summary>
    public Guid Id { get; private set; }

    /// <summary>Display name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Optional cron expression; <see langword="null"/> means manual/event-driven only.</summary>
    public string? CronSchedule { get; private set; }

    /// <summary>Creation timestamp, always normalized to UTC.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Identity that owns this definition. REST callers can only see and
    /// trigger their own definitions; <see cref="SystemOwnerId"/> is reserved
    /// for legacy rows and trusted server-side use cases.
    /// </summary>
    public string OwnerId { get; private set; } = SystemOwnerId;

    /// <summary>Returns <see langword="true"/> when <paramref name="ownerId"/> owns this definition.</summary>
    /// <param name="ownerId">Candidate owner identity.</param>
    public bool IsOwnedBy(string? ownerId) =>
        !string.IsNullOrWhiteSpace(ownerId) &&
        string.Equals(OwnerId, ownerId.Trim(), StringComparison.Ordinal);

    /// <summary>Nodes of the DAG.</summary>
    public IReadOnlyCollection<JobDefinition> Jobs => _jobsView;

    /// <summary>
    /// Creates an empty, validated workflow definition.
    /// </summary>
    /// <param name="name">Human-readable name.</param>
    /// <param name="cronSchedule">Optional cron expression.</param>
    /// <param name="createdAt">Creation timestamp; converted to UTC.</param>
    /// <param name="ownerId">Optional owner identity; defaults to <see cref="SystemOwnerId"/>.</param>
    public static Result<WorkflowDefinition> Create(
        string? name,
        string? cronSchedule,
        DateTimeOffset createdAt,
        string? ownerId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<WorkflowDefinition>(DomainErrors.Definition.NameRequired());
        }

        var trimmedName = name.Trim();
        if (trimmedName.Length > MaxNameLength)
        {
            return Result.Failure<WorkflowDefinition>(DomainErrors.Definition.NameTooLong(MaxNameLength));
        }

        var trimmedCron = string.IsNullOrWhiteSpace(cronSchedule) ? null : cronSchedule.Trim();
        if (trimmedCron is { Length: > MaxCronLength })
        {
            return Result.Failure<WorkflowDefinition>(DomainErrors.Definition.CronTooLong(MaxCronLength));
        }

        var normalizedOwner = NormalizeOwnerId(ownerId);

        return Result.Success(new WorkflowDefinition(
            Guid.CreateVersion7(),
            trimmedName,
            trimmedCron,
            createdAt.ToUniversalTime(),
            normalizedOwner));
    }

    /// <summary>Normalizes an owner identity, falling back to the system owner.</summary>
    /// <param name="ownerId">Candidate owner identity.</param>
    public static string NormalizeOwnerId(string? ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
        {
            return SystemOwnerId;
        }

        var trimmed = ownerId.Trim();
        return trimmed.Length <= MaxOwnerIdLength
            ? trimmed
            : trimmed[..MaxOwnerIdLength];
    }

    /// <summary>
    /// Adds a job and resolves its parent task keys in a single atomic step.
    /// </summary>
    /// <param name="taskKey">Lowercase slug, unique within this workflow.</param>
    /// <param name="commandPayload">JSON object for the worker.</param>
    /// <param name="maxRetries">Additional attempts after the first failure.</param>
    /// <param name="timeoutSeconds">Execution timeout in seconds.</param>
    /// <param name="dependsOnTaskKeys">Parent task keys that must succeed first.</param>
    public Result<JobDefinition> AddJob(
        string? taskKey,
        string? commandPayload,
        int maxRetries,
        int timeoutSeconds,
        params string[]? dependsOnTaskKeys)
    {
        var jobResult = JobDefinition.Create(Id, taskKey, commandPayload, maxRetries, timeoutSeconds);
        if (jobResult.IsFailure)
        {
            return jobResult;
        }

        var job = jobResult.Value;
        if (FindJobByTaskKey(job.TaskKey) is not null)
        {
            return Result.Failure<JobDefinition>(DomainErrors.Definition.TaskKeyDuplicate(job.TaskKey));
        }

        // Resolve every parent before mutating state so a bad key leaves the
        // aggregate untouched (all-or-nothing).
        var parentIds = new List<Guid>();
        foreach (var parentTaskKey in dependsOnTaskKeys ?? [])
        {
            if (string.Equals(parentTaskKey?.Trim(), job.TaskKey, StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<JobDefinition>(DomainErrors.Definition.SelfDependency(job.TaskKey));
            }

            var parent = FindJobByTaskKey(parentTaskKey);
            if (parent is null)
            {
                return Result.Failure<JobDefinition>(
                    DomainErrors.Definition.DependencyNotFound(job.TaskKey, parentTaskKey ?? "<null>"));
            }

            parentIds.Add(parent.Id);
        }

        foreach (var parentId in parentIds)
        {
            var dependencyResult = job.AddDependency(parentId);
            if (dependencyResult.IsFailure)
            {
                return Result.Failure<JobDefinition>(dependencyResult.Error!);
            }
        }

        _jobs.Add(job);
        return Result.Success(job);
    }

    /// <summary>
    /// Adds a fully constructed job to this workflow, enforcing ownership and
    /// task-key uniqueness.
    /// </summary>
    /// <param name="job">The job to add.</param>
    public Result AddJob(JobDefinition? job)
    {
        if (job is null)
        {
            return Result.Failure(DomainErrors.Definition.JobRequired());
        }

        if (job.WorkflowDefinitionId != Id)
        {
            return Result.Failure(DomainErrors.Definition.JobBelongsToAnotherWorkflow());
        }

        if (FindJobByTaskKey(job.TaskKey) is not null)
        {
            return Result.Failure(DomainErrors.Definition.TaskKeyDuplicate(job.TaskKey));
        }

        _jobs.Add(job);
        return Result.Success();
    }

    /// <summary>Removes a job that no other job depends on.</summary>
    /// <param name="jobDefinitionId">Job to remove.</param>
    public Result RemoveJob(Guid jobDefinitionId)
    {
        var job = FindJob(jobDefinitionId);
        if (job is null)
        {
            return Result.Failure(DomainErrors.Definition.JobNotFound(jobDefinitionId));
        }

        var dependent = _jobs.FirstOrDefault(candidate => candidate.DependsOn(jobDefinitionId));
        if (dependent is not null)
        {
            return Result.Failure(
                DomainErrors.Definition.DependencyInUse(jobDefinitionId, dependent.TaskKey));
        }

        _jobs.Remove(job);
        return Result.Success();
    }

    /// <summary>Renames the workflow.</summary>
    /// <param name="name">New name.</param>
    public Result Rename(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure(DomainErrors.Definition.NameRequired());
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            return Result.Failure(DomainErrors.Definition.NameTooLong(MaxNameLength));
        }

        Name = trimmed;
        return Result.Success();
    }

    /// <summary>Sets or clears the cron schedule. Cron syntax is validated by the scheduler.</summary>
    /// <param name="cronSchedule">Cron expression, or <see langword="null"/> to clear.</param>
    public Result SetCronSchedule(string? cronSchedule)
    {
        var trimmed = string.IsNullOrWhiteSpace(cronSchedule) ? null : cronSchedule.Trim();
        if (trimmed is { Length: > MaxCronLength })
        {
            return Result.Failure(DomainErrors.Definition.CronTooLong(MaxCronLength));
        }

        CronSchedule = trimmed;
        return Result.Success();
    }

    /// <summary>Finds a job by its stable task key.</summary>
    /// <param name="taskKey">Task key to look up.</param>
    public JobDefinition? FindJobByTaskKey(string? taskKey)
    {
        if (string.IsNullOrWhiteSpace(taskKey))
        {
            return null;
        }

        var normalized = taskKey.Trim();
        return _jobs.FirstOrDefault(job =>
            string.Equals(job.TaskKey, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds a job by identifier.</summary>
    /// <param name="jobDefinitionId">Job identifier.</param>
    public JobDefinition? FindJob(Guid jobDefinitionId) =>
        _jobs.FirstOrDefault(job => job.Id == jobDefinitionId);

    /// <summary>
    /// Rehydrates a definition from durable storage without re-running
    /// invariants, so that <c>DagValidationService</c> can report corrupt graphs
    /// instead of failing during materialization.
    /// </summary>
    internal static WorkflowDefinition Rehydrate(
        Guid id,
        string name,
        string? cronSchedule,
        DateTimeOffset createdAt,
        string? ownerId,
        IEnumerable<JobDefinition> jobs)
    {
        var definition = new WorkflowDefinition(
            id,
            name,
            cronSchedule,
            createdAt.ToUniversalTime(),
            NormalizeOwnerId(ownerId));

        definition._jobs.AddRange(jobs);
        return definition;
    }
}
