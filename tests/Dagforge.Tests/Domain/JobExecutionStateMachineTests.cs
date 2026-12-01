using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Domain;

public sealed class JobExecutionStateMachineTests
{
    [Fact]
    public void BlockedExecution_CannotJumpDirectlyToRunning()
    {
        var (_, execution) = SingleJobRun();

        var error = execution.Start(TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("execution.invalid-transition");
        error.Message.Should().Contain("Blocked").And.Contain("Running").And.Contain("Ready");
        execution.Status.Should().Be(JobExecutionStatus.Blocked);
        execution.AttemptCount.Should().Be(0);
    }

    [Fact]
    public void BlockedExecution_CannotBeLeased()
    {
        var (_, execution) = SingleJobRun();

        var error = execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertFailure();

        error.Code.Should().Be("execution.invalid-transition");
        execution.AssignedWorkerId.Should().BeNull();
        execution.LeaseExpiresAt.Should().BeNull();
    }

    [Fact]
    public void ReadyExecution_MustBeLeasedBeforeItCanStart()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();

        var error = execution.Start(TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("execution.invalid-transition");
        execution.Status.Should().Be(JobExecutionStatus.Ready);
    }

    [Fact]
    public void Lease_FromReady_TracksWorkerAttemptAndExpiry()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();

        execution.Lease("worker-42", TestWorkflows.Now, TimeSpan.FromMinutes(2)).AssertSuccess();

        execution.Status.Should().Be(JobExecutionStatus.Leased);
        execution.AssignedWorkerId.Should().Be("worker-42");
        execution.AttemptCount.Should().Be(1);
        execution.LeaseExpiresAt.Should().Be(TestWorkflows.Now.AddMinutes(2));
        execution.HasActiveLease(TestWorkflows.Now.AddMinutes(1)).Should().BeTrue();
    }

    [Fact]
    public void Start_AfterLeaseExpiry_IsRejected()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();

        var error = execution.Start(TestWorkflows.Now.AddMinutes(2)).AssertFailure();

