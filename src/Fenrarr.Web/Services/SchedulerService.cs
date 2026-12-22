using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Web.Services;

internal sealed class SchedulerService(JobScheduler scheduler, ScheduleSignal signal, ILogger<SchedulerService> logger) : BackgroundService
{
    /// <summary>Only a safety net: every change that matters sets the signal.</summary>
    private static readonly TimeSpan Fallback = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await scheduler.StartReadyAsync();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not start jobs. Trying again later");
            }

            await signal.Signal.WaitAsync(Fallback, stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await scheduler.StopAsync().WaitAsync(cancellationToken);
    }
}
