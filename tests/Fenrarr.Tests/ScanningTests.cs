using Fenrarr.Core;
using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Tests;

public class ScanningTests : ServiceWorkspace
{
    [Fact]
    public async Task File_that_is_still_being_written_is_not_picked_up()
    {
        await WatchAsync();
        var content = File.ReadAllBytes(Fixture("Rar5.rar"));

        // Grows, pauses for less than the period, then grows again.
        foreach (var length in new[] { 10_000, 30_000, 50_000 })
        {
            AddBytes("a.rar", content[..length]);
            await ScanAsync();
            Time.Advance(TimeSpan.FromSeconds(29));
            await ScanAsync();
            await AssertJobAsync(JobState.Pending);
        }

        AddBytes("a.rar", content);
        await ScanAsync();
        Time.Advance(TimeSpan.FromSeconds(29));
        await ScanAsync();
        await AssertJobAsync(JobState.Pending);

        Time.Advance(TimeSpan.FromSeconds(1));
        await ScanAsync();
        await AssertJobAsync(JobState.Queued);
    }

    [Fact]
    public async Task A_change_of_time_alone_also_counts_as_writing()
    {
        await WatchAsync();
        AddSimpleZip();
        await ScanAsync();
        Time.Advance(TimeSpan.FromSeconds(31));
        File.SetLastWriteTimeUtc(Path.Combine(In, "a.zip"), DateTime.UtcNow.AddYears(-1));
        await ScanAsync();
        await AssertJobAsync(JobState.Pending);
    }

    [Fact]
    public async Task Download_that_stalled_too_long_fails_and_is_done_again_when_complete()
    {
        await WatchAsync(f => f.PostAction = PostAction.Delete);
        var content = File.ReadAllBytes(Fixture("Rar5.rar"));
        AddBytes("a.rar", content[..30_000]);
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Failed);
        Assert.True(File.Exists(Path.Combine(In, "a.rar")));

