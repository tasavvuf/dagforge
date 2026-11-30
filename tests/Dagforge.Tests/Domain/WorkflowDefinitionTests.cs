using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Domain;

public sealed class WorkflowDefinitionTests
{
    private static readonly Guid WorkflowId = Guid.CreateVersion7();

    [Theory]
    [InlineData(null, "job.task-key.required")]
    [InlineData("", "job.task-key.required")]
    [InlineData("   ", "job.task-key.required")]
    [InlineData("Build", "job.task-key.invalid")]
    [InlineData("build docker", "job.task-key.invalid")]
    [InlineData("-build", "job.task-key.invalid")]
    [InlineData("build-", "job.task-key.invalid")]
    [InlineData("build/docker", "job.task-key.invalid")]
    public void CreateJob_InvalidTaskKey_IsRejected(string? taskKey, string expectedCode)
    {
        var error = JobDefinition.Create(WorkflowId, taskKey, "{}", 0, 60).AssertFailure();

        error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void CreateJob_TaskKeyLongerThanLimit_IsRejected()
    {
        var taskKey = new string('a', JobDefinition.MaxTaskKeyLength + 1);

        var error = JobDefinition.Create(WorkflowId, taskKey, "{}", 0, 60).AssertFailure();

        error.Code.Should().Be("job.task-key.invalid");
    }

    [Fact]
    public void CreateJob_WithoutWorkflow_IsRejected()
    {
        var error = JobDefinition.Create(Guid.Empty, "build", "{}", 0, 60).AssertFailure();

        error.Code.Should().Be("job.workflow.required");
    }

    [Theory]
    [InlineData("", "job.payload.required")]
    [InlineData("   ", "job.payload.required")]
    [InlineData("not-json", "job.payload.invalid")]
    [InlineData("[1,2,3]", "job.payload.invalid")]
    [InlineData("\"scalar\"", "job.payload.invalid")]
    public void CreateJob_InvalidPayload_IsRejected(string payload, string expectedCode)
    {
        var error = JobDefinition.Create(WorkflowId, "build", payload, 0, 60).AssertFailure();

        error.Code.Should().Be(expectedCode);
    }

    [Fact]
    public void CreateJob_OversizedPayload_IsRejected()
    {
        var payload = new string('a', JobDefinition.MaxPayloadLength + 1);

        var error = JobDefinition.Create(WorkflowId, "build", payload, 0, 60).AssertFailure();

        error.Code.Should().Be("job.payload.too-large");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(JobDefinition.MaxRetriesLimit + 1)]
    public void CreateJob_RetriesOutOfRange_IsRejected(int maxRetries)
    {
        var error = JobDefinition.Create(WorkflowId, "build", "{}", maxRetries, 60).AssertFailure();

        error.Code.Should().Be("job.retries.out-of-range");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(JobDefinition.MaxTimeoutSeconds + 1)]
    public void CreateJob_TimeoutOutOfRange_IsRejected(int timeoutSeconds)
    {
        var error = JobDefinition.Create(WorkflowId, "build", "{}", 0, timeoutSeconds).AssertFailure();

        error.Code.Should().Be("job.timeout.out-of-range");
    }

    [Fact]
    public void AddDependency_SelfReference_IsRejectedImmediately()
    {
        var job = JobDefinition.Create(WorkflowId, "build", "{}", 0, 60).AssertSuccess();

        var error = job.AddDependency(job.Id).AssertFailure();

        error.Code.Should().Be("job.dependency.self");
        job.DependencyIds.Should().BeEmpty();
    }

    [Fact]
    public void AddDependency_Duplicate_IsRejected()
    {
        var parent = JobDefinition.Create(WorkflowId, "build", "{}", 0, 60).AssertSuccess();
        var child = JobDefinition.Create(WorkflowId, "deploy", "{}", 0, 60).AssertSuccess();

        child.AddDependency(parent.Id).AssertSuccess();
        var error = child.AddDependency(parent.Id).AssertFailure();

        error.Code.Should().Be("job.dependency.duplicate");
        child.DependencyIds.Should().ContainSingle().Which.Should().Be(parent.Id);
    }

    [Fact]
    public void AddJob_UnknownDependencyTaskKey_LeavesDefinitionUnchanged()
    {
        var definition = TestWorkflows.CreateDefinition("atomic");
        definition.AddTask("build");

        var error = definition.AddJob("deploy", "{}", 0, 60, "does-not-exist").AssertFailure();

        error.Code.Should().Be("job.dependency.unknown");
        definition.Jobs.Should().ContainSingle(job => job.TaskKey == "build");
    }

    [Fact]
    public void AddJob_SelfDependencyTaskKey_IsRejected()
    {
        var definition = TestWorkflows.CreateDefinition("self");

        var error = definition.AddJob("build", "{}", 0, 60, "build").AssertFailure();

        error.Code.Should().Be("job.dependency.self");
        definition.Jobs.Should().BeEmpty();
    }

    [Fact]
    public void AddJob_DuplicateTaskKey_IsRejected()
    {
        var definition = TestWorkflows.CreateDefinition("duplicate");
        definition.AddTask("build");

        var error = definition.AddJob("build", "{}", 0, 60).AssertFailure();

        error.Code.Should().Be("job.task-key.duplicate");
        definition.Jobs.Should().HaveCount(1);
    }

    [Fact]
    public void AddJob_FromAnotherWorkflow_IsRejected()
    {
        var definition = TestWorkflows.CreateDefinition("owner");
        var foreignJob = JobDefinition.Create(Guid.CreateVersion7(), "build", "{}", 0, 60).AssertSuccess();

        var error = definition.AddJob(foreignJob).AssertFailure();

        error.Code.Should().Be("job.wrong-workflow");
    }

    [Fact]
    public void RemoveJob_WithDependent_IsRejectedUntilTheDependentIsRemoved()
    {
        var definition = TestWorkflows.CreateDefinition("removal");
        var build = definition.AddTask("build");
        var deploy = definition.AddTask("deploy", "build");

        definition.RemoveJob(build.Id).AssertFailure().Code.Should().Be("job.dependency.in-use");

        definition.RemoveJob(deploy.Id).AssertSuccess();
        definition.RemoveJob(build.Id).AssertSuccess();
        definition.Jobs.Should().BeEmpty();
    }

    [Fact]
    public void CreateWorkflow_TrimsNameAndNormalizesBlankCronToNull()
    {
        var definition = WorkflowDefinition.Create("  nightly  ", "   ", TestWorkflows.Now).AssertSuccess();

        definition.Name.Should().Be("nightly");
        definition.CronSchedule.Should().BeNull();
        definition.CreatedAt.Should().Be(TestWorkflows.Now);
        definition.Jobs.Should().BeEmpty();
    }

    [Fact]
    public void CreateWorkflow_RejectsNameAndCronBeyondLimits()
    {
        WorkflowDefinition.Create(new string('n', WorkflowDefinition.MaxNameLength + 1), null, TestWorkflows.Now)
            .AssertFailure().Code.Should().Be("workflow.name.too-long");

        WorkflowDefinition.Create("name", new string('c', WorkflowDefinition.MaxCronLength + 1), TestWorkflows.Now)
            .AssertFailure().Code.Should().Be("workflow.cron.too-long");
    }

    [Fact]
    public void SetCronSchedule_CanBeReplacedAndCleared()
    {
        var definition = TestWorkflows.CreateDefinition("cron");

        definition.SetCronSchedule("0 2 * * *").AssertSuccess();
        definition.CronSchedule.Should().Be("0 2 * * *");

        definition.SetCronSchedule(null).AssertSuccess();
        definition.CronSchedule.Should().BeNull();
    }

    [Fact]
    public void CreatedAt_IsNormalizedToUtc()
    {
        var local = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.FromHours(3));

        var definition = WorkflowDefinition.Create("tz", null, local).AssertSuccess();

        definition.CreatedAt.Offset.Should().Be(TimeSpan.Zero);
        definition.CreatedAt.Should().Be(local.ToUniversalTime());
    }
}
