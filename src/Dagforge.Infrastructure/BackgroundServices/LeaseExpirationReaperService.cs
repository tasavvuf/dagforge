using Dagforge.Application.Leasing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dagforge.Infrastructure.BackgroundServices;

/// <summary>
/// Periodically reclaims leases abandoned by crashed or partitioned workers.
/// </summary>
/// <remarks>
/// <para>
/// The service runs on a fixed 5-second cadence. Each tick creates a fresh
/// dependency-injection scope, so a failing pass cannot leak a tracking
/// <c>DbContext</c> into the next one.
/// </para>
/// <para>
/// A failed pass is logged and retried on the next tick: reaping is
/// idempotent, so transient database faults must never stop the host.
/// </para>
/// </remarks>
public sealed class LeaseExpirationReaperService(
    IServiceScopeFactory scopeFactory,
    ILogger<LeaseExpirationReaperService> logger) : BackgroundService
{
    /// <summary>How often expired leases are reclaimed.</summary>
    public static readonly TimeSpan ReapInterval = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Lease reaper started; scanning every {IntervalSeconds} seconds.",
            ReapInterval.TotalSeconds);

        using var timer = new PeriodicTimer(ReapInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await ReapOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }

        logger.LogInformation("Lease reaper stopped.");
    }

    private async Task ReapOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var reaper = scope.ServiceProvider.GetRequiredService<ExpiredLeaseReaper>();

        try
        {
            var result = await reaper.ReapAsync(cancellationToken);
            if (result.IsFailure)
            {
                logger.LogError(
                    "Lease reaping failed: {ErrorCode} {ErrorMessage}",
                    result.Error!.Code,
                    result.Error.Message);
                return;
            }

            var report = result.Value;
            if (!report.HasActivity)
            {
                return;
            }

            logger.LogInformation(
                "Reaped leases: runs={RunsScanned} expired={ExpiredLeases} requeued={Requeued} failed={Failed} skipped={Skipped} completed={RunsCompleted}.",
                report.RunsScanned,
                report.ExpiredLeases,
                report.Requeued,
                report.Failed,
                report.Skipped,
                report.RunsCompleted);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Background services must never tear down the host because of a
            // transient database failure.
            logger.LogError(exception, "Lease reaper pass failed; retrying on the next tick.");
        }
    }
}
