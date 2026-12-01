using Dagforge.Domain.Workflows;
using Dagforge.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dagforge.Tests.Infrastructure;

/// <summary>
/// Locks down the relational shape the raw lease query and the reaper index
/// depend on. Building the model never opens a connection, so this runs
/// everywhere.
/// </summary>
public sealed class DagforgeModelTests
{
    [Fact]
    public void JobExecutions_UseSnakeCaseTableAndConfiguredIndexes()
    {
        var model = CreateModel();
        var entity = model.FindEntityType(typeof(JobExecution));

        entity.Should().NotBeNull();
        var executionEntity = entity!;
        executionEntity.GetTableName().Should().Be("job_executions");
        executionEntity.GetIndexes().Select(index => index.GetDatabaseName())
            .Should().Contain([
                "ix_job_executions_status_lease_expires_at",
                "ix_job_executions_status_created_at_id",
            ]);

        var leaseIndex = executionEntity.GetIndexes()
            .Single(index => index.GetDatabaseName() == "ix_job_executions_status_lease_expires_at");
        leaseIndex.Properties.Select(property => property.Name)
            .Should().Equal("Status", "LeaseExpiresAt");
    }

    [Fact]
    public void JobExecutions_PersistStatusAsString()
    {
        var property = CreateModel()
            .FindEntityType(typeof(JobExecution))!
            .FindProperty(nameof(JobExecution.Status))!;

        property.GetColumnType().Should().Be("character varying(32)");
        property.GetTypeMapping().Should().BeAssignableTo<StringTypeMapping>();
        property.GetMaxLength().Should().Be(32);
    }

    [Fact]
    public void JobExecutions_MapXminAsConcurrencyToken()
    {
        var entity = CreateModel().FindEntityType(typeof(JobExecution))!;
        var xmin = entity.FindProperty("xmin");

        xmin.Should().NotBeNull();
        xmin!.IsConcurrencyToken.Should().BeTrue();
        xmin.IsShadowProperty().Should().BeTrue();
        xmin.ClrType.Should().Be<uint>();
    }

    [Fact]
    public void JobDefinitions_PersistDependencyEdgesAsUuidArray()
    {
        var property = CreateModel()
            .FindEntityType(typeof(JobDefinition))!
            .FindProperty(nameof(JobDefinition.DependencyIds))!;

        property.GetColumnType().Should().Be("uuid[]");
    }

    [Fact]
    public void WorkflowRuns_CascadeDeleteExecutions()
    {
        var entity = CreateModel().FindEntityType(typeof(WorkflowRun))!;
        var executions = entity.GetNavigations()
            .Single(navigation => navigation.Name == nameof(WorkflowRun.Executions));

        executions.ForeignKey.DeleteBehavior.Should().Be(DeleteBehavior.Cascade);
        executions.IsCollection.Should().BeTrue();
    }

    private static IModel CreateModel()
    {
        var options = new DbContextOptionsBuilder<DagforgeDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=5432;Database=dagforge_model;Username=postgres")
            .Options;

        using var context = new DagforgeDbContext(options);
        return context.Model;
    }
}
