using System.Collections.Frozen;
using Dagforge.Domain.Primitives;

namespace Dagforge.Domain.Workflows;

/// <summary>
/// Execution instance of a <see cref="JobDefinition"/> inside a
/// <see cref="WorkflowRun"/>. Owns the lease and retry state machine.
/// </summary>
/// <remarks>
/// Allowed transitions (enforced by <see cref="EnsureTransitionAllowed"/>):
/// <code>
/// Blocked -> Ready | Skipped
/// Ready   -> Leased | Skipped
/// Leased  -> Running | Ready (lease expired, retry available) | Failed (attempts exhausted)
/// Running -> Succeeded | Failed (attempts exhausted) | Ready (retry available)
/// Succeeded / Failed / Skipped -> terminal, no outgoing transitions
/// </code>
/// A <c>Blocked</c> job can therefore never jump directly to <c>Running</c>:
/// it must be unlocked (<c>Ready</c>) and leased by a worker first.
/// </remarks>
public sealed class JobExecution
{
    /// <summary>Maximum number of characters kept in <see cref="Logs"/> by the domain.</summary>
    public const int MaxLogCharacters = 1_000_000;

    /// <summary>Maximum accepted worker id length.</summary>
    public const int MaxWorkerIdLength = 128;

    /// <summary>Shortest accepted lease.</summary>
    public const int MinLeaseSeconds = 1;

    /// <summary>Longest accepted lease (1 hour).</summary>
    public const int MaxLeaseSeconds = 3_600;

