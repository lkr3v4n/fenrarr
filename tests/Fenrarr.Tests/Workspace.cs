using System.IO.Compression;
using System.Text;
using Fenrarr.Core;
using Fenrarr.Infrastructure;

namespace Fenrarr.Tests;

/// <summary>A temporary directory with an "in" folder for archives and an "out" folder for results.</summary>
public abstract class Workspace : IDisposable
{
    protected static readonly ExtractionLimits TestLimits = new() { FreeSpaceReserveBytes = 0 };

    private readonly string _root = Directory.CreateTempSubdirectory("fenrarr-test-").FullName;

    protected Workspace()
    {
        Directory.CreateDirectory(In);
        Directory.CreateDirectory(Out);
    }

    protected string In => Path.Combine(_root, "in");

    protected string Out => Path.Combine(_root, "out");

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected static string Fixture(string name)
    {
        var folder = name.EndsWith(".zip", StringComparison.Ordinal) ? "Zip" : "Rar";
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name);
        Assert.True(File.Exists(path), $"Fixture '{name}' has not been provided. See Fixtures/README.md.");
        return path;
    }

    protected void Add(params string[] fixtures)
    {
        foreach (var name in fixtures)
        {
            File.Copy(Fixture(name), Path.Combine(In, name));
        }
    }

    protected void AddSet(string prefix, params string[] except)
    {
        var files = Directory.GetFiles(Path.GetDirectoryName(Fixture("Rar5.rar"))!, prefix + "*").Select(f => Path.GetFileName(f)!);
        Add([.. files.Except(except)]);
    }

    protected void AddBytes(string name, byte[] content) => File.WriteAllBytes(Path.Combine(In, name), content);

    protected void AddZip(string name, Action<ZipArchive> build)
    {
        using var zip = ZipFile.Open(Path.Combine(In, name), ZipArchiveMode.Create);
        build(zip);
    }

    protected static ZipArchiveEntry AddEntry(ZipArchive zip, string name, string content = "content")
    {
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
        return entry;
    }

    /// <summary>Extracts the only archive set in "in".</summary>
    protected Task<ExtractionReport> RunAsync(
        ExtractionLimits? limits = null,
        bool subfolder = true,
        string[]? passwords = null,
        Func<string, long>? freeSpace = null,
        IProgress<ExtractionProgress>? progress = null,
        CancellationTokenSource? cancellation = null) =>
        new ExtractionRunner(new SharpCompressExtractor(freeSpace)).RunAsync(
            new ExtractionJob
            {
                SourceDirectory = In,
                Archive = Assert.Single(VolumeGrouper.Group(Directory.GetFiles(In).Select(f => Path.GetFileName(f)!))),
                OutputRoot = Out,
                SubfolderPerArchive = subfolder,
                Passwords = passwords ?? [],
                Limits = limits ?? TestLimits,
                Progress = progress,
            },
            cancellation?.Token ?? TestContext.Current.CancellationToken);

    protected static void AssertStatus(ExtractionStatus expected, ExtractionReport report) =>
        Assert.True(expected == report.Result.Status, $"Expected {expected} but got {report.Result}");

    /// <summary>Fails if the job left anything behind anywhere: only the inputs and an empty staging root may exist.</summary>
    protected void AssertNothingLeft()
    {
        Assert.Equal(["in", "out"], Names(_root));
        Assert.All(Names(Out), n => Assert.Equal(EntryPathValidator.StagingFolderName, n));
        AssertStagingEmpty();
    }

    protected void AssertStagingEmpty()
    {
        var staging = Path.Combine(Out, EntryPathValidator.StagingFolderName);
        Assert.True(!Directory.Exists(staging) || Names(staging).Length == 0, "Staging was not cleaned up.");
    }

    protected static string[] Names(string directory) =>
        [.. Directory.EnumerateFileSystemEntries(directory).Select(e => Path.GetFileName(e)!).Order(StringComparer.Ordinal)];
}
