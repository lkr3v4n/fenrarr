using Fenrarr.Core;
using Fenrarr.Infrastructure;

namespace Fenrarr.Tests;

public class PlacementTests : Workspace
{
    private void AddSimpleZip(string name = "a.zip") => AddZip(name, zip =>
    {
        AddEntry(zip, "one.txt", "new");
        AddEntry(zip, "dir/two.txt", "new");
    });

    [Fact]
    public async Task Existing_folders_get_a_numbered_neighbour()
    {
        AddSimpleZip();
        Directory.CreateDirectory(Path.Combine(Out, "a")); // Even an empty folder is not reused.
        File.WriteAllText(Path.Combine(Out, "a (1)"), "a file with that name");

        Assert.Equal("a (2)", Path.GetFileName((await RunAsync()).Destination));
        Assert.Equal("a (3)", Path.GetFileName((await RunAsync()).Destination));
        Assert.Empty(Names(Path.Combine(Out, "a")));
        Assert.Equal("a file with that name", File.ReadAllText(Path.Combine(Out, "a (1)")));
    }

    [Fact]
    public async Task Without_subfolder_content_goes_straight_into_the_output()
    {
        AddSimpleZip();
        var report = await RunAsync(subfolder: false);
        Assert.Equal(Path.GetFullPath(Out), report.Destination);
        Assert.Equal([EntryPathValidator.StagingFolderName, "dir", "one.txt"], Names(Out));
        AssertStagingEmpty();
    }

    [Theory]
    [InlineData("one.txt")]
    [InlineData("dir")]
    public async Task Without_subfolder_a_clash_puts_everything_in_a_folder(string clash)
    {
        AddSimpleZip();
        File.WriteAllText(Path.Combine(Out, clash), "old");
        var report = await RunAsync(subfolder: false);
        Assert.Equal("a", Path.GetFileName(report.Destination));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Out, clash)));
        Assert.Equal([EntryPathValidator.StagingFolderName, "a", clash], Names(Out));
    }

    [Theory]
    [InlineData("...zip")]
    [InlineData(".fenrarr-staging.zip")]
    public async Task Archive_name_cannot_redirect_the_output(string name)
    {
        AddSimpleZip(name);
        Assert.Equal(Path.Combine(Path.GetFullPath(Out), "archive"), (await RunAsync()).Destination);
    }

    [Fact]
    public async Task Cancelling_during_extraction_leaves_nothing_behind()
    {
        Add("Rar5.rar");
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RunAsync(progress: new CancelOnFirstWrite(cancellation), cancellation: cancellation));
        AssertNothingLeft();
    }

    [Fact]
    public async Task Missing_output_folder_is_an_error_and_is_not_created()
    {
        AddSimpleZip();
        Directory.Delete(Out);
        AssertStatus(ExtractionStatus.IoError, await RunAsync());
        Assert.False(Directory.Exists(Out));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Moving_between_mounts_fails_instead_of_copying(bool directory)
    {
        var source = Path.Combine(In, "source");
        if (directory)
        {
            Directory.CreateDirectory(source);
        }
        else
        {
            File.WriteAllText(source, "x");
        }

        // On Linux these really are two mounts. On Windows only the drive letters are compared.
        var other = OperatingSystem.IsWindows() ? @"\\?\Z:\fenrarr-test" : $"/dev/shm/fenrarr-test-{Guid.NewGuid():N}";
        Assert.Throws<DifferentMountException>(() => AtomicMove.TryMove(source, other));
        Assert.True(Path.Exists(source));
        Assert.False(Path.Exists(other));
    }

    [Fact]
    public async Task Linked_staging_folder_is_refused()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Creating links on Windows needs extra rights. Covered by the Linux run.");
        }

        AddSimpleZip();
        Directory.CreateSymbolicLink(Path.Combine(Out, EntryPathValidator.StagingFolderName), "/dev/shm");
        AssertStatus(ExtractionStatus.IoError, await RunAsync());
    }

    private sealed class CancelOnFirstWrite(CancellationTokenSource source) : IProgress<ExtractionProgress>
    {
        public void Report(ExtractionProgress value) => source.Cancel();
    }
}
