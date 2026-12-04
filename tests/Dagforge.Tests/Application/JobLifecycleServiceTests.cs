using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Workers;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Application;

/// <summary>
/// Worker callback rules: heartbeat, log ingestion and completion-driven DAG
/// advancement, exercised with an in-memory repository.
/// </summary>
public sealed class JobLifecycleServiceTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task RenewLeaseAsync_ExtendsTheLease()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");
        clock.Advance(TimeSpan.FromSeconds(20));

        var renewal = (await service.RenewLeaseAsync("worker-1", execution.Id, Lease))
            .AssertSuccess();

        renewal.JobExecutionId.Should().Be(execution.Id);
        renewal.LeaseExpiresAt.Should().Be(TestWorkflows.Now.AddSeconds(20).Add(Lease));
        execution.LeaseExpiresAt.Should().Be(renewal.LeaseExpiresAt);
    }

    [Fact]
    public async Task RenewLeaseAsync_FirstHeartbeatStartsTheLeasedExecution()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");
        clock.Advance(TimeSpan.FromSeconds(20));

        (await service.RenewLeaseAsync("worker-1", execution.Id, Lease)).AssertSuccess();

        execution.Status.Should().Be(JobExecutionStatus.Running);
        execution.StartedAt.Should().Be(TestWorkflows.Now.AddSeconds(20));
    }

    [Fact]
    public async Task AppendLogAsync_AppendsChunkForTheOwningWorker()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");

        var append = (await service.AppendLogAsync("worker-1", execution.Id, "compiling"))
            .AssertSuccess();

        append.WorkflowRunId.Should().Be(run.Id);
        execution.Logs.Should().Be("compiling");
    }

    [Fact]
    public async Task AppendLogAsync_RejectsForeignWorker()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);

        var error = (await service.AppendLogAsync("worker-2", run.ExecutionFor("a").Id, "stolen"))
            .AssertFailure();

        error.Code.Should().Be("execution.lease.not-owner");
    }

    [Fact]
    public async Task ReportCompletionAsync_OnSuccess_UnlocksDownstreamJobs()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");

        var report = (await service.ReportCompletionAsync(
                "worker-1",
                execution.Id,
                succeeded: true,
                exitCode: 0,
                errorMessage: null,
                finalOutput: "done"))
            .AssertSuccess();

        report.JobStatus.Should().Be(JobExecutionStatus.Succeeded);
        report.RunStatus.Should().Be(WorkflowRunStatus.Running);
        report.UnlockedTaskKeys.Should().Equal("b");
        report.SkippedTaskKeys.Should().BeEmpty();
        report.Retried.Should().BeFalse();

        execution.CompletedAt.Should().Be(TestWorkflows.Now);
        execution.Logs.Should().Contain("done");
        run.ExecutionFor("b").Status.Should().Be(JobExecutionStatus.Ready);
    }

    [Fact]
    public async Task ReportCompletionAsync_FailureWithBudgetLeft_RequeuesForRetry()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 1);
        var execution = run.ExecutionFor("a");

        var report = (await service.ReportCompletionAsync(
                "worker-1",
                execution.Id,
                succeeded: false,
                exitCode: 17,
                errorMessage: "compiler crashed",
                finalOutput: null))
            .AssertSuccess();

        report.JobStatus.Should().Be(JobExecutionStatus.Ready);
        report.Retried.Should().BeTrue();
        report.RunStatus.Should().Be(WorkflowRunStatus.Running);
        report.UnlockedTaskKeys.Should().BeEmpty();
        report.SkippedTaskKeys.Should().BeEmpty();

        execution.AttemptCount.Should().Be(1);
        execution.LastError.Should().Be("compiler crashed");
        run.ExecutionFor("b").Status.Should().Be(JobExecutionStatus.Blocked);
    }

    [Fact]
    public async Task ReportCompletionAsync_TerminalFailure_SkipsDownstreamAndFailsRun()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");

        var report = (await service.ReportCompletionAsync(
                "worker-1",
                execution.Id,
                succeeded: false,
                exitCode: 2,
                errorMessage: null,
                finalOutput: null))
            .AssertSuccess();

        report.JobStatus.Should().Be(JobExecutionStatus.Failed);
        report.RunStatus.Should().Be(WorkflowRunStatus.Failed);
        report.SkippedTaskKeys.Should().Equal("b");
        report.UnlockedTaskKeys.Should().BeEmpty();

        execution.LastError.Should().Contain("exit code 2");
        run.ExecutionFor("b").Status.Should().Be(JobExecutionStatus.Skipped);
    }

    [Fact]
    public async Task ReportCompletionAsync_LastJob_CompletesTheRun()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateSingleJobLeasedRun(clock);

        var report = (await service.ReportCompletionAsync(
                "worker-1",
                run.ExecutionFor("only").Id,
                succeeded: true,
                exitCode: 0,
                errorMessage: null,
                finalOutput: null))
            .AssertSuccess();

        report.RunStatus.Should().Be(WorkflowRunStatus.Succeeded);
        run.Status.Should().Be(WorkflowRunStatus.Succeeded);
        run.ExecutionFor("only").Status.Should().Be(JobExecutionStatus.Succeeded);
    }

    [Fact]
    public async Task ReportCompletionAsync_UnknownExecution_ReturnsNotFound()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (_, service) = CreateLeasedRun(clock, maxRetries: 0);

        var error = (await service.ReportCompletionAsync(
                "worker-1",
                Guid.CreateVersion7(),
                succeeded: true,
                exitCode: 0,
                errorMessage: null,
                finalOutput: null))
            .AssertFailure();

        error.Code.Should().Be("worker.job-not-found");
    }

    [Fact]
    public async Task ReportCompletionAsync_OnCancelledRun_IsRejectedBeforeMutating()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, service) = CreateLeasedRun(clock, maxRetries: 0);
        var execution = run.ExecutionFor("a");

        run.Cancel(TestWorkflows.Now).AssertSuccess();
        var statusAfterCancel = execution.Status;

        var error = (await service.ReportCompletionAsync(
                "worker-1",
                execution.Id,
                succeeded: true,
                exitCode: 0,
                errorMessage: null,
                finalOutput: "late output"))
            .AssertFailure();

        error.Code.Should().Be("worker.run-not-running");
        execution.Status.Should().Be(statusAfterCancel);
        execution.CompletedAt.Should().BeNull();
    }

    private static (WorkflowRun Run, JobLifecycleService Service) CreateLeasedRun(
        ManualTimeProvider clock,
        int maxRetries)
    {
        var definition = TestWorkflows.CreateDefinition("lifecycle");
        definition.AddTaskWithRetries("a", maxRetries);
        definition.AddTaskWithRetries("b", maxRetries, "a");

        return Seed(definition, clock, "a");
    }

    private static (WorkflowRun Run, JobLifecycleService Service) CreateSingleJobLeasedRun(
        ManualTimeProvider clock)
    {
        var definition = TestWorkflows.CreateDefinition("single");
        definition.AddTask("only");

        return Seed(definition, clock, "only");
    }

    private static (WorkflowRun Run, JobLifecycleService Service) Seed(
        WorkflowDefinition definition,
        ManualTimeProvider clock,
        string taskKey)
    {
        var run = definition.CreateStartedRun();
        var planner = new WorkflowExecutionPlanner(new DagValidationService(), clock);
        planner.EvaluateReadyJobs(run).AssertSuccess();

        var execution = run.ExecutionFor(taskKey);
        execution.Lease("worker-1", TestWorkflows.Now, Lease).AssertSuccess();

        var repository = new FakeJobExecutionRepository(run);
        return (run, new JobLifecycleService(repository, planner, clock));
    }

    private sealed class FakeJobExecutionRepository(WorkflowRun run) : IJobExecutionRepository
    {
        public int SaveCount { get; private set; }

        public Task<WorkflowRun?> LoadRunByExecutionAsync(
            Guid jobExecutionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<WorkflowRun?>(
                run.Executions.Any(execution => execution.Id == jobExecutionId) ? run : null);

        public Task SaveRunAsync(WorkflowRun persisted, CancellationToken cancellationToken = default)
        {
            persisted.Should().BeSameAs(run);
            SaveCount++;
            return Task.CompletedTask;
        }

        public Task<Result<T>> ExecuteWithExecutionLockAsync<T>(
            Guid jobExecutionId,
            Func<CancellationToken, Task<Result<T>>> operation,
            CancellationToken cancellationToken = default) =>
            operation(cancellationToken);
    }
}
