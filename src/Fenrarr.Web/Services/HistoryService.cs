using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Web.Services;

internal sealed class HistoryService(HistoryCleaner cleaner, TimeProvider time, ILogger<HistoryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            // The first scan has to see what is on disk before anything is judged to be gone.
            await Task.Delay(TimeSpan.FromHours(1), time, stoppingToken);
            try
            {
                if (await cleaner.CleanAsync() is > 0 and var removed)
                {
                    logger.LogInformation("Removed {Count} old job(s) from the history", removed);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not clean up the history. Trying again tomorrow");
            }

            await Task.Delay(TimeSpan.FromHours(23), time, stoppingToken);
        }
    }
}
