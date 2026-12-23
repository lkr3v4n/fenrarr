using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Fenrarr.Infrastructure.Jobs;
using Fenrarr.Web.Security;
using Fenrarr.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fenrarr.Tests;

/// <summary>What the pages do through the services.</summary>
public class ManagementTests : ServiceWorkspace
{
    private FolderService Folders => Get<FolderService>();

    private async Task<WatchedFolder> StoredAsync() => Assert.Single(await Folders.ListAsync());

    [Fact]
    public async Task Editing_keeps_reorders_and_replaces_passwords()
    {
        await WatchAsync(passwords: ["one", "two"]);
        var folder = await StoredAsync();
        var stored = folder.ProtectedPasswords.OrderBy(p => p.Order).ToList();
        folder.PostAction = PostAction.Delete;
        folder.Path = Root; // Must be ignored.
        Assert.Null(await Folders.UpdateAsync(folder,
            [new() { StoredId = stored[1].Id }, new() { NewValue = "three" }, new() { NewValue = "" }, new() { StoredId = 999 }]));

        var saved = await StoredAsync();
        Assert.Equal(DataRoot.Resolve(In), saved.Path);
        Assert.Equal(PostAction.Delete, saved.PostAction);
        Assert.Equal(["two", "three"], saved.ProtectedPasswords.OrderBy(p => p.Order).Select(p => Get<PasswordProtector>().TryUnprotect(p.ProtectedValue)));

        saved.NestedDepth = 9;
        Assert.NotNull(await Folders.UpdateAsync(saved, []));
        Assert.Equal(2, (await StoredAsync()).ProtectedPasswords.Count);
    }

    [Fact]
    public async Task Turning_a_folder_off_holds_its_jobs_until_it_is_on_again()
    {
        var folder = await WatchAsync();
        AddSimpleZip("a.zip");
        await SettleAsync();
        await Folders.SetEnabledAsync(folder.Id, false);
        await Get<JobScheduler>().StartReadyAsync();
        await AssertJobAsync(JobState.Queued);

        AddSimpleZip("b.zip");
        await SettleAsync();
        await AssertJobAsync(JobState.Queued);

        await Folders.SetEnabledAsync(folder.Id, true);
        await SettleAndRunAsync();
        Assert.Equal([JobState.Completed, JobState.Completed], (await JobsAsync()).Select(j => j.State));
    }

    [Fact]
    public async Task Removing_a_folder_cancels_its_jobs_and_touches_no_files()
    {
        var folder = await WatchAsync(f => f.PostAction = PostAction.Delete);
        AddSimpleZip("a.zip");
        await SettleAndRunAsync();
        AddSimpleZip("b.zip");
        AddSimpleZip("c.zip");
        await SettleAsync();
        await Folders.RemoveAsync(folder.Id);
        await Get<JobScheduler>().StartReadyAsync();

        Assert.Equal([JobState.Completed, JobState.Cancelled, JobState.Cancelled], (await JobsAsync()).Select(j => j.State));
        Assert.All(await JobsAsync(), j => Assert.Null(j.FolderId));
        Assert.Equal(["b.zip", "c.zip"], Names(In));
        Assert.Equal(["a"], Names(Out));

        await WatchAsync(); // Starts from a new baseline.
        await SettleAndRunAsync();
        Assert.Equal(["a"], Names(Out));
    }

    [Fact]
    public async Task Including_subfolders_later_does_not_extract_what_was_already_there()
    {
        await WatchAsync(f => f.Recursive = false);
        File.Copy(Fixture("plain.zip"), Path.Combine(Dir("in/sub"), "old.zip"));
        await SettleAndRunAsync();
        var folder = await StoredAsync();
        folder.Recursive = true;
        Assert.Null(await Folders.UpdateAsync(folder, []));
        await SettleAndRunAsync();
        Assert.Equal(CancelReason.AlreadyPresent, (await AssertJobAsync(JobState.Cancelled)).CancelReason);

        File.Copy(Fixture("plain.zip"), Path.Combine(In, "sub", "new.zip"));
        await SettleAndRunAsync();
        Assert.Equal(["new"], Names(Out));
    }

