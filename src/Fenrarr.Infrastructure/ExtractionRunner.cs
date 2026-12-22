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

    public int NestedDepth { get; init; }

    /// <summary>Tried in order, after an attempt without a password.</summary>
    public IReadOnlyList<string> Passwords { get; init; } = [];

    public ExtractionLimits Limits { get; init; } = new();

    public IProgress<ExtractionProgress>? Progress { get; init; }

    internal string Staging => ExtractionRunner.StagingPath(OutputRoot, Id);

    internal string Content => Path.Combine(Staging, "content");
}

/// <param name="Warnings">Inner archives that could not be extracted.</param>
/// <param name="Destination">Folder that now holds the content, once placed.</param>
public sealed record ExtractionReport(ExtractorResult Result, IReadOnlyList<string> Warnings, string? Destination = null)
{
    public bool Succeeded => Result.Status == ExtractionStatus.Success;
}

public sealed record PlannedMove(string Source, string Destination);

/// <param name="Destination">Folder that holds the content afterwards.</param>
public sealed record PlacementPlan(string Destination, IReadOnlyList<PlannedMove> Moves);

/// <summary>
/// Runs one archive in two steps: extract into staging, then move into place. The caller can save its progress in
/// between. Failed extractions leave nothing behind.
/// </summary>
public sealed class ExtractionRunner(IExtractor extractor)
{
    public static string StagingPath(string outputRoot, Guid id) =>
        Path.Combine(Path.GetFullPath(outputRoot), EntryPathValidator.StagingFolderName, id.ToString("N"));

    /// <summary>Does both steps.</summary>
    public async Task<ExtractionReport> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        var report = await ExtractAsync(job, cancellationToken);
        if (!report.Succeeded)
        {
            return report;
        }

