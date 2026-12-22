using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>What a user can do with a job.</summary>
public sealed class JobService(JobStore store, JobScheduler scheduler, ScanRequests scans, TimeProvider time)
{
    /// <summary>Bytes written so far by each running job.</summary>
    public IReadOnlyDictionary<long, ExtractionProgress> Progress => scheduler.Progress;

    /// <returns>False when the job has already ended.</returns>
    public Task<bool> CancelAsync(long jobId) => store.ChangeAsync(async db =>
    {
        var job = await db.Jobs.FindAsync(jobId);
        if (job is null || !Job.IsActive(job.State))
        {
            return false;
        }

        if (job.State == JobState.Extracting)
        {
            return scheduler.Cancel(jobId);
        }

        job.HoldSet = job.State != JobState.Queued;
        job.CancelReason = CancelReason.User;
        job.ChangeState(JobState.Cancelled, time.GetUtcNow().UtcDateTime, "Cancelled.");
        return true;
    });

    /// <summary>Runs an ended job again. It first goes through the usual checks for changes and missing volumes.</summary>
    /// <returns>Null on success, otherwise why it cannot be retried.</returns>
    public async Task<string?> RetryAsync(long jobId)
    {
        var (problem, folderId, directory) = await store.ChangeAsync(async db =>
        {
            var job = await db.Jobs.Include(j => j.Folder).SingleOrDefaultAsync(j => j.Id == jobId);
            var reason = job switch
            {
                null => "The job does not exist.",
                _ when Job.IsActive(job.State) || job.PostActionPending => "The job has not ended yet.",
                { Folder: null } => "Its folder is no longer watched.",
                { Folder.Enabled: false } => "Its folder is turned off.",
                _ when await db.Jobs.AnyAsync(j => j.Id > jobId && j.FolderId == job.FolderId && j.Directory == job.Directory && j.SetKey == job.SetKey) =>
                    "There is a newer job for this archive.",
                _ => null,
            };
            if (reason is not null)
            {
                return (reason, 0, "");
            }

            job!.CancelReason = CancelReason.None;
            job.HoldSet = false;
            job.HasWarning = false;
            job.Result = null;
            job.Destination = null;
            job.IntegrityVerified = false;
            job.BytesWritten = 0;
            job.FilesWritten = 0;
            job.ChangeState(JobState.Pending, time.GetUtcNow().UtcDateTime, "Retry requested.");
            return ((string?)null, job.FolderId!.Value, job.Directory);
        });

        if (problem is null)
        {
            scans.Add(folderId, directory);
        }

        return problem;
    }
}
