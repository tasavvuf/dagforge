using System.Data;
using System.Data.Common;
using Dagforge.Application.Leasing;
using Dagforge.Domain.Primitives;
using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dagforge.Infrastructure.Persistence.Repositories;

/// <summary>
/// PostgreSQL-backed lease acquisition.
/// </summary>
/// <remarks>
/// <para>
/// The claim runs inside one transaction:
/// </para>
/// <list type="number">
///   <item><description>
///     <c>SELECT ... FOR UPDATE OF e SKIP LOCKED LIMIT 1</c> pins exactly one
///     <c>Ready</c> row and skips rows another worker is already claiming.
///   </description></item>
///   <item><description>
///     The locked entity is loaded by EF and passed through the domain
///     <see cref="JobExecution.Lease"/> transition, preserving every state
///     invariant (including the attempt counter).
///   </description></item>
///   <item><description>
///     <c>SaveChanges</c> issues the UPDATE while the row lock is still held,
///     then the transaction commits. A second worker can only ever see the next
///     row, never the same one.
///   </description></item>
/// </list>
/// </remarks>
public sealed class JobLeaseRepository(
    DagforgeDbContext dbContext,
    TimeProvider timeProvider) : IJobLeaseRepository
{
    private const string AcquireSql = """
        SELECT e."id",
               j."task_key",
               j."command_payload",
               j."timeout_seconds"
        FROM "job_executions" AS e
        INNER JOIN "job_definitions" AS j ON j."id" = e."job_definition_id"
        WHERE e."status" = @status
        ORDER BY e."created_at", e."id"
        LIMIT 1
        FOR UPDATE OF e SKIP LOCKED;
        """;

    /// <inheritdoc />
    public async Task<Result<JobLease?>> TryAcquireNextReadyJobAsync(
        string workerId,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workerId))
        {
            return Result.Failure<JobLease?>(DomainErrors.Execution.WorkerRequired());
        }

        if (leaseDuration < TimeSpan.FromSeconds(JobExecution.MinLeaseSeconds)
            || leaseDuration > TimeSpan.FromSeconds(JobExecution.MaxLeaseSeconds))
        {
            return Result.Failure<JobLease?>(DomainErrors.Execution.LeaseDurationOutOfRange(
                JobExecution.MinLeaseSeconds,
                JobExecution.MaxLeaseSeconds));
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var candidate = await ReadCandidateAsync(
                transaction.GetDbTransaction(),
                cancellationToken);

            if (candidate is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return Result.Success<JobLease?>(null);
            }

            var execution = await dbContext.JobExecutions
                .SingleOrDefaultAsync(item => item.Id == candidate.ExecutionId, cancellationToken);

            if (execution is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result.Failure<JobLease?>(LeaseErrors.CandidateVanished(candidate.ExecutionId));
            }

            var leaseResult = execution.Lease(workerId, timeProvider.GetUtcNow(), leaseDuration);
            if (leaseResult.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                return Result.Failure<JobLease?>(leaseResult.Error!);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return Result.Success<JobLease?>(new JobLease(
                JobExecutionId: execution.Id,
                WorkflowRunId: execution.WorkflowRunId,
                JobDefinitionId: execution.JobDefinitionId,
                TaskKey: candidate.TaskKey,
                CommandPayload: candidate.CommandPayload,
                TimeoutSeconds: candidate.TimeoutSeconds,
                AttemptCount: execution.AttemptCount,
                LeaseExpiresAt: execution.LeaseExpiresAt!.Value));
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task<LeaseCandidate?> ReadCandidateAsync(
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The lease transaction has no connection.");

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AcquireSql;

        var statusParameter = command.CreateParameter();
        statusParameter.ParameterName = "status";
        statusParameter.DbType = DbType.String;
        statusParameter.Value = JobExecutionStatus.Ready.ToString();
        command.Parameters.Add(statusParameter);

        await using var reader = await command.ExecuteReaderAsync(
            CommandBehavior.SingleRow,
            cancellationToken);

        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new LeaseCandidate(
            ExecutionId: reader.GetGuid(0),
            TaskKey: reader.GetString(1),
            CommandPayload: reader.GetString(2),
            TimeoutSeconds: reader.GetInt32(3));
    }

    private sealed record LeaseCandidate(
        Guid ExecutionId,
        string TaskKey,
        string CommandPayload,
        int TimeoutSeconds);
}