        error.Code.Should().Be("execution.lease.expired");
        execution.Status.Should().Be(JobExecutionStatus.Leased);
    }

    [Fact]
    public void Complete_FromLeased_IsRejectedBecauseTheJobNeverStarted()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();

        var error = execution.Complete(TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("execution.invalid-transition");
        execution.Status.Should().Be(JobExecutionStatus.Leased);
    }

    [Fact]
    public void TerminalExecution_RejectsEveryFurtherTransition()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();
        execution.Start(TestWorkflows.Now).AssertSuccess();
        execution.Complete(TestWorkflows.Now).AssertSuccess();

        execution.IsTerminal.Should().BeTrue();
        execution.MarkReady().AssertFailure().Code.Should().Be("execution.invalid-transition");
        execution.Lease("worker-2", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertFailure();
        execution.Skip("no longer needed", TestWorkflows.Now).AssertFailure();
        execution.Fail("late failure", TestWorkflows.Now).AssertFailure();
        execution.Status.Should().Be(JobExecutionStatus.Succeeded);
    }

    [Fact]
    public void Fail_WithRetryBudget_ReturnsToReadyThenFailsOnFinalAttempt()
    {
        var (_, execution) = SingleJobRun(maxRetries: 2);

        FailAttempt(execution);
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AttemptCount.Should().Be(1);
        execution.LastError.Should().Be("transient failure");

        FailAttempt(execution);
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AttemptCount.Should().Be(2);

        FailAttempt(execution);
        execution.Status.Should().Be(JobExecutionStatus.Failed);
        execution.AttemptCount.Should().Be(3);
        execution.CompletedAt.Should().Be(TestWorkflows.Now);
        execution.AssignedWorkerId.Should().BeNull();
    }

    [Fact]
    public void Fail_WithoutRetryBudget_IsImmediatelyTerminal()
    {
        var (_, execution) = SingleJobRun(maxRetries: 0);

        FailAttempt(execution);

        execution.Status.Should().Be(JobExecutionStatus.Failed);
        execution.CompletedAt.Should().Be(TestWorkflows.Now);
        execution.Logs.Should().Contain("failed permanently");
    }

    [Fact]
    public void Fail_FromBlocked_IsRejected()
    {
        var (_, execution) = SingleJobRun();

        var error = execution.Fail("cannot fail what never ran", TestWorkflows.Now).AssertFailure();

        error.Code.Should().Be("execution.invalid-transition");
        execution.Status.Should().Be(JobExecutionStatus.Blocked);
    }

    [Fact]
    public void RequeueIfLeaseExpired_BeforeExpiry_LeavesExecutionUntouched()
    {
        var (_, execution) = SingleJobRun(maxRetries: 1);
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();

        var requeued = execution.RequeueIfLeaseExpired(TestWorkflows.Now.AddMinutes(1)).AssertSuccess();

        requeued.Should().BeFalse();
        execution.Status.Should().Be(JobExecutionStatus.Leased);
        execution.AssignedWorkerId.Should().Be("worker-1");
    }

    [Fact]
    public void RequeueIfLeaseExpired_AfterExpiry_RequeuesWhenRetriesRemain()
    {
        var (_, execution) = SingleJobRun(maxRetries: 1);
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();

        var requeued = execution.RequeueIfLeaseExpired(TestWorkflows.Now.AddMinutes(2)).AssertSuccess();

        requeued.Should().BeTrue();
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AssignedWorkerId.Should().BeNull();
        execution.LeaseExpiresAt.Should().BeNull();
        execution.LastError.Should().Contain("Lease expired");

        // A fresh lease can run the job to completion.
        execution.Lease("worker-2", TestWorkflows.Now.AddMinutes(2), TestWorkflows.DefaultLease).AssertSuccess();
        execution.Start(TestWorkflows.Now.AddMinutes(2)).AssertSuccess();
        execution.Complete(TestWorkflows.Now.AddMinutes(2)).AssertSuccess();
        execution.Status.Should().Be(JobExecutionStatus.Succeeded);
    }

    [Fact]
    public void RequeueIfLeaseExpired_AfterExpiry_FailsWhenAttemptsAreExhausted()
    {
        var (_, execution) = SingleJobRun(maxRetries: 0);
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();

        var requeued = execution.RequeueIfLeaseExpired(TestWorkflows.Now.AddMinutes(2)).AssertSuccess();

        requeued.Should().BeTrue();
        execution.Status.Should().Be(JobExecutionStatus.Failed);
        execution.CompletedAt.Should().Be(TestWorkflows.Now.AddMinutes(2));
    }

    [Fact]
    public void RequeueIfLeaseExpired_ReclaimsRunningJobWhoseWorkerDied()
    {
        var (_, execution) = SingleJobRun(maxRetries: 1);
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();
        execution.Start(TestWorkflows.Now).AssertSuccess();

        var requeued = execution.RequeueIfLeaseExpired(TestWorkflows.Now.AddMinutes(2)).AssertSuccess();

        requeued.Should().BeTrue();
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AssignedWorkerId.Should().BeNull();
        execution.LeaseExpiresAt.Should().BeNull();
        execution.AttemptCount.Should().Be(1, "reaping must not consume another attempt");
    }

    [Fact]
    public void Skip_IsAllowedFromBlockedAndReadyButNotFromRunning()
    {
        var (_, blocked) = SingleJobRun();
        blocked.Skip("upstream failed", TestWorkflows.Now).AssertSuccess();
        blocked.Status.Should().Be(JobExecutionStatus.Skipped);
        blocked.IsTerminal.Should().BeTrue();

        var (_, ready) = SingleJobRun();
        ready.MarkReady().AssertSuccess();
        ready.Skip("run cancelled", TestWorkflows.Now).AssertSuccess();

        var (_, running) = SingleJobRun();
        running.MarkReady().AssertSuccess();
        running.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();
        running.Start(TestWorkflows.Now).AssertSuccess();
        running.Skip("too late", TestWorkflows.Now).AssertFailure()
            .Code.Should().Be("execution.invalid-transition");
    }

    [Fact]
    public void RenewLease_ExtendsExpiryForTheOwningWorker()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();

        execution.RenewLease("worker-1", TestWorkflows.Now.AddSeconds(30), TimeSpan.FromMinutes(2))
            .AssertSuccess();

        execution.Status.Should().Be(JobExecutionStatus.Leased);
        execution.AssignedWorkerId.Should().Be("worker-1");
        execution.LeaseExpiresAt.Should().Be(TestWorkflows.Now.AddSeconds(30).AddMinutes(2));
        execution.AttemptCount.Should().Be(1, "heartbeats do not consume attempts");
    }

    [Fact]
    public void RenewLease_ShorterDuration_NeverShortensTheCurrentLease()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(5)).AssertSuccess();
        var originalExpiry = execution.LeaseExpiresAt;

        execution.RenewLease("worker-1", TestWorkflows.Now.AddMinutes(1), TimeSpan.FromSeconds(30))
            .AssertSuccess();

        execution.LeaseExpiresAt.Should().Be(originalExpiry);
    }

    [Fact]
    public void RenewLease_ByAnotherWorker_IsRejected()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();

        var error = execution.RenewLease("worker-2", TestWorkflows.Now, TestWorkflows.DefaultLease)
            .AssertFailure();

        error.Code.Should().Be("execution.lease.not-owner");
        execution.AssignedWorkerId.Should().Be("worker-1");
    }

    [Fact]
    public void RenewLease_AfterExpiry_IsRejected()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TimeSpan.FromMinutes(1)).AssertSuccess();

        var error = execution.RenewLease(
                "worker-1",
                TestWorkflows.Now.AddMinutes(2),
                TestWorkflows.DefaultLease)
            .AssertFailure();

        error.Code.Should().Be("execution.lease.expired");
    }

    [Fact]
    public void Complete_ByAnotherWorker_IsRejected()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();
        execution.Start("worker-1", TestWorkflows.Now).AssertSuccess();

        execution.Complete("worker-2", TestWorkflows.Now).AssertFailure()
            .Code.Should().Be("execution.lease.not-owner");
        execution.Status.Should().Be(JobExecutionStatus.Running);
    }

    [Fact]
    public void AppendLogForWorker_RejectsForeignWorker()
    {
        var (_, execution) = SingleJobRun();
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();

        execution.AppendLogForWorker("worker-1", "owned").AssertSuccess();
        execution.AppendLogForWorker("worker-2", "stolen").AssertFailure()
            .Code.Should().Be("execution.lease.not-owner");
        execution.Logs.Should().Be("owned");
    }

    [Fact]
    public void AppendLog_AccumulatesWorkerOutput()
    {
        var (_, execution) = SingleJobRun();

        execution.AppendLog("line one").AssertSuccess();
        execution.AppendLog("line two").AssertSuccess();

        execution.Logs.Should().Be($"line one{Environment.NewLine}line two");
        execution.AppendLog(string.Empty).AssertFailure().Code.Should().Be("execution.log.empty");
    }

    private static (WorkflowRun Run, JobExecution Execution) SingleJobRun(int maxRetries = 0)
    {
        var definition = TestWorkflows.CreateDefinition("state-machine");
        definition.AddTaskWithRetries("build", maxRetries);
        var run = definition.CreateStartedRun();
        return (run, run.ExecutionFor("build"));
    }

    private static void FailAttempt(JobExecution execution)
    {
        if (execution.Status == JobExecutionStatus.Blocked)
        {
            execution.MarkReady().AssertSuccess();
        }

        execution.Lease("worker-1", TestWorkflows.Now, TestWorkflows.DefaultLease).AssertSuccess();
        execution.Start(TestWorkflows.Now).AssertSuccess();
        execution.Fail("transient failure", TestWorkflows.Now).AssertSuccess();
    }
}