    [Fact]
    public async Task History_is_removed_only_when_old_and_no_longer_needed()
    {
        await WatchAsync(f => f.OutputLocation = OutputLocation.BesideArchive);
        AddSimpleZip("present.zip");
        AddSimpleZip("gone.zip");
        AddZip("nested.zip", zip => AddEntry(zip, "inner.zip")); // Its result still holds an archive.
        await SettleAndRunAsync();
        File.Delete(Path.Combine(In, "gone.zip"));
        File.Delete(Path.Combine(In, "nested.zip"));
        await ScanAsync();

        var cleaner = Get<HistoryCleaner>();
        Time.Advance(TimeSpan.FromDays(89));
        Assert.Equal(0, await cleaner.CleanAsync());
        Time.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, await cleaner.CleanAsync());
        Assert.Equal(["nested", "present"], (await JobsAsync()).Select(j => j.Name).Order());

        await SettleAndRunAsync(); // Nothing that was forgotten comes back.
        Assert.Equal(2, (await JobsAsync()).Count);

        Directory.Delete(Path.Combine(In, "nested"), recursive: true);
        await ScanAsync();
        Assert.Equal(1, await cleaner.CleanAsync());
        await AssertJobAsync(JobState.Completed);
    }

    [Fact]
    public async Task History_can_be_kept_forever()
    {
        var settings = await Get<SettingsService>().GetAsync();
        settings.HistoryRetentionDays = 0;
        Assert.Null(await Get<SettingsService>().SaveAsync(settings));
        await WatchAsync();
        AddSimpleZip();
        await SettleAndRunAsync();
        File.Delete(Path.Combine(In, "a.zip"));
        await ScanAsync();
        Time.Advance(TimeSpan.FromDays(4000));
        Assert.Equal(0, await Get<HistoryCleaner>().CleanAsync());
    }

    [Fact]
    public async Task History_filters_combine()
    {
        var folder = await WatchAsync();
        AddSimpleZip("Alpha_1.zip");
        AddSimpleZip("beta.zip");
        AddBytes("alpha-bad.zip", [1]);
        await SettleAndRunAsync();
        async Task<string[]> Find(HistoryFilter filter) => [.. (await Get<JobQueries>().HistoryAsync(filter, 0, 10)).Jobs.Select(j => j.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(["Alpha_1", "alpha-bad"], await Find(new(null, null, "ALPHA", null, null)));
        Assert.Equal(["Alpha_1"], await Find(new(JobState.Completed, folder.Id, "a_", null, null)));
        Assert.Empty(await Find(new(null, folder.Id + 1, null, null, null)));
        Assert.Empty(await Find(new(null, null, null, Time.GetUtcNow().UtcDateTime.AddDays(1), null)));
        Assert.Empty(await Find(new(null, null, "%", null, null)));
    }

    [Fact]
    public void Directory_browser_stays_inside_the_data_root()
    {
        Dir("in/movies");
        var browser = Get<DirectoryBrowser>();
        var top = browser.List(null);
        Assert.Null(top.Parent);
        Assert.Contains("in", top.Names);
        var inner = browser.List(Path.Combine(top.Path, "in"));
        Assert.Equal(["movies"], inner.Names);
        Assert.Equal(top.Path, inner.Parent);

        foreach (var bad in new[] { Path.Combine(top.Path, ".."), Path.Combine(top.Path, "in", "..", ".."), Path.GetPathRoot(top.Path)!, "relative", "a\0b", top.Path + "-other" })
        {
            var refused = browser.List(bad);
            Assert.NotNull(refused.Problem);
            Assert.Empty(refused.Names);
        }
    }

    [Fact]
    public void Directory_browser_hides_links_that_lead_outside()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating links on Windows needs extra rights. Covered by the Linux run.");
        }

        Dir("in/real");
        Directory.CreateSymbolicLink(Path.Combine(In, "inside"), Path.Combine(In, "real"));
        Directory.CreateSymbolicLink(Path.Combine(In, "outside"), "/etc");
        var browser = Get<DirectoryBrowser>();
        Assert.Equal(["inside", "real"], browser.List(In).Names);
        Assert.NotNull(browser.List(Path.Combine(In, "outside")).Problem);
    }

    [Fact]
    public void Throttle_forgets_after_a_minute_and_has_an_overall_limit()
    {
        var throttle = new LoginThrottle(Time);
        for (var i = 0; i < LoginThrottle.PerAddress; i++)
        {
            Assert.False(throttle.IsBlocked("a"));
            throttle.Fail("a");
        }

        Assert.True(throttle.IsBlocked("a"));
        Assert.False(throttle.IsBlocked("b"));
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(throttle.IsBlocked("a"));

        for (var i = 0; i < LoginThrottle.Overall; i++)
        {
            throttle.Fail($"{i}");
        }

        Assert.True(throttle.IsBlocked("new"));
    }

    [Fact]
    public async Task Database_from_the_previous_version_is_upgraded_without_losing_history()
    {
        await using var instance = new FenrarrDbContext(
            (DbContextOptions<FenrarrDbContext>)new DbContextOptionsBuilder<FenrarrDbContext>().UseSqlite($"Data Source={Path.Combine(Root, "old.db")}").Options);
        await instance.GetService<IMigrator>().MigrateAsync("Initial", TestContext.Current.CancellationToken);
        var columns = await instance.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Jobs') WHERE \"notnull\" = 1 AND pk = 0")
            .ToListAsync(TestContext.Current.CancellationToken);
        var values = columns.Select(c => c switch
        {
            "State" => "'Completed'",
            "CancelReason" => "'None'",
            "Format" => "'Zip'",
            "CreatedUtc" or "StateChangedUtc" => "'2026-01-01 00:00:00'",
            "StagingId" => "'00000000-0000-0000-0000-000000000000'",
            "Directory" or "SetKey" or "Name" or "Fingerprint" => "'x'",
            _ => "0",
        });
#pragma warning disable EF1002 // Built from the schema above.
        await instance.Database.ExecuteSqlRawAsync(
            $"INSERT INTO Jobs ({string.Join(',', columns.Select(c => $"\"{c}\""))}) VALUES ({string.Join(',', values)})", TestContext.Current.CancellationToken);