        try
        {
            while (true)
            {
                var plan = PlanPlacement(job);
                if (TryPlace(plan))
                {
                    return report with { Destination = plan.Destination };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(ExtractionStatus.IoError, ex.Message);
        }
        finally
        {
            DeleteStaging(job.OutputRoot, job.Id);
        }
    }

    /// <summary>On success the content is in staging, ready to be placed. Otherwise staging is removed.</summary>
    public async Task<ExtractionReport> ExtractAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        var succeeded = false;
        try
        {
            PrepareStaging(job);
            var budget = new ExtractionBudget(job.Limits, job.Archive.Volumes.Sum(v => new FileInfo(Path.Combine(job.SourceDirectory, v)).Length));
            var result = await ExtractSetAsync(job, job.SourceDirectory, job.Archive, job.Content, budget, cancellationToken);
            var report = new ExtractionReport(result, []);
            if (report.Succeeded && job.NestedDepth > 0)
            {
                report = await ExtractNestedAsync(job, report, budget, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            succeeded = report.Succeeded;
            return report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(ExtractionStatus.IoError, ex.Message);
        }
        finally
        {
            if (!succeeded)
            {
                DeleteStaging(job.OutputRoot, job.Id);
            }
        }
    }

    public static PlacementPlan PlanPlacement(ExtractionJob job)
    {
        var outputRoot = Path.GetFullPath(job.OutputRoot);
        if (!job.SubfolderPerArchive)
        {
            var moves = Directory.EnumerateFileSystemEntries(job.Content)
                .Select(source => new PlannedMove(source, Path.Combine(outputRoot, Path.GetFileName(source))))
                .ToList();
            if (!moves.Any(m => Path.Exists(m.Destination)))
            {
                return new(outputRoot, moves);
            }
        }

        return PlanFolder(job);
    }

    /// <summary>Puts whatever is in staging into one new folder.</summary>
    public static PlacementPlan PlanFolder(ExtractionJob job)
    {
        var destination = FreeFolder(Path.GetFullPath(job.OutputRoot), job.Archive.Name);
        return new(destination, [new(job.Content, destination)]);
    }

    /// <summary>Makes all the moves or none. False when a destination has appeared since the plan was made.</summary>
    public static bool TryPlace(PlacementPlan plan)
    {
        var done = new Stack<PlannedMove>();
        var complete = false;
        try
        {
            foreach (var move in plan.Moves)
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

    /// <returns>False when something could not be removed. It never throws, so it cannot hide the real outcome.</returns>
    public static bool DeleteStaging(string outputRoot, Guid id)
    {
        var staging = StagingPath(outputRoot, id);
        var stagingRoot = new DirectoryInfo(Path.GetDirectoryName(staging)!);
        if (!Directory.Exists(outputRoot))
        {
            return false; // Possibly just not mounted.
        }

        if (!stagingRoot.Exists || stagingRoot.LinkTarget is not null)
        {
            return true; // Nothing of ours: a linked staging root is refused before anything is written.
        }

        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            // Only succeeds when no other job is using it.
            stagingRoot.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return true;
    }

    private static ExtractionReport Failure(ExtractionStatus status, string message) => new(new ExtractorResult(status, message), []);

    private static void PrepareStaging(ExtractionJob job)
    {
        var outputRoot = Path.GetFullPath(job.OutputRoot);
        if (!Directory.Exists(outputRoot))
        {
            throw new DirectoryNotFoundException($"Output folder '{outputRoot}' does not exist.");
        }

        var stagingRoot = new DirectoryInfo(Path.GetDirectoryName(job.Staging)!);
        if (stagingRoot.LinkTarget is not null)
        {
            throw new IOException($"'{stagingRoot.FullName}' is a link. Remove it and try again.");
        }

        var probe = Path.Combine(job.Staging, "probe");
        CreateDirectoryWithRetry(probe);

        // Rename a small folder first, so that a mount problem shows before hours of extraction and not after.
        var landed = Path.Combine(outputRoot, $"{EntryPathValidator.StagingFolderName}-probe-{job.Id:N}");
        if (AtomicMove.TryMove(probe, landed))
        {
            Directory.Delete(landed);
        }
    }

    /// <summary>Another job may remove the empty staging root between two steps of creating a folder below it.</summary>
    private static void CreateDirectoryWithRetry(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(path);
                return;
            }
            catch (DirectoryNotFoundException) when (attempt < 10)
            {
            }
        }
    }

    private async Task<ExtractorResult> ExtractSetAsync(
        ExtractionJob job, string directory, ArchiveSet archive, string target, ExtractionBudget budget, CancellationToken cancellationToken)
    {
        if (archive.UnsupportedReason is { } reason)
        {
            return new(ExtractionStatus.Unsupported, reason);
        }

        if (archive.MissingVolumes.Count > 0)
        {
            return new(ExtractionStatus.MissingVolume, $"Missing: {SafeText.Printable(string.Join(", ", archive.MissingVolumes.Take(10)))}");
        }

        var (bytes, entries) = (budget.BytesWritten, budget.Entries);
        var result = new ExtractorResult(ExtractionStatus.WrongPassword);
        foreach (var password in job.Passwords.Prepend(null))
        {
            // A failed attempt is deleted, so it does not count against the limits.
            DeleteIfPresent(target);
            (budget.BytesWritten, budget.Entries) = (bytes, entries);

            Directory.CreateDirectory(target);
            result = await extractor.ExtractAsync(
                new ExtractorRequest
                {
                    VolumePaths = [.. archive.Volumes.Select(v => Path.Combine(directory, v))],
                    Format = archive.Format,
                    TargetDirectory = target,
                    Budget = budget,
                    Password = password,
                    Progress = job.Progress,
                },
                cancellationToken);

            if (result.Status != ExtractionStatus.WrongPassword)
            {
                break;
            }
        }

        if (result.Status != ExtractionStatus.Success)
        {
            DeleteIfPresent(target);
            (budget.BytesWritten, budget.Entries) = (bytes, entries);
        }

        return result;
    }

    /// <summary>Extracts archives found in the content, each into a folder beside it. The inner archive is kept.</summary>
    private async Task<ExtractionReport> ExtractNestedAsync(
        ExtractionJob job, ExtractionReport outer, ExtractionBudget budget, CancellationToken cancellationToken)
    {
        var result = outer.Result;
        var warnings = new List<string>();
        var search = new List<string> { job.Content };
        var count = 0;

        for (var level = 1; level <= job.NestedDepth && search.Count > 0; level++)
        {
            var found = search
                .SelectMany(root => Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Prepend(root))
                .SelectMany(directory => VolumeGrouper.Group(Directory.EnumerateFiles(directory).Select(f => Path.GetFileName(f)))
                    .Select(set => (Directory: directory, Set: set)))
                .ToList();
            search = [];

            foreach (var (directory, set) in found)
            {
                var target = Path.Combine(job.Staging, $"nested-{++count}");
                var inner = await TryExtractInnerAsync(job, directory, set, target, budget, cancellationToken);
                if (inner.Status != ExtractionStatus.Success)
                {
                    var name = SafeText.Printable(Path.GetRelativePath(job.Content, Path.Combine(directory, set.Volumes[0])));
                    warnings.Add($"Inner archive '{name}' was not extracted: {inner.Status}. {inner.Message}");
                    continue;
                }

                var destination = FreeFolder(directory, set.Name);
                if (!AtomicMove.TryMove(target, destination))
                {
                    throw new IOException("Staging was changed by another program.");
                }

                search.Add(destination);
                result = result with
                {
                    BytesWritten = result.BytesWritten + inner.BytesWritten,
                    FilesWritten = result.FilesWritten + inner.FilesWritten,
                    IntegrityVerified = result.IntegrityVerified && inner.IntegrityVerified,
                };
            }
        }

        return new(result, warnings);
    }

    private async Task<ExtractorResult> TryExtractInnerAsync(
        ExtractionJob job, string directory, ArchiveSet set, string target, ExtractionBudget budget, CancellationToken cancellationToken)
    {
        try
        {
            return await ExtractSetAsync(job, directory, set, target, budget, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(ExtractionStatus.IoError, ex.Message);
        }
    }

    private static void DeleteIfPresent(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string FreeFolder(string parent, string archiveName)
    {
        // A file named "...rar" would otherwise give the folder name "..".
        var name = archiveName.TrimEnd('.', ' ');
        if (name.Length == 0 || name.Equals(EntryPathValidator.StagingFolderName, StringComparison.OrdinalIgnoreCase))
        {
            name = "archive";
        }

        for (var i = 0; ; i++)
        {
            var folder = Path.Combine(parent, i == 0 ? name : $"{name} ({i})");
            if (!Path.Exists(folder))
            {
                return folder;
            }
        }
    }
}
