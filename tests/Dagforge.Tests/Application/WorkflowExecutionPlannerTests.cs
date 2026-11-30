using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Application;

public sealed class WorkflowExecutionPlannerTests
{
    private readonly DagValidationService _dagValidation = new();
    private readonly WorkflowExecutionPlanner _sut;

    public WorkflowExecutionPlannerTests() =>
        _sut = new WorkflowExecutionPlanner(_dagValidation, TimeProvider.System);

    [Fact]
    public void EvaluateReadyJobs_DiamondGraph_UnlocksJoinOnlyAfterBothBranchesSucceed()
    {
        var run = TestWorkflows.Diamond().CreateStartedRun();

        // Pass 1: only the root is runnable.
        var first = _sut.EvaluateReadyJobs(run).AssertSuccess();
        Keys(run, first.Unlocked).Should().Equal("build");
        run.StatusOf("build").Should().Be(JobExecutionStatus.Ready);
        run.StatusOf("lint").Should().Be(JobExecutionStatus.Blocked);
        run.StatusOf("unit-tests").Should().Be(JobExecutionStatus.Blocked);
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Blocked);
        first.BlockedRemaining.Should().Be(3);

        // Pass 2: both direct children become ready, join stays blocked.
        run.Succeed("build");
        var second = _sut.EvaluateReadyJobs(run).AssertSuccess();
        Keys(run, second.Unlocked).Should().Equal("lint", "unit-tests");
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Blocked);

        // Pass 3: one branch is not enough to unlock the join.
        run.Succeed("lint");
        var third = _sut.EvaluateReadyJobs(run).AssertSuccess();
        third.Unlocked.Should().BeEmpty();
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Blocked);
        third.BlockedRemaining.Should().Be(1);

        // Pass 4: the second branch completes the join precondition.
        run.Succeed("unit-tests");
        var fourth = _sut.EvaluateReadyJobs(run).AssertSuccess();
        Keys(run, fourth.Unlocked).Should().Equal("publish");
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Ready);

        // Pass 5: everything is terminal and the run can be finalized.
        run.Succeed("publish");
        var fifth = _sut.EvaluateReadyJobs(run).AssertSuccess();
        fifth.HasChanges.Should().BeFalse();
        fifth.IsRunFinished.Should().BeTrue();
        run.TryComplete(TestWorkflows.Now).AssertSuccess().Should().BeTrue();
        run.Status.Should().Be(WorkflowRunStatus.Succeeded);
    }

    [Fact]
    public void EvaluateReadyJobs_UpstreamFailure_CascadesSkippedDownTheWholeGraph()
    {
        var run = TestWorkflows.Diamond().CreateStartedRun();
        _sut.EvaluateReadyJobs(run).AssertSuccess();

        // MaxRetries is 0 in the fixture, so the first failure is terminal.
        run.Fail("build", "compiler exploded");
        run.StatusOf("build").Should().Be(JobExecutionStatus.Failed);

        var evaluation = _sut.EvaluateReadyJobs(run).AssertSuccess();

        Keys(run, evaluation.Skipped).Should().Equal("lint", "unit-tests", "publish");
        run.StatusOf("lint").Should().Be(JobExecutionStatus.Skipped);
        run.StatusOf("unit-tests").Should().Be(JobExecutionStatus.Skipped);
        run.StatusOf("publish").Should().Be(JobExecutionStatus.Skipped);

        evaluation.Unlocked.Should().BeEmpty();
        evaluation.BlockedRemaining.Should().Be(0);
        evaluation.ReadyRemaining.Should().Be(0);
        evaluation.IsRunFinished.Should().BeTrue();

        run.ExecutionFor("publish").LastError.Should().Contain("'lint'").And.Contain("skipped");

        run.TryComplete(TestWorkflows.Now).AssertSuccess().Should().BeTrue();
        run.Status.Should().Be(WorkflowRunStatus.Failed);
    }

    [Fact]
    public void EvaluateReadyJobs_FailureWithRetriesRemaining_DoesNotSkipDownstream()
    {
        var definition = TestWorkflows.CreateDefinition("retry");
        definition.AddTaskWithRetries("build", maxRetries: 1);
        definition.AddTask("deploy", "build");
        var run = definition.CreateStartedRun();

        _sut.EvaluateReadyJobs(run).AssertSuccess();
        run.Fail("build", "flaky network");
        run.StatusOf("build").Should().Be(JobExecutionStatus.Ready);

        var evaluation = _sut.EvaluateReadyJobs(run).AssertSuccess();

        evaluation.Skipped.Should().BeEmpty();
        run.StatusOf("deploy").Should().Be(JobExecutionStatus.Blocked);

        // Second attempt succeeds and the downstream job unlocks.
        run.Succeed("build");
        var afterRetry = _sut.EvaluateReadyJobs(run).AssertSuccess();
        Keys(run, afterRetry.Unlocked).Should().Equal("deploy");
    }

    [Fact]
    public void EvaluateReadyJobs_RootJobs_AreUnlockedInTopologicalOrder()
    {
        var definition = TestWorkflows.CreateDefinition("roots");
        definition.AddTask("prepare");
        definition.AddTask("fetch");
        definition.AddTask("compile", "prepare", "fetch");
        var run = definition.CreateStartedRun();

        var evaluation = _sut.EvaluateReadyJobs(run).AssertSuccess();

        Keys(run, evaluation.Unlocked).Should().Equal("fetch", "prepare");
        run.StatusOf("compile").Should().Be(JobExecutionStatus.Blocked);
    }

    [Fact]
    public void EvaluateReadyJobs_SecondPassWithoutProgress_IsIdempotent()
    {
        var run = TestWorkflows.Diamond().CreateStartedRun();

        var first = _sut.EvaluateReadyJobs(run).AssertSuccess();
        var second = _sut.EvaluateReadyJobs(run).AssertSuccess();

        first.HasChanges.Should().BeTrue();
        second.HasChanges.Should().BeFalse();
        run.StatusOf("build").Should().Be(JobExecutionStatus.Ready);
    }

    [Fact]
    public void EvaluateReadyJobs_CyclicDefinition_FailsWithoutMutatingExecutions()
    {
        var definition = TestWorkflows.CreateDefinition("cyclic");
        var fetch = definition.AddTask("fetch");
        definition.AddTask("build", "fetch");
        fetch.AddDependency(definition.JobId("build")).AssertSuccess();
        var run = definition.CreateStartedRun();

        var error = _sut.EvaluateReadyJobs(run).AssertFailure();

        error.Code.Should().Be("dag.cycle");
        run.Executions.Should().OnlyContain(execution => execution.Status == JobExecutionStatus.Blocked);
    }

    [Fact]
    public void EvaluateReadyJobs_NullRun_ReturnsRunRequired()
    {
        var error = _sut.EvaluateReadyJobs(null).AssertFailure();

        error.Code.Should().Be("execution.plan.run-required");
    }

    [Fact]
    public void EvaluateReadyJobs_PendingRun_IsRejected()
    {
        var run = WorkflowRun.Create(TestWorkflows.Diamond(), TestWorkflows.Now).AssertSuccess();

        var error = _sut.EvaluateReadyJobs(run).AssertFailure();

        error.Code.Should().Be("execution.plan.run-not-running");
        run.Executions.Should().OnlyContain(execution => execution.Status == JobExecutionStatus.Blocked);
    }

    private static IEnumerable<string> Keys(WorkflowRun run, IEnumerable<JobExecution> executions) =>
        executions.Select(execution =>
            run.Definition.FindJob(execution.JobDefinitionId)!.TaskKey);
}
