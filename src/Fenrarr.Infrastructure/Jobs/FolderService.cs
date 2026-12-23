using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>One line of the password list: either a stored password that is kept, or a new one.</summary>
/// <remarks>A class rather than a record, so that no generated ToString can print the password.</remarks>
public sealed class PasswordEntry
{
    public int? StoredId { get; init; }

    public string NewValue { get; set; } = "";
}

public sealed class FolderService(
    JobStore store, DataRoot dataRoot, PasswordProtector protector, JobScheduler scheduler, ScanRequests scans, ScheduleSignal schedule, WatchSignal watch, TimeProvider time)
{
    public Task<List<WatchedFolder>> ListAsync() =>
        store.ReadAsync(db => db.Folders.Include(f => f.ProtectedPasswords).OrderBy(f => f.Path).ToListAsync());

    public Task<string?> AddAsync(WatchedFolder folder, IEnumerable<string> passwords) =>
        AddAsync(folder, [.. passwords.Select(p => new PasswordEntry { NewValue = p })]);

    /// <returns>Null on success, otherwise the problem.</returns>
    public async Task<string?> AddAsync(WatchedFolder folder, IReadOnlyList<PasswordEntry> passwords)
    {
        if (ResolvePaths(folder) is { } unusable)
        {
            return unusable;
        }

        folder.ProtectedPasswords = Protect(passwords, []);
        var problem = await store.ChangeAsync(async db =>
        {
            if (FolderRules.Validate(folder, await db.Folders.AsNoTracking().ToListAsync(), dataRoot.FullPath) is { } invalid)
            {
                return invalid;
            }

            db.Folders.Add(folder);
            return null;
        });

        if (problem is null)
        {
            Wake(folder.Id);
        }

        return problem;
    }

    /// <summary>Changes everything except the path, which is fixed so that the first-scan rule stays true.</summary>
    /// <returns>Null on success, otherwise the problem.</returns>
    public async Task<string?> UpdateAsync(WatchedFolder edited, IReadOnlyList<PasswordEntry> passwords)
    {
        if (ResolvePaths(edited) is { } unusable)
        {
            return unusable;
        }

        var problem = await store.ChangeAsync(async db =>
        {
            var folder = await db.Folders.Include(f => f.ProtectedPasswords).SingleOrDefaultAsync(f => f.Id == edited.Id);
            if (folder is null)
            {
                return "The folder is no longer watched.";
            }

            edited.Path = folder.Path;
            if (FolderRules.Validate(edited, await db.Folders.AsNoTracking().ToListAsync(), dataRoot.FullPath) is { } invalid)
            {
                return invalid;
            }

            // Subfolders that were never looked at get the same treatment as a new folder.
            folder.BaselineTaken &= folder.Recursive || !edited.Recursive;
            folder.Enabled = edited.Enabled;
            folder.Recursive = edited.Recursive;
            folder.OutputLocation = edited.OutputLocation;
            folder.OutputDirectory = edited.OutputDirectory;
            folder.SubfolderPerArchive = edited.SubfolderPerArchive;
            folder.ConcurrencyLimit = edited.ConcurrencyLimit;
            folder.NestedDepth = edited.NestedDepth;
            folder.PostAction = edited.PostAction;
            folder.MoveToDirectory = edited.MoveToDirectory;

            var updated = Protect(passwords, folder.ProtectedPasswords);
            folder.ProtectedPasswords.Clear();
            folder.ProtectedPasswords.AddRange(updated);
            return null;
        });

        Wake(edited.Id);
        return problem;
    }

    public async Task SetEnabledAsync(int folderId, bool enabled)
    {
        await store.ChangeAsync(async db =>
        {
            if (await db.Folders.FindAsync(folderId) is { } folder)
            {
                folder.Enabled = enabled;
            }
        });
        Wake(folderId);
    }

    /// <summary>Stops watching. History is kept and no files are touched, except staging of a job that was running.</summary>
    public async Task RemoveAsync(int folderId)
    {
        await store.ChangeAsync(db => RemoveAsync(db, folderId));
        watch.Signal.Set();
    }

    private async Task RemoveAsync(FenrarrDbContext db, int folderId)
    {
        if (await db.Folders.FindAsync(folderId) is not { } folder)
        {
            return;
        }

        foreach (var job in await db.Jobs.Where(j => j.FolderId == folderId).ToListAsync())
        {
            job.ArchivePresent = false; // Watching the folder again starts from a new baseline.
            if (job.State == JobState.Extracting)
            {
                scheduler.Cancel(job.Id);
            }
            else if (Job.IsActive(job.State))
            {
                job.CancelReason = CancelReason.User;
                job.ChangeState(JobState.Cancelled, time.GetUtcNow().UtcDateTime, "The folder is no longer watched.");
            }
        }

        db.Folders.Remove(folder);
    }

    public void ScanNow(int folderId) => scans.Add(folderId, null);

    private void Wake(int folderId)
    {
        scans.Add(folderId, null);
        schedule.Signal.Set();
        watch.Signal.Set();
    }

    private static string? ResolvePaths(WatchedFolder folder)
    {
        foreach (var path in new[] { folder.Path, Used(folder.OutputLocation == OutputLocation.ChosenDirectory, folder.OutputDirectory), Used(folder.PostAction == PostAction.Move, folder.MoveToDirectory) }
            .Where(p => !string.IsNullOrEmpty(p)))
        {
            if (!Path.IsPathFullyQualified(path!) || !Directory.Exists(path))
            {
                return $"'{path}' is not an existing directory.";
            }
        }

        folder.Path = DataRoot.Resolve(folder.Path);
        folder.OutputDirectory = ResolveOrNull(Used(folder.OutputLocation == OutputLocation.ChosenDirectory, folder.OutputDirectory));
        folder.MoveToDirectory = ResolveOrNull(Used(folder.PostAction == PostAction.Move, folder.MoveToDirectory));
        return null;
    }

    /// <summary>A directory left over from another choice in the form is dropped.</summary>
    private static string? Used(bool used, string? path) => used ? path : null;

    private static string? ResolveOrNull(string? path) => string.IsNullOrEmpty(path) ? null : DataRoot.Resolve(path);

    private List<FolderPassword> Protect(IReadOnlyList<PasswordEntry> entries, List<FolderPassword> stored) =>
        [.. entries
            .Select(e => e.StoredId is { } id
                ? stored.SingleOrDefault(s => s.Id == id)?.ProtectedValue
                : e.NewValue.Length > 0 ? protector.Protect(e.NewValue) : null)
            .OfType<string>()
            .Select((value, i) => new FolderPassword { Order = i, ProtectedValue = value })];
}
