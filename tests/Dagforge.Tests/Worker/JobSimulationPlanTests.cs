using Dagforge.Worker.Simulation;
using FluentAssertions;

namespace Dagforge.Tests.Worker;

/// <summary>
/// Payload interpretation for the simulated worker. The parser must always
/// return an executable plan, even for legacy or malformed payloads.
/// </summary>
public sealed class JobSimulationPlanTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(3);

    [Fact]
    public void Parse_LegacyPayload_UsesDefaults()
    {
        var plan = JobSimulationPlan.Parse("""{"command":"echo ok"}""", Timeout, DefaultDuration);

        plan.Kind.Should().Be(SimulatedTaskKind.Shell);
        plan.Command.Should().Be("echo ok");
        plan.Duration.Should().Be(DefaultDuration);
        plan.FailureRate.Should().Be(0);
        plan.Timeout.Should().Be(Timeout);
    }

    [Fact]
    public void Parse_ExplicitPayload_ReadsEverySetting()
    {
        const string payload = """
            {
              "type": "webhook",
              "url": "https://example.test/hook",
              "duration_seconds": 12,
              "failure_rate": 0.5
            }
            """;

        var plan = JobSimulationPlan.Parse(payload, Timeout, DefaultDuration);

        plan.Kind.Should().Be(SimulatedTaskKind.Webhook);
        plan.Command.Should().Be("https://example.test/hook");
        plan.Duration.Should().Be(TimeSpan.FromSeconds(12));
        plan.FailureRate.Should().Be(0.5);
        plan.Describe().Should().Contain("webhook POST");
    }

    [Fact]
    public void Parse_NoopKind_SkipsSimulatedWork()
    {
        var plan = JobSimulationPlan.Parse(
            """{"type":"noop","duration_seconds":30}""",
            Timeout,
            DefaultDuration);

        plan.Kind.Should().Be(SimulatedTaskKind.Noop);
        plan.Describe().Should().Be("no-op");
    }

    [Fact]
    public void Parse_ClampsOutOfRangeValues()
    {
        var plan = JobSimulationPlan.Parse(
            """{"duration_seconds":-4,"failure_rate":4.2}""",
            Timeout,
            DefaultDuration);

        plan.Duration.Should().Be(TimeSpan.Zero);
        plan.FailureRate.Should().Be(1);
    }

    [Fact]
    public void Parse_MalformedJson_FallsBackToDefaults()
    {
        var plan = JobSimulationPlan.Parse("{not json", Timeout, DefaultDuration);

        plan.Kind.Should().Be(SimulatedTaskKind.Shell);
        plan.Command.Should().Be("(unparseable command payload)");
        plan.Duration.Should().Be(DefaultDuration);
    }

    [Fact]
    public void Parse_MissingTimeout_UsesSixtySecondBudget()
    {
        var plan = JobSimulationPlan.Parse("""{"command":"echo ok"}""", TimeSpan.Zero, DefaultDuration);

        plan.Timeout.Should().Be(TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData(0.49, true)]
    [InlineData(0.50, false)]
    [InlineData(0.99, false)]
    public void ShouldFail_ComparesRollAgainstFailureRate(double roll, bool expected)
    {
        var plan = JobSimulationPlan.Parse(
            """{"failure_rate":0.5}""",
            Timeout,
            DefaultDuration);

        plan.ShouldFail(roll).Should().Be(expected);
    }
}
