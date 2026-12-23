using Fenrarr.Core;
using Fenrarr.Infrastructure;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Web.Services;

/// <summary>Lets a test supply a watcher that fails on demand.</summary>
internal class WatcherFactory
{
    public virtual FileSystemWatcher Create(string path) => new(path);
}

/// <summary>
/// Turns file events into early scans. Events are only a hint: on Unraid they can be missing altogether, and the
/// periodic rescan finds everything without them.
/// </summary>
internal sealed class WatcherService(
    FenrarrOptions options, JobStore store, ScanRequests requests, WatcherFactory factory, ILogger<WatcherService> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>Keeps a watcher that fails again and again from causing constant rescans.</summary>
    private static readonly TimeSpan RestartDelay = TimeSpan.FromSeconds(1);

    private readonly Dictionary<int, Watch> _watches = [];
    private readonly AsyncSignal _failed = new();

    private sealed record Watch(FileSystemWatcher Watcher, string Path, bool Recursive)
    {
        public volatile bool Failed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.UseWatcher)
        {
            logger.LogInformation("File events are turned off. New archives are found by the periodic rescan");
            return;
        }

        try
        {
            while (true)
            {
                try
                {
                    await RefreshAsync();
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Could not update the folder watchers. Trying again later");
                }

                if (await _failed.WaitAsync(CheckInterval, stoppingToken))
                {
                    await Task.Delay(RestartDelay, stoppingToken);
                }
            }
        }
        finally
        {
            foreach (var watch in _watches.Values)
            {
                watch.Watcher.Dispose();
            }
        }
    }

    /// <summary>Starts watchers for new folders, and replaces those that failed or no longer match.</summary>
    private async Task RefreshAsync()
    {
        var folders = (await store.EnabledFoldersAsync()).ToDictionary(f => f.Id);
        foreach (var (id, watch) in _watches.ToList())
        {
            if (watch.Failed || !folders.TryGetValue(id, out var folder) || folder.Path != watch.Path || folder.Recursive != watch.Recursive)
            {
                watch.Watcher.Dispose();
                _watches.Remove(id);
            }
        }

        foreach (var folder in folders.Values.Where(f => !_watches.ContainsKey(f.Id)))
        {
            if (TryStart(folder) is { } watch)
            {
                _watches[folder.Id] = watch;
                requests.Add(folder.Id, null); // Covers whatever happened while nothing was watching.
            }
        }
    }

    private Watch? TryStart(WatchedFolder folder)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = factory.Create(folder.Path);
            watcher.IncludeSubdirectories = folder.Recursive;
            watcher.InternalBufferSize = 64 * 1024;
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite;
            var watch = new Watch(watcher, folder.Path, folder.Recursive);
            watcher.Created += (_, e) => OnChange(folder, e.FullPath, mayBeDirectory: true);
            watcher.Renamed += (_, e) => OnChange(folder, e.FullPath, mayBeDirectory: true);
            watcher.Changed += (_, e) => OnChange(folder, e.FullPath, mayBeDirectory: false);
            watcher.Error += (_, e) =>
            {
                logger.LogWarning("File events for {Folder} were lost: {Reason}. Rescanning", folder.Path, e.GetException().Message);
                watch.Failed = true;
                requests.Add(folder.Id, null);
                _failed.Set();
            };
            watcher.EnableRaisingEvents = true;
            return watch;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
            logger.LogWarning("Cannot watch {Folder}: {Reason}. The periodic rescan still covers it", folder.Path, ex.Message);
            return null;
        }
    }

    private void OnChange(WatchedFolder folder, string path, bool mayBeDirectory)
    {
        if (path.Contains(EntryPathValidator.StagingFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (VolumeGrouper.IsVolume(Path.GetFileName(path)))
        {
            requests.Add(folder.Id, Path.GetDirectoryName(path));
        }
        else if (mayBeDirectory && folder.Recursive && Directory.Exists(path))
        {
            // A directory that was moved in brings files for which there are no events.
            requests.Add(folder.Id, null);
        }
    }
}
