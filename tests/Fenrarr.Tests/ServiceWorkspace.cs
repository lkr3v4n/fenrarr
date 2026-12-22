using Fenrarr.Core;
using Fenrarr.Infrastructure;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Jobs;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Fenrarr.Tests;

/// <summary>The service's parts on a real database, with a clock that only moves when told to. "in" is watched.</summary>
public abstract class ServiceWorkspace : Workspace, IAsyncLifetime
{
    private ServiceProvider? _services;
    private InstanceLock? _instance;

    protected FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    protected IExtractor? Extractor { get; set; }

    protected ServiceSettings Settings { get; } = new() { FreeSpaceReserveBytes = 0 };

    protected FenrarrOptions Options => new() { ConfigPath = Path.Combine(Root, "config"), DataPath = Root };

    protected JobStore Store => Get<JobStore>();

    protected T Get<T>() where T : notnull => _services!.GetRequiredService<T>();

    public async ValueTask InitializeAsync() => await StartAsync();

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        SqliteConnection.ClearAllPools();
        Dispose();
        GC.SuppressFinalize(this);
    }

    protected async Task StartAsync()
    {
        _instance = InstanceLock.Acquire(Options.ConfigPath);
        var services = new ServiceCollection().AddLogging().AddSingleton<TimeProvider>(Time);
        if (Extractor is not null)
        {
            services.AddSingleton(Extractor);
        }

        _services = services.AddFenrarr(Options).BuildServiceProvider();
        await using var db = await Get<IDbContextFactory<FenrarrDbContext>>().CreateDbContextAsync();
        await DatabaseSetup.InitialiseAsync(db, _instance, Settings);
        await Get<JobRecovery>().RunAsync();
    }

    protected async Task StopAsync()
    {
        if (_services is not null)
        {
            await Get<JobScheduler>().StopAsync();
            await _services.DisposeAsync();
            _services = null;
        }

        _instance?.Dispose();
    }

    protected async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    protected string Dir(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>Watches a directory and takes the baseline of what is already there.</summary>
    protected async Task<WatchedFolder> WatchAsync(Action<WatchedFolder>? configure = null, string? path = null, params string[] passwords)
    {
        var folder = new WatchedFolder { Path = path ?? In, OutputLocation = OutputLocation.ChosenDirectory, OutputDirectory = Out };
        configure?.Invoke(folder);
        Assert.Null(await Get<FolderService>().AddAsync(folder, passwords));
        await ScanAsync();
        return folder;
    }

    protected async Task ScanAsync()
    {
        foreach (var folder in await Store.EnabledFoldersAsync())
        {
            await Get<JobScanner>().ScanAsync(folder);
        }
    }

    /// <summary>Two scans with the whole stability period in between.</summary>
    protected async Task SettleAsync()
    {
        await ScanAsync();
        Time.Advance(TimeSpan.FromSeconds(31));
        await ScanAsync();
    }

    protected async Task RunQueuedAsync()
    {
        while (await Store.ReadAsync(db => db.Jobs.AnyAsync(j => j.State == JobState.Queued)))
        {
            await Get<JobScheduler>().StartReadyAsync();
            await Get<JobScheduler>().WhenIdleAsync();
        }
    }

    protected async Task SettleAndRunAsync()
    {
        await SettleAsync();
        await RunQueuedAsync();
    }

    protected Task<List<Job>> JobsAsync() =>
        Store.ReadAsync(db => db.Jobs.Include(j => j.Events).Include(j => j.Volumes).Include(j => j.Placements).AsSplitQuery().OrderBy(j => j.Id).ToListAsync());

    protected async Task<Job> OnlyJobAsync() => Assert.Single(await JobsAsync());

    protected async Task<Job> AssertJobAsync(JobState state)
    {
        var job = await OnlyJobAsync();
        Assert.True(state == job.State, $"Expected {state} but was {job.State}: {job.Message}");
        return job;
    }

    protected void AddSimpleZip(string name = "a.zip") => AddZip(name, zip => AddEntry(zip, "file.txt", name));
}
