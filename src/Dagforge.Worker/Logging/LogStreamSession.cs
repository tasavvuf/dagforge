using Dagforge.Contracts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Dagforge.Worker.Logging;

/// <summary>
/// Wraps one client-streaming <c>StreamLogs</c> call so concurrent producers
/// (task simulation and heartbeat diagnostics) can write chunks safely.
/// </summary>
/// <remarks>
/// A gRPC request stream does not allow concurrent writes. The session
/// serializes them with a semaphore and remembers failures, so a broken stream
/// degrades to "logs dropped" instead of aborting the job. The job result is
/// reported on a separate unary call.
/// </remarks>
public sealed class LogStreamSession : IAsyncDisposable
{
    private readonly AsyncClientStreamingCall<LogChunk, LogAck> _call;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly string _workerId;
    private readonly WorkAssignment _assignment;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private int _faulted;

    private LogStreamSession(
        AsyncClientStreamingCall<LogChunk, LogAck> call,
        string workerId,
        WorkAssignment assignment,
        TimeProvider timeProvider,
        ILogger logger)
    {
        _call = call;
        _workerId = workerId;
        _assignment = assignment;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>True once a write failed and further chunks are discarded.</summary>
    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

    /// <summary>Opens a streaming call for an assignment.</summary>
    /// <param name="client">Control-plane client.</param>
    /// <param name="workerId">Worker identity reported on every chunk.</param>
    /// <param name="assignment">Leased job.</param>
    /// <param name="timeProvider">Clock used for chunk timestamps.</param>
    /// <param name="logger">Logger for stream failures.</param>
    public static LogStreamSession Start(
        OrchestratorService.OrchestratorServiceClient client,
        string workerId,
        WorkAssignment assignment,
        TimeProvider timeProvider,
        ILogger logger) =>
        new(client.StreamLogs(), workerId, assignment, timeProvider, logger);

    /// <summary>Writes one chunk, dropping it when the stream has already failed.</summary>
    /// <param name="content">Text to send (no trailing newline).</param>
    /// <param name="isStderr">Whether the line represents stderr.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task WriteAsync(string content, bool isStderr, CancellationToken cancellationToken)
    {
        if (IsFaulted || string.IsNullOrEmpty(content))
        {
            return;
        }

        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await _call.RequestStream.WriteAsync(
                new LogChunk
                {
                    WorkerId = _workerId,
                    JobExecutionId = _assignment.JobExecutionId,
                    WorkflowRunId = _assignment.WorkflowRunId,
                    Content = content,
                    IsStderr = isStderr,
                    EmittedAt = Timestamp.FromDateTimeOffset(_timeProvider.GetUtcNow()),
                },
                cancellationToken);
        }
        catch (RpcException exception)
        {
            MarkFaulted(exception);
        }
        catch (InvalidOperationException exception)
        {
            MarkFaulted(exception);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Half-closes the stream and returns the server acknowledgement, or
    /// <see langword="null"/> when the stream failed earlier.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<LogAck?> CompleteAsync(CancellationToken cancellationToken)
    {
        if (IsFaulted)
        {
            return null;
        }

        try
        {
            await _call.RequestStream.CompleteAsync();
            return await _call.ResponseAsync.WaitAsync(cancellationToken);
        }
        catch (RpcException exception)
        {
            MarkFaulted(exception);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _writeGate.Dispose();
        _call.Dispose();
        return ValueTask.CompletedTask;
    }

    private void MarkFaulted(Exception exception)
    {
        if (Interlocked.Exchange(ref _faulted, 1) == 0)
        {
            _logger.LogWarning(
                exception,
                "Log stream for execution {JobExecutionId} failed; remaining output is dropped.",
                _assignment.JobExecutionId);
        }
    }
}
