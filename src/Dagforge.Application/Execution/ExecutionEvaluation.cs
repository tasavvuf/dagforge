using Dagforge.Domain.Workflows;

namespace Dagforge.Application.Execution;

/// <summary>
/// Summary of a single planner pass over a run.
/// </summary>
/// <param name="Unlocked">Jobs transitioned from <c>Blocked</c> to <c>Ready</c>.</param>
/// <param name="Skipped">Jobs cascade-marked as <c>Skipped</c>.</param>
/// <param name="BlockedRemaining">Jobs still waiting on upstream work.</param>
/// <param name="ReadyRemaining">Jobs waiting to be leased.</param>
/// <param name="InFlight">Jobs currently leased or running.</param>
public sealed record ExecutionEvaluation(
    IReadOnlyList<JobExecution> Unlocked,
    IReadOnlyList<JobExecution> Skipped,
    int BlockedRemaining,
    int ReadyRemaining,
    int InFlight)
{
    /// <summary>True when this pass changed at least one execution.</summary>
    public bool HasChanges => Unlocked.Count > 0 || Skipped.Count > 0;

    /// <summary>True when no execution can make progress without external input.</summary>
    public bool IsRunFinished => BlockedRemaining == 0 && ReadyRemaining == 0 && InFlight == 0;
}
