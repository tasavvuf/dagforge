using Dagforge.Application;
using Dagforge.Application.Leasing;
using Dagforge.Application.Workers;
using Dagforge.Application.Workflows;
using Dagforge.Infrastructure.BackgroundServices;
using Dagforge.Infrastructure.Persistence;
using Dagforge.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dagforge.Infrastructure;

/// <summary>
/// Composition root for persistence, repositories and hosted services.
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the PostgreSQL unit of work and every Phase 2 background
    /// worker.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <param name="connectionString">PostgreSQL connection string.</param>
    public static IServiceCollection AddDagforgeInfrastructure(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDagforgeApplication();

        services.AddDbContext<DagforgeDbContext>(options =>
            options.UseNpgsql(connectionString));

        services.TryAddScoped<IJobLeaseRepository, JobLeaseRepository>();
        services.TryAddScoped<ILeaseReaperRepository, LeaseReaperRepository>();
        services.TryAddScoped<IJobExecutionRepository, JobExecutionRepository>();
        services.TryAddScoped<IWorkflowRepository, WorkflowRepository>();

        services.AddHostedService<LeaseExpirationReaperService>();

        return services;
    }
}
