using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Leasing;
using Dagforge.Application.Workers;
using Dagforge.Domain.Workflows;
using Dagforge.Infrastructure.Persistence;
using Dagforge.Infrastructure.Persistence.Repositories;
using Dagforge.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Dagforge.Tests.Infrastructure;

/// <summary>
/// End-to-end checks for worker callbacks. These exercise the advisory lock
/// that serializes heartbeats, log chunks and completion for one execution, a
/// guarantee that cannot be observed with an in-memory repository.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PostgresWorkerCallbackIntegrationTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    [DatabaseFact]
    public async Task Callbacks_RenewLeaseAppendLogsAndUnlockDownstream()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAndLeaseAsync(clock);

        Guid executionId;
        await using (var db = fixture.CreateContext())
        {
            var service = CreateService(db, clock);
            var lease = await LoadLeasedExecutionAsync(db);
            executionId = lease.JobExecutionId;

            clock.Advance(TimeSpan.FromSeconds(10));
            var renewal = (await service.RenewLeaseAsync(
                    "worker-1",
                    lease.JobExecutionId,
                    LeaseDuration))
                .AssertSuccess();
            renewal.LeaseExpiresAt.Should().Be(TestWorkflows.Now.AddSeconds(10).Add(LeaseDuration));

            (await service.AppendLogAsync("worker-1", lease.JobExecutionId, "building"))
                .AssertSuccess();

            var report = (await service.ReportCompletionAsync(
                    "worker-1",
                    lease.JobExecutionId,
                    succeeded: true,
                    exitCode: 0,
                    errorMessage: null,
                    finalOutput: "done"))
                .AssertSuccess();

            report.JobStatus.Should().Be(JobExecutionStatus.Succeeded);
            report.UnlockedTaskKeys.Should().Equal("b");
        }

        await using var verify = fixture.CreateContext();
        var stored = await verify.JobExecutions
            .SingleAsync(execution => execution.Id == executionId);
        stored.Status.Should().Be(JobExecutionStatus.Succeeded);
        stored.AssignedWorkerId.Should().BeNull();
        stored.Logs.Should().Contain("building").And.Contain("done");

        var downstream = await verify.JobExecutions.SingleAsync(execution => execution.Id != stored.Id);
        downstream.Status.Should().Be(JobExecutionStatus.Ready);
    }

    [DatabaseFact]
    public async Task ParallelLogChunksForOneExecution_AreSerializedByTheAdvisoryLock()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAndLeaseAsync(clock);

        Guid executionId;
        await using (var probe = fixture.CreateContext())
        {
            executionId = (await LoadLeasedExecutionAsync(probe)).JobExecutionId;
        }

        const int chunkCount = 8;
        var writes = Enumerable.Range(0, chunkCount).Select(async index =>
        {
            await using var db = fixture.CreateContext();
            var service = CreateService(db, clock);
            var result = await service.AppendLogAsync(
                "worker-1",
                executionId,
                $"chunk-{index}");

            result.IsSuccess.Should().BeTrue($"chunk {index} failed: {result.Error}");
        });

        await Task.WhenAll(writes);

        await using var verify = fixture.CreateContext();
        var stored = await verify.JobExecutions.SingleAsync(execution => execution.Id == executionId);
        stored.Logs.Should().ContainAll(
            Enumerable.Range(0, chunkCount).Select(index => $"chunk-{index}"));
        stored.Status.Should().Be(JobExecutionStatus.Leased);
    }

    [DatabaseFact]
    public async Task LongLivedLogStream_SeesHeartbeatsCommittedOnAnotherContext()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAndLeaseAsync(clock);

        Guid executionId;
        await using (var probe = fixture.CreateContext())
        {
            executionId = (await LoadLeasedExecutionAsync(probe)).JobExecutionId;
        }

        // A client-streaming call keeps one DbContext for its whole lifetime.
        await using var streamDb = fixture.CreateContext();
        var stream = CreateService(streamDb, clock);
        (await stream.AppendLogAsync("worker-1", executionId, "chunk-1")).AssertSuccess();

        // A heartbeat arrives on a different connection and commits first.
        await using (var heartbeatDb = fixture.CreateContext())
        {
            var heartbeat = CreateService(heartbeatDb, clock);
            clock.Advance(TimeSpan.FromSeconds(10));
            (await heartbeat.RenewLeaseAsync("worker-1", executionId, LeaseDuration))
                .AssertSuccess();
        }

        // The stream's next chunk must reload the committed row, not fail the
        // xmin token with the copy it tracked before the heartbeat.
        (await stream.AppendLogAsync("worker-1", executionId, "chunk-2")).AssertSuccess();

        await using var verify = fixture.CreateContext();
        var stored = await verify.JobExecutions.SingleAsync(execution => execution.Id == executionId);
        stored.Logs.Should().Contain("chunk-1").And.Contain("chunk-2");
        stored.Status.Should().Be(JobExecutionStatus.Running);
    }

    [DatabaseFact]
    public async Task CompletionOnCancelledRun_IsRejectedAndLeavesExecutionUntouched()
    {
        var clock = new ManualTimeProvider(TestWorkflows.Now);
        await SeedAndLeaseAsync(clock);

        Guid executionId;
        await using (var db = fixture.CreateContext())
        {
            executionId = (await LoadLeasedExecutionAsync(db)).JobExecutionId;
            var run = await db.WorkflowRuns.SingleAsync();
            run.Cancel(TestWorkflows.Now).AssertSuccess();
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateContext())
        {
            var service = CreateService(db, clock);
            var error = (await service.ReportCompletionAsync(
                    "worker-1",
                    executionId,
                    succeeded: true,
                    exitCode: 0,
                    errorMessage: null,
                    finalOutput: "late output"))
                .AssertFailure();

            error.Code.Should().Be("worker.run-not-running");
        }

        await using var verify = fixture.CreateContext();
        var stored = await verify.JobExecutions.SingleAsync(execution => execution.Id == executionId);
        stored.Status.Should().Be(JobExecutionStatus.Leased);
        stored.CompletedAt.Should().BeNull();
        stored.Logs.Should().BeNull("a rejected callback must roll back its writes");
    }

    private static JobLifecycleService CreateService(DagforgeDbContext db, TimeProvider clock)
    {
        var planner = new WorkflowExecutionPlanner(new DagValidationService(), clock);
        return new JobLifecycleService(new JobExecutionRepository(db), planner, clock);
    }

    private static async Task<JobLease> LoadLeasedExecutionAsync(DagforgeDbContext db)
    {
        var repository = new JobLeaseRepository(
            db,
            new ManualTimeProvider(TestWorkflows.Now));

        var lease = (await repository.TryAcquireNextReadyJobAsync("worker-1", LeaseDuration))
            .AssertSuccess();

        lease.Should().NotBeNull();
        return lease!;
    }

    private async Task SeedAndLeaseAsync(ManualTimeProvider clock)
    {
        await fixture.ResetAsync();

        var definition = TestWorkflows.CreateDefinition("worker-callbacks");
        definition.AddTask("a");
        definition.AddTask("b", "a");

        var run = definition.CreateStartedRun();
        new WorkflowExecutionPlanner(new DagValidationService(), clock)
            .EvaluateReadyJobs(run)
            .AssertSuccess();

        await using var db = fixture.CreateContext();
        db.WorkflowDefinitions.Add(definition);
        await db.SaveChangesAsync();
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync();
    }
}
