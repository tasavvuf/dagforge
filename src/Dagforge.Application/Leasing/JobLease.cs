namespace Dagforge.Application.Leasing;

/// <summary>
/// A job claimed by a worker. Contains everything the worker needs to run the
/// command without a second database round-trip.
/// </summary>
/// <param name="JobExecutionId">Execution that now owns the lease.</param>
/// <param name="WorkflowRunId">Parent run.</param>
/// <param name="JobDefinitionId">Definition node being executed.</param>
/// <param name="TaskKey">Human-readable node key.</param>
/// <param name="CommandPayload">JSON payload to execute.</param>
/// <param name="TimeoutSeconds">Execution timeout enforced by the worker.</param>
/// <param name="AttemptCount">Attempt number including this lease.</param>
/// <param name="LeaseExpiresAt">UTC instant after which the lease is reclaimable.</param>
public sealed record JobLease(
    Guid JobExecutionId,
    Guid WorkflowRunId,
    Guid JobDefinitionId,
    string TaskKey,
    string CommandPayload,
    int TimeoutSeconds,
    int AttemptCount,
    DateTimeOffset LeaseExpiresAt);