    private static readonly FrozenDictionary<JobExecutionStatus, FrozenSet<JobExecutionStatus>> AllowedTransitions =
        new Dictionary<JobExecutionStatus, JobExecutionStatus[]>
        {
            [JobExecutionStatus.Blocked] = [JobExecutionStatus.Ready, JobExecutionStatus.Skipped],
            [JobExecutionStatus.Ready] = [JobExecutionStatus.Leased, JobExecutionStatus.Skipped],
            [JobExecutionStatus.Leased] =
            [
                JobExecutionStatus.Running,
                JobExecutionStatus.Ready,
                JobExecutionStatus.Failed,
            ],
            [JobExecutionStatus.Running] =
            [
                JobExecutionStatus.Succeeded,
                JobExecutionStatus.Failed,
                JobExecutionStatus.Ready,
            ],
            [JobExecutionStatus.Succeeded] = [],
            [JobExecutionStatus.Failed] = [],
            [JobExecutionStatus.Skipped] = [],
        }.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenSet());

    /// <summary>Parameterless constructor reserved for EF Core materialization.</summary>
    private JobExecution()
    {
    }

    private JobExecution(Guid id, Guid workflowRunId, Guid jobDefinitionId, int maxRetries, DateTimeOffset createdAt)
    {
        Id = id;
        WorkflowRunId = workflowRunId;
        JobDefinitionId = jobDefinitionId;
        MaxRetries = maxRetries;
        Status = JobExecutionStatus.Blocked;
        CreatedAt = createdAt;
    }

    /// <summary>Stable identifier (UUID v7).</summary>
    public Guid Id { get; private set; }

    /// <summary>Owning run.</summary>
    public Guid WorkflowRunId { get; private set; }

    /// <summary>The definition node this execution instantiates.</summary>
    public Guid JobDefinitionId { get; private set; }

    /// <summary>Current lifecycle state.</summary>
    public JobExecutionStatus Status { get; private set; }

    /// <summary>Number of leases granted so far (each lease is one attempt).</summary>
    public int AttemptCount { get; private set; }

    /// <summary>
    /// Retry policy snapshotted from the definition when the run was created.
    /// Snapshotting keeps an in-flight run deterministic even if the definition
    /// is edited concurrently.
    /// </summary>
    public int MaxRetries { get; private set; }

    /// <summary>Worker currently holding the lease, if any.</summary>
    public string? AssignedWorkerId { get; private set; }

    /// <summary>UTC instant after which the lease may be reclaimed.</summary>
    public DateTimeOffset? LeaseExpiresAt { get; private set; }

    /// <summary>Captured execution output. Null until the first log chunk arrives.</summary>
    public string? Logs { get; private set; }

    /// <summary>Most recent failure or skip reason.</summary>
    public string? LastError { get; private set; }

    /// <summary>UTC creation timestamp.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>UTC instant the job actually started running (first attempt).</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>UTC instant the execution reached a terminal state.</summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>True when no further transitions are possible.</summary>
    public bool IsTerminal => Status is JobExecutionStatus.Succeeded
        or JobExecutionStatus.Failed
        or JobExecutionStatus.Skipped;

    /// <summary>True when the job holds a lease that has not yet expired.</summary>
    /// <param name="now">Current UTC instant.</param>
    public bool HasActiveLease(DateTimeOffset now) =>
        Status is JobExecutionStatus.Leased or JobExecutionStatus.Running
        && LeaseExpiresAt is { } expiry
        && expiry > now.ToUniversalTime();

    /// <summary>Creates a blocked execution. Called by <see cref="WorkflowRun.Create"/>.</summary>
    internal static JobExecution Create(Guid workflowRunId, Guid jobDefinitionId, int maxRetries, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), workflowRunId, jobDefinitionId, maxRetries, now.ToUniversalTime());

    /// <summary>Unlocks a blocked job because every upstream parent succeeded.</summary>
    public Result MarkReady()
    {
        var transition = EnsureTransitionAllowed(JobExecutionStatus.Ready, "mark ready");
        if (transition.IsFailure)
        {
            return transition;
        }

        Status = JobExecutionStatus.Ready;
        return Result.Success();
    }

    /// <summary>
    /// Grants a time-bounded lease to a worker. Each lease counts as one attempt.
    /// </summary>
    /// <param name="workerId">Non-empty worker identifier.</param>
    /// <param name="now">Current UTC instant.</param>
    /// <param name="leaseDuration">Lease duration (1-3600 seconds).</param>
    public Result Lease(string? workerId, DateTimeOffset now, TimeSpan leaseDuration)
    {
        if (string.IsNullOrWhiteSpace(workerId))
        {
            return Result.Failure(DomainErrors.Execution.WorkerRequired());
        }

        var trimmedWorkerId = workerId.Trim();
        if (trimmedWorkerId.Length > MaxWorkerIdLength)
        {
            return Result.Failure(DomainErrors.Execution.WorkerTooLong(MaxWorkerIdLength));
        }

        if (leaseDuration < TimeSpan.FromSeconds(MinLeaseSeconds)
            || leaseDuration > TimeSpan.FromSeconds(MaxLeaseSeconds))
        {
            return Result.Failure(
                DomainErrors.Execution.LeaseDurationOutOfRange(MinLeaseSeconds, MaxLeaseSeconds));
        }

        var transition = EnsureTransitionAllowed(JobExecutionStatus.Leased, "lease");
        if (transition.IsFailure)
        {
            return transition;
        }

        var utcNow = now.ToUniversalTime();
        Status = JobExecutionStatus.Leased;
        AssignedWorkerId = trimmedWorkerId;
        LeaseExpiresAt = utcNow.Add(leaseDuration);
        AttemptCount++;
        return Result.Success();
    }

    /// <summary>Acknowledges a leased job and starts execution.</summary>
    /// <param name="now">Current UTC instant; must be before the lease expiry.</param>
    public Result Start(DateTimeOffset now)
    {
        var transition = EnsureTransitionAllowed(JobExecutionStatus.Running, "start");
        if (transition.IsFailure)
        {
            return transition;
        }

        var utcNow = now.ToUniversalTime();
        if (LeaseExpiresAt is not { } expiry || expiry <= utcNow)
        {
            return Result.Failure(DomainErrors.Execution.LeaseExpired(Id));
        }

        Status = JobExecutionStatus.Running;
        StartedAt ??= utcNow;
        return Result.Success();
    }

    /// <summary>
    /// Acknowledges a leased job on behalf of a specific worker, then starts it.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="now">Current UTC instant; must be before the lease expiry.</param>
    /// <remarks>
    /// Rejects the transition when the lease belongs to another worker, so a
    /// misrouted or spoofed completion cannot hijack someone else's job.
    /// </remarks>
    public Result Start(string? workerId, DateTimeOffset now)
    {
        var ownership = EnsureLeaseOwner(workerId);
        return ownership.IsFailure ? ownership : Start(now);
    }

    /// <summary>
    /// Extends the lease of a job that is still running. Heartbeats call this so
    /// long tasks keep ownership without changing state.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="now">Current UTC instant.</param>
    /// <param name="leaseDuration">New lease duration (1-3600 seconds).</param>
    /// <remarks>
    /// The expiry never moves backwards: a short renewal cannot shorten a lease
    /// that already extends further into the future. An already expired lease is
    /// rejected so the reaper, not the worker, decides whether to retry.
    /// </remarks>
    public Result RenewLease(string? workerId, DateTimeOffset now, TimeSpan leaseDuration)
    {
        var ownership = EnsureLeaseOwner(workerId);
        if (ownership.IsFailure)
        {
            return ownership;
        }

        if (Status is not (JobExecutionStatus.Leased or JobExecutionStatus.Running))
        {
            return Result.Failure(DomainErrors.Execution.LeaseNotRenewable(Id, Status));
        }

        if (leaseDuration < TimeSpan.FromSeconds(MinLeaseSeconds)
            || leaseDuration > TimeSpan.FromSeconds(MaxLeaseSeconds))
        {
            return Result.Failure(
                DomainErrors.Execution.LeaseDurationOutOfRange(MinLeaseSeconds, MaxLeaseSeconds));
        }

        var utcNow = now.ToUniversalTime();
        if (LeaseExpiresAt is not { } currentExpiry || currentExpiry <= utcNow)
        {
            return Result.Failure(DomainErrors.Execution.LeaseExpired(Id));
        }

        var proposedExpiry = utcNow.Add(leaseDuration);
        if (proposedExpiry > currentExpiry)
        {
            LeaseExpiresAt = proposedExpiry;
        }

        return Result.Success();
    }

    /// <summary>Marks a running job as successfully completed.</summary>
    /// <param name="now">Current UTC instant.</param>
    public Result Complete(DateTimeOffset now)
    {
        var transition = EnsureTransitionAllowed(JobExecutionStatus.Succeeded, "complete");
        if (transition.IsFailure)
        {
            return transition;
        }

        Status = JobExecutionStatus.Succeeded;
        CompletedAt = now.ToUniversalTime();
        ClearLease();
        AppendLogInternal($"[{CompletedAt:O}] attempt {AttemptCount} succeeded.");
        return Result.Success();
    }

    /// <summary>
    /// Marks a running job as successfully completed on behalf of its worker.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="now">Current UTC instant.</param>
    public Result Complete(string? workerId, DateTimeOffset now)
    {
        var ownership = EnsureLeaseOwner(workerId);
        return ownership.IsFailure ? ownership : Complete(now);
    }

    /// <summary>
    /// Records a failed attempt. When attempts remain the execution returns to
    /// <see cref="JobExecutionStatus.Ready"/> for another lease; otherwise it
    /// becomes terminal <see cref="JobExecutionStatus.Failed"/> and downstream
    /// jobs will be skipped by the planner.
    /// </summary>
    /// <param name="reason">Failure reason.</param>
    /// <param name="now">Current UTC instant.</param>
    public Result Fail(string? reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Result.Failure(DomainErrors.Execution.FailureReasonRequired());
        }

        // A failure can only be reported by a worker that actually started the
        // job. Without this guard, "fail" from Blocked would look like a retry
        // (Blocked -> Ready) and silently unlock the job.
        if (Status != JobExecutionStatus.Running)
        {
            return Result.Failure(DomainErrors.Execution.InvalidTransition(
                Id, Status, JobExecutionStatus.Failed, "fail"));
        }

        var target = AttemptCount <= MaxRetries ? JobExecutionStatus.Ready : JobExecutionStatus.Failed;
        var transition = EnsureTransitionAllowed(target, "fail");
        if (transition.IsFailure)
        {
            return transition;
        }

        var utcNow = now.ToUniversalTime();
        LastError = reason.Trim();
        Status = target;
        ClearLease();

        if (target == JobExecutionStatus.Failed)
        {
            CompletedAt = utcNow;
            AppendLogInternal($"[{utcNow:O}] attempt {AttemptCount} failed permanently: {LastError}");
        }
        else
        {
            AppendLogInternal($"[{utcNow:O}] attempt {AttemptCount} failed, retrying: {LastError}");
        }

        return Result.Success();
    }

    /// <summary>
    /// Records a failed attempt on behalf of the worker holding the lease.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="reason">Failure reason.</param>
    /// <param name="now">Current UTC instant.</param>
    public Result Fail(string? workerId, string? reason, DateTimeOffset now)
    {
        var ownership = EnsureLeaseOwner(workerId);
        return ownership.IsFailure ? ownership : Fail(reason, now);
    }

    /// <summary>
    /// Marks the job as skipped because an upstream parent failed or the run was
    /// cancelled. Allowed from <see cref="JobExecutionStatus.Blocked"/> and
    /// <see cref="JobExecutionStatus.Ready"/> only.
    /// </summary>
    /// <param name="reason">Why the job will never run.</param>
    /// <param name="now">Current UTC instant.</param>
    public Result Skip(string? reason, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Result.Failure(DomainErrors.Execution.SkipReasonRequired());
        }

        var transition = EnsureTransitionAllowed(JobExecutionStatus.Skipped, "skip");
        if (transition.IsFailure)
        {
            return transition;
        }

        var utcNow = now.ToUniversalTime();
        Status = JobExecutionStatus.Skipped;
        LastError = reason.Trim();
        CompletedAt = utcNow;
        ClearLease();
        AppendLogInternal($"[{utcNow:O}] skipped: {LastError}");
        return Result.Success();
    }

    /// <summary>
    /// Reclaims a lease that expired without a heartbeat. Returns
    /// <see langword="true"/> when the execution changed state.
    /// </summary>
    /// <param name="now">Current UTC instant.</param>
    /// <remarks>
    /// Both <see cref="JobExecutionStatus.Leased"/> and
    /// <see cref="JobExecutionStatus.Running"/> are reclaimable: a worker can
    /// die after acknowledging the job but before reporting a result. A crashed
    /// worker still consumed an attempt, so if attempts remain the job returns
    /// to <see cref="JobExecutionStatus.Ready"/>; otherwise it becomes
    /// <see cref="JobExecutionStatus.Failed"/> so the planner can cascade skips.
    /// </remarks>
    public Result<bool> RequeueIfLeaseExpired(DateTimeOffset now)
    {
        if (Status is not (JobExecutionStatus.Leased or JobExecutionStatus.Running))
        {
            return Result.Success(false);
        }

        var utcNow = now.ToUniversalTime();
        if (LeaseExpiresAt is not { } expiry || expiry > utcNow)
        {
            return Result.Success(false);
        }

        var target = AttemptCount <= MaxRetries ? JobExecutionStatus.Ready : JobExecutionStatus.Failed;
        var transition = EnsureTransitionAllowed(target, "requeue expired lease");
        if (transition.IsFailure)
        {
            return Result.Failure<bool>(transition.Error!);
        }

        Status = target;
        ClearLease();
        LastError = $"Lease expired at {expiry:O}.";

        if (target == JobExecutionStatus.Failed)
        {
            CompletedAt = utcNow;
            AppendLogInternal($"[{utcNow:O}] lease expired on final attempt; failing job.");
        }
        else
        {
            AppendLogInternal($"[{utcNow:O}] lease expired; requeued for retry.");
        }

        return Result.Success(true);
    }

    /// <summary>Appends a chunk of worker output to the execution log.</summary>
    /// <param name="chunk">Log text. A newline is appended automatically.</param>
    public Result AppendLog(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk))
        {
            return Result.Failure(DomainErrors.Execution.LogChunkRequired());
        }

        var projectedLength = (Logs?.Length ?? 0) + chunk.Length + Environment.NewLine.Length;
        if (projectedLength > MaxLogCharacters)
        {
            return Result.Failure(DomainErrors.Execution.LogLimitExceeded(MaxLogCharacters));
        }

        AppendLogInternal(chunk);
        return Result.Success();
    }

    /// <summary>
    /// Appends worker output after verifying that the caller still owns the
    /// lease and that the job has not finished.
    /// </summary>
    /// <param name="workerId">Worker that holds the lease.</param>
    /// <param name="chunk">Log text. A newline is appended automatically.</param>
    public Result AppendLogForWorker(string? workerId, string? chunk)
    {
        var ownership = EnsureLeaseOwner(workerId);
        if (ownership.IsFailure)
        {
            return ownership;
        }

        if (IsTerminal)
        {
            return Result.Failure(DomainErrors.Execution.LogAfterCompletion(Id, Status));
        }

        return AppendLog(chunk);
    }

    private Result EnsureLeaseOwner(string? workerId)
    {
        if (string.IsNullOrWhiteSpace(workerId))
        {
            return Result.Failure(DomainErrors.Execution.WorkerRequired());
        }

        var trimmedWorkerId = workerId.Trim();
        if (trimmedWorkerId.Length > MaxWorkerIdLength)
        {
            return Result.Failure(DomainErrors.Execution.WorkerTooLong(MaxWorkerIdLength));
        }

        if (AssignedWorkerId is null)
        {
            return Result.Failure(DomainErrors.Execution.NotLeased(Id, Status));
        }

        if (!string.Equals(AssignedWorkerId, trimmedWorkerId, StringComparison.Ordinal))
        {
            return Result.Failure(DomainErrors.Execution.LeaseNotOwned(Id, trimmedWorkerId));
        }

        return Result.Success();
    }

    private Result EnsureTransitionAllowed(JobExecutionStatus target, string action)
    {
        if (!AllowedTransitions.TryGetValue(Status, out var targets) || !targets.Contains(target))
        {
            return Result.Failure(DomainErrors.Execution.InvalidTransition(Id, Status, target, action));
        }

        return Result.Success();
    }

    private void ClearLease()
    {
        AssignedWorkerId = null;
        LeaseExpiresAt = null;
    }

    private void AppendLogInternal(string line) =>
        Logs = string.IsNullOrEmpty(Logs) ? line : Logs + Environment.NewLine + line;
}
