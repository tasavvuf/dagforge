using Dagforge.Application.Dag;
using Dagforge.Application.Execution;
using Dagforge.Application.Leasing;
using Dagforge.Application.Workers;
using Dagforge.Application.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dagforge.Application;

/// <summary>
/// Composition root for the application layer.
/// </summary>
public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers DAG validation, the execution planner and lease reaping.
    /// </summary>
    /// <param name="services">Target service collection.</param>
    /// <remarks>
    /// Persistence ports (<see cref="IJobLeaseRepository"/>,
    /// <see cref="ILeaseReaperRepository"/>) are registered by the
    /// infrastructure layer; this method only wires use cases.
    /// </remarks>
    public static IServiceCollection AddDagforgeApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IDagValidationService, DagValidationService>();
        services.TryAddSingleton<IWorkflowExecutionPlanner, WorkflowExecutionPlanner>();
        services.TryAddScoped<ExpiredLeaseReaper>();
        services.TryAddScoped<JobLifecycleService>();
        services.TryAddScoped<WorkflowManagementService>();

        return services;
    }
}
