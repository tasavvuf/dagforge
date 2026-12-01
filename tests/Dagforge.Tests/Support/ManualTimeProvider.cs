namespace Dagforge.Tests.Support;

/// <summary>
/// Deterministic, manually advanced clock. Prefer this over
/// <see cref="TimeProvider.System"/> in tests so timer-driven services can be
/// exercised without sleeping.
/// </summary>
internal sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    private DateTimeOffset _utcNow = utcNow.ToUniversalTime();

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);

    public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();
}
