using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dagforge.Infrastructure.Persistence.Configurations;

/// <summary>Relational mapping for <see cref="WorkflowRun"/>.</summary>
public sealed class WorkflowRunConfiguration : IEntityTypeConfiguration<WorkflowRun>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<WorkflowRun> builder)
    {
        builder.ToTable("workflow_runs");

        builder.HasKey(run => run.Id);

        builder.Property(run => run.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(run => run.WorkflowDefinitionId)
            .HasColumnName("workflow_definition_id")
            .IsRequired();

        builder.Property(run => run.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(run => run.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(run => run.StartedAt)
            .HasColumnName("started_at");

        builder.Property(run => run.CompletedAt)
            .HasColumnName("completed_at");

        builder.HasOne(run => run.Definition)
            .WithMany()
            .HasForeignKey(run => run.WorkflowDefinitionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(run => run.Executions)
            .WithOne()
            .HasForeignKey(execution => execution.WorkflowRunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(run => run.Executions)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(run => new { run.WorkflowDefinitionId, run.Status })
            .HasDatabaseName("ix_workflow_runs_workflow_definition_id_status");

        builder.HasIndex(run => new { run.Status, run.CreatedAt })
            .HasDatabaseName("ix_workflow_runs_status_created_at");
    }
}
