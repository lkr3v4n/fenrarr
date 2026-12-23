using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Compares what is on disk with the known jobs, and moves jobs up to the point where they are queued.</summary>
public sealed class JobScanner(
    JobStore store, DataRoot dataRoot, StabilityTracker stability, ScheduleSignal schedule, FolderStatus status, TimeProvider time, ILogger<JobScanner> logger)
{
    private sealed record Found(string Directory, ArchiveSet Set, List<VolumeFile> Files, string Fingerprint)
    {
        public (string, string) Key => (Directory, Set.Key);

        public string StabilityKey => $"{Directory}\0{Set.Key}";
    }

    private sealed record Known(
        long Id, string Directory, string SetKey, string Fingerprint, JobState State, CancelReason CancelReason, bool HoldSet, DateTime? WaitingSince, bool ArchivePresent);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <param name="only">Directories to look at, or null for the whole folder.</param>
    public async Task ScanAsync(WatchedFolder folder, IReadOnlyCollection<string>? only = null)
    {
        only = folder.BaselineTaken ? only : null;
        var startedUtc = Now;
        if (ReadFolder(folder, only) is not { } listing)
        {
            return;
        }

        // Read after the listing: results are recorded before they are moved into place, so any that were listed are here.
        var produced = await store.ReadAsync(db => db.ProducedArchives.ToDictionaryAsync(p => (p.Path, p.Size, p.ModifiedTicks), p => p.Id));
        var seenProduced = new HashSet<long>();
        var volumes = new List<FoundVolume>();
        foreach (var volume in listing.Volumes)
        {
            if (produced.TryGetValue((Path.Combine(volume.Directory, volume.File.Name), volume.File.Size, volume.File.ModifiedTicks), out var id))
            {
                seenProduced.Add(id);
            }
            else
            {
                volumes.Add(volume);
            }
        }

        var found = volumes.GroupBy(v => v.Directory, PathRules.Comparer).SelectMany(Group).ToList();
        var settings = await store.SettingsAsync();
        var settled = await store.ChangeAsync(db => ApplyAsync(db, folder.Id, found, settings, d => WasListed(folder, only, listing, d)));

        if (only is null)
        {
            await ForgetProducedAsync(folder, listing, seenProduced, startedUtc);
        }

        // Checking for a missing last volume reads the archive, so it is done only for jobs that are about to be queued.
        foreach (var (jobId, archive) in settled)
        {
            await SettleAsync(jobId, archive);
        }
    }

    private FolderListing? ReadFolder(WatchedFolder folder, IReadOnlyCollection<string>? only)
    {
        try
        {
            if (!Directory.Exists(folder.Path) || !dataRoot.Contains(folder.Path))
            {
                status.Report(folder.Id, "The folder is missing or leads outside the data root.");
                logger.LogWarning("Folder {Folder} is missing or leads outside the data root. It will be tried again", folder.Path);
                return null;
            }

            if (only is null)
            {
                var all = FolderListing.Read(folder.Path, folder.Recursive);
                foreach (var directory in all.Unreadable)
                {
                    logger.LogWarning("Cannot read {Directory}", SafeText.Printable(directory));
                }

                status.Report(folder.Id, all.Unreadable.Count == 0 ? null : $"{all.Unreadable.Count} subfolder(s) cannot be read.");
                return all;
            }

            var volumes = new List<FoundVolume>();
            var unreadable = new List<string>();
            foreach (var directory in only.Where(d => IsScannable(folder, d) && Directory.Exists(d)))
            {
                try
                {
                    volumes.AddRange(FolderListing.Read(directory, recursive: false).Volumes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unreadable.Add(directory);
                }
            }

            return new(volumes, unreadable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Report(folder.Id, "The folder cannot be read.");
            logger.LogWarning("Cannot read folder {Folder}: {Reason}. It will be tried again", folder.Path, ex.Message);
            return null;
        }
    }

    private static bool IsScannable(WatchedFolder folder, string directory) =>
        PathRules.IsInside(folder.Path, directory)
        && (folder.Recursive || directory.Equals(folder.Path, PathRules.Comparison))
        && !Path.GetRelativePath(folder.Path, directory).Split(Path.DirectorySeparatorChar)
            .Contains(EntryPathValidator.StagingFolderName, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the absence of a file in this directory means that the file is gone.</summary>
    private static bool WasListed(WatchedFolder folder, IReadOnlyCollection<string>? only, FolderListing listing, string directory) =>
        (only is null || only.Contains(directory, PathRules.Comparer))
        && PathRules.IsInside(folder.Path, directory)
        && !listing.Unreadable.Any(u => PathRules.IsInside(u, directory));

    private static IEnumerable<Found> Group(IGrouping<string, FoundVolume> directory)
    {
        var files = directory.ToDictionary(v => v.File.Name, v => v.File);
        return VolumeGrouper.Group(files.Keys).Select(set =>
        {
            var ordered = set.Volumes.Select(name => files[name]).ToList();
            return new Found(directory.Key, set, ordered, ArchiveFingerprint.Compute(directory.Key, ordered));
        });
    }

    /// <returns>Pending jobs that have stopped changing.</returns>
    private async Task<List<(long, Found)>> ApplyAsync(
        FenrarrDbContext db, int folderId, List<Found> found, ServiceSettings settings, Func<string, bool> wasListed)
    {
        var settled = new List<(long, Found)>();
        var folder = await db.Folders.FindAsync(folderId);
        if (folder is not { Enabled: true })
        {
            return settled;
        }

        var all = await db.Jobs.Where(j => j.FolderId == folderId)
                .Select(j => new Known(j.Id, j.Directory, j.SetKey, j.Fingerprint, j.State, j.CancelReason, j.HoldSet,
                    j.State == JobState.WaitingForVolumes ? j.StateChangedUtc : null, j.ArchivePresent))
                .ToListAsync();
        var latest = all
            .GroupBy(j => (j.Directory, j.SetKey))
            .ToDictionary(g => g.Key, g => g.MaxBy(j => j.Id)!);

        foreach (var archive in found)
        {
            if (!latest.TryGetValue(archive.Key, out var known))
            {
                db.Jobs.Add(Create(folderId, archive, alreadyPresent: !folder.BaselineTaken));
            }
            else if (Job.IsActive(known.State))
            {
                if (await UpdateActiveAsync(db, known, archive, settings))
                {
                    settled.Add((known.Id, archive));
                }
            }
            else if (ShouldStartAgain(known, archive))
            {
                db.Jobs.Add(Create(folderId, archive, alreadyPresent: false));
            }
        }

        var present = found.Select(f => f.Key).ToHashSet();
        foreach (var gone in latest.Values.Where(k => !present.Contains((k.Directory, k.SetKey)) && wasListed(k.Directory)))
        {
            if (gone.State is JobState.Pending or JobState.WaitingForVolumes or JobState.Queued)
            {
                var job = await db.Jobs.FindAsync(gone.Id);
                job!.CancelReason = CancelReason.Removed;
                job.ChangeState(JobState.Cancelled, Now, "The archive is no longer there.");
            }
            else if (gone.HoldSet)
            {
                (await db.Jobs.FindAsync(gone.Id))!.HoldSet = false;
            }
        }

        // Directories that are skipped because of the recursive setting may still hold their archives.
        bool IsCovered(string directory) => folder.Recursive || directory.Equals(folder.Path, PathRules.Comparison);
        foreach (var known in all.Where(k => IsCovered(k.Directory) && wasListed(k.Directory)))
        {
            var isPresent = latest[(known.Directory, known.SetKey)].Id == known.Id && present.Contains((known.Directory, known.SetKey));
            if (isPresent != known.ArchivePresent)
            {
                (await db.Jobs.FindAsync(known.Id))!.ArchivePresent = isPresent;
            }
        }

        folder.BaselineTaken = true;
        return settled;
    }

    private static bool ShouldStartAgain(Known known, Found archive) =>
        known.CancelReason == CancelReason.Removed || (known.Fingerprint != archive.Fingerprint && !known.HoldSet);

    private Job Create(int folderId, Found archive, bool alreadyPresent)
    {
        var job = new Job
        {
            FolderId = folderId,
            Directory = archive.Directory,
            SetKey = archive.Set.Key,
            Name = archive.Set.Name,
            Format = archive.Set.Format,
            Fingerprint = archive.Fingerprint,
            Volumes = ToVolumes(archive),
            CreatedUtc = Now,
            StateChangedUtc = Now,
        };
        job.AddEvent(Now, $"Found {archive.Files.Count} file(s).");
        if (alreadyPresent)
        {
            job.CancelReason = CancelReason.AlreadyPresent;
            job.ChangeState(JobState.Cancelled, Now, "Already present when the folder was added.");
        }
        else
        {
            logger.LogInformation("Found archive {Archive} in {Directory}", SafeText.Printable(job.Name), SafeText.Printable(job.Directory));
            stability.IsStable(archive.StabilityKey, archive.Fingerprint, TimeSpan.MaxValue); // Starts the clock.
        }

        return job;
    }

    /// <returns>True when a pending job is ready for its final checks.</returns>
    private async Task<bool> UpdateActiveAsync(FenrarrDbContext db, Known known, Found archive, ServiceSettings settings)
    {
        if (known.State == JobState.Extracting)
        {
            return false; // Whatever changed is compared again once the job has ended.
        }

        if (known.Fingerprint != archive.Fingerprint)
        {
            var job = await db.Jobs.Include(j => j.Volumes).SingleAsync(j => j.Id == known.Id);
            job.Fingerprint = archive.Fingerprint;
            job.Volumes.Clear();
            job.Volumes.AddRange(ToVolumes(archive));
            if (job.State != JobState.Pending)
            {
                job.ChangeState(JobState.Pending, Now, "The files changed.");
            }

            stability.IsStable(archive.StabilityKey, archive.Fingerprint, TimeSpan.MaxValue);
            return false;
        }

        if (known.WaitingSince is { } since && Now - since >= settings.MissingVolumeTimeout)
        {
            var job = await db.Jobs.FindAsync(known.Id);
            job!.Result = ExtractionStatus.MissingVolume;
            job.ChangeState(JobState.Failed, Now, "Gave up waiting for a missing volume. It is tried again if the files change.", JobEventLevel.Error);
            return false;
        }

        return known.State == JobState.Pending && stability.IsStable(archive.StabilityKey, archive.Fingerprint, settings.StabilityPeriod);
    }

    private static List<JobVolume> ToVolumes(Found archive) =>
        [.. archive.Files.Select((f, i) => new JobVolume { Index = i, FileName = f.Name, Size = f.Size, ModifiedTicks = f.ModifiedTicks })];

    private async Task SettleAsync(long jobId, Found archive)
    {
        var missing = archive.Set.MissingVolumes.Count > 0
            ? SafeText.Printable(string.Join(", ", archive.Set.MissingVolumes.Take(10)))
            : null;
        if (missing is null && archive.Set is { Format: ArchiveFormat.Rar, UnsupportedReason: null })
        {
            try
            {
                missing = RarVolumeInspector.SaysAnotherVolumeFollows(Path.Combine(archive.Directory, archive.Set.Volumes[^1]))
                    ? "the last volume"
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // Still in use or just removed. The next scan decides.
            }
        }

        var queued = await store.ChangeAsync(async db =>
        {
            var job = await db.Jobs.FindAsync(jobId);
            if (job is not { State: JobState.Pending } || job.Fingerprint != archive.Fingerprint)
            {
                return false;
            }

            if (archive.Set.UnsupportedReason is { } reason)
            {
                job.Result = ExtractionStatus.Unsupported;
                job.ChangeState(JobState.Failed, Now, reason, JobEventLevel.Error);
            }
            else if (missing is not null)
            {
                job.ChangeState(JobState.WaitingForVolumes, Now, $"Waiting for {missing}.");
            }
            else
            {
                job.ChangeState(JobState.Queued, Now, "Ready.");
            }

            return job.State == JobState.Queued;
        });

        stability.Forget(archive.StabilityKey);
        if (queued)
        {
            schedule.Signal.Set();
        }
    }

    /// <summary>Drops records of extracted archives that are gone or changed.</summary>
    private Task ForgetProducedAsync(WatchedFolder folder, FolderListing listing, HashSet<long> seen, DateTime startedUtc) =>
        store.ChangeAsync(async db =>
        {
            // A job that ended after the listing began may have placed files that the listing could not see.
            var candidates = await db.ProducedArchives
                .Where(p => db.Jobs.Any(j => j.Id == p.JobId && j.StateChangedUtc < startedUtc
                    && (j.State == JobState.Completed || j.State == JobState.Failed || j.State == JobState.Cancelled)))
                .ToListAsync();
            db.ProducedArchives.RemoveRange(candidates.Where(p =>
                !seen.Contains(p.Id) && WasListed(folder, null, listing, Path.GetDirectoryName(p.Path)!)));
        });
}
