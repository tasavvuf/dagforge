using Dagforge.Domain.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dagforge.Infrastructure.Persistence.Configurations;

/// <summary>Relational mapping for <see cref="WorkflowDefinition"/>.</summary>
public sealed class WorkflowDefinitionConfiguration : IEntityTypeConfiguration<WorkflowDefinition>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<WorkflowDefinition> builder)
    {
        builder.ToTable("workflow_definitions");

        builder.HasKey(definition => definition.Id);

        builder.Property(definition => definition.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(definition => definition.Name)
            .HasColumnName("name")
            .HasMaxLength(WorkflowDefinition.MaxNameLength)
            .IsRequired();

        builder.Property(definition => definition.CronSchedule)
            .HasColumnName("cron_schedule")
            .HasMaxLength(WorkflowDefinition.MaxCronLength);

        builder.Property(definition => definition.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.HasMany(definition => definition.Jobs)
            .WithOne()
            .HasForeignKey(job => job.WorkflowDefinitionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Jobs is a read-only collection backed by a private list; EF must
        // materialize through the field instead of looking for a setter.
        builder.Navigation(definition => definition.Jobs)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(definition => definition.Name)
            .HasDatabaseName("ix_workflow_definitions_name");
    }
}