        AddBytes("a.rar", content);
        await SettleAndRunAsync();
        Assert.Equal([JobState.Failed, JobState.Completed], (await JobsAsync()).Select(j => j.State));
    }

    [Theory]
    [InlineData("Rar5.multi.part03.rar", "Rar5.multi.part06.rar", "Rar5.multi.part01.rar", "Rar5.multi.part02.rar", "Rar5.multi.part05.rar", "Rar5.multi.part04.rar")]
    [InlineData("Rar2.multi.r03", "Rar2.multi.r00", "Rar2.multi.rar", "Rar2.multi.r05", "Rar2.multi.r04", "Rar2.multi.r01", "Rar2.multi.r02")]
    public async Task Volumes_that_arrive_out_of_order_are_one_job(params string[] order)
    {
        await WatchAsync();
        foreach (var volume in order)
        {
            Assert.False(Directory.Exists(Path.Combine(Out, "Rar5.multi")));
            Add(volume);
            await SettleAndRunAsync();
        }

        var job = await AssertJobAsync(JobState.Completed);
        Assert.Equal(order.Length, job.Volumes.Count);
    }

    [Theory]
    [InlineData("Rar5.multi.part06.rar")] // Cannot be seen from the names.
    [InlineData("Rar5.multi.part02.rar")]
    public async Task Missing_volume_waits_then_fails_then_recovers_when_it_arrives(string missing)
    {
        await WatchAsync();
        AddSet("Rar5.multi.", except: missing);
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.WaitingForVolumes);

        Time.Advance(TimeSpan.FromHours(23));
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.WaitingForVolumes);

        Time.Advance(TimeSpan.FromHours(1));
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Failed);

        Add(missing);
        await SettleAndRunAsync();
        Assert.Equal(JobState.Completed, (await JobsAsync())[^1].State);
    }

    [Fact]
    public async Task Archives_already_present_are_listed_but_only_run_on_request()
    {
        AddSimpleZip("old.zip");
        await WatchAsync();
        await SettleAndRunAsync();
        var old = await AssertJobAsync(JobState.Cancelled);
        Assert.Equal(CancelReason.AlreadyPresent, old.CancelReason);

        Assert.Null(await Get<JobService>().RetryAsync(old.Id));
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);
    }

    [Fact]
    public async Task Archives_that_arrive_while_stopped_are_extracted()
    {
        await WatchAsync();
        await StopAsync();
        AddSimpleZip();
        await StartAsync();
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);
    }

    [Fact]
    public async Task Finished_archives_are_not_repeated_even_after_a_restart()
    {
        await WatchAsync();
        AddSimpleZip();
        AddBytes("bad.zip", [1, 2, 3]);
        await SettleAndRunAsync();
        await RestartAsync();
        await SettleAndRunAsync();
        Assert.Equal([JobState.Completed, JobState.Failed], (await JobsAsync()).Select(j => j.State));
        Assert.Equal(["a"], Names(Out));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Extracted_archives_inside_the_watched_folder_are_not_picked_up(bool subfolder)
    {
        await WatchAsync(f =>
        {
            f.OutputLocation = OutputLocation.BesideArchive;
            f.SubfolderPerArchive = subfolder;
        });
        AddZip("outer.zip", zip =>
        {
            using var inner = zip.CreateEntry("inner.zip").Open();
            inner.Write(File.ReadAllBytes(Fixture("plain.zip")));
        });
        await SettleAndRunAsync();
        await RestartAsync();
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);

        // The same path with new content is a new archive.
        var path = Path.Combine(In, subfolder ? "outer" : "", "inner.zip");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(1));
        await SettleAndRunAsync();
        Assert.Equal(2, (await JobsAsync()).Count);
    }

    [Fact]
    public async Task Removed_archive_is_cancelled_and_returns_after_a_remount()
    {
        await WatchAsync();
        AddSimpleZip();
        await ScanAsync();
        var path = Path.Combine(In, "a.zip");
        File.Move(path, Path.Combine(Root, "a.zip"));
        await ScanAsync();
        Assert.Equal(CancelReason.Removed, (await AssertJobAsync(JobState.Cancelled)).CancelReason);

        File.Move(Path.Combine(Root, "a.zip"), path);
        await SettleAndRunAsync();
        Assert.Equal(JobState.Completed, (await JobsAsync())[^1].State);
    }

    [Fact]
    public async Task Unavailable_folder_leaves_its_jobs_alone()
    {
        await WatchAsync();
        AddSimpleZip();
        await ScanAsync();
        Directory.Move(In, In + "-away");
        await ScanAsync();
        await AssertJobAsync(JobState.Pending);
        Directory.Move(In + "-away", In);
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);
    }

    [Fact]
    public async Task Subdirectories_follow_the_recursive_setting()
    {
        var flat = Dir("flat");
        await WatchAsync();
        await WatchAsync(f => f.Recursive = false, flat);
        File.Copy(Fixture("plain.zip"), Path.Combine(Dir("in/deep/deeper"), "found.zip"));
        File.Copy(Fixture("plain.zip"), Path.Combine(Dir("flat/deep"), "ignored.zip"));
        await ScanAsync();
        Assert.Equal("found", (await OnlyJobAsync()).Name);
    }

    [Fact]
    public async Task Split_zip_is_reported_as_unsupported()
    {
        await WatchAsync();
        AddBytes("a.zip", [1]);
        AddBytes("a.z01", [1]);
        await SettleAndRunAsync();
        Assert.Equal(ExtractionStatus.Unsupported, (await AssertJobAsync(JobState.Failed)).Result);
    }

    [Fact]
    public async Task Partial_scan_does_not_cancel_jobs_elsewhere()
    {
        var folder = await WatchAsync();
        AddSimpleZip();
        await ScanAsync();
        await Get<JobScanner>().ScanAsync((await Store.EnabledFoldersAsync()).Single(f => f.Id == folder.Id), [Dir("in/other")]);
        await AssertJobAsync(JobState.Pending);
    }
}
