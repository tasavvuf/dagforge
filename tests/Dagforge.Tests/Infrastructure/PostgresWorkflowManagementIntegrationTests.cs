using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Workflows;
using Dagforge.Domain.Workflows;
using Dagforge.Infrastructure.Persistence.Repositories;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Infrastructure;

/// <summary>
/// End-to-end checks for the REST control-plane use cases against PostgreSQL.
/// </summary>
/// <remarks>
/// The unit tests cover validation errors with an in-memory repository. These
/// tests prove that definitions, edges and the initial execution set survive a
/// round-trip through EF Core (including the <c>uuid[]</c> dependency column).
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class PostgresWorkflowManagementIntegrationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private const string Payload = """{"type":"shell","command":"echo ok","duration_seconds":1}""";

    [DatabaseFact]
    public async Task CreateTriggerAndReloadRun_PersistsGraphAndExecutionStates()
    {
        await fixture.ResetAsync();

        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var dagValidation = new DagValidationService();

        WorkflowDefinition definition;
        WorkflowRun triggered;

        await using (var db = fixture.CreateContext())
        {
            var service = new WorkflowManagementService(
                new WorkflowRepository(db),
                dagValidation,
                new WorkflowExecutionPlanner(dagValidation, clock),
                clock);

            var draft = new WorkflowDraft(
                "persisted-diamond",
                null,
                [
                    Job("publish", "lint", "unit-tests"),
                    Job("lint", "build"),
                    Job("unit-tests", "build"),
                    Job("build"),
                ]);

            definition = (await service.CreateDefinitionAsync(draft)).AssertSuccess();
            triggered = (await service.TriggerRunAsync(definition.Id)).AssertSuccess();
        }

        await using var verify = fixture.CreateContext();
        var repository = new WorkflowRepository(verify);

        var storedDefinition = await repository.FindDefinitionAsync(definition.Id);
        storedDefinition.Should().NotBeNull();
        storedDefinition!.Jobs.Should().HaveCount(4);
        storedDefinition.FindJobByTaskKey("publish")!.DependencyIds.Should().HaveCount(2);

        var storedRun = await repository.FindRunAsync(triggered.Id);
        storedRun.Should().NotBeNull();
        storedRun!.Status.Should().Be(WorkflowRunStatus.Running);
        storedRun.Executions.Should().HaveCount(4);

        storedRun.StatusOf("build").Should().Be(JobExecutionStatus.Ready);
        storedRun.StatusOf("lint").Should().Be(JobExecutionStatus.Blocked);
        storedRun.StatusOf("unit-tests").Should().Be(JobExecutionStatus.Blocked);
        storedRun.StatusOf("publish").Should().Be(JobExecutionStatus.Blocked);
    }

    private static JobDraft Job(string taskKey, params string[] dependsOn) =>
        new(taskKey, Payload, MaxRetries: 0, TimeoutSeconds: 60, dependsOn);
}
