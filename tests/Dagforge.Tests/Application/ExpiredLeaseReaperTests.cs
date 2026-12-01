using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Leasing;
using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Application;

/// <summary>
/// Behaviour of the lease reaper without a database. The repository port is
/// faked so each rule (retry, terminal failure, cascade skip, run completion)
/// is asserted in isolation.
/// </summary>
public sealed class ExpiredLeaseReaperTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task ReapAsync_WithoutCandidates_ReturnsEmptyReport()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var repository = new FakeLeaseReaperRepository([]);
        var reaper = CreateReaper(repository, clock);

        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.Should().Be(LeaseReapReport.Empty);
        report.HasActivity.Should().BeFalse();
        repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task ReapAsync_ExpiredLeaseWithRetriesRemaining_RequeuesJob()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, _) = CreateLeasedRun(maxRetries: 1, taskKey: "a");
        var repository = new FakeLeaseReaperRepository([run]);
        var reaper = CreateReaper(repository, clock);

        clock.Advance(TimeSpan.FromMinutes(2));
        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.ExpiredLeases.Should().Be(1);
        report.Requeued.Should().Be(1);
        report.Failed.Should().Be(0);
        report.Skipped.Should().Be(0);
        report.RunsCompleted.Should().Be(0);

        var execution = run.ExecutionFor("a");
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AttemptCount.Should().Be(1, "the attempt was consumed when the lease was granted");
        execution.AssignedWorkerId.Should().BeNull();
        repository.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task ReapAsync_ExpiredLeaseOnFinalAttempt_FailsJobAndSkipsDependents()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, _) = CreateLeasedRun(maxRetries: 0, taskKey: "a");
        var repository = new FakeLeaseReaperRepository([run]);
        var reaper = CreateReaper(repository, clock);

        clock.Advance(TimeSpan.FromMinutes(2));
        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.ExpiredLeases.Should().Be(1);
        report.Requeued.Should().Be(0);
        report.Failed.Should().Be(1);
        report.Skipped.Should().Be(1);
        report.RunsCompleted.Should().Be(1);

        run.ExecutionFor("a").Status.Should().Be(JobExecutionStatus.Failed);
        run.ExecutionFor("b").Status.Should().Be(JobExecutionStatus.Skipped);
        run.ExecutionFor("b").LastError.Should().Contain("'a' failed");
        run.Status.Should().Be(WorkflowRunStatus.Failed);
        repository.SaveCount.Should().Be(1);
    }

    [Fact]
    public async Task ReapAsync_ExpiredLeaseOnRunningJob_RequeuesIt()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, definition) = CreateLeasedRun(maxRetries: 1, taskKey: "a");
        run.ExecutionFor("a").Start(TestWorkflows.Now).AssertSuccess();
        var repository = new FakeLeaseReaperRepository([run]);
        var reaper = CreateReaper(repository, clock);

        clock.Advance(TimeSpan.FromMinutes(2));
        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.Requeued.Should().Be(1);
        run.ExecutionFor("a").Status.Should().Be(JobExecutionStatus.Ready);
        run.ExecutionFor("a").StartedAt.Should().Be(TestWorkflows.Now);
        repository.SaveCount.Should().Be(1);
        definition.Jobs.Should().HaveCount(2);
    }

    [Fact]
    public async Task ReapAsync_ActiveLease_IsLeftUntouched()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, _) = CreateLeasedRun(maxRetries: 1, taskKey: "a");
        var repository = new FakeLeaseReaperRepository([run]);
        var reaper = CreateReaper(repository, clock);

        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.ExpiredLeases.Should().Be(0);
        run.ExecutionFor("a").Status.Should().Be(JobExecutionStatus.Leased);
        repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task ReapAsync_IgnoresRunsThatAreNoLongerRunning()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var (run, _) = CreateLeasedRun(maxRetries: 1, taskKey: "a");
        run.Cancel(TestWorkflows.Now).AssertSuccess();
        var repository = new FakeLeaseReaperRepository([run]);
        var reaper = CreateReaper(repository, clock);

        clock.Advance(TimeSpan.FromMinutes(2));
        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.RunsScanned.Should().Be(0);
        report.HasActivity.Should().BeFalse();
        run.ExecutionFor("a").Status.Should().Be(
            JobExecutionStatus.Leased,
            "cancelled runs must not be requeued behind a terminal run");
        repository.SaveCount.Should().Be(0);
    }

    [Fact]
    public async Task ReapAsync_SkipsRunsDeletedBetweenQueryAndLoad()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var repository = new FakeLeaseReaperRepository([]);
        repository.SetPendingRunIds([Guid.CreateVersion7()]);
        var reaper = CreateReaper(repository, clock);

        var report = (await reaper.ReapAsync()).AssertSuccess();

        report.RunsScanned.Should().Be(0);
        repository.SaveCount.Should().Be(0);
    }

    private static ExpiredLeaseReaper CreateReaper(
        FakeLeaseReaperRepository repository,
        ManualTimeProvider clock)
    {
        var validation = new DagValidationService();
        var planner = new WorkflowExecutionPlanner(validation, clock);
        return new ExpiredLeaseReaper(repository, planner, clock);
    }

    /// <summary>
    /// Builds <c>a -&gt; b</c>, starts it, and leases <paramref name="taskKey"/>.
    /// </summary>
    private static (WorkflowRun Run, WorkflowDefinition Definition) CreateLeasedRun(
        int maxRetries,
        string taskKey)
    {
        var definition = TestWorkflows.CreateDefinition("reaper");
        definition.AddTaskWithRetries("a", maxRetries);
        definition.AddTaskWithRetries("b", maxRetries, "a");

        var run = definition.CreateStartedRun();
        var execution = run.ExecutionFor(taskKey);
        execution.MarkReady().AssertSuccess();
        execution.Lease("worker-1", TestWorkflows.Now, Lease).AssertSuccess();

        return (run, definition);
    }

    private sealed class FakeLeaseReaperRepository(IEnumerable<WorkflowRun> runs) : ILeaseReaperRepository
    {
        private readonly Dictionary<Guid, WorkflowRun> _runs = runs.ToDictionary(run => run.Id);
        private IReadOnlyList<Guid>? _pendingRunIds;

        public int SaveCount { get; private set; }

        public void SetPendingRunIds(IReadOnlyList<Guid> runIds) => _pendingRunIds = runIds;

        public Task<IReadOnlyList<Guid>> FindRunsWithExpiredLeasesAsync(
            DateTimeOffset now,
            int maxRuns,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<Guid> ids = _pendingRunIds
                ?? _runs.Values
                    .Where(run => run.Executions.Any(execution =>
                        execution.LeaseExpiresAt is { } expiry && expiry < now))
                    .Select(run => run.Id)
                    .Take(maxRuns)
                    .ToArray();

            return Task.FromResult(ids);
        }

        public Task<WorkflowRun?> LoadRunAsync(
            Guid workflowRunId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_runs.GetValueOrDefault(workflowRunId));

        public Task SaveRunAsync(WorkflowRun run, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            _runs[run.Id] = run;
            return Task.CompletedTask;
        }
    }
}