#pragma warning restore EF1002

        await instance.Database.MigrateAsync(TestContext.Current.CancellationToken);
        Assert.True((await instance.Jobs.SingleAsync(TestContext.Current.CancellationToken)).ArchivePresent);
    }

    private sealed class FailingWatcher(string path) : FileSystemWatcher(path)
    {
        public bool IsDisposed { get; private set; }

        public void Fail() => OnError(new ErrorEventArgs(new InternalBufferOverflowException("overflow")));

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FailingWatcherFactory : WatcherFactory
    {
        public List<FailingWatcher> Created { get; } = [];

        public override FileSystemWatcher Create(string path)
        {
            var watcher = new FailingWatcher(path);
            Created.Add(watcher);
            return watcher;
        }
    }

    [Fact]
    public async Task Failed_watcher_causes_a_rescan_and_is_replaced()
    {
        var folder = await WatchAsync();
        var factory = new FailingWatcherFactory();
        var requests = Get<ScanRequests>();
        using var service = new WatcherService(Options, Store, requests, Get<WatchSignal>(), factory, NullLogger<WatcherService>.Instance);
        await service.StartAsync(TestContext.Current.CancellationToken);
        await WaitAsync(() => factory.Created.Count == 1 && requests.Take().ContainsKey(folder.Id));

        factory.Created[0].Fail();
        var asked = requests.Take();
        Assert.Null(Assert.Contains(folder.Id, (IDictionary<int, IReadOnlyCollection<string>?>)asked)); // The whole folder.
        await WaitAsync(() => factory.Created.Count == 2);
        Assert.True(factory.Created[0].IsDisposed);

        await WaitAsync(() => requests.Take().ContainsKey(folder.Id)); // Covers the gap between the two.
        AddSimpleZip();
        await WaitAsync(() => requests.Take().TryGetValue(folder.Id, out var directories) && directories is not null);

        await Folders.SetEnabledAsync(folder.Id, false); // Changes to the folders take effect without waiting either.
        await WaitAsync(() => factory.Created[1].IsDisposed);
        await service.StopAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Fail("Timed out.");
    }
}
