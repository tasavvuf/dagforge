using System.Collections.ObjectModel;
using Dagforge.Domain.Primitives;

namespace Dagforge.Domain.Workflows;

/// <summary>
/// One execution of a <see cref="WorkflowDefinition"/>. Owns the per-job
/// execution state for a single run, so two runs of the same definition never
/// share mutable state.
/// </summary>
public sealed class WorkflowRun
{
    private readonly List<JobExecution> _executions = [];
    private readonly ReadOnlyCollection<JobExecution> _executionsView;

    /// <summary>Parameterless constructor reserved for EF Core materialization.</summary>
    private WorkflowRun() => _executionsView = _executions.AsReadOnly();

    private WorkflowRun(Guid id, WorkflowDefinition definition, DateTimeOffset createdAt)
        : this()
    {
        Id = id;
        WorkflowDefinitionId = definition.Id;
        Definition = definition;
        Status = WorkflowRunStatus.Pending;
        CreatedAt = createdAt;
    }

    /// <summary>Stable identifier (UUID v7).</summary>
    public Guid Id { get; private set; }

    /// <summary>The definition this run instantiates.</summary>
    public Guid WorkflowDefinitionId { get; private set; }

    /// <summary>
    /// Definition navigation used by the planner to read the DAG topology.
    /// Loaded eagerly by the persistence layer.
    /// </summary>
    public WorkflowDefinition Definition { get; private set; } = null!;

    /// <summary>Current run lifecycle state.</summary>
    public WorkflowRunStatus Status { get; private set; }

    /// <summary>UTC creation timestamp.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>UTC instant the run started.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>UTC instant the run reached a terminal state.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>Per-job execution state for this run.</summary>
    public IReadOnlyCollection<JobExecution> Executions => _executionsView;

    /// <summary>
    /// Materializes a run: one <see cref="JobExecutionStatus.Blocked"/> execution
    /// per definition job, with the retry policy snapshotted.
    /// </summary>
    /// <param name="definition">Validated workflow definition.</param>
    /// <param name="now">Creation instant; converted to UTC.</param>
    public static Result<WorkflowRun> Create(WorkflowDefinition? definition, DateTimeOffset now)
    {
        if (definition is null)
        {
            return Result.Failure<WorkflowRun>(DomainErrors.Run.DefinitionRequired());
        }

        if (definition.Jobs.Count == 0)
        {
            return Result.Failure<WorkflowRun>(
                DomainErrors.Definition.EmptyWorkflow(definition.Name));
        }

        var utcNow = now.ToUniversalTime();
        var run = new WorkflowRun(Guid.CreateVersion7(), definition, utcNow);

        foreach (var job in definition.Jobs)
        {
            run._executions.Add(JobExecution.Create(run.Id, job.Id, job.MaxRetries, utcNow));
        }

        return Result.Success(run);
    }

    /// <summary>Transitions the run from <see cref="WorkflowRunStatus.Pending"/> to running.</summary>
    /// <param name="now">Current UTC instant.</param>
    public Result Start(DateTimeOffset now)
    {
        if (Status != WorkflowRunStatus.Pending)
        {
            return Result.Failure(DomainErrors.Run.InvalidTransition(
                Id, Status, WorkflowRunStatus.Running, "start"));
        }

        Status = WorkflowRunStatus.Running;
        StartedAt = now.ToUniversalTime();
        return Result.Success();
    }

    /// <summary>Marks a running workflow as succeeded.</summary>
    /// <param name="now">Current UTC instant.</param>
    public Result MarkSucceeded(DateTimeOffset now)
    {
        if (Status != WorkflowRunStatus.Running)
        {
            return Result.Failure(DomainErrors.Run.InvalidTransition(
                Id, Status, WorkflowRunStatus.Succeeded, "succeed"));
        }

        Status = WorkflowRunStatus.Succeeded;
        CompletedAt = now.ToUniversalTime();
        return Result.Success();
    }

    /// <summary>Marks a running workflow as failed.</summary>
    /// <param name="now">Current UTC instant.</param>
    public Result MarkFailed(DateTimeOffset now)
    {
        if (Status != WorkflowRunStatus.Running)
        {
            return Result.Failure(DomainErrors.Run.InvalidTransition(
                Id, Status, WorkflowRunStatus.Failed, "fail"));
        }

        Status = WorkflowRunStatus.Failed;
        CompletedAt = now.ToUniversalTime();
        return Result.Success();
    }

    /// <summary>
    /// Cancels a pending or running workflow. In-flight job executions are not
    /// mutated here; the caller (or the cancellation sweeper) marks them skipped
    /// through <see cref="JobExecution.Skip"/>.
    /// </summary>
    /// <param name="now">Current UTC instant.</param>
    public Result Cancel(DateTimeOffset now)
    {
        if (Status is not (WorkflowRunStatus.Pending or WorkflowRunStatus.Running))
        {
            return Result.Failure(DomainErrors.Run.InvalidTransition(
                Id, Status, WorkflowRunStatus.Cancelled, "cancel"));
        }

        Status = WorkflowRunStatus.Cancelled;
        CompletedAt = now.ToUniversalTime();
        return Result.Success();
    }

    /// <summary>
    /// Finalizes the run when every execution is terminal.
    /// </summary>
    /// <param name="now">Current UTC instant.</param>
    /// <returns>
    /// <see langword="true"/> when the run transitioned to a terminal status;
    /// <see langword="false"/> when work is still in flight.
    /// </returns>
    /// <remarks>
    /// A run fails when at least one execution failed. Otherwise, once every
    /// execution is terminal, the run succeeds. Skipped executions therefore do
    /// not fail a run by themselves, which keeps manual skips meaningful.
    /// </remarks>
    public Result<bool> TryComplete(DateTimeOffset now)
    {
        if (Status != WorkflowRunStatus.Running)
        {
            return Result.Success(false);
        }

        if (_executions.Any(execution => !execution.IsTerminal))
        {
            return Result.Success(false);
        }

        var result = _executions.Any(execution => execution.Status == JobExecutionStatus.Failed)
            ? MarkFailed(now)
            : MarkSucceeded(now);

        return result.IsFailure ? Result.Failure<bool>(result.Error!) : Result.Success(true);
    }

    /// <summary>Finds the execution for a given definition node.</summary>
    /// <param name="jobDefinitionId">Definition node identifier.</param>
    public JobExecution? FindExecution(Guid jobDefinitionId) =>
        _executions.FirstOrDefault(execution => execution.JobDefinitionId == jobDefinitionId);
}
