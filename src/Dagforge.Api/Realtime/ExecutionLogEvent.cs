namespace Dagforge.Api.Realtime;

/// <summary>SignalR payload for one stdout/stderr chunk.</summary>
/// <param name="WorkflowRunId">Run the chunk belongs to (SignalR group).</param>
/// <param name="JobExecutionId">Execution that produced it.</param>
/// <param name="Content">Text without a trailing newline.</param>
/// <param name="IsStderr">True when the worker marked the chunk as stderr.</param>
/// <param name="EmittedAt">Timestamp supplied by the worker.</param>
public sealed record ExecutionLogEvent(
    Guid WorkflowRunId,
    Guid JobExecutionId,
    string Content,
    bool IsStderr,
    DateTimeOffset EmittedAt);

/// <summary>SignalR payload emitted after a worker reports a terminal result.</summary>
/// <param name="WorkflowRunId">Parent run.</param>
/// <param name="JobExecutionId">Execution that finished or was retried.</param>
/// <param name="Status">Execution status after the transition.</param>
/// <param name="WorkflowRunStatus">Run status after planning.</param>
public sealed record JobCompletedEvent(
    Guid WorkflowRunId,
    Guid JobExecutionId,
    string Status,
    string WorkflowRunStatus);
