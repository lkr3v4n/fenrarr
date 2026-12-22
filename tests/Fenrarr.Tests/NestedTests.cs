using System.IO.Compression;
using Fenrarr.Core;

namespace Fenrarr.Tests;

public class NestedTests : ServiceWorkspace
{
    /// <summary>level0.zip holds level1.zip and so on; each level also has a text file.</summary>
    private static byte[] Build(int level, int last)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(zip, $"text{level}.txt", new string('x', 1000));
            if (level < last)
            {
                using var inner = zip.CreateEntry($"level{level + 1}.zip").Open();
                inner.Write(Build(level + 1, last));
            }
        }

        return memory.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Depth_limits_how_far_nesting_goes(int depth)
    {
        await WatchAsync(f => (f.NestedDepth, f.PostAction) = (depth, PostAction.Delete));
        AddBytes("level0.zip", Build(0, 5));
        await SettleAndRunAsync();

        var job = await AssertJobAsync(JobState.Completed);
        Assert.False(job.HasWarning);
        Assert.Empty(Names(In));
        var files = Directory.GetFiles(Out, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).ToList();
        Assert.Equal(depth + 1, files.Count(f => f.StartsWith("text", StringComparison.Ordinal)));
        Assert.Equal(depth + 1, files.Count(f => f.EndsWith(".zip", StringComparison.Ordinal))); // Inner archives are kept.
        AssertStagingEmpty();
    }

    [Fact]
    public async Task Inner_archives_share_the_limits_of_the_outer_one()
    {
        // Two entries per level: the third level would make six.
        AddBytes("level0.zip", Build(0, 3));
        var report = await RunAsync(TestLimits with { MaxEntries = 5 }, nestedDepth: 3);
        AssertStatus(ExtractionStatus.Success, report);
        Assert.Contains(nameof(ExtractionStatus.LimitExceeded), Assert.Single(report.Warnings));
        Assert.Equal(["level1", "level1.zip", "text0.txt"], Names(report.Destination!));
        Assert.Equal(["level2.zip", "text1.txt"], Names(Path.Combine(report.Destination!, "level1")));
    }

    [Fact]
    public async Task Unsafe_inner_archive_is_left_alone()
    {
        AddZip("a.zip", zip =>
        {
            using var memory = new MemoryStream();
            using (var hostile = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                AddEntry(hostile, "../../../evil.txt");
            }

            using var inner = zip.CreateEntry("inner.zip").Open();
            inner.Write(memory.ToArray());
        });
        var report = await RunAsync(nestedDepth: 1);
        AssertStatus(ExtractionStatus.Success, report);
        Assert.Single(report.Warnings);
        Assert.Equal(["inner.zip"], Names(report.Destination!));
        Assert.Empty(Directory.GetFiles(Root, "evil.txt", SearchOption.AllDirectories));
    }
}
