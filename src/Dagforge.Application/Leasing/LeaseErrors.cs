using Dagforge.Domain.Primitives;

namespace Dagforge.Application.Leasing;

/// <summary>Errors raised by lease acquisition and reaping.</summary>
public static class LeaseErrors
{
    /// <summary>The selected row disappeared between the locking read and the update.</summary>
    public static Error CandidateVanished(Guid jobExecutionId) =>
        Error.Unexpected(
            "lease.candidate-vanished",
            $"Job execution '{jobExecutionId}' was locked for leasing but could no longer be loaded.");

    /// <summary>The reaper could not load a run selected by its own query.</summary>
    public static Error RunVanished(Guid workflowRunId) =>
        Error.Unexpected(
            "lease.run-vanished",
            $"Workflow run '{workflowRunId}' was selected for lease reaping but could not be loaded.");
}
