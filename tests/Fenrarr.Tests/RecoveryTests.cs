using Fenrarr.Core;
using Fenrarr.Infrastructure;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Tests;

/// <summary>Recreates what a crash leaves behind at each step. A real crash is in <see cref="ServiceProcessTests"/>.</summary>
public class RecoveryTests : ServiceWorkspace
{
    /// <summary>A job that is marked as extracting, with content in its staging folder.</summary>
    private async Task<(Job Job, string Content)> InterruptAsync(Action<WatchedFolder>? configure = null)
    {
        await WatchAsync(configure);
        AddSimpleZip();
        await SettleAsync();
        await Store.ChangeAsync(async db =>
        {
            var saved = await db.Jobs.SingleAsync();
            saved.ChangeState(JobState.Extracting, DateTime.UtcNow, "Extracting.");
            saved.OutputRoot = Out;
            saved.StagingMayExist = true;
        });
        var job = await OnlyJobAsync();
        var content = Directory.CreateDirectory(Path.Combine(ExtractionRunner.StagingPath(Out, job.StagingId), "content")).FullName;
        File.WriteAllText(Path.Combine(content, "one.txt"), "staged");
        File.WriteAllText(Path.Combine(content, "two.txt"), "staged");
        return (job, content);
    }

    private Task PlanAsync(params (string Source, string Destination)[] moves) => Store.ChangeAsync(async db =>
    {
        var job = await db.Jobs.SingleAsync();
        job.IntegrityVerified = true;
        job.FilesWritten = 2;
        job.Destination = Path.Combine(Out, "a");
        job.Placements.AddRange(moves.Select(m => new Placement { Source = m.Source, Destination = m.Destination }));
    });

    [Fact]
    public async Task Interrupted_extraction_starts_again_from_nothing()
    {
        await InterruptAsync();
        await RestartAsync();
        Assert.Empty(Names(Out));
        await AssertJobAsync(JobState.Queued);
        await RunQueuedAsync();
        await AssertJobAsync(JobState.Completed);
        Assert.Equal(["file.txt"], Names(Path.Combine(Out, "a")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_placement_is_finished_without_extracting_again(bool alreadyMoved)
    {
        var (_, content) = await InterruptAsync(f => f.PostAction = PostAction.Delete);
        var destination = Path.Combine(Out, "a");
        await PlanAsync((content, destination));
        if (alreadyMoved)
        {
            Directory.Move(content, destination);
        }

        await RestartAsync();
        await AssertJobAsync(JobState.Completed);
        Assert.Equal(["a"], Names(Out));
        Assert.Equal(["one.txt", "two.txt"], Names(destination));
        Assert.Empty(Names(In)); // The post-action still ran.
    }

    [Fact]
    public async Task Placement_interrupted_between_two_files_is_finished()
    {
        var (_, content) = await InterruptAsync(f => f.SubfolderPerArchive = false);
        await PlanAsync(
            (Path.Combine(content, "one.txt"), Path.Combine(Out, "one.txt")),
            (Path.Combine(content, "two.txt"), Path.Combine(Out, "two.txt")));
        File.Move(Path.Combine(content, "one.txt"), Path.Combine(Out, "one.txt"));
        await RestartAsync();
        await AssertJobAsync(JobState.Completed);
        Assert.Equal(["one.txt", "two.txt"], Names(Out));
    }

    [Fact]
    public async Task Placement_whose_target_was_taken_meanwhile_overwrites_nothing()
    {
        var (_, content) = await InterruptAsync();
        var destination = Path.Combine(Out, "a");
        await PlanAsync((content, destination));
        Directory.CreateDirectory(destination);
        await RestartAsync();
        Assert.Equal(Path.Combine(Out, "a (1)"), (await AssertJobAsync(JobState.Completed)).Destination);
        Assert.Empty(Names(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_post_action_resumes_only_for_unchanged_volumes(bool changed)
    {
        await WatchAsync();
        AddSet("Rar5.multi.");
        await SettleAndRunAsync();
        await Store.ChangeAsync(async db =>
        {
            (await db.Folders.SingleAsync()).PostAction = PostAction.Delete;
            (await db.Jobs.SingleAsync()).PostActionPending = true;
        });
        File.Delete(Path.Combine(In, "Rar5.multi.part01.rar"));
        if (changed)
        {
            File.AppendAllText(Path.Combine(In, "Rar5.multi.part02.rar"), "x");
        }

        await RestartAsync();
        var job = await AssertJobAsync(JobState.Completed);
        Assert.False(job.PostActionPending);
        Assert.Equal(changed, job.HasWarning);
        Assert.Equal(changed ? 5 : 0, Names(In).Length);
    }

    [Fact]
    public async Task Only_staging_that_belongs_to_a_job_is_removed()
    {
        await InterruptAsync();
        var foreign = Dir($"out/{EntryPathValidator.StagingFolderName}/not-ours");
        await RestartAsync();
        Assert.Equal(["not-ours"], Names(Path.GetDirectoryName(foreign)!));
    }

    [Fact]
    public async Task Leftover_migration_lock_does_not_block_startup()
    {
        // The row that EF writes before migrating, as left behind by a killed process.
        await Store.ChangeAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" ("Id" INTEGER NOT NULL PRIMARY KEY, "Timestamp" TEXT NOT NULL);
            INSERT OR REPLACE INTO "__EFMigrationsLock" VALUES (1, '2026-01-01');
            """));
        await RestartAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Second_instance_on_the_same_configuration_is_refused() =>
        Assert.Throws<InvalidOperationException>(() => InstanceLock.Acquire(Options.ConfigPath));
}
