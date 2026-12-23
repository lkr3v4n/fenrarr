using System.Collections.Concurrent;
using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Starts queued jobs, oldest first, within the global and per-folder limits.</summary>
public sealed class JobScheduler(JobStore store, JobProcessor processor, ScheduleSignal signal, TimeProvider time)
{
    private sealed class Running(int folderId) : IProgress<ExtractionProgress>
    {
        public int FolderId { get; } = folderId;

        public CancellationTokenSource Cancelled { get; } = new();

        public Task Task { get; set; } = Task.CompletedTask;

        public ExtractionProgress Progress { get; private set; }

        public void Report(ExtractionProgress value) => Progress = value;
    }

    private readonly ConcurrentDictionary<long, Running> _running = new();

    /// <summary>Has no timer, so it needs no disposal, and the service can be stopped more than once.</summary>
    private readonly CancellationTokenSource _stopping = new();

    public IReadOnlyDictionary<long, ExtractionProgress> Progress => _running.ToDictionary(r => r.Key, r => r.Value.Progress);

    /// <summary>Fills every free slot.</summary>
    public async Task StartReadyAsync()
    {
        while (!_stopping.IsCancellationRequested && await store.ChangeAsync(ClaimNextAsync) is { } id)
        {
            // Started only after the claim is saved.
            var job = _running[id];
            job.Task = Task.Run(async () =>
            {
                try
                {
                    await processor.RunAsync(id, job, job.Cancelled.Token, _stopping.Token);
                }
                finally
                {
                    _running.TryRemove(id, out _);
                    signal.Signal.Set();
                }
            });
        }
    }

    /// <returns>False when the job is not running.</returns>
    public bool Cancel(long jobId)
    {
        if (!_running.TryGetValue(jobId, out var job))
        {
            return false;
        }

        job.Cancelled.Cancel();
        return true;
    }

    /// <summary>Completes when the jobs that are running now have ended.</summary>
    public Task WhenIdleAsync() => Task.WhenAll(_running.Values.Select(r => r.Task));

    /// <summary>Interrupts running jobs, which puts them back in the queue.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        await WhenIdleAsync();
    }

    private async Task<long?> ClaimNextAsync(FenrarrDbContext db)
    {
        var settings = await db.Settings.AsNoTracking().SingleAsync();
        if (_running.Count >= settings.GlobalConcurrency)
        {
            return null;
        }

        var queued = await db.Jobs.Where(j => j.State == JobState.Queued && j.Folder!.Enabled)
            .OrderBy(j => j.Id)
            .Select(j => new { j.Id, FolderId = j.FolderId!.Value, j.Folder!.ConcurrencyLimit })
            .ToListAsync();
        var next = queued.FirstOrDefault(q => _running.Values.Count(r => r.FolderId == q.FolderId) < q.ConcurrencyLimit);
        if (next is null)
        {
            return null;
        }

        var job = await db.Jobs.Include(j => j.Folder).SingleAsync(j => j.Id == next.Id);
        job.ChangeState(JobState.Extracting, time.GetUtcNow().UtcDateTime, "Extracting.");
        job.OutputRoot = job.Folder!.OutputLocation == OutputLocation.ChosenDirectory ? job.Folder.OutputDirectory : job.Directory;
        job.StagingMayExist = true;
        job.HasWarning = false; // An interrupted attempt may have left one.

        // Registered while changes are locked out, so a cancel request can never miss a job that has just started.
        _running[job.Id] = new Running(next.FolderId);
        try
        {
            await db.SaveChangesAsync();
        }
        catch
        {
            _running.TryRemove(job.Id, out _);
            throw;
        }

        return job.Id;
    }
}
