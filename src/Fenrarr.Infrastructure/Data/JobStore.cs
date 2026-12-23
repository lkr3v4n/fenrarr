using Fenrarr.Core;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Data;

/// <summary>
/// The only way to change the database. Changes run one at a time, so a state that was just read cannot be changed
/// by another service before it is saved. Do no file access inside a change.
/// </summary>
public sealed class JobStore(IDbContextFactory<FenrarrDbContext> factory) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised after every saved change, on the thread that made it. Handlers must return at once.</summary>
    public event Action? Changed;

    public async Task<T> ChangeAsync<T>(Func<FenrarrDbContext, Task<T>> change)
    {
        // Not cancellable on purpose: a job's outcome must be saved even during shutdown.
        await _gate.WaitAsync();
        var changed = false;
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            var result = await change(db);
            changed = await db.SaveChangesAsync() > 0;
            return result;
        }
        finally
        {
            _gate.Release();
            if (changed)
            {
                Changed?.Invoke();
            }
        }
    }

    public Task ChangeAsync(Func<FenrarrDbContext, Task> change) => ChangeAsync(async db =>
    {
        await change(db);
        return true;
    });

    public async Task<T> ReadAsync<T>(Func<FenrarrDbContext, Task<T>> read)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await read(db);
    }

    public Task<ServiceSettings> SettingsAsync() => ReadAsync(db => db.Settings.SingleAsync());

    public Task<List<WatchedFolder>> EnabledFoldersAsync() =>
        ReadAsync(db => db.Folders.Where(f => f.Enabled).OrderBy(f => f.Id).ToListAsync());

    public void Dispose() => _gate.Dispose();
}
