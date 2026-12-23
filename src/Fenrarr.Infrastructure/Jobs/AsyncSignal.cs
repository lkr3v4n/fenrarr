namespace Fenrarr.Infrastructure.Jobs;

/// <summary>Wakes one waiting loop. Several calls to <see cref="Set"/> before it wakes count as one.</summary>
public sealed class AsyncSignal : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Set()
    {
        try
        {
            _semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already set.
        }
    }

    /// <returns>False when the timeout passed first.</returns>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _semaphore.WaitAsync(timeout, cancellationToken);

    public void Dispose() => _semaphore.Dispose();
}

/// <summary>Tells the scheduler that a job may be ready or a slot may be free.</summary>
public sealed class ScheduleSignal
{
    public AsyncSignal Signal { get; } = new();
}

/// <summary>Tells the watchers that the list of folders changed, or that one of them failed.</summary>
public sealed class WatchSignal
{
    public AsyncSignal Signal { get; } = new();
}

/// <summary>Collects reasons to scan before the next periodic rescan.</summary>
public sealed class ScanRequests
{
    private readonly Lock _lock = new();
    private HashSet<(int FolderId, string? Directory)> _requests = [];

    public AsyncSignal Signal { get; } = new();

    /// <param name="directory">Null for the whole folder.</param>
    public void Add(int folderId, string? directory)
    {
        lock (_lock)
        {
            _requests.Add((folderId, directory));
        }

        Signal.Set();
    }

    /// <returns>Per folder, the directories to look at, or null for all of it.</returns>
    public Dictionary<int, IReadOnlyCollection<string>?> Take()
    {
        lock (_lock)
        {
            var taken = _requests;
            _requests = [];
            return taken.GroupBy(r => r.FolderId).ToDictionary(
                g => g.Key,
                g => g.Any(r => r.Directory is null) ? null : (IReadOnlyCollection<string>)[.. g.Select(r => r.Directory!)]);
        }
    }
}
