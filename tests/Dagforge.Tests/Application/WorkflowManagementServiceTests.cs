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
    public async Task CreateDefinitionAsync_StampsTheAuthenticatedOwner()
    {
        var definition = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("owned", null, [Job("build")]),
            ownerId: "user-123")).AssertSuccess();

        definition.OwnerId.Should().Be("user-123");
        definition.IsOwnedBy("user-123").Should().BeTrue();
        definition.IsOwnedBy("user-456").Should().BeFalse();
    }

    [Fact]
    public async Task CreateDefinitionAsync_DefaultsToTheSystemOwner()
    {
        var definition = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("system-owned", null, [Job("build")]))).AssertSuccess();

        definition.OwnerId.Should().Be(WorkflowDefinition.SystemOwnerId);
    }

    [Fact]
    public async Task TriggerRunAsync_ReturnsNotFoundForAnotherUsersDefinition()
    {
        var definition = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("private", null, [Job("build")]),
            ownerId: "owner-a")).AssertSuccess();

        var error = (await _service.TriggerRunAsync(definition.Id, ownerId: "owner-b")).AssertFailure();

        error.Code.Should().Be("workflow.not-found");
        _repository.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task GetRunAsync_ReturnsNotFoundForAnotherUsersRun()
    {
        var definition = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("private-run", null, [Job("build")]),
            ownerId: "owner-a")).AssertSuccess();
        var run = (await _service.TriggerRunAsync(definition.Id, ownerId: "owner-a")).AssertSuccess();

        var error = (await _service.GetRunAsync(run.Id, ownerId: "owner-b")).AssertFailure();

        error.Code.Should().Be("run.not-found");
    }

    [Fact]
    public async Task ListDefinitionsAsync_OnlyReturnsTheCallersWorkflows()
    {
        await _service.CreateDefinitionAsync(
            new WorkflowDraft("a-one", null, [Job("build")]),
            ownerId: "owner-a");
        await _service.CreateDefinitionAsync(
            new WorkflowDraft("b-one", null, [Job("build")]),
            ownerId: "owner-b");

        var owned = await _service.ListDefinitionsAsync("owner-a");

        owned.Should().ContainSingle().Which.Name.Should().Be("a-one");
    }

    [Fact]
    public async Task GetRunAsync_ReturnsNotFoundForUnknownRun()
    {
        var error = (await _service.GetRunAsync(Guid.CreateVersion7())).AssertFailure();

        error.Code.Should().Be("run.not-found");
        error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task UpdateDefinitionAsync_RekeysAJobWithoutLosingItsIdentity()
    {
        var created = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("editable", null, [Job("build"), Job("test", "build")]),
            ownerId: "owner-a")).AssertSuccess();
        var buildId = created.Jobs.Single(job => job.TaskKey == "build").Id;

        var updated = (await _service.UpdateDefinitionAsync(
            created.Id,
            new WorkflowDraft(
                "editable-renamed",
                "*/5 * * * *",
                [
                    JobDraftWithId("compile", Payload, 0, 60, [], buildId),
                    JobDraftWithId("test", Payload, 1, 90, ["compile"]),
                ]),
            ownerId: "owner-a")).AssertSuccess();

        updated.Name.Should().Be("editable-renamed");
        updated.CronSchedule.Should().Be("*/5 * * * *");
        updated.Jobs.Should().ContainSingle(job => job.TaskKey == "compile").Which.Id.Should().Be(buildId);
        updated.Jobs.Single(job => job.TaskKey == "test").MaxRetries.Should().Be(1);
        updated.Jobs.Single(job => job.TaskKey == "test").TimeoutSeconds.Should().Be(90);
        updated.Jobs.Should().NotContain(job => job.TaskKey == "build");
    }

    [Fact]
    public async Task UpdateDefinitionAsync_RejectsACycle()
    {
        var created = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("cycle-check", null, [Job("a"), Job("b", "a")]),
            ownerId: "owner-a")).AssertSuccess();

        var error = (await _service.UpdateDefinitionAsync(
            created.Id,
            new WorkflowDraft(
                "cycle-check",
                null,
                [Job("a", "b"), Job("b", "a")]),
            ownerId: "owner-a")).AssertFailure();

        error.Type.Should().Be(ErrorType.Validation);
        var stored = (await _service.GetDefinitionAsync(created.Id, "owner-a")).AssertSuccess();
        stored.Jobs.Single(job => job.TaskKey == "a").DependencyIds.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateDefinitionAsync_ReturnsNotFoundForAnotherUsersDefinition()
    {
        var created = (await _service.CreateDefinitionAsync(
            new WorkflowDraft("private-update", null, [Job("build")]),
            ownerId: "owner-a")).AssertSuccess();

        var error = (await _service.UpdateDefinitionAsync(
            created.Id,
            new WorkflowDraft("private-update", null, [Job("build"), Job("test", "build")]),
            ownerId: "owner-b")).AssertFailure();

        error.Code.Should().Be("workflow.not-found");
        var stored = (await _service.GetDefinitionAsync(created.Id, "owner-a")).AssertSuccess();
        stored.Jobs.Should().ContainSingle();
    }

    private static JobDraft Job(string taskKey, params string[] dependsOn) =>
        new(taskKey, Payload, MaxRetries: 0, TimeoutSeconds: 60, dependsOn);

    private static JobDraft JobDraftWithId(
        string taskKey,
        string payload,
        int maxRetries,
        int timeoutSeconds,
        string[] dependsOn,
        Guid? id = null) =>
        new(taskKey, payload, maxRetries, timeoutSeconds, dependsOn, id);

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

        public Task UpdateDefinitionAsync(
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

        public Task<WorkflowDefinition?> FindDefinitionAsync(
            Guid definitionId,
            string ownerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Definitions.TryGetValue(definitionId, out var definition) &&
                              definition.OwnerId == ownerId
                ? definition
                : null);

        public Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkflowDefinition>>(
                Definitions.Values.OrderByDescending(definition => definition.CreatedAt).ToArray());

        public Task<IReadOnlyList<WorkflowDefinition>> ListDefinitionsAsync(
            string ownerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkflowDefinition>>(
                Definitions.Values
                    .Where(definition => definition.OwnerId == ownerId)
                    .OrderByDescending(definition => definition.CreatedAt)
                    .ToArray());

        public Task AddRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
        {
            Runs[run.Id] = run;
            return Task.CompletedTask;
        }

        public Task<WorkflowRun?> FindRunAsync(
            Guid runId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Runs.GetValueOrDefault(runId));

        public Task<WorkflowRun?> FindRunAsync(
            Guid runId,
            string ownerId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Runs.TryGetValue(runId, out var run) &&
                            run.Definition.OwnerId == ownerId
                ? run
                : null);

        public Task<IReadOnlyList<WorkflowRun>> ListRunsAsync(
            Guid definitionId,
            string ownerId,
            int limit,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WorkflowRun>>(
                Runs.Values
                    .Where(run => run.WorkflowDefinitionId == definitionId &&
                                  run.Definition.OwnerId == ownerId)
                    .OrderByDescending(run => run.CreatedAt)
                    .Take(limit)
                    .ToArray());
    }
}
