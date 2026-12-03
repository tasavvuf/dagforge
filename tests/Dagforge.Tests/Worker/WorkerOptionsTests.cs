using Dagforge.Worker;
using FluentAssertions;

namespace Dagforge.Tests.Worker;

/// <summary>Startup validation for worker configuration.</summary>
public sealed class WorkerOptionsTests
{
    [Fact]
    public void Defaults_AreValid()
    {
        var options = new WorkerOptions();

        options.Invoking(item => item.Validate()).Should().NotThrow();
    }

    [Fact]
    public void HeartbeatLongerThanLease_IsRejected()
    {
        var options = new WorkerOptions { LeaseSeconds = 5, HeartbeatSeconds = 5 };

        options.Invoking(item => item.Validate())
            .Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName(nameof(WorkerOptions.HeartbeatSeconds));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveConcurrency_IsRejected(int maxConcurrentTasks)
    {
        var options = new WorkerOptions { MaxConcurrentTasks = maxConcurrentTasks };

        options.Invoking(item => item.Validate())
            .Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName(nameof(WorkerOptions.MaxConcurrentTasks));
    }

    [Fact]
    public void BlankOrchestratorAddress_IsRejected()
    {
        var options = new WorkerOptions { OrchestratorAddress = " " };

        options.Invoking(item => item.Validate())
            .Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName(nameof(WorkerOptions.OrchestratorAddress));
    }
}
