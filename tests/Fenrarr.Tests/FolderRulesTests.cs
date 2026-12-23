using Fenrarr.Core;
using Fenrarr.Infrastructure.Jobs;

namespace Fenrarr.Tests;

public class FolderRulesTests : ServiceWorkspace
{
    private Task<string?> TryAddAsync(string path, Action<WatchedFolder>? configure = null)
    {
        var folder = new WatchedFolder { Path = path };
        configure?.Invoke(folder);
        return Get<FolderService>().AddAsync(folder, Array.Empty<string>());
    }

    [Fact]
    public async Task Folders_outside_the_data_root_are_refused()
    {
        Assert.NotNull(await TryAddAsync(Path.GetTempPath()));
        Assert.NotNull(await TryAddAsync(Path.Combine(In, "..", "..")));
        Assert.NotNull(await TryAddAsync(In, f => (f.OutputLocation, f.OutputDirectory) = (OutputLocation.ChosenDirectory, Path.GetTempPath())));
        Assert.NotNull(await TryAddAsync(In, f => (f.PostAction, f.MoveToDirectory) = (PostAction.Move, Path.GetTempPath())));
        Assert.NotNull(await TryAddAsync(Path.Combine(Root, "missing")));
        Assert.Null(await TryAddAsync(In));
    }

    [Fact]
    public async Task Overlaps_and_move_loops_are_refused()
    {
        Assert.Null(await TryAddAsync(Dir("a/b"), f => (f.PostAction, f.MoveToDirectory) = (PostAction.Move, Dir("done/x"))));
        Assert.NotNull(await TryAddAsync(Dir("a/b")));
        Assert.NotNull(await TryAddAsync(Dir("a/b/c")));
        Assert.NotNull(await TryAddAsync(Dir("a")));
        Assert.NotNull(await TryAddAsync(Dir("done")));
        Assert.NotNull(await TryAddAsync(In, f => (f.PostAction, f.MoveToDirectory) = (PostAction.Move, Dir("in/done"))));
        Assert.Null(await TryAddAsync(Dir("a/bb")));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 4)]
    [InlineData(1, -1)]
    public async Task Numbers_out_of_range_are_refused(int concurrency, int depth) =>
        Assert.NotNull(await TryAddAsync(In, f => (f.ConcurrencyLimit, f.NestedDepth) = (concurrency, depth)));

    [Fact]
    public async Task Links_cannot_lead_out_of_the_data_root()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating links on Windows needs extra rights. Covered by the Linux run.");
        }

        var outside = Directory.CreateTempSubdirectory("fenrarr-outside-");
        try
        {
            File.Copy(Fixture("plain.zip"), Path.Combine(outside.FullName, "outside.zip"));
            Directory.CreateSymbolicLink(Path.Combine(Root, "link"), outside.FullName);
            Directory.CreateSymbolicLink(Path.Combine(Root, "link2"), "link"); // A relative link to a link.
            Assert.NotNull(await TryAddAsync(Path.Combine(Root, "link")));
            Assert.NotNull(await TryAddAsync(Path.Combine(Root, "link2")));

            // A link inside a watched folder is not followed, whether it is a directory or a file.
            await WatchAsync();
            Directory.CreateSymbolicLink(Path.Combine(In, "sub"), outside.FullName);
            File.CreateSymbolicLink(Path.Combine(In, "file.zip"), Path.Combine(outside.FullName, "outside.zip"));
            await ScanAsync();
            Assert.Empty(await JobsAsync());

            // A watched folder that is swapped for a link later is not scanned either.
            Directory.Delete(In, recursive: true);
            Directory.CreateSymbolicLink(In, outside.FullName);
            await ScanAsync();
            Assert.Empty(await JobsAsync());
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }
}
