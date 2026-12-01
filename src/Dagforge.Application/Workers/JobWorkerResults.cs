using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Workers;

/// <summary>Outcome of a successful lease renewal.</summary>
/// <param name="JobExecutionId">Renewed execution.</param>
/// <param name="LeaseExpiresAt">New UTC expiry (never earlier than before).</param>
public sealed record LeaseRenewal(Guid JobExecutionId, DateTimeOffset LeaseExpiresAt);

/// <summary>Identifiers returned after accepting a log chunk.</summary>
/// <param name="JobExecutionId">Execution that received the chunk.</param>
/// <param name="WorkflowRunId">Run used as the SignalR group.</param>
public sealed record JobLogAppend(Guid JobExecutionId, Guid WorkflowRunId);

/// <summary>Result of a worker's completion report.</summary>
/// <param name="JobExecutionId">Execution that finished or was retried.</param>
/// <param name="WorkflowRunId">Parent run.</param>
/// <param name="JobStatus">Execution status after the transition.</param>
/// <param name="RunStatus">Run status after planning (may still be running).</param>
/// <param name="UnlockedTaskKeys">Downstream jobs made ready by this completion.</param>
/// <param name="SkippedTaskKeys">Downstream jobs cascade-skipped by a terminal failure.</param>
public sealed record JobCompletionReport(
    Guid JobExecutionId,
    Guid WorkflowRunId,
    JobExecutionStatus JobStatus,
    WorkflowRunStatus RunStatus,
    IReadOnlyList<string> UnlockedTaskKeys,
    IReadOnlyList<string> SkippedTaskKeys)
{
    /// <summary>True when the attempt failed but the retry budget allows another run.</summary>
    public bool Retried => JobStatus == JobExecutionStatus.Ready;
}
