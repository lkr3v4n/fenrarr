using Fenrarr.Core;

namespace Fenrarr.Infrastructure;

/// <summary>A class rather than a record, so that no generated ToString can print passwords.</summary>
public sealed class ExtractionJob
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string SourceDirectory { get; init; }

    public required ArchiveSet Archive { get; init; }

    /// <summary>Existing directory that receives the result and holds the staging folder.</summary>
    public required string OutputRoot { get; init; }

    public bool SubfolderPerArchive { get; init; } = true;

    /// <summary>Tried in order, after an attempt without a password.</summary>
    public IReadOnlyList<string> Passwords { get; init; } = [];

    public ExtractionLimits Limits { get; init; } = new();

    public IProgress<ExtractionProgress>? Progress { get; init; }
}

/// <param name="Destination">Folder that now holds the content, when successful.</param>
public sealed record ExtractionReport(ExtractorResult Result, string? Destination = null)
{
    public bool Succeeded => Result.Status == ExtractionStatus.Success;
}

/// <summary>Runs one archive: staging, extraction, then moving into place. Failures leave nothing behind.</summary>
public sealed class ExtractionRunner(IExtractor extractor)
{
    public async Task<ExtractionReport> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        if (job.Archive.UnsupportedReason is { } reason)
        {
            return Failure(ExtractionStatus.Unsupported, reason);
        }

        if (job.Archive.MissingVolumes.Count > 0)
        {
            return Failure(ExtractionStatus.MissingVolume, $"Missing: {string.Join(", ", job.Archive.MissingVolumes.Take(10))}");
        }

        var outputRoot = Path.GetFullPath(job.OutputRoot);
        var staging = Path.Combine(outputRoot, EntryPathValidator.StagingFolderName, job.Id.ToString("N"));
        try
        {
            PrepareStaging(outputRoot, staging);
            var content = Path.Combine(staging, "content");
            var result = await TryPasswordsAsync(job, content, cancellationToken);
            if (result.Status != ExtractionStatus.Success)
            {
                return new(result);
            }

            // Last chance to cancel: placement is quick and is not interrupted half way.
            cancellationToken.ThrowIfCancellationRequested();
            return new(result, Place(job, outputRoot, content));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(ExtractionStatus.IoError, ex.Message);
        }
        finally
        {
            DeleteStaging(staging);
        }
    }

    private static ExtractionReport Failure(ExtractionStatus status, string message) => new(new ExtractorResult(status, message));

    private static void PrepareStaging(string outputRoot, string staging)
    {
        if (!Directory.Exists(outputRoot))
        {
            throw new DirectoryNotFoundException($"Output folder '{outputRoot}' does not exist.");
        }

        var stagingRoot = new DirectoryInfo(Path.GetDirectoryName(staging)!);
        if (stagingRoot.LinkTarget is not null)
        {
            throw new IOException($"'{stagingRoot.FullName}' is a link. Remove it and try again.");
        }

        // Rename a small folder first, so that a mount problem shows before hours of extraction and not after.
        var probe = Path.Combine(staging, "probe");
        Directory.CreateDirectory(probe);
        var landed = Path.Combine(outputRoot, $"{EntryPathValidator.StagingFolderName}-probe-{Path.GetFileName(staging)}");
        if (AtomicMove.TryMove(probe, landed))
        {
            Directory.Delete(landed);
        }
    }

    private async Task<ExtractorResult> TryPasswordsAsync(ExtractionJob job, string content, CancellationToken cancellationToken)
    {
        var result = new ExtractorResult(ExtractionStatus.WrongPassword);
        foreach (var password in job.Passwords.Prepend(null))
        {
            if (Directory.Exists(content))
            {
                Directory.Delete(content, recursive: true);
            }

            Directory.CreateDirectory(content);
            result = await extractor.ExtractAsync(
                new ExtractorRequest
                {
                    VolumePaths = [.. job.Archive.Volumes.Select(v => Path.Combine(job.SourceDirectory, v))],
                    Format = job.Archive.Format,
                    TargetDirectory = content,
                    Limits = job.Limits,
                    Password = password,
                    Progress = job.Progress,
                },
                cancellationToken);

            if (result.Status != ExtractionStatus.WrongPassword)
            {
                break;
            }
        }

        return result;
    }

    private static string Place(ExtractionJob job, string outputRoot, string content)
    {
        if (!job.SubfolderPerArchive && TryPlaceLoose(outputRoot, content))
        {
            return outputRoot;
        }

        // A file named "...rar" would otherwise give the folder name "..".
        var name = job.Archive.Name.Trim('.', ' ') is { Length: > 0 } trimmed ? job.Archive.Name.TrimEnd('.', ' ') : "archive";
        if (name.Equals(EntryPathValidator.StagingFolderName, StringComparison.OrdinalIgnoreCase))
        {
            name = "archive";
        }

        for (var i = 0; ; i++)
        {
            var destination = Path.Combine(outputRoot, i == 0 ? name : $"{name} ({i})");
            if (AtomicMove.TryMove(content, destination))
            {
                return destination;
            }
        }
    }

    /// <summary>Moves the top-level items straight into the output folder: all of them, or none.</summary>
    private static bool TryPlaceLoose(string outputRoot, string content)
    {
        var moves = Directory.EnumerateFileSystemEntries(content)
            .Select(source => (Source: source, Destination: Path.Combine(outputRoot, Path.GetFileName(source))))
            .ToList();
        if (moves.Any(m => Path.Exists(m.Destination)))
        {
            return false;
        }

        var done = new Stack<(string Source, string Destination)>();
        var complete = false;
        try
        {
            foreach (var move in moves)
            {
                if (!AtomicMove.TryMove(move.Source, move.Destination))
                {
                    return false;
                }

                done.Push(move);
            }

            return complete = true;
        }
        finally
        {
            while (!complete && done.TryPop(out var move))
            {
                AtomicMove.TryMove(move.Destination, move.Source);
            }
        }
    }

    private static void DeleteStaging(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Must not hide the real outcome. Leftovers are cleaned up at the next start.
        }
    }
}
