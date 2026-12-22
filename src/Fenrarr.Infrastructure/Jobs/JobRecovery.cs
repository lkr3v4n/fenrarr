using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Runs once at startup, before anything is scanned or scheduled.</summary>
public sealed class JobRecovery(JobStore store, JobProcessor processor, ILogger<JobRecovery> logger)
{
    public async Task RunAsync()
    {
        var interrupted = await store.ReadAsync(db => db.Jobs
            .Where(j => j.State == JobState.Extracting || j.PostActionPending)
            .OrderBy(j => j.Id).Select(j => j.Id).ToListAsync());
        foreach (var id in interrupted)
        {
            logger.LogInformation("Job {JobId} was interrupted. Recovering it", id);
            await processor.ResumeAsync(id);
        }

        // Only folders that a job is known to have created are removed, by their exact name.
        var leftovers = await store.ReadAsync(db => db.Jobs
            .Where(j => j.StagingMayExist && j.State != JobState.Extracting && j.OutputRoot != null)
            .Select(j => new { j.Id, j.OutputRoot, j.StagingId }).ToListAsync());
        foreach (var leftover in leftovers.Where(l => ExtractionRunner.DeleteStaging(l.OutputRoot!, l.StagingId)))
        {
            await store.ChangeAsync(async db => (await db.Jobs.FindAsync(leftover.Id))!.StagingMayExist = false);
        }
    }
}
