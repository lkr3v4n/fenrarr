using System.Collections.Concurrent;

namespace Fenrarr.Infrastructure.Jobs;

/// <summary>What the last look at each folder found.</summary>
public sealed class FolderStatus(TimeProvider time)
{
    private readonly ConcurrentDictionary<int, (DateTime AtUtc, string? Problem)> _last = new();

    public void Report(int folderId, string? problem) => _last[folderId] = (time.GetUtcNow().UtcDateTime, problem);

    /// <summary>Null when the folder has not been scanned since the start.</summary>
    public (DateTime AtUtc, string? Problem)? Get(int folderId) => _last.TryGetValue(folderId, out var last) ? last : null;
}
