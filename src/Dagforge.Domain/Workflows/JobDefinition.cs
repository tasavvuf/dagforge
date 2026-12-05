using System.Text.Json;
using System.Text.RegularExpressions;
using Dagforge.Domain.Primitives;

namespace Dagforge.Domain.Workflows;

/// <summary>
/// Immutable-by-design description of a single node in the workflow DAG.
/// Mutations are only possible through intention-revealing methods that
/// enforce the definition invariants.
/// </summary>
public sealed class JobDefinition
{
    /// <summary>Maximum length of <see cref="TaskKey"/>.</summary>
    public const int MaxTaskKeyLength = 128;

    /// <summary>Maximum length of <see cref="CommandPayload"/>.</summary>
    public const int MaxPayloadLength = 64 * 1024;

    /// <summary>Upper bound for <see cref="MaxRetries"/>.</summary>
    public const int MaxRetriesLimit = 50;

    /// <summary>Minimum accepted execution timeout.</summary>
    public const int MinTimeoutSeconds = 1;

    /// <summary>Maximum accepted execution timeout (24 hours).</summary>
    public const int MaxTimeoutSeconds = 86_400;

    // Compiled once per process; the timeout protects the API from pathological input.
    private static readonly Regex TaskKeyPattern = new(
        "^[a-z0-9](?:[a-z0-9._-]{0,126}[a-z0-9])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(200));

    private List<Guid> _dependencyIds = [];

    /// <summary>Parameterless constructor reserved for EF Core materialization.</summary>
    private JobDefinition()
    {
    }

    private JobDefinition(
        Guid id,
        Guid workflowDefinitionId,
        string taskKey,
        string commandPayload,
        int maxRetries,
        int timeoutSeconds)
        : this()
    {
        Id = id;
        WorkflowDefinitionId = workflowDefinitionId;
        TaskKey = taskKey;
        CommandPayload = commandPayload;
        MaxRetries = maxRetries;
        TimeoutSeconds = timeoutSeconds;
    }

    /// <summary>Stable identifier (UUID v7, time-ordered for index locality).</summary>
    public Guid Id { get; private set; }

    /// <summary>Owning workflow definition.</summary>
    public Guid WorkflowDefinitionId { get; private set; }

    /// <summary>Stable, human-readable node key, unique within the workflow (e.g. <c>build-docker</c>).</summary>
    public string TaskKey { get; private set; } = string.Empty;

    /// <summary>JSON object handed to the worker when the job runs.</summary>
    public string CommandPayload { get; private set; } = "{}";

    /// <summary>Number of <em>additional</em> attempts after the first failure.</summary>
    public int MaxRetries { get; private set; }

    /// <summary>Hard execution timeout, in seconds.</summary>
    public int TimeoutSeconds { get; private set; }

    /// <summary>
    /// Identifiers of parent jobs. An empty set marks a root job, which is
    /// immediately eligible once the run starts.
    /// </summary>
    public IReadOnlyCollection<Guid> DependencyIds => _dependencyIds;

    /// <summary>
    /// Creates a validated job definition.
    /// </summary>
    /// <param name="workflowDefinitionId">Owning workflow identifier.</param>
    /// <param name="taskKey">Lowercase slug identifying the node.</param>
    /// <param name="commandPayload">JSON object describing the work.</param>
    /// <param name="maxRetries">Additional attempts after the first failure (0-50).</param>
    /// <param name="timeoutSeconds">Execution timeout in seconds (1-86400).</param>
    /// <returns>A successful result with the job, or a validation error.</returns>
    public static Result<JobDefinition> Create(
        Guid workflowDefinitionId,
        string? taskKey,
        string? commandPayload,
        int maxRetries,
        int timeoutSeconds)
    {
        if (workflowDefinitionId == Guid.Empty)
        {
            return Result.Failure<JobDefinition>(DomainErrors.Definition.WorkflowIdRequired());
        }

        var keyResult = NormalizeTaskKey(taskKey);
        if (keyResult.IsFailure)
        {
            return Result.Failure<JobDefinition>(keyResult.Error!);
        }

        var payloadResult = NormalizePayload(commandPayload);
        if (payloadResult.IsFailure)
        {
            return Result.Failure<JobDefinition>(payloadResult.Error!);
        }

        if (maxRetries is < 0 or > MaxRetriesLimit)
        {
            return Result.Failure<JobDefinition>(
                DomainErrors.Definition.RetriesOutOfRange(0, MaxRetriesLimit));
        }

        if (timeoutSeconds is < MinTimeoutSeconds or > MaxTimeoutSeconds)
        {
            return Result.Failure<JobDefinition>(
                DomainErrors.Definition.TimeoutOutOfRange(MinTimeoutSeconds, MaxTimeoutSeconds));
        }

        return Result.Success(new JobDefinition(
            Guid.CreateVersion7(),
            workflowDefinitionId,
            keyResult.Value,
            payloadResult.Value,
            maxRetries,
            timeoutSeconds));
    }

    /// <summary>
    /// Declares that this job may only run after <paramref name="parentJobDefinitionId"/> succeeds.
    /// Self-dependencies are rejected immediately; longer cycles are rejected by
    /// <c>DagValidationService</c> because they span multiple aggregates.
    /// </summary>
    /// <param name="parentJobDefinitionId">Parent job identifier.</param>
    public Result AddDependency(Guid parentJobDefinitionId)
    {
        if (parentJobDefinitionId == Guid.Empty)
        {
            return Result.Failure(Error.Validation("job.dependency.empty", "Parent job id cannot be empty."));
        }

        if (parentJobDefinitionId == Id)
        {
            return Result.Failure(DomainErrors.Definition.SelfDependency(TaskKey));
        }

        if (_dependencyIds.Contains(parentJobDefinitionId))
        {
            return Result.Failure(
                DomainErrors.Definition.DependencyAlreadyExists(TaskKey, parentJobDefinitionId));
        }

        _dependencyIds.Add(parentJobDefinitionId);
        return Result.Success();
    }

    /// <summary>Removes a previously declared dependency. Missing edges are reported as not found.</summary>
    /// <param name="parentJobDefinitionId">Parent job identifier.</param>
    public Result RemoveDependency(Guid parentJobDefinitionId) => _dependencyIds.Remove(parentJobDefinitionId)
        ? Result.Success()
        : Result.Failure(Error.NotFound(
            "job.dependency.missing",
            $"Job '{TaskKey}' does not depend on '{parentJobDefinitionId}'."));

    /// <summary>
    /// Re-keys the job after re-validating the slug.
    /// </summary>
    /// <remarks>
    /// Uniqueness within the workflow is an aggregate-level rule, so it is
    /// checked by <c>WorkflowManagementService</c> against the whole incoming
    /// graph rather than here. Keeping the identifier stable across a rename is
    /// what lets existing runs keep their execution history.
    /// </remarks>
    /// <param name="taskKey">New task key.</param>
    public Result RenameTaskKey(string? taskKey)
    {
        var keyResult = NormalizeTaskKey(taskKey);
        if (keyResult.IsFailure)
        {
            return Result.Failure(keyResult.Error!);
        }

        TaskKey = keyResult.Value;
        return Result.Success();
    }

    /// <summary>Replaces the retry budget and the hard execution timeout.</summary>
    /// <param name="maxRetries">Additional attempts after the first failure.</param>
    /// <param name="timeoutSeconds">Execution timeout in seconds.</param>
    public Result UpdateExecutionPolicy(int maxRetries, int timeoutSeconds)
    {
        if (maxRetries is < 0 or > MaxRetriesLimit)
        {
            return Result.Failure(
                DomainErrors.Definition.RetriesOutOfRange(0, MaxRetriesLimit));
        }

        if (timeoutSeconds is < MinTimeoutSeconds or > MaxTimeoutSeconds)
        {
            return Result.Failure(
                DomainErrors.Definition.TimeoutOutOfRange(MinTimeoutSeconds, MaxTimeoutSeconds));
        }

        MaxRetries = maxRetries;
        TimeoutSeconds = timeoutSeconds;
        return Result.Success();
    }

    /// <summary>Replaces the command payload after re-validating it as a JSON object.</summary>
    /// <param name="commandPayload">New JSON payload.</param>
    public Result UpdateCommandPayload(string? commandPayload)
    {
        var payloadResult = NormalizePayload(commandPayload);
        if (payloadResult.IsFailure)
        {
            return Result.Failure(payloadResult.Error!);
        }

        CommandPayload = payloadResult.Value;
        return Result.Success();
    }

    /// <summary>Returns <see langword="true"/> when this job declares a direct dependency on the given job.</summary>
    /// <param name="parentJobDefinitionId">Candidate parent.</param>
    public bool DependsOn(Guid parentJobDefinitionId) => _dependencyIds.Contains(parentJobDefinitionId);

    /// <summary>
    /// Rehydrates a job from durable storage without re-running invariants.
    /// </summary>
    /// <remarks>
    /// Persistence is allowed to contain a graph that violates definition-time
    /// guards (for example after a manual SQL edit). Rehydration therefore stays
    /// permissive so that <c>DagValidationService</c> can detect and report the
    /// corruption instead of failing during materialization.
    /// </remarks>
    internal static JobDefinition Rehydrate(
        Guid id,
        Guid workflowDefinitionId,
        string taskKey,
        string commandPayload,
        int maxRetries,
        int timeoutSeconds,
        IEnumerable<Guid> dependencyIds)
    {
        var job = new JobDefinition(
            id,
            workflowDefinitionId,
            taskKey,
            commandPayload,
            maxRetries,
            timeoutSeconds);

        job._dependencyIds.AddRange(dependencyIds);
        return job;
    }

    private static Result<string> NormalizeTaskKey(string? taskKey)
    {
        if (string.IsNullOrWhiteSpace(taskKey))
        {
            return Result.Failure<string>(DomainErrors.Definition.TaskKeyRequired());
        }

        var trimmed = taskKey.Trim();
        if (trimmed.Length > MaxTaskKeyLength || !TaskKeyPattern.IsMatch(trimmed))
        {
            return Result.Failure<string>(DomainErrors.Definition.TaskKeyInvalid(trimmed));
        }

        return Result.Success(trimmed);
    }

    private static Result<string> NormalizePayload(string? commandPayload)
    {
        if (string.IsNullOrWhiteSpace(commandPayload))
        {
            return Result.Failure<string>(DomainErrors.Definition.PayloadRequired());
        }

        var trimmed = commandPayload.Trim();
        if (trimmed.Length > MaxPayloadLength)
        {
            return Result.Failure<string>(DomainErrors.Definition.PayloadTooLarge(MaxPayloadLength));
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            if (document.RootElement.ValueKind is not JsonValueKind.Object)
            {
                return Result.Failure<string>(
                    DomainErrors.Definition.PayloadInvalid("the root element must be an object."));
            }
        }
        catch (JsonException exception)
        {
            return Result.Failure<string>(DomainErrors.Definition.PayloadInvalid(exception.Message));
        }

        return Result.Success(trimmed);
    }
}
