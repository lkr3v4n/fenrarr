using System.Collections.Concurrent;
using Fenrarr.Core;
using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Tests;

public class SchedulerTests : ServiceWorkspace
{
    private readonly BlockingExtractor _extractor = new();

    public SchedulerTests() => Extractor = _extractor;

    /// <summary>Each extraction runs until it is released or cancelled.</summary>
    private sealed class BlockingExtractor : IExtractor
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _running = new();

        public IEnumerable<string> Running => _running.Keys.Order(StringComparer.Ordinal);

        public void Release(string name) => _running[name].SetResult();

        public async Task<ExtractorResult> ExtractAsync(ExtractorRequest request, CancellationToken cancellationToken)
        {
            var name = Path.GetFileNameWithoutExtension(request.VolumePaths[0]);
            var release = _running[name] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(request.TargetDirectory, "partial"), "x", cancellationToken);
                await release.Task.WaitAsync(cancellationToken);
                return new(ExtractionStatus.Success, null, 1, 1, true);
            }
            finally
            {
                _running.TryRemove(name, out _);
            }
        }
    }

    private async Task StartAndExpectAsync(params string[] names)
    {
        await Get<JobScheduler>().StartReadyAsync();
        await WaitForAsync(() => _extractor.Running.SequenceEqual(names));
        await Task.Delay(50, TestContext.Current.CancellationToken); // Would show one too many.
        Assert.Equal(names, _extractor.Running);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private async Task ReleaseAsync(string name)
    {
        var running = Get<JobService>().Progress.Count;
        _extractor.Release(name);
        await WaitForAsync(() => Get<JobService>().Progress.Count < running);
    }

    [Fact]
    public async Task Limits_apply_globally_and_per_folder_and_a_full_folder_does_not_block_others()
    {
        var second = Dir("in2");
        await WatchAsync();
        await WatchAsync(f => f.ConcurrencyLimit = 2, second);
        AddSimpleZip("a1.zip");
        AddSimpleZip("a2.zip");
        await SettleAsync();
        foreach (var name in new[] { "b1.zip", "b2.zip" })
        {
            File.Copy(Path.Combine(In, "a1.zip"), Path.Combine(second, name));
        }

        await SettleAsync();

        await StartAndExpectAsync("a1", "b1"); // a2 is older than b1, but its folder is full.
        await ReleaseAsync("b1");
        await StartAndExpectAsync("a1", "b2");
        await ReleaseAsync("a1");
        await StartAndExpectAsync("a2", "b2");
        await ReleaseAsync("a2");
        await ReleaseAsync("b2");
        Assert.All(await JobsAsync(), j => Assert.Equal(JobState.Completed, j.State));
    }

    [Fact]
    public async Task Cancelling_a_running_job_cleans_up_and_is_final()
    {
        await WatchAsync(f => f.PostAction = PostAction.Delete);
        AddSimpleZip();
        await SettleAsync();
        await StartAndExpectAsync("a");
        Assert.True(await Get<JobService>().CancelAsync((await OnlyJobAsync()).Id));
        await Get<JobScheduler>().WhenIdleAsync();

        await SettleAsync();
        var job = await AssertJobAsync(JobState.Cancelled);
        Assert.Equal(CancelReason.User, job.CancelReason);
        Assert.False(await Get<JobService>().CancelAsync(job.Id));
        Assert.Equal(["a.zip"], Names(In));
        Assert.Empty(Names(Out));
    }

    [Fact]
    public async Task Shutdown_puts_running_jobs_back_in_the_queue()
    {
        await WatchAsync();
        AddSimpleZip();
        await SettleAsync();
        await StartAndExpectAsync("a");
        await RestartAsync();
        await AssertJobAsync(JobState.Queued);
        Assert.Empty(Names(Out));
        await StartAndExpectAsync("a");
        await ReleaseAsync("a");
        await AssertJobAsync(JobState.Completed);
    }
}
