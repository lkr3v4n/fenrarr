using System.Text;
using Fenrarr.Core;
using Fenrarr.Infrastructure.Jobs;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Tests;

public class ProcessingTests : ServiceWorkspace
{
    [Fact]
    public async Task Database_uses_write_ahead_logging()
    {
        var mode = await Store.ReadAsync(db => db.Database.SqlQueryRaw<string>("SELECT journal_mode AS Value FROM pragma_journal_mode").SingleAsync());
        Assert.Equal("wal", mode);
    }

    [Theory]
    [InlineData(PostAction.Keep)]
    [InlineData(PostAction.Move)]
    [InlineData(PostAction.Delete)]
    public async Task Post_action_covers_every_volume_after_success(PostAction action)
    {
        var done = Dir("done");
        await WatchAsync(f => (f.PostAction, f.MoveToDirectory) = (action, done));
        AddSet("Rar5.multi.");
        File.WriteAllText(Path.Combine(In, "other.txt"), "not part of the archive");
        await SettleAndRunAsync();

        await AssertJobAsync(JobState.Completed);
        Assert.Equal(action == PostAction.Keep ? 7 : 1, Names(In).Length);
        Assert.Equal(action == PostAction.Move ? 6 : 0, Names(done).Length);
        Assert.Equal(["Rar5.multi"], Names(Out));
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("wrong password")]
    [InlineData("not verified")]
    [InlineData("nested failure")]
    [InlineData("missing volume")]
    public async Task Post_action_never_runs_without_complete_success(string problem)
    {
        var done = Dir("done");
        var other = Dir("in2");
        var password = problem == "not verified" ? "test" : "wrong";
        await WatchAsync(f => (f.PostAction, f.NestedDepth) = (PostAction.Delete, 1), passwords: password);
        await WatchAsync(f => (f.PostAction, f.MoveToDirectory, f.NestedDepth) = (PostAction.Move, done, 1), other, password);

        switch (problem)
        {
            case "corrupt":
                AddBytes("a.rar", File.ReadAllBytes(Fixture("Rar5.rar"))[..40_000]);
                break;
            case "wrong password" or "not verified":
                Add("Rar5.encrypted_filesOnly.rar");
                break;
            case "nested failure":
                AddZip("a.zip", zip => AddEntry(zip, "inner.zip", "not a zip"));
                break;
            default:
                AddSet("Rar5.multi.", except: "Rar5.multi.part06.rar");
                break;
        }

        var before = Names(In);
        foreach (var name in before)
        {
            File.Copy(Path.Combine(In, name), Path.Combine(other, name));
        }

        await SettleAndRunAsync();

        var jobs = await JobsAsync();
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, j => Assert.Equal(
            problem switch
            {
                "missing volume" => JobState.WaitingForVolumes,
                "corrupt" or "wrong password" => JobState.Failed,
                _ => JobState.Completed,
            },
            j.State));
        Assert.All(jobs.Where(j => j.State == JobState.Completed), j => Assert.True(j.HasWarning));
        Assert.Equal(before, Names(In));
        Assert.Equal(before, Names(other));
        Assert.Empty(Names(done));
    }

    [Fact]
    public async Task Bad_archives_do_not_affect_the_others()
    {
        await WatchAsync(passwords: "wrong");
        AddSimpleZip("1.zip");
        AddBytes("2.rar", File.ReadAllBytes(Fixture("Rar5.rar"))[..30_000]);
        Add("aes.zip");
        AddZip("3.zip", zip => AddEntry(zip, "../evil"));
        AddSimpleZip("4.zip");
        await SettleAndRunAsync();

        var states = (await JobsAsync()).ToDictionary(j => j.Name, j => (j.State, j.Result));
        Assert.Equal((JobState.Completed, ExtractionStatus.Success), states["1"]);
        Assert.Equal((JobState.Failed, ExtractionStatus.Corrupt), states["2"]);
        Assert.Equal((JobState.Failed, ExtractionStatus.WrongPassword), states["aes"]);
        Assert.Equal((JobState.Failed, ExtractionStatus.UnsafeEntry), states["3"]);
        Assert.Equal((JobState.Completed, ExtractionStatus.Success), states["4"]);
        Assert.Equal(["1", "4"], Names(Out));
    }

    [Fact]
    public async Task Archive_that_changed_since_it_was_queued_is_not_deleted()
    {
        await WatchAsync(f => f.PostAction = PostAction.Delete);
        AddSimpleZip();
        await SettleAsync();
        File.SetLastWriteTimeUtc(Path.Combine(In, "a.zip"), DateTime.UtcNow.AddDays(1));
        await RunQueuedAsync();
        Assert.True((await AssertJobAsync(JobState.Completed)).HasWarning);
        Assert.Equal(["a.zip"], Names(In));
    }

    [Fact]
    public async Task Move_that_would_overwrite_moves_nothing()
    {
        var done = Dir("done");
        File.WriteAllText(Path.Combine(done, "Rar5.multi.part04.rar"), "older");
        await WatchAsync(f => (f.PostAction, f.MoveToDirectory) = (PostAction.Move, done));
        AddSet("Rar5.multi.");
        await SettleAndRunAsync();
        Assert.True((await AssertJobAsync(JobState.Completed)).HasWarning);
        Assert.Equal(6, Names(In).Length);
        Assert.Equal("older", File.ReadAllText(Path.Combine(done, Assert.Single(Names(done)))));
    }

    [Fact]
    public async Task Failed_job_can_be_retried()
    {
        await WatchAsync();
        AddSimpleZip();
        await SettleAsync();
        Directory.Delete(Out);
        await RunQueuedAsync();
        var job = await AssertJobAsync(JobState.Failed);

        Directory.CreateDirectory(Out);
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Failed); // Not by itself.
        Assert.Null(await Get<JobService>().RetryAsync(job.Id));
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);
    }

    [Fact]
    public async Task Cancelled_download_stays_cancelled_while_it_grows()
    {
        await WatchAsync();
        AddBytes("a.zip", [1]);
        await ScanAsync();
        Assert.True(await Get<JobService>().CancelAsync((await OnlyJobAsync()).Id));
        AddBytes("a.zip", [1, 2]);
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Cancelled);

        File.Delete(Path.Combine(In, "a.zip"));
        await ScanAsync();
        AddSimpleZip();
        await SettleAndRunAsync();
        Assert.Equal(JobState.Completed, (await JobsAsync())[^1].State);
    }

    [Fact]
    public async Task Stored_passwords_are_encrypted_and_work_after_a_restart()
    {
        await WatchAsync(passwords: ["Unique-Secret-1", "test"]);
        await RestartAsync();
        Add("aes.zip");
        await SettleAndRunAsync();
        await AssertJobAsync(JobState.Completed);

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Options.KeysPath));
        }

        await StopAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Options.ConfigPath, "fenrarr.db*"))
        {
            Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes("Unique-Secret-1")));
        }
    }
}
