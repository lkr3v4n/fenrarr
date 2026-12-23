using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Web.Services;

/// <summary>Rescans every folder at startup and periodically, and looks sooner where something is happening.</summary>
internal sealed class ScanService(
    JobStore store, JobScanner scanner, ScanRequests requests, ServiceHeartbeat heartbeat, TimeProvider time, ILogger<ScanService> logger)
    : BackgroundService
{
    /// <summary>Lets a burst of file events become one scan.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan MaxRecheck = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastFull = (long?)null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = MaxRecheck;
            try
            {
                var settings = await store.SettingsAsync();
                var full = lastFull is null || time.GetElapsedTime(lastFull.Value) >= settings.RescanInterval;
                var started = time.GetTimestamp();
                await ScanAsync(full, stoppingToken);
                lastFull = full ? started : lastFull;

                // Pending jobs are looked at every few seconds. Otherwise nothing touches the disks until the next rescan.
                var untilFull = settings.RescanInterval - time.GetElapsedTime(lastFull!.Value);
                wait = await store.ReadAsync(db => db.Jobs.AnyAsync(j => j.State == JobState.Pending && j.Folder!.Enabled))
                    ? Min(untilFull, Min(MaxRecheck, settings.StabilityPeriod))
                    : untilFull;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Scan failed. Trying again shortly");
            }

            heartbeat.Beat();
            if (wait > TimeSpan.Zero && await requests.Signal.WaitAsync(wait, stoppingToken))
            {
                await Task.Delay(Settle, stoppingToken);
            }
        }
    }

    private async Task ScanAsync(bool full, CancellationToken stoppingToken)
    {
        var requested = requests.Take();
        var pending = full ? null : await store.ReadAsync(db => db.Jobs
            .Where(j => j.State == JobState.Pending && j.FolderId != null)
            .Select(j => new { FolderId = j.FolderId!.Value, j.Directory }).Distinct().ToListAsync());

        foreach (var folder in await store.EnabledFoldersAsync())
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (full || (requested.TryGetValue(folder.Id, out var directories) && directories is null))
            {
                await scanner.ScanAsync(folder);
                continue;
            }

            var wanted = pending!.Where(p => p.FolderId == folder.Id).Select(p => p.Directory)
                .Concat(requested.GetValueOrDefault(folder.Id) ?? [])
                .ToHashSet(PathRules.Comparer);
            if (wanted.Count > 0)
            {
                await scanner.ScanAsync(folder, wanted);
            }
        }
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
