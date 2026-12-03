using System.Collections.Concurrent;
using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Leasing;
using Dagforge.Domain.Workflows;
using Dagforge.Infrastructure.Persistence;
using Dagforge.Infrastructure.Persistence.Repositories;
using Dagforge.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Tests.Infrastructure;

/// <summary>
/// End-to-end checks against a real PostgreSQL database. These cover the
/// behaviour that cannot be faked: row locking, transaction isolation and the
/// SQL translation of the reaper scan.
/// </summary>
/// <remarks>
/// Run with, for example:
/// <code>
/// DAGFORGE_TEST_DB="Host=127.0.0.1;Port=55432;Database=dagforge_test;Username=postgres" \
///   dotnet test Dagforge.sln
/// </code>
/// The database must be disposable: the fixture truncates every table.
/// </remarks>
[Collection(PostgresCollection.Name)]
public sealed class PostgresLeasingIntegrationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    [DatabaseFact]
    public async Task TryAcquireNextReadyJobAsync_ClaimsTheOnlyReadyJobOnce()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAsync(clock, definition => definition.AddTask("only"));

        await using var db = fixture.CreateContext();
        var repository = new JobLeaseRepository(db, clock);

        var lease = (await repository.TryAcquireNextReadyJobAsync("worker-1", LeaseDuration))
            .AssertSuccess();

        lease.Should().NotBeNull();
        lease!.TaskKey.Should().Be("only");
        lease.AttemptCount.Should().Be(1);
        lease.LeaseExpiresAt.Should().Be(TestWorkflows.Now.Add(LeaseDuration));

        var second = (await repository.TryAcquireNextReadyJobAsync("worker-2", LeaseDuration))
            .AssertSuccess();
        second.Should().BeNull("the only ready job is already leased");

        await using var verify = fixture.CreateContext();
        var stored = await verify.JobExecutions.SingleAsync();
        stored.Status.Should().Be(JobExecutionStatus.Leased);
        stored.AssignedWorkerId.Should().Be("worker-1");
        stored.AttemptCount.Should().Be(1);
    }

    [DatabaseFact]
    public async Task ConcurrentAcquirers_NeverReceiveTheSameExecution()
    {
        const int jobCount = 4;
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAsync(clock, definition =>
        {
            for (var index = 0; index < jobCount; index++)
            {
                definition.AddTask($"job-{index}");
            }
        });

        var acquired = new ConcurrentBag<JobLease>();
        var workers = Enumerable.Range(0, jobCount).Select(index => Task.Run(async () =>
        {
            await using var db = fixture.CreateContext();
            var repository = new JobLeaseRepository(db, clock);
            var result = await repository.TryAcquireNextReadyJobAsync(
                $"worker-{index}",
                LeaseDuration);

            result.IsSuccess.Should().BeTrue($"worker {index} failed: {result.Error}");
            if (result.Value is { } lease)
            {
                acquired.Add(lease);
            }
        }));

        await Task.WhenAll(workers);

        // A contender may legitimately observe no row when another transaction
        // wins the lock, so drain the queue sequentially to prove that every
        // execution is handed out exactly once overall.
        await using (var drainDb = fixture.CreateContext())
        {
            var drainRepository = new JobLeaseRepository(drainDb, clock);
            while (true)
            {
                var next = (await drainRepository.TryAcquireNextReadyJobAsync("drain", LeaseDuration))
                    .AssertSuccess();
                if (next is null)
                {
                    break;
                }

                acquired.Add(next);
            }
        }

        var leases = acquired.ToArray();
        leases.Select(lease => lease.JobExecutionId).Should().OnlyHaveUniqueItems();
        leases.Should().HaveCount(jobCount);

        await using var verify = fixture.CreateContext();
        var leased = await verify.JobExecutions
            .CountAsync(execution => execution.Status == JobExecutionStatus.Leased);
        leased.Should().Be(jobCount);
        (await verify.JobExecutions.Select(execution => execution.AttemptCount).ToListAsync())
            .Should().OnlyContain(attempts => attempts == 1);
    }

    [DatabaseFact]
    public async Task Reaper_RequeuesExpiredLeaseWhileAttemptsRemain()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var definition = await SeedAndLeaseAsync(clock, maxRetries: 1);
        clock.Advance(LeaseDuration + TimeSpan.FromMinutes(1));

        await using var db = fixture.CreateContext();
        var report = (await CreateReaper(db, clock).ReapAsync()).AssertSuccess();

        report.ExpiredLeases.Should().Be(1);
        report.Requeued.Should().Be(1);
        report.Failed.Should().Be(0);
        report.RunsCompleted.Should().Be(0);

        await using var verify = fixture.CreateContext();
        var execution = await verify.JobExecutions
            .SingleAsync(item => item.JobDefinitionId == definition.JobId("a"));
        execution.Status.Should().Be(JobExecutionStatus.Ready);
        execution.AttemptCount.Should().Be(1, "reaping must not consume the retry budget");
        execution.AssignedWorkerId.Should().BeNull();

        // The requeued job can be claimed again and now uses its second attempt.
        await using var leaseDb = fixture.CreateContext();
        var leaseRepository = new JobLeaseRepository(leaseDb, clock);
        var reacquired = (await leaseRepository.TryAcquireNextReadyJobAsync("worker-2", LeaseDuration))
            .AssertSuccess();
        reacquired.Should().NotBeNull();
        reacquired!.AttemptCount.Should().Be(2);
    }

    [DatabaseFact]
    public async Task Reaper_FailsExhaustedLeaseAndCascadeSkipsDownstream()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        var definition = await SeedAndLeaseAsync(clock, maxRetries: 0);
        clock.Advance(LeaseDuration + TimeSpan.FromMinutes(1));

        await using var db = fixture.CreateContext();
        var report = (await CreateReaper(db, clock).ReapAsync()).AssertSuccess();

        report.ExpiredLeases.Should().Be(1);
        report.Requeued.Should().Be(0);
        report.Failed.Should().Be(1);
        report.Skipped.Should().Be(1);
        report.RunsCompleted.Should().Be(1);

        await using var verify = fixture.CreateContext();
        var storedRun = await verify.WorkflowRuns
            .Include(item => item.Executions)
            .SingleAsync();
        storedRun.Status.Should().Be(WorkflowRunStatus.Failed);
        storedRun.Executions.Single(item => item.JobDefinitionId == definition.JobId("a"))
            .Status.Should().Be(JobExecutionStatus.Failed);
        storedRun.Executions.Single(item => item.JobDefinitionId == definition.JobId("b"))
            .Status.Should().Be(JobExecutionStatus.Skipped);
    }

    [DatabaseFact]
    public async Task Reaper_IgnoresRunsCancelledAfterTheLeaseExpired()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAndLeaseAsync(clock, maxRetries: 0);

        await using (var db = fixture.CreateContext())
        {
            var run = await db.WorkflowRuns
                .Include(item => item.Executions)
                .SingleAsync();
            run.Cancel(TestWorkflows.Now).AssertSuccess();
            await db.SaveChangesAsync();
        }

        clock.Advance(LeaseDuration + TimeSpan.FromMinutes(1));
        await using var reapDb = fixture.CreateContext();
        var report = (await CreateReaper(reapDb, clock).ReapAsync()).AssertSuccess();

        report.RunsScanned.Should().Be(0);
        report.ExpiredLeases.Should().Be(0);

        await using var verify = fixture.CreateContext();
        (await verify.JobExecutions.SingleAsync(item => item.Status == JobExecutionStatus.Leased))
            .AttemptCount.Should().Be(1);
    }

    private async Task SeedAsync(ManualTimeProvider clock, Action<WorkflowDefinition> configure)
    {
        await fixture.ResetAsync();

        var definition = TestWorkflows.CreateDefinition("integration");
        configure(definition);

        var run = definition.CreateStartedRun();
        var planner = new WorkflowExecutionPlanner(new DagValidationService(), clock);
        planner.EvaluateReadyJobs(run).AssertSuccess();

        await using var db = fixture.CreateContext();
        db.WorkflowDefinitions.Add(definition);
        await db.SaveChangesAsync();
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync();
    }

    /// <summary>Seeds <c>a -&gt; b</c> and leases <c>a</c>.</summary>
    private async Task<WorkflowDefinition> SeedAndLeaseAsync(
        ManualTimeProvider clock,
        int maxRetries)
    {
        WorkflowDefinition? definition = null;

        await SeedAsync(clock, seeded =>
        {
            seeded.AddTaskWithRetries("a", maxRetries);
            seeded.AddTaskWithRetries("b", maxRetries, "a");
            definition = seeded;
        });

        await using var db = fixture.CreateContext();
        var repository = new JobLeaseRepository(db, clock);
        var lease = (await repository.TryAcquireNextReadyJobAsync("worker-1", LeaseDuration))
            .AssertSuccess();

        lease.Should().NotBeNull("the seeded root job must be ready");
        lease!.TaskKey.Should().Be("a");

        return definition!;
    }

    private static ExpiredLeaseReaper CreateReaper(DagforgeDbContext db, ManualTimeProvider clock)
    {
        var planner = new WorkflowExecutionPlanner(new DagValidationService(), clock);
        return new ExpiredLeaseReaper(new LeaseReaperRepository(db), planner, clock);
    }
}
