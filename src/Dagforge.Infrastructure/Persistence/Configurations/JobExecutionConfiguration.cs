using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dagforge.Infrastructure.Persistence.Configurations;

/// <summary>Relational mapping for <see cref="JobExecution"/>.</summary>
public sealed class JobExecutionConfiguration : IEntityTypeConfiguration<JobExecution>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<JobExecution> builder)
    {
        builder.ToTable("job_executions");

        builder.HasKey(execution => execution.Id);

        builder.Property(execution => execution.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(execution => execution.WorkflowRunId)
            .HasColumnName("workflow_run_id")
            .IsRequired();

        builder.Property(execution => execution.JobDefinitionId)
            .HasColumnName("job_definition_id")
            .IsRequired();

        builder.Property(execution => execution.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(execution => execution.AttemptCount)
            .HasColumnName("attempt_count")
            .IsRequired();

        builder.Property(execution => execution.MaxRetries)
            .HasColumnName("max_retries")
            .IsRequired();

        builder.Property(execution => execution.AssignedWorkerId)
            .HasColumnName("assigned_worker_id")
            .HasMaxLength(JobExecution.MaxWorkerIdLength);

        builder.Property(execution => execution.LeaseExpiresAt)
            .HasColumnName("lease_expires_at");

        builder.Property(execution => execution.Logs)
            .HasColumnName("logs")
            .HasColumnType("text");

        builder.Property(execution => execution.LastError)
            .HasColumnName("last_error")
            .HasColumnType("text");

        builder.Property(execution => execution.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(execution => execution.StartedAt)
            .HasColumnName("started_at");

        builder.Property(execution => execution.CompletedAt)
            .HasColumnName("completed_at");

        // Lease reaper scans this composite index every 5 seconds; the worker
        // polling query uses the status/created_at index for FIFO ordering.
        builder.HasIndex(execution => new { execution.Status, execution.LeaseExpiresAt })
            .HasDatabaseName("ix_job_executions_status_lease_expires_at");

        builder.HasIndex(execution => new { execution.Status, execution.CreatedAt, execution.Id })
            .HasDatabaseName("ix_job_executions_status_created_at_id");

        builder.HasIndex(execution => execution.WorkflowRunId)
            .HasDatabaseName("ix_job_executions_workflow_run_id");

        // PostgreSQL's xmin system column doubles as an optimistic concurrency
        // token, so two orchestrator instances cannot overwrite each other's
        // reaper decisions silently. Npgsql maps this row-version property to
        // the system column and keeps it out of generated migrations.
        builder.Property<uint>("xmin")
            .HasColumnName("xmin")
            .IsRowVersion();
    }
}
