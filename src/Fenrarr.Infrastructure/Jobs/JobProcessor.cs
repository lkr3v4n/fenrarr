using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Takes one job from Extracting to its end, saving each step so that a restart can continue.</summary>
public sealed class JobProcessor(
    JobStore store, ExtractionRunner runner, PostActionRunner postActions, PasswordProtector protector, DataRoot dataRoot,
    TimeProvider time, ILogger<JobProcessor> logger)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <param name="cancelled">Cancelled by the user.</param>
    /// <param name="stopping">The service is shutting down, so the job goes back to the queue.</param>
    public async Task RunAsync(long jobId, IProgress<ExtractionProgress>? progress, CancellationToken cancelled, CancellationToken stopping)
    {
        try
        {
            var (job, extraction) = await LoadAsync(jobId, progress);
            if (!dataRoot.Contains(job.Directory) || !dataRoot.Contains(job.OutputRoot!))
            {
                await EndAsync(jobId, new(ExtractionStatus.IoError, "The archive or output folder leads outside the data root."));
                return;
            }

            logger.LogInformation("Extracting {Archive}", SafeText.Printable(job.Name));
            ExtractionReport report;
            using (var either = CancellationTokenSource.CreateLinkedTokenSource(cancelled, stopping))
            {
                report = await runner.ExtractAsync(extraction, either.Token);
            }

            if (!report.Succeeded)
            {
                await EndAsync(jobId, report.Result);
                return;
            }

            await store.ChangeAsync(async db => RecordContent((await db.Jobs.FindAsync(jobId))!, report));
            await PlaceAndFinishAsync(jobId, extraction, ExtractionRunner.PlanPlacement(extraction), ExtractionRunner.PlanPlacement);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested || stopping.IsCancellationRequested)
        {
            await StopAsync(jobId, byUser: cancelled.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await EndAsync(jobId, new(ExtractionStatus.IoError, ex.Message));
        }
        catch (Exception ex)
        {
            // Library and system errors do not contain passwords: they are only ever handed to the extractor,
            // which reports its errors without the original text.
            logger.LogError(ex, "Job {JobId} failed unexpectedly", jobId);
            try
            {
                await EndAsync(jobId, new(ExtractionStatus.IoError, $"Unexpected error ({ex.GetType().Name}). See the service log."));
            }
            catch (Exception saveError)
            {
                // The database itself is failing. The job stays in Extracting and is recovered at the next start.
                logger.LogError(saveError, "The result of job {JobId} could not be saved", jobId);
            }
        }
    }

    /// <summary>Continues a job that was interrupted by a crash or a power cut.</summary>
    public async Task ResumeAsync(long jobId)
    {
        var (job, extraction) = await LoadAsync(jobId, null);
        if (job.State != JobState.Extracting)
        {
            await RunPostActionAsync(jobId, resuming: true);
            return;
        }

        // Placements are saved only after the content was extracted, checked and flushed to disk.
        var pending = job.Placements.Where(p => Path.Exists(p.Source)).Select(p => new PlannedMove(p.Source, p.Destination)).ToList();
        var allArrived = job.Placements.Where(p => !pending.Any(m => m.Source == p.Source)).All(p => Path.Exists(p.Destination));
        if (job.Placements.Count == 0 || !allArrived)
        {
            await RequeueAsync(jobId, "Interrupted by a restart. Starting again.");
            return;
        }

        try
        {
            logger.LogInformation("Finishing {Archive} after a restart", SafeText.Printable(job.Name));
            await PlaceAndFinishAsync(jobId, extraction, new(job.Destination!, pending), ExtractionRunner.PlanFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await EndAsync(jobId, new(ExtractionStatus.IoError, ex.Message));
        }
    }

    public Task RequeueAsync(long jobId, string message) => EndExtractionAsync(jobId, job => job.ChangeState(JobState.Queued, Now, message));

    private Task StopAsync(long jobId, bool byUser) => byUser
        ? EndExtractionAsync(jobId, job =>
        {
            job.CancelReason = CancelReason.User;
            job.ChangeState(JobState.Cancelled, Now, "Cancelled.");
        })
        : RequeueAsync(jobId, "Interrupted by shutdown. Queued again.");

    private async Task<(Job Job, ExtractionJob Extraction)> LoadAsync(long jobId, IProgress<ExtractionProgress>? progress)
    {
        var (job, settings) = await store.ReadAsync(async db => (
            await db.Jobs.Include(j => j.Volumes).Include(j => j.Placements).Include(j => j.Folder!.ProtectedPasswords)
                .AsSplitQuery().SingleAsync(j => j.Id == jobId),
            await db.Settings.SingleAsync()));

        var passwords = new List<string>();
        foreach (var item in job.Folder?.ProtectedPasswords.OrderBy(p => p.Order) ?? Enumerable.Empty<FolderPassword>())
        {
            if (protector.TryUnprotect(item.ProtectedValue) is { } password)
            {
                passwords.Add(password);
            }
            else
            {
                logger.LogWarning("A stored password of folder {Folder} cannot be read. Enter it again", job.Folder!.Path);
            }
        }

        return (job, new ExtractionJob
        {
            Id = job.StagingId,
            SourceDirectory = job.Directory,
            Archive = VolumeGrouper.Group(job.Volumes.Select(v => v.FileName)).Single(s => s.Key == job.SetKey),
            OutputRoot = job.OutputRoot ?? job.Directory,
            SubfolderPerArchive = job.Folder?.SubfolderPerArchive ?? true,
            NestedDepth = job.Folder?.NestedDepth ?? 0,
            Passwords = passwords,
            Limits = settings.ToLimits(),
            Progress = progress,
        });
    }

    private void RecordContent(Job job, ExtractionReport report)
    {
        job.BytesWritten = report.Result.BytesWritten;
        job.FilesWritten = report.Result.FilesWritten;
        job.IntegrityVerified = report.Result.IntegrityVerified;
        foreach (var warning in report.Warnings)
        {
            job.AddEvent(Now, warning, JobEventLevel.Warning);
        }

        if (!report.Result.IntegrityVerified)
        {
            job.AddEvent(Now, "The content could not be checked against a checksum.", JobEventLevel.Warning);
        }
    }

    /// <param name="replan">Used when a planned destination has been taken by something else.</param>
    private async Task PlaceAndFinishAsync(long jobId, ExtractionJob extraction, PlacementPlan plan, Func<ExtractionJob, PlacementPlan> replan)
    {
        if (plan.Moves.Count > 0)
        {
            await SavePlanAsync(jobId, plan);
            while (!ExtractionRunner.TryPlace(plan))
            {
                plan = replan(extraction);
                await SavePlanAsync(jobId, plan);
            }
        }

        await EndExtractionAsync(jobId, job =>
        {
            job.Result = ExtractionStatus.Success;
            job.Destination = plan.Destination;
            var action = job.Folder?.PostAction ?? PostAction.Keep;
            if (action != PostAction.Keep)
            {
                job.PostActionPending = job is { IntegrityVerified: true, HasWarning: false };
                if (!job.PostActionPending)
                {
                    job.AddEvent(Now, "The archive was kept because its content was not fully extracted and checked.", JobEventLevel.Warning);
                }
            }

            job.ChangeState(JobState.Completed, Now, $"Extracted {job.FilesWritten} file(s) to '{SafeText.Printable(plan.Destination)}'.");
        });
        logger.LogInformation("Job {JobId} extracted to {Destination}", jobId, SafeText.Printable(plan.Destination));
        await RunPostActionAsync(jobId, resuming: false);
    }

    /// <summary>Saves the moves, and any archives among the results so that the scanner will not extract those too.</summary>
    private async Task SavePlanAsync(long jobId, PlacementPlan plan)
    {
        var produced = plan.Moves.SelectMany(move => ArchivesIn(move.Source).Select(file => new ProducedArchive
        {
            JobId = jobId,
            Path = move.Destination + file.FullName[move.Source.Length..],
            Size = file.Length,
            ModifiedTicks = file.LastWriteTimeUtc.Ticks,
        })).ToList();

        await store.ChangeAsync(async db =>
        {
            var job = await db.Jobs.Include(j => j.Placements).SingleAsync(j => j.Id == jobId);
            job.Destination = plan.Destination;
            job.Placements.Clear();
            job.Placements.AddRange(plan.Moves.Select(m => new Placement { Source = m.Source, Destination = m.Destination }));

            foreach (var item in produced)
            {
                // One record per path: the scanner looks them up by path, size and time.
                await db.ProducedArchives.Where(p => p.Path == item.Path).ExecuteDeleteAsync();
            }

            db.ProducedArchives.AddRange(produced);
        });
    }

    private static IEnumerable<FileInfo> ArchivesIn(string path)
    {
        var files = File.Exists(path) ? [new FileInfo(path)] : new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories);
        return files.Where(f => VolumeGrouper.IsVolume(f.Name));
    }

    private async Task EndAsync(long jobId, ExtractorResult result)
    {
        var text = result.Message ?? result.Status.ToString();
        await EndExtractionAsync(jobId, job =>
        {
            job.Result = result.Status;
            if (result.Status == ExtractionStatus.MissingVolume)
            {
                job.ChangeState(JobState.WaitingForVolumes, Now, text);
            }
            else
            {
                job.ChangeState(JobState.Failed, Now, text, JobEventLevel.Error);
            }
        });
        logger.LogWarning("Job {JobId} was not extracted: {Status}. {Reason}", jobId, result.Status, text);
    }

    private async Task EndExtractionAsync(long jobId, Action<Job> change)
    {
        var place = await store.ReadAsync(db => db.Jobs.Where(j => j.Id == jobId).Select(j => new { j.OutputRoot, j.StagingId }).SingleAsync());

        // Results are final before staging is removed, so a crash in between costs nothing. Everything else
        // removes staging first.
        await store.ChangeAsync(async db =>
        {
            var job = await db.Jobs.Include(j => j.Placements).Include(j => j.Folder).SingleAsync(j => j.Id == jobId);
            if (job.State != JobState.Extracting)
            {
                return; // Already ended; an error came afterwards.
            }

            change(job);
            job.Placements.Clear();
        });

        if (place.OutputRoot is { } root && ExtractionRunner.DeleteStaging(root, place.StagingId))
        {
            await store.ChangeAsync(async db => (await db.Jobs.FindAsync(jobId))!.StagingMayExist = false);
        }
    }

    private async Task RunPostActionAsync(long jobId, bool resuming)
    {
        var job = await store.ReadAsync(db => db.Jobs.Include(j => j.Volumes).Include(j => j.Folder).SingleAsync(j => j.Id == jobId));
        if (!job.PostActionPending)
        {
            return;
        }

        var action = job.Folder?.PostAction ?? PostAction.Keep;
        var problem = postActions.Run(action, job.Directory, job.Volumes, job.Folder?.MoveToDirectory, resuming);
        await store.ChangeAsync(async db =>
        {
            var saved = (await db.Jobs.FindAsync(jobId))!;
            saved.PostActionPending = false;
            if (problem is not null)
            {
                saved.AddEvent(Now, $"The archive was left where it is: {problem}.", JobEventLevel.Warning);
            }
            else if (action != PostAction.Keep)
            {
                saved.AddEvent(Now, action == PostAction.Delete ? "Deleted the archive." : "Moved the archive.");
            }
        });

        if (problem is not null)
        {
            logger.LogWarning("The archive of job {JobId} was left where it is: {Problem}", jobId, problem);
        }
    }
}
