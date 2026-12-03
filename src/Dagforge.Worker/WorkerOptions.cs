namespace Dagforge.Worker;

/// <summary>
/// Worker node configuration bound from the <c>Worker</c> configuration
/// section (for example <c>Worker:MaxConcurrentTasks</c> or
/// <c>Worker__MaxConcurrentTasks</c> in the environment).
/// </summary>
public sealed class WorkerOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Worker";

    /// <summary>gRPC endpoint of the control plane.</summary>
    public string OrchestratorAddress { get; set; } = "http://localhost:5051";

    /// <summary>
    /// Identity reported on every callback. Defaults to a stable machine-based
    /// id when left empty.
    /// </summary>
    public string WorkerId { get; set; } = string.Empty;

    /// <summary>Maximum number of jobs executed concurrently.</summary>
    public int MaxConcurrentTasks { get; set; } = 4;

    /// <summary>Requested lease length in seconds.</summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>How often a running job renews its lease.</summary>
    public int HeartbeatSeconds { get; set; } = 5;

    /// <summary>Delay between polls when the queue is empty.</summary>
    public int PollIntervalMilliseconds { get; set; } = 1_000;

    /// <summary>Simulated duration used when a payload does not specify one.</summary>
    public double DefaultTaskDurationSeconds { get; set; } = 3;

    /// <summary>Validates the range relationships that the binder cannot express.</summary>
    /// <exception cref="ArgumentOutOfRangeException">When a value is inconsistent.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(OrchestratorAddress))
        {
            throw new ArgumentOutOfRangeException(nameof(OrchestratorAddress), "An orchestrator address is required.");
        }

        if (MaxConcurrentTasks < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrentTasks), "At least one concurrent task is required.");
        }

        if (LeaseSeconds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(LeaseSeconds), "The lease must last at least one second.");
        }

        if (HeartbeatSeconds < 1 || HeartbeatSeconds >= LeaseSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(HeartbeatSeconds),
                "The heartbeat interval must be positive and shorter than the lease.");
        }

        if (PollIntervalMilliseconds < 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(PollIntervalMilliseconds),
                "The poll interval must be at least 100 milliseconds.");
        }

        if (DefaultTaskDurationSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DefaultTaskDurationSeconds),
                "The default task duration cannot be negative.");
        }
    }
}
