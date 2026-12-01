using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dagforge.Infrastructure.Persistence.Configurations;

/// <summary>Relational mapping for <see cref="JobDefinition"/>.</summary>
public sealed class JobDefinitionConfiguration : IEntityTypeConfiguration<JobDefinition>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<JobDefinition> builder)
    {
        builder.ToTable("job_definitions");

        builder.HasKey(job => job.Id);

        builder.Property(job => job.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(job => job.WorkflowDefinitionId)
            .HasColumnName("workflow_definition_id")
            .IsRequired();

        builder.Property(job => job.TaskKey)
            .HasColumnName("task_key")
            .HasMaxLength(JobDefinition.MaxTaskKeyLength)
            .IsRequired();

        builder.Property(job => job.CommandPayload)
            .HasColumnName("command_payload")
            .HasColumnType("jsonb")
            .IsRequired();

        builder.Property(job => job.MaxRetries)
            .HasColumnName("max_retries")
            .IsRequired();

        builder.Property(job => job.TimeoutSeconds)
            .HasColumnName("timeout_seconds")
            .IsRequired();

        // PostgreSQL native uuid[] keeps the edge list compact and lets the
        // planner load a whole definition in one round-trip. The domain only
        // exposes IReadOnlyCollection<Guid>, so EF writes through the field.
        builder.PrimitiveCollection(job => job.DependencyIds)
            .HasColumnName("dependency_ids")
            .HasColumnType("uuid[]")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(job => new { job.WorkflowDefinitionId, job.TaskKey })
            .IsUnique()
            .HasDatabaseName("ux_job_definitions_workflow_definition_id_task_key");
    }
}
