using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Removes old jobs that are no longer needed to recognise files on disk.</summary>
public sealed class HistoryCleaner(JobStore store, TimeProvider time)
{
    /// <returns>How many jobs were removed.</returns>
    public Task<int> CleanAsync() => store.ChangeAsync(async db =>
    {
        // Records of extracted archives only matter inside a watched folder. A folder that is added later starts
        // from a baseline of its own.
        var watched = await db.Folders.Select(f => f.Path).ToListAsync();
        var produced = await db.ProducedArchives
            .Where(p => db.Jobs.Any(j => j.Id == p.JobId && j.State != JobState.Extracting)).ToListAsync();
        db.ProducedArchives.RemoveRange(produced.Where(p => !watched.Any(w => PathRules.IsInside(w, p.Path))));
        await db.SaveChangesAsync();

        var days = (await db.Settings.SingleAsync()).HistoryRetentionDays;
        if (days == 0)
        {
            return 0;
        }

        var cutoff = time.GetUtcNow().UtcDateTime.AddDays(-days);
        var old = await db.Jobs
            .Where(j => (j.State == JobState.Completed || j.State == JobState.Failed || j.State == JobState.Cancelled)
                && j.StateChangedUtc < cutoff
                && !j.ArchivePresent && !j.PostActionPending && !j.StagingMayExist
                && !db.ProducedArchives.Any(p => p.JobId == j.Id))
            .ToListAsync();
        db.Jobs.RemoveRange(old);
        return old.Count;
    });
}
