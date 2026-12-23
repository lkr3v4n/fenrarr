using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

public sealed record HistoryFilter(JobState? State, int? FolderId, string? Name, DateTime? FromUtc, DateTime? ToUtc);

/// <summary>What the pages show.</summary>
public sealed class JobQueries(JobStore store)
{
    public Task<List<Job>> ActiveAsync(int limit) => store.ReadAsync(db => db.Jobs
        .Where(j => j.State == JobState.Extracting || j.State == JobState.Queued || j.State == JobState.WaitingForVolumes || j.State == JobState.Pending)
        .OrderBy(j => j.Id).Take(limit).Include(j => j.Folder).ToListAsync());

    public Task<Dictionary<JobState, int>> CountAsync() => store.ReadAsync(db => db.Jobs
        .GroupBy(j => j.State).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count));

    /// <summary>The latest results. Archives that were merely found when a folder was added are left out.</summary>
    public Task<List<Job>> RecentAsync(int limit) => store.ReadAsync(db => db.Jobs
        .Where(j => j.State == JobState.Completed || j.State == JobState.Failed || (j.State == JobState.Cancelled && j.CancelReason == CancelReason.User))
        .OrderByDescending(j => j.StateChangedUtc).ThenByDescending(j => j.Id).Take(limit).ToListAsync());

    public Task<(List<Job> Jobs, int Total)> HistoryAsync(HistoryFilter filter, int skip, int take) => store.ReadAsync(async db =>
    {
        var query = db.Jobs.AsQueryable();
        if (filter.State is { } state)
        {
            query = query.Where(j => j.State == state);
        }

        if (filter.FolderId is { } folder)
        {
            query = query.Where(j => j.FolderId == folder);
        }

        if (!string.IsNullOrWhiteSpace(filter.Name))
        {
            var name = filter.Name.Trim().ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Translated to SQL.
            query = query.Where(j => j.Name.ToLower().Contains(name));
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(j => j.StateChangedUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(j => j.StateChangedUtc < to);
        }

        return (await query.OrderByDescending(j => j.StateChangedUtc).ThenByDescending(j => j.Id).Skip(skip).Take(take).ToListAsync(),
            await query.CountAsync());
    });

    public Task<Job?> FindAsync(long id) => store.ReadAsync(db => db.Jobs
        .Include(j => j.Volumes.OrderBy(v => v.Index)).Include(j => j.Events.OrderBy(e => e.Id)).Include(j => j.Folder)
        .AsSplitQuery().SingleOrDefaultAsync(j => j.Id == id));
}
