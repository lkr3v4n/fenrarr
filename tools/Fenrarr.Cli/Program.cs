using Fenrarr.Core;
using Fenrarr.Infrastructure;

const string passwordVariable = "FENRARR_PASSWORD";

if (args is not ["extract", var archivePath, "--output", var output])
{
    Console.Error.WriteLine($"Usage: fenrarr extract <archive> --output <directory>\nSet {passwordVariable} for encrypted archives.");
    return 2;
}

var archive = new FileInfo(archivePath);
if (!archive.Exists)
{
    Console.Error.WriteLine($"Not found: {archive.FullName}");
    return 2;
}

var set = VolumeGrouper.Group(archive.Directory!.EnumerateFiles().Select(f => f.Name))
    .FirstOrDefault(s => s.Volumes.Contains(archive.Name));
if (set is null)
{
    Console.Error.WriteLine("Not a zip or rar archive.");
    return 2;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var password = Environment.GetEnvironmentVariable(passwordVariable);
Console.WriteLine($"{set.Name}: {set.Volumes.Count} volume(s)");

try
{
    var report = await new ExtractionRunner(new SharpCompressExtractor()).RunAsync(
        new ExtractionJob
        {
            SourceDirectory = archive.DirectoryName!,
            Archive = set,
            OutputRoot = output,
            Passwords = string.IsNullOrEmpty(password) ? [] : [password],
        },
        cancellation.Token);

    if (!report.Succeeded)
    {
        Console.Error.WriteLine($"{report.Result.Status}: {report.Result.Message}");
        return 1;
    }

    Console.WriteLine($"Extracted {report.Result.FilesWritten} file(s), {report.Result.BytesWritten} bytes, to {report.Destination}");
    if (!report.Result.IntegrityVerified)
    {
        Console.WriteLine("Warning: integrity not verified. Keep the original archive.");
    }

    return 0;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
