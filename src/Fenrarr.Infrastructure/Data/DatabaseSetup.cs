using Fenrarr.Core;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Data;

/// <summary>Held for the life of the process, so that two instances never share one configuration folder.</summary>
public sealed class InstanceLock : IDisposable
{
    private readonly FileStream _file;

    private InstanceLock(FileStream file) => _file = file;

    public static InstanceLock Acquire(string configPath)
    {
        Directory.CreateDirectory(configPath);
        var path = Path.Combine(configPath, "fenrarr.lock");
        try
        {
            return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"Could not lock '{path}'. Is another Fenrarr using this folder?", ex);
        }
    }

    public void Dispose() => _file.Dispose();
}

public static class DatabaseSetup
{
    /// <summary>Creates or migrates the database.</summary>
    /// <param name="instance">Proof that no other instance can be migrating.</param>
    /// <param name="defaults">Settings to store when the database has none yet.</param>
    public static async Task<ServiceSettings> InitialiseAsync(FenrarrDbContext db, InstanceLock instance, ServiceSettings defaults)
    {
        ArgumentNullException.ThrowIfNull(instance);

        // EF only does this for a database file that it creates itself, and the query below already creates it.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL");

        // EF waits forever for this lock if an earlier process was killed while migrating.
        var hasLockTable = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .SingleAsync() > 0;
        if (hasLockTable)
        {
            await db.Database.ExecuteSqlAsync($"DELETE FROM __EFMigrationsLock");
        }

        await db.Database.MigrateAsync();

        if (await db.Settings.SingleOrDefaultAsync() is { } existing)
        {
            return existing;
        }

        if (defaults.Validate() is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        db.Settings.Add(defaults);
        await db.SaveChangesAsync();
        return defaults;
    }
}
