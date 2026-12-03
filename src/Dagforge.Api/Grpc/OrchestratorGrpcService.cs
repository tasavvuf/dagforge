using Dagforge.Api.Hubs;
using Dagforge.Api.Realtime;
using Dagforge.Application.Leasing;
using Dagforge.Application.Workers;
using Dagforge.Contracts;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.SignalR;

namespace Dagforge.Api.Grpc;

/// <summary>
/// gRPC implementation of the worker control plane.
/// </summary>
/// <remarks>
/// The service is intentionally thin: leasing, heartbeat, log persistence and
/// DAG advancement live in the application layer. This type only maps protobuf
/// messages, translates <see cref="Result{T}"/> failures into gRPC status codes,
/// and publishes SignalR events.
/// </remarks>
public sealed class OrchestratorGrpcService(
    IJobLeaseRepository leaseRepository,
    JobLifecycleService lifecycleService,
    IHubContext<ExecutionHub> hubContext,
    ILogger<OrchestratorGrpcService> logger) : OrchestratorService.OrchestratorServiceBase
{
    private const int DefaultLeaseSeconds = 60;
    private const int EmptyQueuePollMilliseconds = 1_000;

    /// <inheritdoc />
    public override async Task<WorkAssignmentResponse> RequestWork(
        WorkerPollRequest request,
        ServerCallContext context)
    {
        var leaseSeconds = request.LeaseSeconds > 0 ? request.LeaseSeconds : DefaultLeaseSeconds;

        var result = await leaseRepository.TryAcquireNextReadyJobAsync(
            request.WorkerId,
            TimeSpan.FromSeconds(leaseSeconds),
            context.CancellationToken);

        if (result.IsFailure)
        {
            throw ToRpcException(result.Error!);
        }

        if (result.Value is not { } lease)
        {
            return new WorkAssignmentResponse
            {
                HasWork = false,
                PollAfterMs = EmptyQueuePollMilliseconds,
            };
        }

        logger.LogInformation(
            "Worker {WorkerId} leased job {TaskKey} (execution {JobExecutionId}, attempt {Attempt}).",
            request.WorkerId,
            lease.TaskKey,
            lease.JobExecutionId,
            lease.AttemptCount);

        return new WorkAssignmentResponse
        {
            HasWork = true,
            Assignment = new WorkAssignment
            {
                JobExecutionId = lease.JobExecutionId.ToString(),
                WorkflowRunId = lease.WorkflowRunId.ToString(),
                JobDefinitionId = lease.JobDefinitionId.ToString(),
                TaskKey = lease.TaskKey,
                CommandPayload = lease.CommandPayload,
                TimeoutSeconds = lease.TimeoutSeconds,
                AttemptCount = lease.AttemptCount,
                LeaseExpiresAt = Timestamp.FromDateTimeOffset(lease.LeaseExpiresAt),
            },
        };
    }

    /// <inheritdoc />
    public override async Task<HeartbeatResponse> SendHeartbeat(
        HeartbeatRequest request,
        ServerCallContext context)
    {
        var jobExecutionId = ParseGuid(request.JobExecutionId, nameof(request.JobExecutionId));
        var leaseSeconds = request.LeaseSeconds > 0 ? request.LeaseSeconds : DefaultLeaseSeconds;

        var result = await lifecycleService.RenewLeaseAsync(
            request.WorkerId,
            jobExecutionId,
            TimeSpan.FromSeconds(leaseSeconds),
            context.CancellationToken);

        if (result.IsFailure)
        {
            logger.LogWarning(
                "Heartbeat rejected for execution {JobExecutionId} / worker {WorkerId}: {ErrorCode}.",
                jobExecutionId,
                request.WorkerId,
                result.Error!.Code);

            return new HeartbeatResponse
            {
                Accepted = false,
                Message = result.Error.Message,
            };
        }

        return new HeartbeatResponse
        {
            Accepted = true,
            LeaseExpiresAt = Timestamp.FromDateTimeOffset(result.Value.LeaseExpiresAt),
            Message = "Lease extended.",
        };
    }

    /// <inheritdoc />
    public override async Task<LogAck> StreamLogs(
        IAsyncStreamReader<LogChunk> requestStream,
        ServerCallContext context)
    {
        var chunks = 0;
        long bytes = 0;

        await foreach (var chunk in requestStream.ReadAllAsync(context.CancellationToken))
        {
            if (string.IsNullOrEmpty(chunk.Content))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    "Log content must not be empty."));
            }

            var jobExecutionId = ParseGuid(
                chunk.JobExecutionId,
                nameof(chunk.JobExecutionId));

            var append = await lifecycleService.AppendLogAsync(
                chunk.WorkerId,
                jobExecutionId,
                chunk.Content,
                context.CancellationToken);

            if (append.IsFailure)
            {
                throw ToRpcException(append.Error!);
            }

            await hubContext.Clients
                .Group(ExecutionHub.RunGroup(append.Value.WorkflowRunId))
                .SendAsync(
                    "ExecutionLog",
                    new ExecutionLogEvent(
                        append.Value.WorkflowRunId,
                        jobExecutionId,
                        chunk.Content,
                        chunk.IsStderr,
                        chunk.EmittedAt is null
                            ? DateTimeOffset.UtcNow
                            : chunk.EmittedAt.ToDateTimeOffset()),
                    context.CancellationToken);

            chunks++;
            bytes += System.Text.Encoding.UTF8.GetByteCount(chunk.Content);
        }

        logger.LogDebug("Accepted {ChunkCount} log chunks ({ByteCount} bytes).", chunks, bytes);
        return new LogAck { ChunksReceived = chunks, BytesReceived = bytes };
    }

    /// <inheritdoc />
    public override async Task<JobResultResponse> ReportCompletion(
        JobResultRequest request,
        ServerCallContext context)
    {
        var jobExecutionId = ParseGuid(request.JobExecutionId, nameof(request.JobExecutionId));

        var result = await lifecycleService.ReportCompletionAsync(
            request.WorkerId,
            jobExecutionId,
            request.Succeeded,
            request.ExitCode,
            request.ErrorMessage,
            request.FinalOutput,
            context.CancellationToken);

        if (result.IsFailure)
        {
            throw ToRpcException(result.Error!);
        }

        var report = result.Value;

        await hubContext.Clients
            .Group(ExecutionHub.RunGroup(report.WorkflowRunId))
            .SendAsync(
                "JobCompleted",
                new JobCompletedEvent(
                    report.WorkflowRunId,
                    report.JobExecutionId,
                    report.JobStatus.ToString(),
                    report.RunStatus.ToString()),
                context.CancellationToken);

        logger.LogInformation(
            "Execution {JobExecutionId} reported {JobStatus}; run {WorkflowRunId} is {RunStatus}. Unlocked: {Unlocked}. Skipped: {Skipped}.",
            report.JobExecutionId,
            report.JobStatus,
            report.WorkflowRunId,
            report.RunStatus,
            string.Join(", ", report.UnlockedTaskKeys),
            string.Join(", ", report.SkippedTaskKeys));

        return new JobResultResponse
        {
            Accepted = true,
            Status = report.JobStatus.ToString(),
            WorkflowRunStatus = report.RunStatus.ToString(),
            UnlockedTaskKeys = { report.UnlockedTaskKeys },
            SkippedTaskKeys = { report.SkippedTaskKeys },
            Message = BuildCompletionMessage(report),
        };
    }

    private static string BuildCompletionMessage(JobCompletionReport report) => report.JobStatus switch
    {
        JobExecutionStatus.Succeeded => "Job succeeded.",
        JobExecutionStatus.Ready => "Attempt failed; the job was requeued for another attempt.",
        JobExecutionStatus.Failed => "Job failed permanently; downstream jobs were skipped.",
        _ => $"Job finished as {report.JobStatus}.",
    };

    private static Guid ParseGuid(string value, string fieldName) =>
        Guid.TryParse(value, out var parsed)
            ? parsed
            : throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"'{fieldName}' must be a UUID, but was '{value}'."));

    private static RpcException ToRpcException(Error error) => new(new Status(
        error.Type switch
        {
            ErrorType.Validation => StatusCode.InvalidArgument,
            ErrorType.NotFound => StatusCode.NotFound,
            ErrorType.Conflict => StatusCode.FailedPrecondition,
            ErrorType.Forbidden => StatusCode.PermissionDenied,
            _ => StatusCode.Internal,
        },
        error.Message));
}
