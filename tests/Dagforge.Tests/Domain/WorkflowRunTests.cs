using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Domain;

public sealed class WorkflowRunTests
{
    [Fact]
    public void Create_WithoutJobs_IsRejected()
    {
        var definition = TestWorkflows.CreateDefinition("empty");

        var error = WorkflowRun.Create(definition, TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("workflow.empty");
    }

    [Fact]
    public void Create_WithoutDefinition_IsRejected()
    {
        var error = WorkflowRun.Create(null, TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("run.definition.required");
    }

    [Fact]
    public void Create_MaterializesOneBlockedExecutionPerJobWithSnapshottedRetries()
    {
        var definition = TestWorkflows.CreateDefinition("snapshot");
        definition.AddTaskWithRetries("build", maxRetries: 3);
        definition.AddTask("deploy", "build");

        var run = WorkflowRun.Create(definition, TestWorkflows.Now).AssertSuccess();

        run.Status.Should().Be(WorkflowRunStatus.Pending);
        run.Executions.Should().HaveCount(2);
        run.Executions.Should().OnlyContain(execution => execution.Status == JobExecutionStatus.Blocked);
        run.ExecutionFor("build").MaxRetries.Should().Be(3);
        run.ExecutionFor("deploy").MaxRetries.Should().Be(0);
        run.StartedAt.Should().BeNull();
    }

    [Fact]
    public void Start_FromPending_TransitionsToRunningOnce()
    {
        var run = WorkflowRun.Create(TestWorkflows.Diamond(), TestWorkflows.Now).AssertSuccess();

        run.Start(TestWorkflows.Now).AssertSuccess();
        run.Status.Should().Be(WorkflowRunStatus.Running);
        run.StartedAt.Should().Be(TestWorkflows.Now);

        run.Start(TestWorkflows.Now).AssertFailure().Code.Should().Be("run.invalid-transition");
    }

    [Fact]
    public void MarkSucceeded_BeforeStart_IsRejected()
    {
        var run = WorkflowRun.Create(TestWorkflows.Diamond(), TestWorkflows.Now).AssertSuccess();

        var error = run.MarkSucceeded(TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("run.invalid-transition");
        error.Message.Should().Contain("Pending").And.Contain("Succeeded");
    }

    [Fact]
    public void Cancel_PendingRun_IsAllowed()
    {
        var run = WorkflowRun.Create(TestWorkflows.Diamond(), TestWorkflows.Now).AssertSuccess();

        run.Cancel(TestWorkflows.Now).AssertSuccess();

        run.Status.Should().Be(WorkflowRunStatus.Cancelled);
        run.CompletedAt.Should().Be(TestWorkflows.Now);
        run.Cancel(TestWorkflows.Now).AssertFailure().Code.Should().Be("run.invalid-transition");
    }

    [Fact]
    public void TryComplete_WithWorkInFlight_ReturnsFalse()
    {
        var run = TestWorkflows.Diamond().CreateStartedRun();

        run.TryComplete(TestWorkflows.Now).AssertSuccess().Should().BeFalse();
        run.Status.Should().Be(WorkflowRunStatus.Running);
    }

    [Fact]
    public void TryComplete_WhenAllJobsSucceed_MarksRunSucceeded()
    {
        var run = TestWorkflows.Diamond().CreateStartedRun();
        foreach (var taskKey in new[] { "build", "lint", "unit-tests", "publish" })
        {
            run.Succeed(taskKey);
        }

        run.TryComplete(TestWorkflows.Now).AssertSuccess().Should().BeTrue();

        run.Status.Should().Be(WorkflowRunStatus.Succeeded);
        run.CompletedAt.Should().Be(TestWorkflows.Now);
    }

    [Fact]
    public void TryComplete_WhenAJobFailed_MarksRunFailed()
    {
        var definition = TestWorkflows.CreateDefinition("failure");
        definition.AddTask("build");
        var run = definition.CreateStartedRun();
        run.Fail("build");

        run.TryComplete(TestWorkflows.Now).AssertSuccess().Should().BeTrue();

        run.Status.Should().Be(WorkflowRunStatus.Failed);
    }
}
