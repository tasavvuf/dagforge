namespace Dagforge.Domain.Workflows;

/// <summary>Lifecycle of a single job execution inside a workflow run.</summary>
public enum JobExecutionStatus
{
    /// <summary>Waiting for one or more upstream parents to succeed.</summary>
    Blocked = 0,

    /// <summary>All parents succeeded; the job may be leased by a worker.</summary>
    Ready = 1,

    /// <summary>A worker holds a time-bounded lease but has not acknowledged the work yet.</summary>
    Leased = 2,

    /// <summary>The worker acknowledged the lease and is executing the payload.</summary>
    Running = 3,

    /// <summary>Terminal: the job completed successfully.</summary>
    Succeeded = 4,

    /// <summary>Terminal: the job failed and all retry attempts are exhausted.</summary>
    Failed = 5,

    /// <summary>Terminal: an upstream job failed or the run was cancelled.</summary>
    Skipped = 6,
}

/// <summary>Lifecycle of a workflow run.</summary>
public enum WorkflowRunStatus
{
    /// <summary>Created but not started.</summary>
    Pending = 0,

    /// <summary>At least one job may be executing.</summary>
    Running = 1,

    /// <summary>Terminal: every non-skipped job succeeded.</summary>
    Succeeded = 2,

    /// <summary>Terminal: at least one job failed.</summary>
    Failed = 3,

    /// <summary>Terminal: cancelled by a user or by the scheduler.</summary>
    Cancelled = 4,
}
