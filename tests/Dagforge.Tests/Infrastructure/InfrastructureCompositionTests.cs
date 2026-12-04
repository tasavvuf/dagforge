using Dagforge.Application.Leasing;
using Dagforge.Application.Workflows;
using Dagforge.Infrastructure;
using Dagforge.Infrastructure.BackgroundServices;
using Dagforge.Infrastructure.Persistence;
using Dagforge.Infrastructure.Persistence.Repositories;
using Dagforge.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dagforge.Tests.Infrastructure;

/// <summary>
/// Composition and validation guards that do not need a live database.
/// </summary>
public sealed class InfrastructureCompositionTests
{
    [Fact]
    public void AddDagforgeInfrastructure_RegistersPortsAndHostedReaper()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddDagforgeInfrastructure(
            "Host=127.0.0.1;Port=5432;Database=dagforge;Username=postgres");

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IJobLeaseRepository>()
            .Should().BeOfType<JobLeaseRepository>();
        scope.ServiceProvider.GetRequiredService<ILeaseReaperRepository>()
            .Should().BeOfType<LeaseReaperRepository>();
        scope.ServiceProvider.GetRequiredService<IWorkflowRepository>()
            .Should().BeOfType<WorkflowRepository>();
        scope.ServiceProvider.GetRequiredService<WorkflowManagementService>()
            .Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<ExpiredLeaseReaper>()
            .Should().NotBeNull();

        provider.GetServices<IHostedService>()
            .Should().ContainSingle(service => service is LeaseExpirationReaperService);
    }

    [Fact]
    public async Task TryAcquireNextReadyJobAsync_RejectsBlankWorkerBeforeTouchingTheDatabase()
    {
        await using var db = CreateOfflineContext();
        var repository = new JobLeaseRepository(db, TimeProvider.System);

        var error = (await repository.TryAcquireNextReadyJobAsync("   ", TimeSpan.FromMinutes(1)))
            .AssertFailure();

        error.Code.Should().Be("execution.worker.required");
    }

    [Fact]
    public async Task TryAcquireNextReadyJobAsync_RejectsOutOfRangeLeaseBeforeTouchingTheDatabase()
    {
        await using var db = CreateOfflineContext();
        var repository = new JobLeaseRepository(db, TimeProvider.System);

        var tooShort = (await repository.TryAcquireNextReadyJobAsync(
            "worker-1",
            TimeSpan.Zero)).AssertFailure();
        var tooLong = (await repository.TryAcquireNextReadyJobAsync(
            "worker-1",
            TimeSpan.FromHours(2))).AssertFailure();

        tooShort.Code.Should().Be("execution.lease.duration");
        tooLong.Code.Should().Be("execution.lease.duration");
    }

    /// <summary>
    /// Creates a context that is configured for Npgsql but never connects.
    /// Invalid arguments must be rejected before a transaction is opened.
    /// </summary>
    private static DagforgeDbContext CreateOfflineContext()
    {
        var options = new DbContextOptionsBuilder<DagforgeDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=unreachable;Username=postgres;Timeout=1")
            .Options;

        return new DagforgeDbContext(options);
    }
}
