using System.Collections.Concurrent;
using Dagforge.Contracts;
using Dagforge.Worker.Execution;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace Dagforge.Worker;

/// <summary>
/// Long-running dispatcher that keeps up to
/// <see cref="WorkerOptions.MaxConcurrentTasks"/> jobs in flight.
/// </summary>
/// <remarks>
/// A semaphore is acquired <em>before</em> polling, so the worker never claims
/// more work than it can run. The permit is released by the job task, not by
/// the dispatcher, which means a busy worker simply stops polling until a slot
/// frees up instead of queueing work it would later have to abandon.
/// </remarks>
public sealed class WorkerNodeService(
    OrchestratorService.OrchestratorServiceClient client,
    JobExecutionRunner runner,
    IOptions<WorkerOptions> optionsAccessor,
    ILogger<WorkerNodeService> logger) : BackgroundService
{
    private static readonly TimeSpan PollDeadline = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = optionsAccessor.Value;
        using var slots = new SemaphoreSlim(options.MaxConcurrentTasks, options.MaxConcurrentTasks);
        var inFlight = new ConcurrentDictionary<Task, byte>();

        logger.LogInformation(
            "Worker {WorkerId} polling {OrchestratorAddress} with {MaxConcurrentTasks} concurrent slots (lease {LeaseSeconds}s, heartbeat {HeartbeatSeconds}s).",
            options.WorkerId,
            options.OrchestratorAddress,
            options.MaxConcurrentTasks,
            options.LeaseSeconds,
            options.HeartbeatSeconds);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await slots.WaitAsync(stoppingToken);

                WorkAssignmentResponse response;
                try
                {
                    response = await client.RequestWorkAsync(
                        new WorkerPollRequest
                        {
                            WorkerId = options.WorkerId,
                            LeaseSeconds = options.LeaseSeconds,
                        },
                        deadline: DateTime.UtcNow.Add(PollDeadline),
                        cancellationToken: stoppingToken);
                }
                catch (RpcException) when (stoppingToken.IsCancellationRequested)
                {
                    slots.Release();
                    break;
                }
                catch (RpcException exception)
                {
                    slots.Release();
                    logger.LogWarning(
                        "RequestWork failed with {StatusCode}: {Detail}. Retrying.",
                        exception.StatusCode,
                        exception.Status.Detail);

                    if (!await DelayAsync(options.PollIntervalMilliseconds, stoppingToken))
                    {
                        break;
                    }

                    continue;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    slots.Release();
                    break;
                }

                if (!response.HasWork || response.Assignment is null)
                {
                    slots.Release();

                    var delay = response.PollAfterMs > 0
                        ? response.PollAfterMs
                        : options.PollIntervalMilliseconds;

                    if (!await DelayAsync(delay, stoppingToken))
                    {
                        break;
                    }

                    continue;
                }

                var task = RunJobAsync(response.Assignment, options, slots, stoppingToken);
                inFlight.TryAdd(task, 0);
                _ = task.ContinueWith(
                    completed => inFlight.TryRemove(completed, out _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
        finally
        {
            if (!inFlight.IsEmpty)
            {
                logger.LogInformation("Waiting for {Count} in-flight job(s) to stop.", inFlight.Count);
                await Task.WhenAll(inFlight.Keys);
            }

            logger.LogInformation("Worker {WorkerId} stopped.", options.WorkerId);
        }
    }

    private async Task RunJobAsync(
        WorkAssignment assignment,
        WorkerOptions options,
        SemaphoreSlim slots,
        CancellationToken stoppingToken)
    {
        try
        {
            await runner.RunAsync(assignment, options, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown abandons the attempt; the reaper requeues it.
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Unhandled failure while executing {TaskKey} (execution {JobExecutionId}).",
                assignment.TaskKey,
                assignment.JobExecutionId);
        }
        finally
        {
            slots.Release();
        }
    }

    private static async Task<bool> DelayAsync(int milliseconds, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(milliseconds, cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
