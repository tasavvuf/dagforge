using Dagforge.Contracts;
using Dagforge.Worker.Logging;
using Dagforge.Worker.Simulation;
using Grpc.Core;

namespace Dagforge.Worker.Execution;

/// <summary>
/// Executes a single leased assignment: simulates the command, streams logs,
/// renews the lease every <see cref="WorkerOptions.HeartbeatSeconds"/>, and
/// reports the terminal result.
/// </summary>
/// <remarks>
/// The worker never executes shell commands or performs HTTP calls. A payload
/// is interpreted as a simulation script (see <see cref="JobSimulationPlan"/>)
/// so the orchestration protocol can be exercised safely.
/// </remarks>
public sealed class JobExecutionRunner(
    OrchestratorService.OrchestratorServiceClient client,
    TimeProvider timeProvider,
    ILogger<JobExecutionRunner> logger)
{
    private const int SimulationSteps = 4;
    private const int SimulatedTimeoutExitCode = 124;

    private static readonly TimeSpan CallDeadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeartbeatDeadline = TimeSpan.FromSeconds(10);

    /// <summary>Runs an assignment until it completes, fails, or loses its lease.</summary>
    /// <param name="assignment">Work returned by <c>RequestWork</c>.</param>
    /// <param name="options">Worker options (worker id, heartbeat interval).</param>
    /// <param name="stoppingToken">Host shutdown token.</param>
    public async Task RunAsync(
        WorkAssignment assignment,
        WorkerOptions options,
        CancellationToken stoppingToken)
    {
        if (!Guid.TryParse(assignment.JobExecutionId, out var jobExecutionId))
        {
            logger.LogError(
                "Ignoring assignment with invalid execution id '{JobExecutionId}'.",
                assignment.JobExecutionId);
            return;
        }

        var plan = JobSimulationPlan.Parse(
            assignment.CommandPayload,
            TimeSpan.FromSeconds(assignment.TimeoutSeconds),
            TimeSpan.FromSeconds(options.DefaultTaskDurationSeconds));

        logger.LogInformation(
            "Starting {TaskKey} (execution {JobExecutionId}, attempt {Attempt}, lease {LeaseSeconds}s): {Description}.",
            assignment.TaskKey,
            jobExecutionId,
            assignment.AttemptCount,
            options.LeaseSeconds,
            plan.Describe());

        using var leaseLost = new CancellationTokenSource();
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken,
            leaseLost.Token);
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        await using var logs = LogStreamSession.Start(
            client,
            options.WorkerId,
            assignment,
            timeProvider,
            logger);

        var heartbeat = HeartbeatLoopAsync(assignment, options, leaseLost, heartbeatCts.Token);

        JobOutcome outcome;
        try
        {
            outcome = await SimulateAsync(assignment, plan, logs, workCts.Token);
        }
        catch (OperationCanceledException) when (leaseLost.IsCancellationRequested)
        {
            logger.LogWarning(
                "Lease for {TaskKey} (execution {JobExecutionId}) was lost; abandoning the attempt.",
                assignment.TaskKey,
                jobExecutionId);
            await StopHeartbeatAsync(heartbeatCts, heartbeat);
            return;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation(
                "Worker is shutting down; abandoning {TaskKey} (execution {JobExecutionId}). The lease will expire and the job will be requeued.",
                assignment.TaskKey,
                jobExecutionId);
            await StopHeartbeatAsync(heartbeatCts, heartbeat);
            return;
        }

        await StopHeartbeatAsync(heartbeatCts, heartbeat);

        var ack = await logs.CompleteAsync(CancellationToken.None);
        if (ack is not null)
        {
            logger.LogDebug(
                "Streamed {ChunkCount} log chunks ({ByteCount} bytes) for execution {JobExecutionId}.",
                ack.ChunksReceived,
                ack.BytesReceived,
                jobExecutionId);
        }

        await ReportAsync(assignment, options.WorkerId, outcome, stoppingToken);
    }

    private async Task<JobOutcome> SimulateAsync(
        WorkAssignment assignment,
        JobSimulationPlan plan,
        LogStreamSession logs,
        CancellationToken workToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(workToken);
        timeoutCts.CancelAfter(plan.Timeout);

        await logs.WriteAsync(
            $"[dagforge] attempt {assignment.AttemptCount}: {plan.Describe()} (simulated)",
            isStderr: false,
            workToken);

        var steps = plan.Kind == SimulatedTaskKind.Noop || plan.Duration <= TimeSpan.Zero
            ? 0
            : SimulationSteps;
        var stepDelay = steps == 0 ? TimeSpan.Zero : plan.Duration / steps;

        try
        {
            for (var step = 1; step <= steps; step++)
            {
                if (stepDelay > TimeSpan.Zero)
                {
                    await Task.Delay(stepDelay, timeoutCts.Token);
                }

                await logs.WriteAsync(
                    $"[{assignment.TaskKey}] step {step}/{steps} ({step * 100 / steps}%)",
                    isStderr: false,
                    workToken);
            }
        }
        catch (OperationCanceledException)
            when (timeoutCts.IsCancellationRequested && !workToken.IsCancellationRequested)
        {
            await logs.WriteAsync(
                $"[{assignment.TaskKey}] timed out after {plan.Timeout.TotalSeconds:0.#}s",
                isStderr: true,
                workToken);

            return new JobOutcome(
                Succeeded: false,
                ExitCode: SimulatedTimeoutExitCode,
                ErrorMessage: $"Simulated task exceeded its {plan.Timeout.TotalSeconds:0.#}s timeout.");
        }

        if (plan.ShouldFail(Random.Shared.NextDouble()))
        {
            await logs.WriteAsync(
                $"[{assignment.TaskKey}] simulated failure (configured rate {plan.FailureRate:P0})",
                isStderr: true,
                workToken);

            return new JobOutcome(
                Succeeded: false,
                ExitCode: 1,
                ErrorMessage: $"Simulated {plan.Kind.ToString().ToLowerInvariant()} task failed on attempt {assignment.AttemptCount}.");
        }

        await logs.WriteAsync(
            $"[{assignment.TaskKey}] finished successfully",
            isStderr: false,
            workToken);

        return new JobOutcome(Succeeded: true, ExitCode: 0, ErrorMessage: null);
    }

    private async Task HeartbeatLoopAsync(
        WorkAssignment assignment,
        WorkerOptions options,
        CancellationTokenSource leaseLost,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.HeartbeatSeconds));

        try
        {
            // Acknowledge the work immediately: the first heartbeat also moves
            // the execution from Leased to Running, so the control plane sees
            // "executing" before the periodic timer's first tick.
            do
            {
                try
                {
                    var response = await client.SendHeartbeatAsync(
                        new HeartbeatRequest
                        {
                            WorkerId = options.WorkerId,
                            JobExecutionId = assignment.JobExecutionId,
                            LeaseSeconds = options.LeaseSeconds,
                        },
                        deadline: DateTime.UtcNow.Add(HeartbeatDeadline),
                        cancellationToken: cancellationToken);

                    if (!response.Accepted)
                    {
                        logger.LogWarning(
                            "Lease renewal for {TaskKey} (execution {JobExecutionId}) was rejected: {Reason}. Aborting the attempt.",
                            assignment.TaskKey,
                            assignment.JobExecutionId,
                            response.Message);
                        await leaseLost.CancelAsync();
                        return;
                    }

                    logger.LogDebug(
                        "Renewed lease for {TaskKey} until {LeaseExpiresAt:O}.",
                        assignment.TaskKey,
                        response.LeaseExpiresAt.ToDateTimeOffset());
                }
                catch (RpcException) when (cancellationToken.IsCancellationRequested)
                {
                    // Intentional stop: the job finished and the loop is being
                    // cancelled while a heartbeat call is in flight.
                    return;
                }
                catch (RpcException exception) when (IsTransient(exception.StatusCode))
                {
                    logger.LogWarning(
                        "Heartbeat for {TaskKey} (execution {JobExecutionId}) failed with {StatusCode}; retrying on the next tick.",
                        assignment.TaskKey,
                        assignment.JobExecutionId,
                        exception.StatusCode);
                }
                catch (RpcException exception)
                {
                    logger.LogWarning(
                        "Heartbeat for {TaskKey} (execution {JobExecutionId}) was rejected with {StatusCode}; abandoning the attempt.",
                        assignment.TaskKey,
                        assignment.JobExecutionId,
                        exception.StatusCode);
                    await leaseLost.CancelAsync();
                    return;
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path: the job finished or the host is stopping.
        }
    }

    private async Task ReportAsync(
        WorkAssignment assignment,
        string workerId,
        JobOutcome outcome,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.ReportCompletionAsync(
                new JobResultRequest
                {
                    WorkerId = workerId,
                    JobExecutionId = assignment.JobExecutionId,
                    Succeeded = outcome.Succeeded,
                    ExitCode = outcome.ExitCode,
                    ErrorMessage = outcome.ErrorMessage ?? string.Empty,
                },
                deadline: DateTime.UtcNow.Add(CallDeadline),
                cancellationToken: cancellationToken);

            logger.LogInformation(
                "Execution {JobExecutionId} ({TaskKey}) reported {Status}; run {WorkflowRunId} is {RunStatus}. Unlocked: [{Unlocked}]. Skipped: [{Skipped}].",
                assignment.JobExecutionId,
                assignment.TaskKey,
                response.Status,
                assignment.WorkflowRunId,
                response.WorkflowRunStatus,
                string.Join(", ", response.UnlockedTaskKeys),
                string.Join(", ", response.SkippedTaskKeys));
        }
        catch (RpcException exception)
        {
            logger.LogError(
                exception,
                "Could not report the completion of {TaskKey} (execution {JobExecutionId}); the lease will expire and the job will be retried.",
                assignment.TaskKey,
                assignment.JobExecutionId);
        }
    }

    private static async Task StopHeartbeatAsync(
        CancellationTokenSource heartbeatCts,
        Task heartbeat)
    {
        await heartbeatCts.CancelAsync();
        await heartbeat;
    }

    private static bool IsTransient(StatusCode statusCode) => statusCode
        is StatusCode.Unavailable
        or StatusCode.DeadlineExceeded
        or StatusCode.ResourceExhausted
        or StatusCode.Internal;

    private sealed record JobOutcome(bool Succeeded, int ExitCode, string? ErrorMessage);
}
