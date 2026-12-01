namespace Dagforge.Application.Leasing;

/// <summary>Outcome of one lease reaper pass.</summary>
/// <param name="RunsScanned">Runs that contained at least one expired lease.</param>
/// <param name="ExpiredLeases">Expired leases actually reclaimed.</param>
/// <param name="Requeued">Leases returned to <c>Ready</c> because attempts remain.</param>
/// <param name="Failed">Leases failed because the attempt budget was exhausted.</param>
/// <param name="Skipped">Downstream jobs cascade-skipped after a failure.</param>
/// <param name="RunsCompleted">Runs that reached a terminal state during the pass.</param>
public sealed record LeaseReapReport(
    int RunsScanned,
    int ExpiredLeases,
    int Requeued,
    int Failed,
    int Skipped,
    int RunsCompleted)
{
    /// <summary>An empty report, used when a pass finds nothing to do.</summary>
    public static LeaseReapReport Empty { get; } = new(0, 0, 0, 0, 0, 0);

    /// <summary>True when the pass changed any execution.</summary>
    public bool HasActivity => ExpiredLeases > 0 || Skipped > 0 || RunsCompleted > 0;
}
