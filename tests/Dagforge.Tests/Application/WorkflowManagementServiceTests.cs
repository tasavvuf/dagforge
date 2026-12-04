using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Workflows;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Application;

/// <summary>
/// Behaviour of the REST-facing workflow management use cases.
/// </summary>
public sealed class WorkflowManagementServiceTests
{
    private const string Payload = """{"type":"shell","command":"echo ok","duration_seconds":1}""";

    private readonly ManualTimeProvider _clock = new(TestWorkflows.Now);
    private readonly InMemoryWorkflowRepository _repository = new();
    private readonly WorkflowManagementService _service;

    public WorkflowManagementServiceTests()
    {
        var dagValidation = new DagValidationService();
        _service = new WorkflowManagementService(
            _repository,
            dagValidation,
            new WorkflowExecutionPlanner(dagValidation, _clock),
            _clock);
    }

    [Fact]
    public async Task CreateDefinitionAsync_ResolvesEdgesRegardlessOfDraftOrder()
    {
        var draft = new WorkflowDraft(
            "deploy",
            null,
            [
                Job("publish", "lint", "unit-tests"),
                Job("lint", "build"),
                Job("unit-tests", "build"),
                Job("build"),
            ]);

        var definition = (await _service.CreateDefinitionAsync(draft)).AssertSuccess();

        definition.Jobs.Should().HaveCount(4);
        _repository.Definitions.Should().ContainKey(definition.Id);

        definition.FindJobByTaskKey("publish")!.DependencyIds.Should().HaveCount(2);
        definition.FindJobByTaskKey("build")!.DependencyIds.Should().BeEmpty();
        definition.FindJobByTaskKey("lint")!.DependencyIds.Should().ContainSingle()
            .Which.Should().Be(definition.FindJobByTaskKey("build")!.Id);
    }

    [Fact]
    public async Task CreateDefinitionAsync_RejectsCycleWithTrace()
    {
        var draft = new WorkflowDraft(
            "cyclic",
            null,
            [
                Job("a", "c"),
                Job("b", "a"),
                Job("c", "b"),
            ]);

        var error = (await _service.CreateDefinitionAsync(draft)).AssertFailure();

        error.Code.Should().Be("dag.cycle");
        error.Type.Should().Be(ErrorType.Validation);
        error.Message.Should().Contain("->");
        _repository.Definitions.Should().BeEmpty("an invalid graph must not be persisted");
    }

    [Fact]
    public async Task CreateDefinitionAsync_RejectsUnknownDependency()
    {
        var draft = new WorkflowDraft("broken", null, [Job("build", "missing")]);

        var error = (await _service.CreateDefinitionAsync(draft)).AssertFailure();

        error.Code.Should().Be("job.dependency.unknown");
        error.Type.Should().Be(ErrorType.Validation);
    }

    [Fact]
    public async Task CreateDefinitionAsync_RejectsDuplicateTaskKey()
    {
        var draft = new WorkflowDraft("duplicate", null, [Job("build"), Job("build")]);

        var error = (await _service.CreateDefinitionAsync(draft)).AssertFailure();

        error.Code.Should().Be("job.task-key.duplicate");
        error.Type.Should().Be(ErrorType.Conflict);
    }

    [Fact]
    public async Task CreateDefinitionAsync_RejectsEmptyDraft()
    {
        var draft = new WorkflowDraft("empty", null, []);

        var error = (await _service.CreateDefinitionAsync(draft)).AssertFailure();

        error.Code.Should().Be("workflow.jobs.required");
    }

    [Fact]
    public async Task TriggerRunAsync_UnlocksOnlyRootJobs()
    {
        var definition = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("diamond", null, [Job("build"), Job("lint", "build"), Job("publish", "lint")])))
            .AssertSuccess();

        var run = (await _service.TriggerRunAsync(definition.Id)).AssertSuccess();

        run.Status.Should().Be(WorkflowRunStatus.Running);
        run.StatusOf("build").Should().Be(JobExecutionStatus.Ready);
        run.StatusOf("lint").Should().Be(JobExecutionStatus.Blocked);
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Blocked);
        _repository.Runs.Should().ContainKey(run.Id);
    }

    [Fact]
    public async Task TriggerRunAsync_ReturnsNotFoundForUnknownDefinition()
    {
        var error = (await _service.TriggerRunAsync(Guid.CreateVersion7())).AssertFailure();

        error.Code.Should().Be("workflow.not-found");
        error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task GetRunAsync_ReturnsNotFoundForUnknownRun()
    {
        var error = (await _service.GetRunAsync(Guid.CreateVersion7())).AssertFailure();

        error.Code.Should().Be("run.not-found");
        error.Type.Should().Be(ErrorType.NotFound);
    }

    private static JobDraft Job(string taskKey, params string[] dependsOn) =>
        new(taskKey, Payload, MaxRetries: 0, TimeoutSeconds: 60, dependsOn);

    private sealed class InMemoryWorkflowRepository : IWorkflowRepository
    {
        public Dictionary<Guid, WorkflowDefinition> Definitions { get; } = [];
        public Dictionary<Guid, WorkflowRun> Runs { get; } = [];

        public Task AddDefinitionAsync(
            WorkflowDefinition definition,
            CancellationToken cancellationToken = default)
        {
            Definitions[definition.Id] = definition;
            return Task.CompletedTask;
        }

        public Task<WorkflowDefinition?> FindDefinitionAsync(
            Guid definitionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Definitions.GetValueOrDefault(definitionId));

        public Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkflowDefinition>>(
                Definitions.Values.OrderByDescending(definition => definition.CreatedAt).ToArray());

        public Task AddRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
        {
            Runs[run.Id] = run;
            return Task.CompletedTask;
        }

        public Task<WorkflowRun?> FindRunAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Runs.GetValueOrDefault(runId));
    }
}
