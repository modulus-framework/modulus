using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Modulus.Authorization.EntityFrameworkCore;

/// <summary>
/// Runs <see cref="CompanyProvisioningExtensions.TopUpCompanyGrantsAsync"/> every <see cref="CompanyProvisioningOptions.TopUpInterval"/>,
/// so companies created after this host started (by another host sharing the tenant store) receive the baseline grants. Idle when no
/// interval is set. A failed run is logged and the next one still happens.
/// </summary>
internal sealed class CompanyGrantTopUpService(
    IServiceProvider services,
    IOptions<CompanyProvisioningOptions> options,
    ILogger<CompanyGrantTopUpService> logger,
    TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.TopUpInterval is not { } interval || interval <= TimeSpan.Zero)
            return;

        using var timer = new PeriodicTimer(interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await services.TopUpCompanyGrantsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The periodic company grant top-up failed; it runs again in {Interval}.", interval);
            }
        }
    }
}
